# MediaInfo task resume and statistics / 媒体信息提取断点与统计

The existing **Extract MediaInfo** scheduled task now snapshots its current eligible candidate list (rather than a numerical cursor). Every terminal item outcome is appended to a small durable journal. After a clean finish or cancellation, the journal is compacted into the snapshot; after an interrupted server process the saved in-flight and pending items can resume. The queue is independent of the optional portable `-mediainfo.json` sidecars.

每次运行 **Extract MediaInfo** 时重新按当前媒体库范围、配置及提取条件筛选资源；不是按上次处理的数字位置继续。未完成项优先按之前顺序处理，其次重试失败或未完整项（含部分 ISO 标题），最后处理新任务。已不需要提取的资源、移除或移出当前范围的资源不会因为旧队列而重新扫描；如果已提取资源后来缺少轨道或目录仍不完整，则重新进入候选。实际并行度仍遵循原来的主并发限制。

- **Resume first:** pending and in-flight candidates with unchanged source identities from the previous run. Then retry previous failed/incomplete candidates, and finally process current new candidates in the existing ordering. The exact start/completion order of parallel workers is not guaranteed.
- **Scope and identity:** every retry must still be in the newly selected extraction candidates. Identities hash the item path and, where available, local file length and modification time; short STRM file contents are also hashed. A changed identity enters as new work. The remote resource served by an unchanged STRM URL cannot be guaranteed to be the same image without a source-specific validator.
- **Counts are for the current/last task batch, not the entire library.** Items excluded by the current eligibility query are not falsely counted as extracted or skipped. A still-eligible item is not suppressed solely by an earlier successful queue record. In particular, the queue marks both thrown errors and incomplete outcomes without inventing a successful result.
- `Extracted`: new extraction reported success and the current item no longer needs work. `RestoredOrReused`: cache restore/reuse reported success and the item no longer needs work. These are separate counters; older extraction APIs do not always distinguish already-valid reuse from actual restore IO.
- `Failed`: an exception interrupted the item. `Incomplete`: no usable outcome, unresolved work (for example, partial ISO catalog), or the source changed while queued/processing. Both are retryable when still eligible; the next run makes one attempt per candidate rather than an immediate retry loop.
- `Skipped`: no restore result in restore-only mode, item disappeared, or another task already made it valid. `Pending`: not started or cancelled; the task does not report a cancelled item as successful. Unsupported/unchanged sources may remain eligible if the host cannot establish a completed result.
- UI: Emby dashboard → plugin **MediaInfo Extract** tab, review counts and choose **Refresh extraction statistics** (or reopen the page). The read-only snapshot is recomputed independently of saved settings.

## Administrator status endpoint / 管理员统计接口

`GET /emby/StrmAssistant/MediaInfo/TaskStatus` (authenticated administrator; no probe, task start, retry or settings mutation).

`Total = Pending + Running + Extracted + RestoredOrReused + Failed + Incomplete + Skipped`. `ResumedFromPrevious`, `RetriedFromPrevious`, and `NewItems` describe the initial batch ordering. `Reasons` summarizes safe diagnostic tokens, not exception messages. `RetryItems` provides at most 100 item IDs with state/reason; counts remain exact. `WasInterrupted` is true if an earlier process stopped without finalizing the task; `WasCancelled` distinguishes a clean cancellation. `CheckpointAvailable=false` means durable storage could not be written or read; extraction can still run in memory, but restart continuity is not guaranteed. Emby's normal logs contain item-level context for actual diagnostics.

Server-local checkpoint files (`<programdata>/data/strmassistant-mediainfo-queue/`) contain item IDs, hashed identities and bounded state only. No raw paths, remote URLs or credentials are persisted by the queue or returned by its API. Existing media, portable sidecars, and Emby metadata are not deleted by this mechanism. Checkpoint entries are reconciled from the current scope every run; the stored queue supports up to 250,000 entries and bounded journal/snapshot size. If these safety limits or storage errors are hit, work continues in memory with a logged warning, without dropping eligible items.

## Test

```sh
dotnet run --project tests/QueueTests/QueueTests.csproj
```

The standalone tests cover process-interruption replay, torn journal, graceful cancellation, scope reconciliation, priority, changed STRM identity, source-reference redaction, bounded details, outcomes and storage failure. Actual Emby scheduler/API/UI validation is separate from these tests.
