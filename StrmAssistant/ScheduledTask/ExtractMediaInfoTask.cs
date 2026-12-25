using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;
using StrmAssistant.Common;
using StrmAssistant.Properties;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static StrmAssistant.Options.MediaInfoExtractOptions;

namespace StrmAssistant.ScheduledTask
{
    public class ExtractMediaInfoTask : IScheduledTask
    {
        private readonly ILogger _logger = Plugin.Instance.Logger;

        private static int _running;
        private static MediaInfoWorkQueue _queue;

        private static string QueueDirectory => Path.Combine(Plugin.Instance.ApplicationPaths.DataPath, "strmassistant-mediainfo-queue");

        public static MediaInfoTaskStatus GetStatus()
        {
            var queue = Volatile.Read(ref _queue);
            if (queue == null)
            {
                var loaded = new MediaInfoWorkQueue(QueueDirectory, _ => { });
                queue = Interlocked.CompareExchange(ref _queue, loaded, null) ?? loaded;
            }
            return queue.Status();
        }

        private static string Identity(BaseItem item) => MediaInfoWorkQueue.SourceIdentity(item.Path, item.IsShortcut,
            item.DateModified.ToUniversalTime().Ticks);

        // The scheduler accepts only one active extraction batch; protect against overlapping
        // manual invocations as well. All outstanding workers are drained before marking it idle.
        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            {
                _logger.Info("MediaInfoExtract - Scheduled Task already running");
                return;
            }

