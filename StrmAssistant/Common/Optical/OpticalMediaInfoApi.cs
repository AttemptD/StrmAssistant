using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.MediaInfo;
using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StrmAssistant.Common.Optical
{
    internal sealed class OpticalMediaInfoApi
    {
        private readonly IMediaProbeManager _probe;
        private readonly IItemRepository _repo;
        private readonly IFfmpegManager _ffmpeg;
        private readonly ILibraryManager _library;
        private readonly ILogger _logger;
        internal OpticalMediaInfoApi(IMediaProbeManager probe, IItemRepository repo, ILibraryManager library, ILogger logger, IFfmpegManager ffmpeg)
        { _probe = probe; _repo = repo; _library = library; _logger = logger; _ffmpeg = ffmpeg; }

        public static bool IsIso(string path, string container = null)
        {
            if (string.Equals(container, "iso", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(container, "dvdiso", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(container, "blurayiso", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)) path = uri.AbsolutePath;
            return string.Equals(Path.GetExtension(path), ".iso", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsClearlyNonOpticalMedia(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)) path = uri.AbsolutePath;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return new[]{".mkv",".mp4",".avi",".mov",".m2ts",".ts",".m4v",".webm",".mpg",".mpeg",".flv",".wmv",".m3u8"}.Contains(ext);
        }

        public async Task<bool> ExtractAsync(BaseItem item, string path, CancellationToken cancellationToken)
        {
            if (!Plugin.MediaInfoApi.BeginOpticalOperation(item.InternalId)) return false;
            // Total I/O and ffprobe lifetime bounded. No elevation, mounting, decryption or file copying.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            var token = timeout.Token;
            try
            {
                var stamp = MediaInfoApi.OpticalSourceStamp(item);
                using var image = OpenImage(path, token);
                using var catalog = OpticalCatalog.Open(image);
                var titles = catalog.Titles();
                var title = OpticalCatalog.SelectMain(titles);
                var disc = new OpticalDiscInfo { DiscType = title.Kind, ImageSize = image.Length, MainTitleId = title.Id,
                    ScannedAtUtc = DateTimeOffset.UtcNow, Titles = titles.Select(OpticalTitleInfo.From).ToList() };
                // Resume only from an identity-checked full main snapshot and the same authored navigation.
                var validator = (image as HttpRangeImageStream)?.SourceValidator ?? string.Empty;
                var previous = Plugin.MediaInfoApi.ReadOpticalDiscInfo(item);
                var previousValidator = Plugin.MediaInfoApi.ReadOpticalSourceValidator(item);
                var snapshot = Plugin.MediaInfoApi.ReadOpticalSnapshot(item);
                bool resume = snapshot != null && NavigationMatches(previous, disc) && string.Equals(previousValidator, validator, StringComparison.Ordinal);
                var work = _library.GetItemById(item.InternalId);
                if (work == null || !string.Equals(work.Path, item.Path, StringComparison.Ordinal)) return false;
                if (MediaInfoApi.OpticalSourceStamp(work) != stamp) return false;
                resume = resume && Plugin.MediaInfoApi.HasCurrentOpticalMain(work, previous);
                if (resume)
                {
                    foreach (var entry in disc.Titles)
                    {
                        var prior = previous.Titles.First(t => t.TitleId == entry.TitleId);
                        if (prior.ProbeStatus == "complete") { entry.MediaStreams = prior.MediaStreams; entry.ProbeStatus = "complete"; }
                        entry.ProbeAttempts = prior.ProbeAttempts;
                        entry.LastProbeUtc = prior.LastProbeUtc;
                    }
                    _logger.Info($"ISO MediaInfo - resume cached titles: item {work.InternalId}, {disc.Titles.Count(t=>t.ProbeStatus=="complete")} already complete");
                }
                else
                {
                    var media = await ProbeTitleAsync(catalog, title, token).ConfigureAwait(false);
                    var streams = media.MediaStreams;
                    var video = streams.First(s => s.Type == MediaStreamType.Video && s.Width > 0 && s.Height > 0);
                    var mainEntry = disc.Titles.First(t=>t.TitleId==title.Id);
                    mainEntry.SetStreams(streams); mainEntry.ProbeAttempts = 1; mainEntry.LastProbeUtc = DateTimeOffset.UtcNow;
                    // Preserve external subtitles and never replace real item path with the ephemeral probe URL.
                    if (MediaInfoApi.OpticalSourceStamp(work) != stamp) return false;
                    var embedded = System.Text.Json.JsonSerializer.Deserialize<List<MediaStream>>(System.Text.Json.JsonSerializer.Serialize(streams));
                    snapshot = new MediaInfoApi.OpticalMainSnapshot { Size = image.Length, Duration = title.DurationTicks, Container = title.Kind, Bitrate = media.Bitrate.GetValueOrDefault(), Streams = embedded };
                    var oldStreams = work.GetMediaStreams().ToList();
                    var externalIndexes = oldStreams.Where(s => s.IsExternal && s.Type == MediaStreamType.Subtitle)
                        .Select(s => (Stream: s, OriginalIndex: s.Index)).ToArray();
                    var index = streams.Max(s => s.Index) + 1;
                    foreach (var external in externalIndexes) { external.Stream.Index = index++; streams.Add(external.Stream); }
                    var oldChapters = _repo.GetChapters(item);
                    var chapters = title.Chapters.Distinct().OrderBy(t => t).Where(t => t >= 0 && t < title.DurationTicks)
                        .Select((t, i) => new ChapterInfo { StartPositionTicks = t, Name = "Chapter " + (i + 1), MarkerType = MarkerType.Chapter }).ToList();
                    if (chapters.Count > 0)
                    {
                        // Preserve existing intro/credits markers and any chapter images at the same position.
                        foreach (var c in chapters)
                        {
                            var old = oldChapters.FirstOrDefault(x => x.MarkerType == MarkerType.Chapter && x.StartPositionTicks == c.StartPositionTicks);
                            if (old != null) { c.Name = old.Name ?? c.Name; c.ImageTag = old.ImageTag; c.ImagePath = old.ImagePath; c.ImageDateModified = old.ImageDateModified; }
                        }
                        chapters.AddRange(oldChapters.Where(c => c.MarkerType != MarkerType.Chapter));
                        chapters = chapters.OrderBy(c => c.StartPositionTicks).ToList();
                    }
                    token.ThrowIfCancellationRequested();
                    // Finish the short repository update as a unit once validated; restore the previous values on error.
                    var before = (work.Size, work.RunTimeTicks, work.Container, work.Width, work.Height, work.TotalBitrate);
                    try
                    {
                        _repo.SaveMediaStreams(work.InternalId, streams, CancellationToken.None);
                        work.Size = image.Length;
                        work.RunTimeTicks = title.DurationTicks;
                        work.Container = title.Kind;
                        work.Width = video.Width.GetValueOrDefault(); work.Height = video.Height.GetValueOrDefault();
                        work.TotalBitrate = media.Bitrate.GetValueOrDefault();
                        _library.UpdateItems(new List<BaseItem> { work }, null, ItemUpdateType.MetadataImport, false, false, null, CancellationToken.None);
                        if (chapters.Count > 0) _repo.SaveChapters(work.InternalId, false, chapters);
                    }
                    catch
                    {
                        foreach (var external in externalIndexes) external.Stream.Index = external.OriginalIndex;
                        (work.Size, work.RunTimeTicks, work.Container, work.Width, work.Height, work.TotalBitrate) = before;
                        try
                        {
                            _repo.SaveMediaStreams(work.InternalId, oldStreams, CancellationToken.None);
                            _library.UpdateItems(new List<BaseItem> { work }, null, ItemUpdateType.MetadataImport, false, false, null, CancellationToken.None);
                            if (chapters.Count > 0) _repo.SaveChapters(work.InternalId, false, oldChapters);
                        }
                        catch (Exception rollback) { _logger.Error($"ISO MediaInfo - repository rollback failed: item {work.InternalId}: {rollback.GetType().Name}"); }
                        throw;
                    }
                    if (!Plugin.MediaInfoApi.SaveOpticalDiscInfo(work, disc, snapshot, stamp, false, validator)) return false;
                    _logger.Info($"ISO MediaInfo - Success: item {work.InternalId}, {title.Kind}, title {title.Name}, segments {title.PlayItemCount}, {TimeSpan.FromTicks(title.DurationTicks)}, streams {streams.Count}, chapters {chapters.Count}");
                }
                // Retain every authored title in the catalog. Probe the other playable titles independently;
                // Emby's item media streams continue to represent the main title only. Bound work for huge discs.
                var studied = resume ? 0 : 1;
                foreach (var other in titles.Where(t=>t!=title).OrderByDescending(t=>t.DurationTicks))
                {
                    var entry=disc.Titles.First(t=>t.TitleId==other.Id);
                    if (entry.ProbeStatus == "complete") continue;
                    if (other.Parts.Count==0 || other.DurationTicks<=0) { if (entry.ProbeStatus == "pending") entry.ProbeStatus = "unsupported_navigation"; continue; }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (token.IsCancellationRequested || studied>=32) { entry.ProbeStatus="not_probed_limit";continue; }
                    studied++;
                    entry.ProbeAttempts++;
                    entry.LastProbeUtc = DateTimeOffset.UtcNow;
                    try
                    {
                        var detail=await ProbeTitleAsync(catalog,other,token).ConfigureAwait(false);
                        entry.SetStreams(detail.MediaStreams);
                    }
                    catch(OperationCanceledException) when(!cancellationToken.IsCancellationRequested) { entry.ProbeStatus="not_probed_limit"; }
                    catch(OperationCanceledException) { throw; }
                    catch(Exception e) {entry.ProbeStatus="probe_failed"; _logger.Debug("ISO MediaInfo - secondary title " + other.Id + " unavailable: " + e.GetType().Name);}
                    if (!Plugin.MediaInfoApi.SaveOpticalDiscInfo(work, disc, snapshot, stamp, false, validator)) return false;
                }
                if (!Plugin.MediaInfoApi.SaveOpticalDiscInfo(work, disc, snapshot, stamp, true, validator)) return false;
                _logger.Info($"ISO MediaInfo - title catalog: item {work.InternalId}, {disc.Titles.Count} titles, {disc.Titles.Count(t=>t.ProbeStatus=="complete")} probed");
                return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { _logger.Warn($"ISO MediaInfo - timed out: item {item.InternalId}"); return false; }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                // Do not expose a signed STRM URL, and do not write empty/fabricated media info.
                var reason = e is IsoRangeException ? e.Message : e.InnerException is IsoRangeException range ? range.Message : e is OpticalProbeException ? e.Message : e.GetType().Name;
                _logger.Warn($"ISO MediaInfo - failed: item {item.InternalId}: {reason}");
                if (Plugin.Instance.DebugMode) _logger.Debug("ISO MediaInfo - failure location: " + e.StackTrace);
                return false;
            }
            finally { Plugin.MediaInfoApi.EndOpticalOperation(item.InternalId); }
        }

        private static bool NavigationMatches(OpticalDiscInfo previous, OpticalDiscInfo current)
        {
            if (previous?.Titles == null || previous.ImageSize != current.ImageSize || previous.DiscType != current.DiscType || previous.MainTitleId != current.MainTitleId || previous.Titles.Count != current.Titles.Count) return false;
            return current.Titles.All(t => previous.Titles.Any(p => p != null && p.TitleId == t.TitleId && p.RunTimeTicks == t.RunTimeTicks && p.SegmentCount == t.SegmentCount &&
                (p.ChapterStartTicks ?? Array.Empty<long>()).SequenceEqual(t.ChapterStartTicks ?? Array.Empty<long>())));
        }

        private sealed class OpticalProbeException : IOException
        { public OpticalProbeException(string message, Exception inner) : base(message, inner) { } }

        private async Task<MediaInfo> ProbeTitleAsync(OpticalCatalog catalog, OpticalTitle title, CancellationToken token)
        {
            using var titleStream=catalog.OpenTitle(title);
            await using var endpoint=new OpticalProbeServer(titleStream,title.Kind=="dvdiso"?"vob":"m2ts",token);
            MediaInfo media;
            var elapsed = Stopwatch.StartNew();
            try
            {
                media=await _probe.GetMediaInfo(new MediaInfoRequest
                {
                    MediaType=DlnaProfileType.Video,ExtractChapters=false,
                    MediaSource=new MediaSourceInfo{Path=endpoint.Url,Protocol=MediaProtocol.Http,IsRemote=true,Container=title.Kind=="dvdiso"?"mpeg":"mpegts"}
                },token).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                // Host errors may contain signed URLs or command arguments. Only report safe facts.
                var cause = endpoint.SourceError;
                var reason = cause is IsoRangeException range ? range.Message : cause != null ? "source read " + cause.GetType().Name :
                    e.Message.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0 || e.Message.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 ? "ffprobe timed out" : e.GetType().Name;
                throw new OpticalProbeException($"{reason}; probe requests {endpoint.RequestCount}, bytes served {endpoint.BytesSent}, elapsed {elapsed.Elapsed.TotalSeconds:F1}s", e);
            }
            token.ThrowIfCancellationRequested();
            if(endpoint.SourceError!=null)throw new IOException("Optical source read failed.",endpoint.SourceError);
            var streams=media?.MediaStreams?.Where(s=>!s.IsExternal&&(s.Type==MediaStreamType.Video||s.Type==MediaStreamType.Audio||s.Type==MediaStreamType.Subtitle)).ToList();
            if(streams?.Any(s=>s.Type==MediaStreamType.Video&&s.Width>0&&s.Height>0)!=true)throw new InvalidDataException("Probe did not return a valid video stream.");
            await ApplyAuthoredLanguagesAsync(title,streams,endpoint.Url,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(endpoint.SourceError!=null)throw new IOException("Optical source read failed during language mapping.",endpoint.SourceError);
            foreach(var s in streams){s.Path=null;s.DeliveryUrl=null;}
            media.MediaStreams=streams;return media;
        }

        private async Task ApplyAuthoredLanguagesAsync(OpticalTitle title, List<MediaStream> streams, string url, CancellationToken token)
        {
            if (title.Languages.Count == 0 || !streams.Any(s => (s.Type == MediaStreamType.Audio || s.Type == MediaStreamType.Subtitle) &&
                (string.IsNullOrWhiteSpace(s.Language) || s.Language == "und"))) return;
            // Emby's normalized stream model does not expose the packet ID. Ask the same bundled ffprobe
            // for just stream indices and PIDs. Match those IDs to authored DVD/MPLS language entries.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(20));
            Process process = null;
            try
            {
                var config = _ffmpeg.FfmpegConfiguration;
                var start = new ProcessStartInfo(config.ProbePath) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                foreach (var a in new[] { "-v", "error", "-i", url, "-show_entries", "stream=index,id,codec_type", "-of", "json" }) start.ArgumentList.Add(a);
                foreach (var variable in config.EnvironmentVariables ?? Array.Empty<EnvironmentVariableSetting>())
                    if (!string.IsNullOrEmpty(variable.VariableName)) start.Environment[variable.VariableName] = variable.Value;
                process = Process.Start(start);
                if (process == null) return;
                var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync(budget.Token).ConfigureAwait(false);
                await error.ConfigureAwait(false);
                if (process.ExitCode != 0) return;
                using var json = JsonDocument.Parse(await output.ConfigureAwait(false));
                if (!json.RootElement.TryGetProperty("streams", out var raw)) return;
                foreach (var r in raw.EnumerateArray())
                {
                    if (!r.TryGetProperty("index", out var i) || !i.TryGetInt32(out var index) || !r.TryGetProperty("id", out var id) ||
                        !r.TryGetProperty("codec_type", out var type)) continue;
                    var value = id.GetString();
                    if (string.IsNullOrEmpty(value) || !value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
                        !int.TryParse(value.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var pid) || !title.Languages.TryGetValue(pid, out var language)) continue;
                    var stream = streams.FirstOrDefault(s => s.Index == index && string.Equals(s.Type.ToString(), type.GetString(), StringComparison.OrdinalIgnoreCase));
                    if (stream == null || (stream.Type != MediaStreamType.Audio && stream.Type != MediaStreamType.Subtitle) || (!string.IsNullOrWhiteSpace(stream.Language) && stream.Language != "und")) continue;
                    if (language.Length == 2) { try { language = CultureInfo.GetCultureInfo(language).ThreeLetterISOLanguageName; } catch (CultureNotFoundException) { } }
                    stream.Language = language;
                }
            }
            catch (Exception e) when (!(e is OperationCanceledException && token.IsCancellationRequested))
            { _logger.Debug("ISO MediaInfo - optional authored language mapping unavailable: " + e.GetType().Name); }
            finally
            {
                if (process != null) { try { if (!process.HasExited) process.Kill(true); } catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { } process.Dispose(); }
            }
        }

        private static Stream OpenImage(string path, CancellationToken token)
        {
            if (Uri.TryCreate(path, UriKind.Absolute, out var uri))
            {
                if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) return new HttpRangeImageStream(uri, token);
                if (uri.IsFile) path = uri.LocalPath;
                else if (!Path.IsPathRooted(path)) throw new NotSupportedException("Unsupported ISO source protocol.");
            }
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.RandomAccess);
        }
    }
}
