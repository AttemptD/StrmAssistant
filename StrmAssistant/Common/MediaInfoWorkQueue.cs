using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StrmAssistant.Common
{
    // Read-only administrator DTO. No media paths, URLs, or credentials leave the server.
    public sealed class MediaInfoTaskStatus
    {
        public bool IsRunning { get; set; }
        public bool WasInterrupted { get; set; }
        public bool WasCancelled { get; set; }
        public bool CheckpointAvailable { get; set; }
        public string Mode { get; set; }
        public DateTimeOffset? StartedAtUtc { get; set; }
        public DateTimeOffset? FinishedAtUtc { get; set; }
        public int Total { get; set; }
        public int Pending { get; set; }
        public int Running { get; set; }
        public int Extracted { get; set; }
        public int RestoredOrReused { get; set; }
        public int Failed { get; set; }
        public int Incomplete { get; set; }
        public int Skipped { get; set; }
        public int ResumedFromPrevious { get; set; }
        public int RetriedFromPrevious { get; set; }
        public int NewItems { get; set; }
        public IReadOnlyDictionary<string, int> Reasons { get; set; }
        public IReadOnlyList<MediaInfoRetryItem> RetryItems { get; set; }
    }

    public sealed class MediaInfoRetryItem
    {
        public long ItemId { get; set; }
        public string Status { get; set; }
        public string Reason { get; set; }
    }

    internal enum MediaInfoOutcome { Pending, Running, Extracted, RestoredOrReused, Failed, Incomplete, Skipped }

    internal sealed class MediaInfoQueueCandidate
    {
        public MediaInfoQueueCandidate(long id, string identity) { Id = id; Identity = identity; }
        public long Id { get; }
        public string Identity { get; }
    }

    internal sealed class MediaInfoQueueEntry
    {
        public MediaInfoQueueEntry() { }
        public long Id { get; set; }
        public string Identity { get; set; }
        public MediaInfoOutcome Outcome { get; set; }
        public string Reason { get; set; }
    }

    internal sealed class MediaInfoQueueCheckpoint
    {
        public MediaInfoQueueCheckpoint() { }
        public int Version { get; set; } = 1;
        public string Epoch { get; set; }
        public bool Active { get; set; }
        public bool Cancelled { get; set; }
        public string Mode { get; set; }
        public DateTimeOffset? StartedAtUtc { get; set; }
        public DateTimeOffset? FinishedAtUtc { get; set; }
        public int Resumed { get; set; }
        public int Retried { get; set; }
        public int NewItems { get; set; }
        public List<MediaInfoQueueEntry> Entries { get; set; } = new List<MediaInfoQueueEntry>();
    }

    internal sealed class MediaInfoQueueEvent
    {
        public MediaInfoQueueEvent() { }
        public string Epoch { get; set; }
        public long Id { get; set; }
        public string Identity { get; set; }
        public MediaInfoOutcome Outcome { get; set; }
        public string Reason { get; set; }
    }

    // A snapshot is written atomically before dispatch; one small fsynced journal event per
    // terminal outcome avoids rewriting the entire queue after every item. An in-flight item
    // stays Pending on disk until committed. A new epoch makes old journal entries harmless
    // if a process dies after replacing a snapshot but before rotating its journal.
    internal sealed class MediaInfoWorkQueue
    {
        private const int MaximumEntries = 250000;
        private const long MaximumFileBytes = 128L * 1024 * 1024;
        private const int MaximumReasonLength = 80;
        private const int MaxRetryItemsInResponse = 100;
        private readonly object _gate = new object();
        private readonly string _checkpointPath;
        private readonly string _journalPath;
        private readonly Action<string> _warning;
        private MediaInfoQueueCheckpoint _state;
        private Dictionary<long, MediaInfoQueueEntry> _index;
        private bool _checkpointAvailable = true;
        private bool _running;
        private bool _interrupted;

        public MediaInfoWorkQueue(string directory, Action<string> warning)
        {
            _checkpointPath = Path.Combine(directory, "checkpoint.json");
            _journalPath = Path.Combine(directory, "events.jsonl");
            _warning = warning ?? (_ => { });
            _state = new MediaInfoQueueCheckpoint();
            _index = new Dictionary<long, MediaInfoQueueEntry>();
            try { Load(); }
            catch (Exception e) when (IsStorageError(e))
            {
                _state = new MediaInfoQueueCheckpoint();
                _index.Clear();
                _checkpointAvailable = false;
                _warning("MediaInfoExtract - checkpoint unavailable; rebuilding from scoped candidates: " + e.GetType().Name);
            }
        }

        public static string SourceIdentity(string path, bool shortcut, long fallbackModifiedTicks)
        {
            path = path ?? string.Empty;
            var stamp = "remote:" + fallbackModifiedTicks.ToString(CultureInfo.InvariantCulture);
            try
            {
                var local = path;
                if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile) local = uri.LocalPath;
                if (Path.IsPathRooted(local))
                {
                    var file = new FileInfo(local);
                    if (file.Exists)
                    {
                        stamp = file.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + ":" + file.Length.ToString(CultureInfo.InvariantCulture);
                        // A short STRM stores a target reference. Hash its contents (not the URL) to
                        // notice replacements that happen to preserve its length and modification time.
                        if (shortcut && file.Length <= 65536)
                        {
                            using var strm = File.Open(local, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            if (strm.Length <= 65536)
                            {
                                using var hash = SHA256.Create();
                                // Bound work even if a concurrent writer extends the file.
                                var bytes = new byte[65536];
                                int total = 0;
                                while (total < bytes.Length)
                                {
                                    var read = strm.Read(bytes, total, bytes.Length - total);
                                    if (read == 0) break;
                                    total += read;
                                }
                                stamp += ":" + Convert.ToHexString(hash.ComputeHash(bytes, 0, total));
                            }
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
            { /* inaccessible source remains eligible, without exposing its path */ }
            using var identityHash = SHA256.Create();
            return Convert.ToHexString(identityHash.ComputeHash(Encoding.UTF8.GetBytes(path + "\n" + stamp)));
        }

        public IReadOnlyList<long> Begin(IEnumerable<MediaInfoQueueCandidate> scopedCandidates, string mode)
        {
            lock (_gate)
            {
                // The authoritative list is rebuilt using the live library, permissions, options and
                // extraction predicate. Never resurrect a deleted, moved, excluded or already-valid item.
                var candidates = scopedCandidates.GroupBy(c => c.Id).Select(g => g.First()).ToList();
                var priorOrder = _state.Entries.Select((entry, order) => (entry.Id, order)).ToDictionary(x => x.Id, x => x.order);
                var ranked = candidates.Select((c, order) =>
                {
                    var rank = 2;
                    var position = order;
                    if (_index.TryGetValue(c.Id, out var prior) && prior.Identity == c.Identity)
                    {
                        if (prior.Outcome == MediaInfoOutcome.Pending || prior.Outcome == MediaInfoOutcome.Running) rank = 0;
                        else if (prior.Outcome == MediaInfoOutcome.Failed || prior.Outcome == MediaInfoOutcome.Incomplete) rank = 1;
                        if (rank < 2) position = priorOrder[c.Id];
                    }
                    return (candidate: c, rank, position);
                }).OrderBy(x => x.rank).ThenBy(x => x.position).ToList();
                _state = new MediaInfoQueueCheckpoint
                {
                    Epoch = Guid.NewGuid().ToString("N"), Active = true, Mode = mode, StartedAtUtc = DateTimeOffset.UtcNow,
                    Resumed = ranked.Count(x => x.rank == 0), Retried = ranked.Count(x => x.rank == 1), NewItems = ranked.Count(x => x.rank == 2),
                    Entries = ranked.Select(x => new MediaInfoQueueEntry { Id = x.candidate.Id, Identity = x.candidate.Identity, Outcome = MediaInfoOutcome.Pending }).ToList()
                };
                _index = _state.Entries.ToDictionary(e => e.Id);
                _running = true;
                _interrupted = false;
                PersistCheckpoint();
                return _state.Entries.Select(e => e.Id).ToArray();
            }
        }

        public void MarkRunning(long id)
        {
            lock (_gate)
            {
                if (_running && _index.TryGetValue(id, out var entry) && entry.Outcome == MediaInfoOutcome.Pending)
                    entry.Outcome = MediaInfoOutcome.Running;
            }
        }

        public void MarkOutcome(long id, MediaInfoOutcome outcome, string reason = null)
        {
            lock (_gate)
            {
                if (!_running || !_index.TryGetValue(id, out var entry) || entry.Outcome != MediaInfoOutcome.Running)
                    return;
                if (outcome == MediaInfoOutcome.Running) throw new ArgumentException("A running entry cannot be its own outcome.");
                entry.Outcome = outcome;
                entry.Reason = SafeReason(reason);
                if (outcome == MediaInfoOutcome.Pending) return; // Pending was already persisted on disk.
                if (!_checkpointAvailable) return;
                try
                {
                    var update = JsonSerializer.Serialize(new MediaInfoQueueEvent
                    { Epoch = _state.Epoch, Id = id, Identity = entry.Identity, Outcome = outcome, Reason = entry.Reason });
                    var bytes = Encoding.UTF8.GetBytes(update + "\n");
                    using var journal = new FileStream(_journalPath, FileMode.Append, FileAccess.Write, FileShare.Read);
                    if (journal.Length + bytes.Length > MaximumFileBytes) throw new IOException("Journal size limit.");
                    journal.Write(bytes, 0, bytes.Length);
                    journal.Flush(true);
                }
                catch (Exception e) when (IsStorageError(e))
                {
                    _checkpointAvailable = false;
                    _warning("MediaInfoExtract - outcome checkpoint write failed; continuing without durable updates: " + e.GetType().Name);
                }
            }
        }

        public void Finish(bool cancelled)
        {
            lock (_gate)
            {
                foreach (var entry in _state.Entries.Where(e => e.Outcome == MediaInfoOutcome.Running)) entry.Outcome = MediaInfoOutcome.Pending;
                _state.Active = false;
                _state.Cancelled = cancelled;
                _state.FinishedAtUtc = DateTimeOffset.UtcNow;
                _running = false;
                PersistCheckpoint();
            }
        }

        public MediaInfoTaskStatus Status()
        {
            lock (_gate)
            {
                var counts = _state.Entries.GroupBy(e => e.Outcome).ToDictionary(g => g.Key, g => g.Count());
                int Count(MediaInfoOutcome o) => counts.TryGetValue(o, out var value) ? value : 0;
                return new MediaInfoTaskStatus
                {
                    IsRunning = _running, WasInterrupted = _interrupted, WasCancelled = _state.Cancelled,
                    CheckpointAvailable = _checkpointAvailable, StartedAtUtc = _state.StartedAtUtc, FinishedAtUtc = _state.FinishedAtUtc,
                    Mode = _state.Mode, Total = _state.Entries.Count, Pending = Count(MediaInfoOutcome.Pending), Running = Count(MediaInfoOutcome.Running),
                    Extracted = Count(MediaInfoOutcome.Extracted), RestoredOrReused = Count(MediaInfoOutcome.RestoredOrReused),
                    Failed = Count(MediaInfoOutcome.Failed), Incomplete = Count(MediaInfoOutcome.Incomplete), Skipped = Count(MediaInfoOutcome.Skipped),
                    ResumedFromPrevious = _state.Resumed, RetriedFromPrevious = _state.Retried, NewItems = _state.NewItems,
                    Reasons = _state.Entries.Where(e => !string.IsNullOrEmpty(e.Reason)).GroupBy(e => e.Reason).ToDictionary(g => g.Key, g => g.Count()),
                    RetryItems = _state.Entries.Where(e => e.Outcome == MediaInfoOutcome.Pending || e.Outcome == MediaInfoOutcome.Failed || e.Outcome == MediaInfoOutcome.Incomplete)
                        .Take(MaxRetryItemsInResponse).Select(e => new MediaInfoRetryItem { ItemId = e.Id, Status = e.Outcome.ToString(), Reason = e.Reason }).ToArray()
                };
            }
        }

        private void Load()
        {
            if (!File.Exists(_checkpointPath)) return;
            using (var checkpoint = File.OpenRead(_checkpointPath))
            {
                if (checkpoint.Length > MaximumFileBytes) throw new IOException("Checkpoint size limit.");
                _state = JsonSerializer.Deserialize<MediaInfoQueueCheckpoint>(checkpoint);
            }
            if (_state == null || _state.Version != 1 || string.IsNullOrEmpty(_state.Epoch) || _state.Entries == null || _state.Entries.Count > MaximumEntries ||
                _state.Entries.Any(e => e == null || e.Id <= 0 || !ValidIdentity(e.Identity) || !Enum.IsDefined(typeof(MediaInfoOutcome), e.Outcome)) ||
                _state.Entries.Select(e => e.Id).Distinct().Count() != _state.Entries.Count)
                throw new JsonException("Invalid checkpoint format.");
            _index = _state.Entries.ToDictionary(e => e.Id);
            if (File.Exists(_journalPath))
            {
                using var journal = File.OpenRead(_journalPath);
                if (journal.Length > MaximumFileBytes) throw new IOException("Journal size limit.");
                using var reader = new StreamReader(journal, Encoding.UTF8);
                while (reader.ReadLine() is string line)
                {
                    if (line.Length > 1024) continue;
                    MediaInfoQueueEvent update;
                    try { update = JsonSerializer.Deserialize<MediaInfoQueueEvent>(line); }
                    catch (JsonException) { continue; } // An abruptly killed append may leave a torn last line.
                    if (update == null || update.Epoch != _state.Epoch || !_index.TryGetValue(update.Id, out var entry) || update.Identity != entry.Identity ||
                        update.Outcome == MediaInfoOutcome.Pending || update.Outcome == MediaInfoOutcome.Running || !Enum.IsDefined(typeof(MediaInfoOutcome), update.Outcome)) continue;
                    entry.Outcome = update.Outcome;
                    entry.Reason = SafeReason(update.Reason);
                }
            }
            foreach (var entry in _state.Entries)
            {
                if (entry.Outcome == MediaInfoOutcome.Running) entry.Outcome = MediaInfoOutcome.Pending;
                entry.Reason = SafeReason(entry.Reason);
            }
            _interrupted = _state.Active;
        }

        private void PersistCheckpoint()
        {
            try
            {
                if (_state.Entries.Count > MaximumEntries) throw new IOException("Checkpoint entry limit.");
                var folder = Path.GetDirectoryName(_checkpointPath);
                Directory.CreateDirectory(folder);
                var temp = Path.Combine(folder, "checkpoint-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        JsonSerializer.Serialize(file, _state);
                        if (file.Length > MaximumFileBytes) throw new IOException("Checkpoint size limit.");
                        file.Flush(true);
                    }
                    File.Move(temp, _checkpointPath, true);
                }
                finally { try { File.Delete(temp); } catch (Exception e) when (IsStorageError(e)) { } }
                // The snapshot is complete. Old journal records from this epoch are idempotent.
                // At Begin the epoch changed, so they will also be ignored after a crash.
                File.Delete(_journalPath);
                _checkpointAvailable = true;
            }
            catch (Exception e) when (IsStorageError(e))
            {
                _checkpointAvailable = false;
                _warning("MediaInfoExtract - durable checkpoint write failed; continuing in memory: " + e.GetType().Name);
            }
        }

        private static bool IsStorageError(Exception e) => e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is JsonException || e is NotSupportedException;
        private static bool ValidIdentity(string identity) => identity != null && identity.Length == 64 && identity.All(c => c >= '0' && c <= '9' || c >= 'A' && c <= 'F');
        // Only stable reason tokens should be persisted; prevent accidental log/path/secret disclosure.
        private static string SafeReason(string value) => string.IsNullOrEmpty(value) || value.Length > MaximumReasonLength || value.Any(c => !(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '_' || c == '-')) ? null : value;
    }
}