            _logger.Info("MediaInfoExtract - Scheduled Task Execute");
            MediaInfoWorkQueue queue = null;
            var tasks = new List<Task>();
            var progressGate = new object();
            var current = 0;
            var cancelled = false;
            var began = false;
            try
            {
                var maxConcurrentCount = Plugin.Instance.MainOptionsStore.GetOptions().GeneralOptions.MaxConcurrentCount;
                _logger.Info("Master Max Concurrent Count: " + maxConcurrentCount);
                var cooldownSeconds = maxConcurrentCount == 1
                    ? Plugin.Instance.MainOptionsStore.GetOptions().GeneralOptions.CooldownDurationSeconds
                    : (int?)null;
                if (cooldownSeconds.HasValue) _logger.Info("Cooldown Duration Seconds: " + cooldownSeconds.Value);

                var persistMediaInfoMode = Plugin.Instance.MediaInfoExtractStore.GetOptions().PersistMediaInfoMode;
                _logger.Info("Persist MediaInfo Mode: " + persistMediaInfoMode);
                var mediaInfoRestoreMode = persistMediaInfoMode == PersistMediaInfoOption.Restore.ToString();
                var enableImageCapture = Plugin.Instance.MediaInfoExtractStore.GetOptions().EnableImageCapture;
                _logger.Info("Enable Image Capture: " + enableImageCapture);
                var enableIntroSkip = Plugin.Instance.IntroSkipStore.GetOptions().EnableIntroSkip;
                _logger.Info("Intro Skip Enabled: " + enableIntroSkip);

                var items = Plugin.LibraryApi.FetchPreExtractTaskItems().GroupBy(i => i.InternalId).Select(g => g.First()).ToList();
                var identities = new Dictionary<long, string>();
                foreach (var item in items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    identities[item.InternalId] = Identity(item);
                }
                var queueItems = items.ToDictionary(i => i.InternalId);
                queue = new MediaInfoWorkQueue(QueueDirectory, message => _logger.Warn(message));
                var orderedIds = queue.Begin(items.Select(i => new MediaInfoQueueCandidate(i.InternalId, identities[i.InternalId])), persistMediaInfoMode);
                began = true;
                Volatile.Write(ref _queue, queue);
                var initial = queue.Status();
                _logger.Info($"MediaInfoExtract - Queue: total {initial.Total}, resume {initial.ResumedFromPrevious}, retry {initial.RetriedFromPrevious}, new {initial.NewItems}, durable {initial.CheckpointAvailable}");
                var total = orderedIds.Count;
                var index = 0;

                foreach (var id in orderedIds)
                {
                    // Capture the acquired semaphore. Releasing the global property instead could
                    // inflate a replacement semaphore when the concurrency setting changes mid-run.
                    var semaphore = QueueManager.MasterSemaphore;
                    try { await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { cancelled = true; break; }
                    if (cancellationToken.IsCancellationRequested)
                    {
                        Release(semaphore);
                        cancelled = true;
                        break;
                    }
                    var taskIndex = ++index;
                    var taskItem = queueItems[id];
                    // Do not pass the cancellation token to Task.Run: its delegate must always
                    // execute to release the acquired semaphore and persist the item outcome.
                    var task = Task.Run(async () =>
                    {
                        bool? result = null;
                        var outcome = MediaInfoOutcome.Pending;
                        string reason = null;
                        queue.MarkRunning(id);
                        try
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var latest = Plugin.LibraryApi.GetItemsByIds(new[] { id }).FirstOrDefault();
                            if (latest == null)
                            {
                                outcome = MediaInfoOutcome.Skipped; reason = "ItemRemoved"; return;
                            }
                            if (Identity(latest) != identities[id])
                            {
                                outcome = MediaInfoOutcome.Incomplete; reason = "SourceChangedBeforeWork"; return;
                            }
                            if (!Plugin.LibraryApi.IsExtractNeeded(latest, enableImageCapture))
                            {
                                outcome = MediaInfoOutcome.Skipped; reason = "AlreadyValid"; return;
                            }
                            result = await Plugin.LibraryApi.OrchestrateMediaInfoProcessAsync(latest, "MediaInfoExtract Task", cancellationToken).ConfigureAwait(false);
                            cancellationToken.ThrowIfCancellationRequested();
                            if (result is null)
                            {
                                // Null cannot establish successful extraction. It can mean an unsupported,
                                // inaccessible or failed source (or absent cache in restore-only mode).
                                outcome = mediaInfoRestoreMode ? MediaInfoOutcome.Skipped : MediaInfoOutcome.Incomplete;
                                reason = mediaInfoRestoreMode ? "NoRestoreResult" : "NoMediaResult";
                                if (!mediaInfoRestoreMode) _logger.Info($"MediaInfoExtract - Item incomplete (no result): {taskItem.Name} - {taskItem.Path}");
                                return;
                            }
                            var updated = Plugin.LibraryApi.GetItemsByIds(new[] { id }).FirstOrDefault();
                            if (updated == null)
                            { outcome = MediaInfoOutcome.Skipped; reason = "ItemRemoved"; return; }
                            if (Identity(updated) != identities[id])
                            { outcome = MediaInfoOutcome.Incomplete; reason = "SourceChangedDuringWork"; return; }
                            // Final eligibility is the reference, not just the return value. In particular,
                            // optical media with only a main title and failed secondary titles is incomplete.
                            if (!Plugin.LibraryApi.HasMediaInfo(updated) || Plugin.LibraryApi.IsExtractNeeded(updated, enableImageCapture))
                            { outcome = MediaInfoOutcome.Incomplete; reason = "RemainingWork"; }
                            else outcome = result is true ? MediaInfoOutcome.Extracted : MediaInfoOutcome.RestoredOrReused;

                            if (enableIntroSkip && updated is Episode episode &&
                                Plugin.PlaySessionMonitor.IsLibraryInScope(episode) && Plugin.ChapterApi.SeasonHasIntroCredits(episode))
                                QueueManager.IntroSkipItemQueue.Enqueue(episode);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            outcome = MediaInfoOutcome.Pending;
                            _logger.Info($"MediaInfoExtract - Item cancelled: {taskItem.Name} - {taskItem.Path}");
                        }
                        catch (Exception e)
                        {
                            outcome = MediaInfoOutcome.Failed;
                            reason = e.GetType().Name;
                            _logger.Error($"MediaInfoExtract - Item failed: {taskItem.Name} - {taskItem.Path}");
                            _logger.Error(e.Message);
                            _logger.Debug(e.StackTrace);
                        }
                        finally
                        {
                            // Commit completion before cooldown; an interrupted cooldown must not
                            // cause a successfully extracted item to be retried.
                            queue.MarkOutcome(id, outcome, reason);
                            try
                            {
                                if (result is true && cooldownSeconds.HasValue)
                                {
                                    try { await Task.Delay(cooldownSeconds.Value * 1000, cancellationToken).ConfigureAwait(false); }
                                    catch (OperationCanceledException) { }
                                }
                            }
                            finally { Release(semaphore); }
                            if (outcome != MediaInfoOutcome.Pending)
                            {
                                lock (progressGate)
                                {
                                    var currentCount = ++current;
                                    progress.Report(currentCount * 100.0 / total);
                                    if (!mediaInfoRestoreMode) _logger.Info($"MediaInfoExtract - Progress {currentCount}/{total} - Task {taskIndex}: {taskItem.Path}");
                                }
                            }
                        }
                    });
                    tasks.RemoveAll(t => t.IsCompletedSuccessfully);
                    tasks.Add(task);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { cancelled = true; }
            finally
            {
                try { await Task.WhenAll(tasks).ConfigureAwait(false); }
                finally
                {
                    cancelled |= cancellationToken.IsCancellationRequested;
                    if (began)
                    {
                        queue.Finish(cancelled);
                        var status = queue.Status();
                        _logger.Info($"MediaInfoExtract - Queue result: total {status.Total}, extracted {status.Extracted}, restored/reused {status.RestoredOrReused}, failed {status.Failed}, incomplete {status.Incomplete}, skipped {status.Skipped}, pending {status.Pending}, durable {status.CheckpointAvailable}");
                    }
                    Interlocked.Exchange(ref _running, 0);
                }
            }
            if (cancelled)
            {
                _logger.Info("MediaInfoExtract - Scheduled Task Cancelled; pending work is eligible to resume");
                cancellationToken.ThrowIfCancellationRequested();
                return;
            }
            progress.Report(100.0);
            _logger.Info("MediaInfoExtract - Scheduled Task Complete");
        }

        private void Release(SemaphoreSlim semaphore)
        {
            try { semaphore.Release(); }
            catch (ObjectDisposedException) { _logger.Warn("MediaInfoExtract - concurrency semaphore changed during extraction"); }
        }

        public string Category =>
            Resources.ResourceManager.GetString("PluginOptions_EditorTitle_Strm_Assistant",
                Plugin.Instance.DefaultUICulture);

        public string Key => "MediaInfoExtractTask";

        public string Description => Resources.ResourceManager.GetString(
            "ExtractMediaInfoTask_Description_Extracts_media_info_from_videos_and_audios",
            Plugin.Instance.DefaultUICulture);

        public string Name => "Extract MediaInfo";
        //public string Name => Resources.ResourceManager.GetString("ExtractMediaInfoTask_Name_Extract_MediaInfo",
        //    Plugin.Instance.DefaultUICulture);

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        {
            return Array.Empty<TaskTriggerInfo>();
        }

        public static bool IsRunning => Volatile.Read(ref _running) != 0;
    }
}
