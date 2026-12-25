using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;
using StrmAssistant.Common.OfflineMarkers;
using StrmAssistant.Common;
using StrmAssistant.Options;
using StrmAssistant.Properties;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StrmAssistant.ScheduledTask
{
    public sealed class OfflineIntroCreditsTask : IScheduledTask
    {
        private readonly ILibraryManager _library;
        private readonly IItemRepository _repo;
        private readonly IFfmpegManager _ffmpeg;
        private readonly ILogger _log;
        internal static readonly SemaphoreSlim MarkerTaskGate=new SemaphoreSlim(1,1);
        public OfflineIntroCreditsTask(ILibraryManager library,IItemRepository repo,IFfmpegManager ffmpeg)
        { _library=library;_repo=repo;_ffmpeg=ffmpeg;_log=Plugin.Instance.Logger; }
        public string Category=>Resources.ResourceManager.GetString("PluginOptions_EditorTitle_Strm_Assistant",Plugin.Instance.DefaultUICulture);
        public string Key=>"OfflineIntroCreditsTask";
        public string Name=>"Detect Intro and Credits (Offline)";
        public string Description=>Resources.ResourceManager.GetString("OfflineMarkerTask_Description",Plugin.Instance.DefaultUICulture);
        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()=>Array.Empty<TaskTriggerInfo>();

        private sealed class Sample
        {
            public Episode Episode;
            public string Identity;
            public string SourceIdentity;
            public double TailStart;
            public Fingerprint.Frame[] Head,Tail;
            public List<Fingerprint.Vote> IntroVotes=new List<Fingerprint.Vote>(),CreditVotes=new List<Fingerprint.Vote>();
        }
        private static bool HasIntro(List<ChapterInfo> chapters)=>chapters.Any(c=>c.MarkerType==MarkerType.IntroStart || c.MarkerType==MarkerType.IntroEnd);
        private static bool HasCredits(List<ChapterInfo> chapters)=>chapters.Any(c=>c.MarkerType==MarkerType.CreditsStart);
        private static string Identity(Episode e)=>MediaInfoWorkQueue.SourceIdentity(e.Path,e.IsShortcut||LibraryApi.IsFileShortcut(e.Path),e.DateModified.ToUniversalTime().Ticks)+"|"+e.RunTimeTicks;
        private static string TargetIdentity(string target)
        {
            if(string.IsNullOrWhiteSpace(target))return null;
            return MediaInfoWorkQueue.SourceIdentity(target,false,0);
        }
        private static long ToTicks(double seconds)=>TimeSpan.FromSeconds(seconds).Ticks;
        private static bool InScope(Episode e,string[] paths)=>!string.IsNullOrEmpty(e.Path)&&paths.Any(p=>e.Path.StartsWith(p,StringComparison.Ordinal));

        private string Resolve(Episode e)
        {
            var path=e.Path;
            if(e.IsShortcut || LibraryApi.IsFileShortcut(path))
            {
                // Only the user-configured single STRM target, no chained playlist or shell.
                var info=new FileInfo(path);
                if(!info.Exists || info.Length>65536) return null;
                var lines=File.ReadLines(path).Select(l=>l.Trim()).Where(l=>l.Length>0 && !l.StartsWith("#",StringComparison.Ordinal)).Take(2).ToArray();
                if(lines.Length!=1) return null;
                path=lines[0];
            }
            if(Uri.TryCreate(path,UriKind.Absolute,out var uri))
            {
                if(uri.IsFile)path=uri.LocalPath;
                else if(uri.Scheme=="http" || uri.Scheme=="https")
                {
                    if(Common.Optical.OpticalMediaInfoApi.IsIso(path) || uri.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase))return null;
                    return path;
                }
                else if(!Path.IsPathRooted(path))return null;
            }
            if(!Path.IsPathRooted(path) || !File.Exists(path) || !Common.Optical.OpticalMediaInfoApi.IsClearlyNonOpticalMedia(path) || path.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase))return null;
            return path;
        }

        public async Task Execute(CancellationToken cancellationToken,IProgress<double> progress)
        {
            if(!MarkerTaskGate.Wait(0)){_log.Warn("OfflineMarkers - another marker task already running");return;}
            int done=0,total=0,failed=0,skipped=0,uncertain=0,intros=0,credits=0,preview=0,reused=0,inspected=0,fingerprinted=0;
            bool previewOnly=true,started=false,completed=false;
            FingerprintCache cache=null;
            var meter=new OfflineMarkerProgress();
            var startedUtc=DateTimeOffset.UtcNow;
            DateTimeOffset lastSave=DateTimeOffset.MinValue,lastReport=DateTimeOffset.MinValue;
            string phase="prepare";
            long? currentId=null;
            int stepCurrent=0,stepTotal=0,stepElapsed=0;
            double shownPercent=0;
            void UpdateStatus(string state,bool persist) => OfflineMarkerStatusStore.Set(new OfflineMarkerStatus
            {State=state,StartedUtc=startedUtc,FinishedUtc=state=="running"?null:(DateTimeOffset?)DateTimeOffset.UtcNow,
                Preview=previewOnly,Total=total,Processed=done,Intros=intros,Credits=credits,Uncertain=uncertain,Skipped=skipped,Failed=failed,Reused=reused,
                Percent=shownPercent,Inspected=inspected,Fingerprinted=fingerprinted,Phase=phase,CurrentItemId=currentId,StepCurrent=stepCurrent,StepTotal=stepTotal,
                StepElapsedSeconds=stepElapsed,UpdatedUtc=DateTimeOffset.UtcNow},persist);
            void Report(double partial=0,bool force=false)
            {
                var now=DateTimeOffset.UtcNow;
                if(!force && (now-lastReport).TotalMilliseconds<500)return;
                lastReport=now;shownPercent=meter.Percent(partial);
                progress.Report(shownPercent);
                bool persist=force || (now-lastSave).TotalSeconds>=5;
                if(persist)lastSave=now;
                UpdateStatus("running",persist);
            }
            void SkipCompleted(int count)
            {skipped+=count;done+=count;inspected+=count;meter.Advance(count);phase="skip";currentId=null;stepCurrent=stepTotal=stepElapsed=0;Report(force:true);}
            async Task<Fingerprint.Frame[]> ReadWindow(Episode e, IFfmpegConfiguration config,string source,double start,int length,bool ending)
            {
                phase=ending?"tail":"head";currentId=e.InternalId;stepCurrent=0;stepTotal=length;stepElapsed=0;
                double offset=ending?OfflineMarkerProgress.WindowWeight:0;
                bool remote=Uri.TryCreate(source,UriKind.Absolute,out var uri) && (uri.Scheme=="http"||uri.Scheme=="https");
                var watch=Stopwatch.StartNew();int decoded=0,lastHeartbeat=0;
                _log.Info($"OfflineMarkers - probe start, item {e.InternalId}, phase {phase}, {(remote?"HTTP":"local")}, window {length}s, timeout 120s, inspected {inspected}/{total}");
                Report(offset,true);
                var read=AudioWindowReader.ReadAsync(config,source,start,length,cancellationToken,x=>Volatile.Write(ref decoded,x));
                while(!read.IsCompleted)
                {
                    // Keep the progress/status responsive even when a distant server sends no bytes.
                    await Task.WhenAny(read,Task.Delay(1000)).ConfigureAwait(false);
                    stepCurrent=Math.Min(length,Volatile.Read(ref decoded));stepElapsed=(int)watch.Elapsed.TotalSeconds;
                    Report(offset+OfflineMarkerProgress.WindowWeight*Math.Min(.99,stepCurrent/(double)Math.Max(1,length)));
                    if(stepElapsed-lastHeartbeat>=15)
                    {
                        lastHeartbeat=stepElapsed;
                        _log.Info($"OfflineMarkers - probe progress, item {e.InternalId}, phase {phase}, decoded {stepCurrent}/{length}s, elapsed {stepElapsed}s, overall {shownPercent:F3}%");
                    }
                }
                var result=await read.ConfigureAwait(false);
                stepCurrent=Math.Min(length,Volatile.Read(ref decoded));stepElapsed=(int)watch.Elapsed.TotalSeconds;
                _log.Info($"OfflineMarkers - probe finished, item {e.InternalId}, phase {phase}, decoded {stepCurrent}/{length}s, elapsed {stepElapsed}s");
                Report(offset+OfflineMarkerProgress.WindowWeight,true);
                return result;
            }

            try
            {
                var options=Plugin.Instance.IntroSkipStore.GetOptions();
                if(!options.EnableOfflineMarkers){_log.Info("OfflineMarkers - disabled");progress.Report(100);return;}
                if(ExtractIntroFingerprintTask.IsRunning){_log.Warn("OfflineMarkers - native fingerprint task already running; run separately.");return;}
                previewOnly=options.OfflinePreviewOnly;
                string initialScope=options.OfflineLibraryScope;
                var scope=(options.OfflineLibraryScope??"").Split(new[]{','},StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Trim()).ToArray();
                var folders=_library.GetVirtualFolders().Where(f=>(f.CollectionType==CollectionType.TvShows.ToString()||f.CollectionType==null) &&
                    (scope.Length==0||scope.Contains(f.ItemId)||scope.Contains(f.Id))).ToList();
                var paths=folders.SelectMany(f=>f.Locations).Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar).Distinct().ToArray();
                if(paths.Length==0){_log.Info("OfflineMarkers - no matching TV library");progress.Report(100);return;}
                started=true;phase="prepare";Report(force:true);
                var blacklist=Plugin.FingerprintApi.GetAllBlacklistSeasons();
                var episodes=_library.GetItemList(new InternalItemsQuery{IncludeItemTypes=new[]{nameof(Episode)},Recursive=true,PathStartsWithAny=paths,
                    GroupByPresentationUniqueKey=false,MinRunTimeTicks=TimeSpan.FromMinutes(3).Ticks,HasPath=true,IsLocked=false})
                    .OfType<Episode>().Where(e=>e.ParentId>0 && e.IndexNumber.HasValue && e.IndexNumber>0 && e.ParentIndexNumber!=0 &&
                    !blacklist.Contains(e.ParentId)&&!Plugin.MediaInfoApi.IsKnownOpticalItem(e)&&InScope(e,paths))
                    .GroupBy(e=>e.InternalId).Select(g=>g.First()).ToList();
                total=episodes.Count;meter.Total=total;
                cache=new FingerprintCache(Path.Combine(Plugin.Instance.ApplicationPaths.DataPath,"strmassistant-offline-fingerprints"));
                cache.Trim();
                Report(force:true);
                _log.Info($"OfflineMarkers - start, episodes {total}, libraries {folders.Count}, preview {previewOnly}");
                foreach(var season in episodes.GroupBy(e=>e.ParentId))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Multiple cuts of same episode must not count as independent evidence.
                    var ordered=season.GroupBy(e=>e.IndexNumber).Where(g=>g.Count()==1).Select(g=>g.Single()).OrderBy(e=>e.IndexNumber).ToList();
                    int omitted=season.Count()-ordered.Count;if(omitted>0)SkipCompleted(omitted);
                    if(ordered.Count<3){SkipCompleted(ordered.Count);continue;}
                    // Non-overlapping bounded cohorts, fold a small final remainder into the previous cohort.
                    for(int offset=0;offset<ordered.Count;)
                    {
                        int take=Math.Min(12,ordered.Count-offset);
                        if(ordered.Count-offset-take==1 || ordered.Count-offset-take==2)take=ordered.Count-offset;
                        var cohort=ordered.GetRange(offset,take);offset+=take;
                        if(cohort.All(e=>{var c=_repo.GetChapters(e);return HasIntro(c)&&HasCredits(c);}))
                        {SkipCompleted(cohort.Count);continue;}
                        var samples=new List<Sample>();
                        foreach(var e in cohort)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            bool probeOk=false;
                            phase="resolve";currentId=e.InternalId;stepCurrent=0;stepTotal=0;stepElapsed=0;Report(force:true);
                            try
                            {
                                var source=Resolve(e);
                                if(source==null){skipped++;done++;_log.Info($"OfflineMarkers - skipped unsupported item {e.InternalId}");continue;}
                                var runtime=TimeSpan.FromTicks(e.RunTimeTicks??0).TotalSeconds;
                                // Head and tail never overlap, even for short episodes.
                                int head=(int)Math.Min(480,Math.Floor(runtime*.40));
                                int tail=(int)Math.Min(360,Math.Floor(runtime*.40));
                                if(head<20||tail<20){skipped++;done++;continue;}
                                double tailStart=runtime-tail;
                                var identity=Identity(e);
                                var config=_ffmpeg.FfmpegConfiguration;
                                var targetIdentity=TargetIdentity(source);
                                var sample=new Sample{Episode=e,Identity=identity,SourceIdentity=targetIdentity,TailStart=tailStart};
                                bool local=Path.IsPathRooted(source)&&File.Exists(source);
                                string key=local?FingerprintCache.Key(identity,targetIdentity,head,tail):null;
                                bool fromCache=local&&cache.TryRead(e.InternalId,key,out sample.Head,out sample.Tail);
                                if(fromCache){reused++;phase="cache";Report(force:true);}
                                else
                                {
                                    sample.Head=await ReadWindow(e,config,source,0,head,false).ConfigureAwait(false);
                                    sample.Tail=await ReadWindow(e,config,source,tailStart,tail,true).ConfigureAwait(false);
                                }
                                // Require decoded duration to agree with catalog. A truncated/network-short
                                // tail is not evidence of the actual ending.
                                if(Math.Abs(sample.Head.Length-head*Fingerprint.FramesPerSecond)>Fingerprint.FramesPerSecond || Math.Abs(sample.Tail.Length-tail*Fingerprint.FramesPerSecond)>Fingerprint.FramesPerSecond)
                                {failed++;done++;_log.Warn($"OfflineMarkers - incomplete window, item {e.InternalId}");continue;}
                                if(local && !fromCache && Identity(e)==identity && TargetIdentity(source)==targetIdentity)
                                    cache.Write(e.InternalId,key,sample.Head,sample.Tail);
                                samples.Add(sample);probeOk=true;fingerprinted++;
                            }
                            catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested){throw;}
                            catch(Exception ex){failed++;done++;_log.Warn($"OfflineMarkers - unreadable item {e.InternalId}, phase {phase}, elapsed {stepElapsed}s: {ex.GetType().Name}");}
                            finally
                            {
                                if(!cancellationToken.IsCancellationRequested)
                                {
                                    inspected++;meter.Advance(probeOk?OfflineMarkerProgress.ProbeWeight:1);
                                    phase="probe_done";Report(force:true);
                                }
                            }
                        }
                        int pairs=samples.Count*(samples.Count-1)/2,completedPairs=0;
                        double pairWeight=pairs>0?OfflineMarkerProgress.CompareWeight*samples.Count/pairs:0;
                        phase="compare";currentId=null;stepCurrent=0;stepTotal=pairs;stepElapsed=0;
                        Report(force:true);
                        _log.Info($"OfflineMarkers - matching {samples.Count} sampled episodes, pairs {pairs}, inspected {inspected}/{total}");
                        if(pairs==0){meter.Advance(OfflineMarkerProgress.CompareWeight*samples.Count);Report(force:true);}
                        var pairWatch=Stopwatch.StartNew();
                        for(int i=0;i<samples.Count;i++)
                        for(int j=i+1;j<samples.Count;j++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var a=samples[i];var b=samples[j];
                            if(a.SourceIdentity!=b.SourceIdentity)
                            {
                                foreach(var m in Fingerprint.MatchPair(a.Head,b.Head,180*Fingerprint.FramesPerSecond,false,cancellationToken,x=>{
                                    stepElapsed=(int)pairWatch.Elapsed.TotalSeconds;Report(pairWeight*.5*x);
                                }))
                                {a.IntroVotes.Add(new Fingerprint.Vote(j,m.A));b.IntroVotes.Add(new Fingerprint.Vote(i,m.B));}
                                foreach(var m in Fingerprint.MatchPair(a.Tail,b.Tail,360*Fingerprint.FramesPerSecond,true,cancellationToken,x=>{
                                    stepElapsed=(int)pairWatch.Elapsed.TotalSeconds;Report(pairWeight*(.5+.5*x));
                                }))
                                {a.CreditVotes.Add(new Fingerprint.Vote(j,m.A));b.CreditVotes.Add(new Fingerprint.Vote(i,m.B));}
                            }
                            meter.Advance(pairWeight);stepCurrent=++completedPairs;Report();
                        }
                        foreach(var s in samples)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            phase=previewOnly?"preview":"write";currentId=s.Episode.InternalId;stepCurrent=0;stepTotal=0;stepElapsed=0;Report(force:true);
                            try
                            {
                                var current=_library.GetItemById(s.Episode.InternalId) as Episode;
                                var liveOptions=Plugin.Instance.IntroSkipStore.GetOptions();
                                if(!liveOptions.EnableOfflineMarkers || liveOptions.OfflineLibraryScope!=initialScope || liveOptions.OfflinePreviewOnly!=previewOnly || ExtractIntroFingerprintTask.IsRunning)
                                {skipped++;continue;}
                                if(current==null || current.IsLocked || !InScope(current,paths)||Identity(current)!=s.Identity||TargetIdentity(Resolve(current))!=s.SourceIdentity||Plugin.MediaInfoApi.IsKnownOpticalItem(current))
                                {skipped++;continue;}
                                var chapters=_repo.GetChapters(current);
                                var intro=HasIntro(chapters)?null:Fingerprint.Consensus(s.IntroVotes);
                                var ending=HasCredits(chapters)?null:Fingerprint.Consensus(s.CreditVotes);
                                var added=new List<ChapterInfo>();
                                if(intro.HasValue)
                                {
                                    double start=intro.Value.Start/(double)Fingerprint.FramesPerSecond+.5,end=intro.Value.End/(double)Fingerprint.FramesPerSecond-.5;
                                    if(end-start>=18){added.Add(Marker(MarkerType.IntroStart,start));added.Add(Marker(MarkerType.IntroEnd,end));}
                                }
                                if(ending.HasValue)
                                {
                                    double start=s.TailStart+ending.Value.Start/(double)Fingerprint.FramesPerSecond+.5;
                                    if(start>0 && ToTicks(start)<current.RunTimeTicks.GetValueOrDefault())added.Add(Marker(MarkerType.CreditsStart,start));
                                }
                                bool missingIntro=!HasIntro(chapters)&&!added.Any(c=>c.MarkerType==MarkerType.IntroStart);
                                bool missingCredits=!HasCredits(chapters)&&!added.Any(c=>c.MarkerType==MarkerType.CreditsStart);
                                if(missingIntro||missingCredits)
                                {
                                    uncertain++;
                                    _log.Info($"OfflineMarkers - no confident {(missingIntro&&missingCredits?"intro/credits":missingIntro?"intro":"credits")} match, item {current.InternalId}");
                                }
                                if(added.Count==0){if(HasIntro(chapters)&&HasCredits(chapters))skipped++;continue;}
                                var dryRun=previewOnly||liveOptions.OfflinePreviewOnly;
                                if(!dryRun)
                                {
                                    // Re-read just before write and never replace even one existing intro marker.
                                    chapters=_repo.GetChapters(current);
                                    added.RemoveAll(c=>c.MarkerType==MarkerType.CreditsStart?HasCredits(chapters):HasIntro(chapters));
                                    if(added.Count==0){skipped++;continue;}
                                    chapters.AddRange(added);
                                    chapters.Sort((a,b)=>a.StartPositionTicks.CompareTo(b.StartPositionTicks));
                                    _repo.SaveChapters(current.InternalId,false,chapters);
                                    var saved=_repo.GetChapters(current);
                                    if(added.Any(a=>!saved.Any(c=>c.MarkerType==a.MarkerType && c.StartPositionTicks==a.StartPositionTicks)))
                                        throw new IOException("Marker persistence not verified.");
                                }
                                else preview++;
                                if(added.Any(c=>c.MarkerType==MarkerType.IntroStart))intros++;
                                if(added.Any(c=>c.MarkerType==MarkerType.CreditsStart))credits++;
                                _log.Info($"OfflineMarkers - {(dryRun?"candidate":"saved")}, item {current.InternalId}: "+string.Join(", ",added.Select(c=>$"{c.MarkerType}={TimeSpan.FromTicks(c.StartPositionTicks):c}")));
                            }
                            catch(Exception ex){failed++;_log.Warn($"OfflineMarkers - marker write/check failed, item {s.Episode.InternalId}: {ex.GetType().Name}");}
                            finally{done++;meter.Advance(OfflineMarkerProgress.FinishWeight);Report(force:true);}
                        }
                    }
                }
                shownPercent=meter.Percent(completed:true);progress.Report(shownPercent);completed=true;phase="finished";currentId=null;stepCurrent=0;stepTotal=0;stepElapsed=0;
            }
            finally
            {
                _log.Info($"OfflineMarkers - summary, processed {done}/{total}, intro candidates/saved {intros}, credits candidates/saved {credits}, preview episodes {preview}, fingerprint cache reused {reused}, uncertain {uncertain}, skipped {skipped}, failed {failed}, cancelled {cancellationToken.IsCancellationRequested}");
                cache?.Trim();
                if(started)UpdateStatus(cancellationToken.IsCancellationRequested?"cancelled":completed?"completed":"failed",true);
                MarkerTaskGate.Release();
            }
        }
        private static ChapterInfo Marker(MarkerType type,double seconds)=>new ChapterInfo{Name=type+"#SAOffline",MarkerType=type,StartPositionTicks=ToTicks(seconds)};
    }
}
