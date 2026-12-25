using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Dto;
using StrmAssistant.Common.Optical;
using StrmAssistant.Mod;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace StrmAssistant.Common
{
    public partial class MediaInfoApi
    {
        // A full host MediaStream snapshot is deliberately separate from the public, path-free title DTO.
        internal sealed class OpticalMainSnapshot
        {
            public long Size { get; set; }
            public long Duration { get; set; }
            public string Container { get; set; }
            public int Bitrate { get; set; }
            public List<MediaStream> Streams { get; set; }
        }

        private readonly ConcurrentDictionary<long, byte> _opticalBusy = new ConcurrentDictionary<long, byte>();
        private readonly ConcurrentDictionary<long, byte> _opticalRecoveryPending = new ConcurrentDictionary<long, byte>();
        private readonly ConcurrentQueue<(long Id, string Source)> _opticalRecoveries = new ConcurrentQueue<(long, string)>();
        private int _opticalRecoveryDraining;
        internal bool BeginOpticalOperation(long id) => _opticalBusy.TryAdd(id, 0);
        internal void EndOpticalOperation(long id) => _opticalBusy.TryRemove(id, out _);

        internal static string OpticalSourceStamp(BaseItem item)
        {
            // Keep local file identity and additionally hash a bounded STRM pointer, never store its URL.
            var basic = OpticalIdentity(item);
            if (!item.IsShortcut || string.IsNullOrWhiteSpace(item.Path)) return basic;
            var file = new FileInfo(item.Path);
            if (!file.Exists || file.Length > 64 * 1024) return basic;
            using var sha = SHA256.Create();
            using var stream = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[64 * 1024 + 1]; int total = 0, n;
            while (total < bytes.Length && (n = stream.Read(bytes, total, bytes.Length - total)) > 0) total += n;
            if (total >= bytes.Length || OpticalIdentity(item) != basic) throw new IOException("Optical pointer changed during identity check.");
            return basic + ":" + Convert.ToBase64String(sha.ComputeHash(bytes, 0, total));
        }

        private OpticalCacheEntry ReadActiveOpticalEntry(BaseItem item)
        {
            try
            {
                var path = OpticalCachePath(item);
                if (!ReadableOpticalJson(path)) return null;
                var entry = System.Text.Json.JsonSerializer.Deserialize<OpticalCacheEntry>(File.ReadAllText(path));
                return entry?.Identity == OpticalIdentity(item) && ValidateOpticalDiscInfo(entry.Catalog) != null &&
                    (entry.SourceStamp == null || entry.SourceStamp == OpticalSourceStamp(item)) ? entry : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Text.Json.JsonException || e is ArgumentException || e is NotSupportedException)
            { return null; }
        }

        internal bool IsKnownOpticalItem(BaseItem item) => item is Video && (OpticalMediaInfoApi.IsIso(item.Path, item.Container) ||
            (item.IsShortcut && File.Exists(OpticalCachePath(item)) && ReadActiveOpticalEntry(item) != null));
        internal bool HasIncompleteOpticalTitles(BaseItem item)
        {
            var catalog = ReadOpticalDiscInfo(item);
            return catalog == null || catalog.Titles.Any(t => t != null && (t.ProbeStatus == "pending" || t.ProbeStatus == "probe_failed" || t.ProbeStatus == "not_probed_limit"));
        }

        internal bool NeedsOpticalWork(BaseItem item)
        {
            var entry = ReadActiveOpticalEntry(item);
            return entry == null || !SnapshotMatches(entry.MainSnapshot, entry.Catalog) ||
                entry.Catalog.Titles.Any(t => t != null && (t.ProbeStatus == "pending" || t.ProbeStatus == "probe_failed" || t.ProbeStatus == "not_probed_limit")) ||
                !HasCurrentOpticalMain(item, entry.Catalog);
        }

        internal bool HasCurrentOpticalMain(BaseItem item, OpticalDiscInfo catalog) => SnapshotMatches(new OpticalMainSnapshot {
            Size = item.Size, Duration = item.RunTimeTicks.GetValueOrDefault(), Container = item.Container, Bitrate = item.TotalBitrate,
            Streams = item.GetMediaStreams().Where(s => !s.IsExternal && (s.Type == MediaStreamType.Video || s.Type == MediaStreamType.Audio || s.Type == MediaStreamType.Subtitle)).ToList()
        }, catalog);

        internal string ReadOpticalSourceValidator(BaseItem item) => ReadActiveOpticalEntry(item)?.SourceValidator;

        internal OpticalMainSnapshot ReadOpticalSnapshot(BaseItem item)
        {
            var entry = ReadActiveOpticalEntry(item);
            return entry != null && SnapshotMatches(entry.MainSnapshot, entry.Catalog) ? entry.MainSnapshot : null;
        }

        internal static OpticalMainSnapshot CaptureOpticalMain(BaseItem item)
        {
            // Deep clone before the repo changes stream indices or clears them asynchronously. No external paths.
            var raw = item.GetMediaStreams().Where(s => !s.IsExternal && (s.Type == MediaStreamType.Video || s.Type == MediaStreamType.Audio || s.Type == MediaStreamType.Subtitle)).ToList();
            var streams = System.Text.Json.JsonSerializer.Deserialize<List<MediaStream>>(System.Text.Json.JsonSerializer.Serialize(raw));
            foreach (var stream in streams) { stream.Path = null; stream.DeliveryUrl = null; }
            return new OpticalMainSnapshot { Size = item.Size, Duration = item.RunTimeTicks.GetValueOrDefault(), Container = item.Container, Bitrate = item.TotalBitrate, Streams = streams };
        }

        private static bool SnapshotMatches(OpticalMainSnapshot snapshot, OpticalDiscInfo disc)
        {
            var main = disc?.Titles?.FirstOrDefault(t => t != null && t.TitleId == disc.MainTitleId && t.ProbeStatus == "complete");
            return snapshot != null && main?.MediaStreams != null && snapshot.Streams != null && snapshot.Streams.Count > 0 && snapshot.Streams.Count <= 256 &&
                snapshot.Duration == main.RunTimeTicks && snapshot.Size == disc.ImageSize && string.Equals(snapshot.Container, disc.DiscType, StringComparison.OrdinalIgnoreCase) &&
                snapshot.Streams.Any(s => s != null && s.Type == MediaStreamType.Video && s.Width > 0 && s.Height > 0) &&
                snapshot.Streams.Count == main.MediaStreams.Count && main.MediaStreams.All(t => t != null && snapshot.Streams.Any(s => s != null && !s.IsExternal && s.Index == t.Index && string.Equals(s.Type.ToString(), t.Type, StringComparison.Ordinal) && string.Equals(s.Codec, t.Codec, StringComparison.OrdinalIgnoreCase) &&
                    (t.Width.GetValueOrDefault() <= 0 || s.Width == t.Width) && (t.Height.GetValueOrDefault() <= 0 || s.Height == t.Height) &&
                    (t.Channels.GetValueOrDefault() <= 0 || s.Channels == t.Channels) && (string.IsNullOrWhiteSpace(t.Language) || t.Language == "und" || string.Equals(s.Language, t.Language, StringComparison.OrdinalIgnoreCase))));
        }

        private static OpticalMainSnapshot SnapshotFromSidecar(MediaSourceInfo media)
        {
            if (media?.MediaStreams == null) return null;
            var streams = media.MediaStreams.Where(s => !s.IsExternal && (s.Type == MediaStreamType.Video || s.Type == MediaStreamType.Audio || s.Type == MediaStreamType.Subtitle)).ToList();
            foreach (var stream in streams) { stream.Path = null; stream.DeliveryUrl = null; }
            return new OpticalMainSnapshot { Size = media.Size.GetValueOrDefault(), Duration = media.RunTimeTicks.GetValueOrDefault(), Container = media.Container, Bitrate = media.Bitrate.GetValueOrDefault(), Streams = streams };
        }

        // True means a valid current snapshot exists and the primary item media information is complete.
        // No probing or source network requests here. A legacy beta cache without a valid full snapshot is
        // upgraded from still-valid DB streams or a verified portable sidecar; never invent missing fields.
        internal async Task<bool> EnsureOpticalMainAsync(BaseItem item, string source, CancellationToken cancellationToken)
        {
            if (!(item is Video) || !BeginOpticalOperation(item.InternalId)) return false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var work = _libraryManager.GetItemById(item.InternalId);
                if (!(work is Video) || work.Path != item.Path) return false;
                var entry = ReadActiveOpticalEntry(work);
                if (entry == null)
                {
                    // Portable backup is eligible only when the active cache does not exist and the
                    // normal media-source freshness rule accepted the backup.
                    var portable = ReadOpticalDiscInfo(work);
                    if (portable == null) return false;
                    entry = new OpticalCacheEntry { Catalog = portable };
                }
                var stamp = OpticalSourceStamp(work);
                var live = CaptureOpticalMain(work);
                var good = SnapshotMatches(live, entry.Catalog);
                var snapshot = entry.MainSnapshot;
                if (!SnapshotMatches(snapshot, entry.Catalog))
                {
                    if (good) snapshot = live;
                    else
                    {
                        var sidecar = GetMediaInfoJsonPath(work);
                        if (!ReadableOpticalJson(sidecar) || Plugin.LibraryApi.HasFileChanged(work, new MediaBrowser.Controller.Providers.DirectoryService(_logger, _fileSystem))) return false;
                        var sourceFile = new FileInfo(work.Path);
                        if (sourceFile.Exists && sourceFile.LastWriteTimeUtc > File.GetLastWriteTimeUtc(sidecar)) return false;
                        var saved = await _jsonSerializer.DeserializeFromFileAsync<List<MediaSourceWithChapters>>(sidecar).ConfigureAwait(false);
                        snapshot = SnapshotFromSidecar(saved?.FirstOrDefault()?.MediaSourceInfo);
                        if (!SnapshotMatches(snapshot, entry.Catalog)) return false;
                    }
                    if (!SaveOpticalDiscInfo(work, entry.Catalog, snapshot, stamp)) return false;
                }
                if (good) return true;
                cancellationToken.ThrowIfCancellationRequested();
                if (OpticalSourceStamp(work) != stamp) return false;
                var fresh = _libraryManager.GetItemById(item.InternalId);
                if (!(fresh is Video) || fresh.Path != work.Path || OpticalSourceStamp(fresh) != stamp) return false;
                if (SnapshotMatches(CaptureOpticalMain(fresh), entry.Catalog)) return true;
                var oldStreams = fresh.GetMediaStreams().ToList();
                var restored = snapshot.Streams.ToList();
                var maxIndex = restored.Max(s => s.Index) + 1;
                var externalIndexes = oldStreams.Where(s => s.IsExternal && s.Type == MediaStreamType.Subtitle).Select(s => (Stream: s, Original: s.Index)).ToArray();
                foreach (var external in externalIndexes) { external.Stream.Index = maxIndex++; restored.Add(external.Stream); }
                var before = (fresh.Size, fresh.RunTimeTicks, fresh.Container, fresh.Width, fresh.Height, fresh.TotalBitrate);
                var oldChapters = _itemRepository.GetChapters(fresh);
                var main = entry.Catalog.Titles.First(t => t.TitleId == entry.Catalog.MainTitleId);
                var chapters = (main.ChapterStartTicks ?? Array.Empty<long>()).Where(t => t >= 0 && t < snapshot.Duration).Distinct().OrderBy(t => t)
                    .Select((t, i) => oldChapters.FirstOrDefault(c => c.MarkerType == MarkerType.Chapter && c.StartPositionTicks == t) ?? new ChapterInfo { StartPositionTicks = t, Name = "Chapter " + (i+1), MarkerType = MarkerType.Chapter }).ToList();
                if (chapters.Count > 0) { chapters.AddRange(oldChapters.Where(c => c.MarkerType != MarkerType.Chapter)); chapters = chapters.OrderBy(c => c.StartPositionTicks).ToList(); }
                try
                {
                    var video = restored.First(s => s.Type == MediaStreamType.Video && s.Width > 0 && s.Height > 0);
                    _itemRepository.SaveMediaStreams(fresh.InternalId, restored, CancellationToken.None);
                    fresh.Size = snapshot.Size; fresh.RunTimeTicks = snapshot.Duration; fresh.Container = snapshot.Container;
                    fresh.Width = video.Width.GetValueOrDefault(); fresh.Height = video.Height.GetValueOrDefault(); fresh.TotalBitrate = snapshot.Bitrate;
                    _libraryManager.UpdateItems(new List<BaseItem>{ fresh }, null, ItemUpdateType.MetadataImport, false, false, null, CancellationToken.None);
                    if (chapters.Count > 0) _itemRepository.SaveChapters(fresh.InternalId, false, chapters);
                    _logger.Info($"ISO MediaInfo - restored from validated cache ({source}): item {fresh.InternalId}, {restored.Count} streams");
                    return true;
                }
                catch
                {
                    foreach (var external in externalIndexes) external.Stream.Index = external.Original;
                    (fresh.Size, fresh.RunTimeTicks, fresh.Container, fresh.Width, fresh.Height, fresh.TotalBitrate) = before;
                    try { _itemRepository.SaveMediaStreams(fresh.InternalId, oldStreams, CancellationToken.None); _libraryManager.UpdateItems(new List<BaseItem>{fresh}, null, ItemUpdateType.MetadataImport, false, false, null, CancellationToken.None); if (chapters.Count > 0) _itemRepository.SaveChapters(fresh.InternalId, false, oldChapters); }
                    catch (Exception rollback) { _logger.Warn($"ISO MediaInfo - cache restore rollback failed: item {fresh.InternalId}: {rollback.GetType().Name}"); }
                    throw;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception e) { _logger.Warn($"ISO MediaInfo - cache restore failed: item {item.InternalId}: {e.GetType().Name}"); return false; }
            finally { EndOpticalOperation(item.InternalId); }
        }

        internal void QueueOpticalRecovery(BaseItem item, string source)
        {
            if (!Plugin.Instance.MediaInfoExtractStore.GetOptions().EnableIsoExtraction || !(item is Video) ||
                !File.Exists(OpticalCachePath(item)) || _opticalBusy.ContainsKey(item.InternalId) || !_opticalRecoveryPending.TryAdd(item.InternalId, 0)) return;
            _opticalRecoveries.Enqueue((item.InternalId, source));
            StartRecoveryDrain();
        }

        private void StartRecoveryDrain()
        {
            if (Interlocked.CompareExchange(ref _opticalRecoveryDraining, 1, 0) != 0) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!_opticalRecoveries.IsEmpty)
                    {
                        // RefreshComplete/ItemUpdated can precede the host's commit. Coalesce events,
                        // then read the latest data; do not create thousands of independent tasks.
                        await Task.Delay(750).ConfigureAwait(false);
                        var batch = new List<Task>(8);
                        for (int i = 0; i < 8 && _opticalRecoveries.TryDequeue(out var next); i++)
                            batch.Add(RecoverQueuedAsync(next.Id, next.Source));
                        await Task.WhenAll(batch).ConfigureAwait(false);
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _opticalRecoveryDraining, 0);
                    if (!_opticalRecoveries.IsEmpty) StartRecoveryDrain();
                }
            });
        }

        private async Task RecoverQueuedAsync(long id, string source)
        {
            try
            {
                var current = _libraryManager.GetItemById(id);
                if (current is Video && Plugin.Instance.MediaInfoExtractStore.GetOptions().EnableIsoExtraction)
                    await EnsureOpticalMainAsync(current, source, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) { _logger.Warn($"ISO MediaInfo - queued recovery failed: item {id}: {e.GetType().Name}"); }
            finally { _opticalRecoveryPending.TryRemove(id, out _); }
        }
    }
}
