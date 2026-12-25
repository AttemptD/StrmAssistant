using System.Text.Json;
using StrmAssistant.Common;

var root = Path.Combine(Path.GetTempPath(), "strmassistant-queue-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int tests = 0;
void Check(bool passed, string description)
{
    if (!passed) throw new Exception("FAIL: " + description);
    Console.WriteLine("PASS: " + description);
    tests++;
}
MediaInfoQueueCandidate Candidate(long id, string source = "file") => new(id, MediaInfoWorkQueue.SourceIdentity($"http://test.invalid/{id}/{source}", false, 100));
void Done(MediaInfoWorkQueue q, long id, MediaInfoOutcome status, string reason = null)
{ q.MarkRunning(id); q.MarkOutcome(id, status, reason); }
try
{
    var warnings = new List<string>();
    var journalDir = Path.Combine(root, "durable");
    var q = new MediaInfoWorkQueue(journalDir, warnings.Add);
    Check(q.Status().Total == 0 && !q.Status().IsRunning, "empty status");
    Check(q.Begin(Enumerable.Range(1, 7).Select(i => Candidate(i)), "Default").SequenceEqual(new long[]{1,2,3,4,5,6,7}), "new candidates preserve extraction order");
    Check(q.Status().CheckpointAvailable && File.Exists(Path.Combine(journalDir, "checkpoint.json")), "atomic queue snapshot before dispatch");
    Done(q, 1, MediaInfoOutcome.Extracted);
    Done(q, 2, MediaInfoOutcome.Failed, "IOError");
    Done(q, 3, MediaInfoOutcome.RestoredOrReused);
    Done(q, 4, MediaInfoOutcome.Incomplete, "RemainingWork");
    q.MarkRunning(5);
    Done(q, 7, MediaInfoOutcome.Skipped, "NoRestoreResult");
    var active = q.Status();
    Check(active.IsRunning && active.Pending == 1 && active.Running == 1 && active.Extracted == 1 && active.RestoredOrReused == 1 && active.Failed == 1 && active.Incomplete == 1 && active.Skipped == 1, "live independent outcome counters");
    // An uncommitted/torn append is the most adverse ordinary process-kill window.
    File.AppendAllText(Path.Combine(journalDir, "events.jsonl"), "{\"Epoch\":\"torn");
    var restarted = new MediaInfoWorkQueue(journalDir, warnings.Add);
    var afterCrash = restarted.Status();
    Check(afterCrash.WasInterrupted && !afterCrash.IsRunning && afterCrash.Pending == 2 && afterCrash.Running == 0 && afterCrash.Extracted == 1 && afterCrash.Failed == 1 && afterCrash.Incomplete == 1, "replay terminal outcomes and resume interrupted in-flight item");
    Check(afterCrash.Reasons["IOError"] == 1 && afterCrash.RetryItems.Select(x => x.ItemId).SequenceEqual(new long[]{2,4,5,6}), "failure tokens and bounded retry list");
    // The old successful item is no longer in the authoritative list; the deleted/out-of-scope
    // pending item 6 and restore-only skip 7 must not be resurrected. A changed source is new.
    var order = restarted.Begin(new[]{Candidate(12),Candidate(4,"changed"),Candidate(2),Candidate(5),Candidate(3)}, "Default");
    Check(order.SequenceEqual(new long[]{5,2,12,4,3}), "previous pending then failed then valid newly scoped candidates");
    Check(restarted.Status().ResumedFromPrevious == 1 && restarted.Status().RetriedFromPrevious == 1 && restarted.Status().NewItems == 3, "separate resume, retry and new counts");
    Check(!order.Contains(1) && !order.Contains(6) && !order.Contains(7), "never resurrect old completed, removed, excluded or skipped items absent from live scope");
    Check(order.Contains(3), "previous success cannot suppress an item the live predicate says requires work");
    Done(restarted, 5, MediaInfoOutcome.Extracted);
    Done(restarted, 2, MediaInfoOutcome.Pending); // cancel after dispatch
    restarted.Finish(true);
    var afterCancel = new MediaInfoWorkQueue(journalDir, warnings.Add);
    Check(afterCancel.Status().WasCancelled && !afterCancel.Status().WasInterrupted && afterCancel.Status().Pending == 4 && afterCancel.Status().Extracted == 1, "graceful cancellation persists unfinished queue");
    Check(!File.Exists(Path.Combine(journalDir, "events.jsonl")), "queue compacts journal after completion/cancel");
    Check(afterCancel.Begin(new[]{Candidate(14),Candidate(12),Candidate(2)}, "Default").SequenceEqual(new long[]{2,12,14}), "previous incomplete order preserved across clean stop");
    Done(afterCancel, 2, MediaInfoOutcome.Failed, "/private/path/token");
    Done(afterCancel, 12, MediaInfoOutcome.Incomplete, "ForceRetry");
    Done(afterCancel, 14, MediaInfoOutcome.Skipped, "NoRestoreResult");
    afterCancel.Finish(false);
    var final = afterCancel.Status();
    Check(final.Extracted == 0 && final.Pending == 0 && final.Failed == 1 && final.Incomplete == 1 && final.Skipped == 1 && !final.IsRunning, "normal completion counters distinguish failed, incomplete and skipped");
    Check(final.RetryItems.First(x => x.ItemId == 2).Reason == null && !JsonSerializer.Serialize(final).Contains("/private"), "invalid or sensitive reasons do not persist");
    var snapshot = File.ReadAllText(Path.Combine(journalDir, "checkpoint.json"));
    Check(!snapshot.Contains("test.invalid") && !snapshot.Contains("/private"), "checkpoint stores hashes and IDs instead of media references");
    // A changed STRM reference with same length and timestamp changes the source identity.
    var strm = Path.Combine(root, "secret.strm");
    File.WriteAllText(strm, "http://foo/a");
    var stamp = File.GetLastWriteTimeUtc(strm);
    var first = MediaInfoWorkQueue.SourceIdentity(strm, true, 0);
    File.WriteAllText(strm, "http://foo/b");
    File.SetLastWriteTimeUtc(strm, stamp);
    var second = MediaInfoWorkQueue.SourceIdentity(strm, true, 0);
    Check(first != second && first.Length == 64 && !second.Contains("foo"), "same-length same-timestamp STRM target change invalidates resume identity");
    var bigDir = Path.Combine(root, "bounded");
    var bounded = new MediaInfoWorkQueue(bigDir, warnings.Add);
    bounded.Begin(Enumerable.Range(1, 120).Select(i => Candidate(i)), "None");
    Check(bounded.Status().RetryItems.Count == 100 && bounded.Status().Pending == 120, "admin retry detail capped while totals remain exact");
    bounded.Finish(true);
    // Read corrupted durable storage safely and recover from the fresh candidate list.
    File.WriteAllText(Path.Combine(journalDir, "checkpoint.json"), "not json");
    var damaged = new MediaInfoWorkQueue(journalDir, warnings.Add);
    Check(!damaged.Status().CheckpointAvailable && damaged.Status().Total == 0, "corrupt snapshot degrades safely");
    damaged.Begin(new[]{Candidate(42)}, "None");
    Check(damaged.Status().CheckpointAvailable && damaged.Status().Total == 1, "fresh run safely replaces corrupted checkpoint");
    damaged.Finish(false);
    // Simulate a write-denied directory portably: parent path is already a regular file.
    var unavailable = Path.Combine(root, "unavailable");
    File.WriteAllText(unavailable, "cannot use as directory");
    var volatileQueue = new MediaInfoWorkQueue(unavailable, warnings.Add);
    Check(volatileQueue.Begin(new[]{Candidate(91)}, "Restore").SequenceEqual(new long[]{91}) && !volatileQueue.Status().CheckpointAvailable, "storage error does not prevent eligible media work");
    Done(volatileQueue, 91, MediaInfoOutcome.Skipped, "NoRestoreResult");
    volatileQueue.Finish(false);
    Check(volatileQueue.Status().Skipped == 1 && !volatileQueue.Status().CheckpointAvailable && warnings.Count >= 3, "in-memory stats honest when checkpoint unavailable");
    Console.WriteLine($"{tests} queue checks passed");
}
finally { Directory.Delete(root, true); }
