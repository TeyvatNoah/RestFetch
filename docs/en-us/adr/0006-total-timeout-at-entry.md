# Total Timeout Uses Entry-Point Linked `CancellationTokenSource`, Not Outer Polly Timeout

The semantics of `TotalTimeout` is "the entire request budget starting at request method entry, including parameter serialization and hooks." Polly's `Timeout` strategy only starts timing once `ExecuteAsync` begins, so it cannot cover `IRequestIdGenerator`, `IParamSerializer`, `IQueryStringSerializer`, or `ValidateRequestBody` (all of which execute prior to the pipeline). Therefore, a `CancellationTokenSource` linked to the caller's token is created at request method entry with `CancelAfter(TotalTimeout)` and threaded through all downstream calls; once the budget expires, the outermost layer wraps it into `RestFetchTimeoutException`.

This revises an earlier decision that planned to delegate `AttemptTimeout` to an inner Polly `Timeout` strategy. During implementation, an isolated probe against Polly.Core 8.9 (100ms handler delay, 50ms `Timeout`, `MaxRetryAttempts = 2`, `Delay = Zero`, across three combinations) ruled out that approach:

| Combination | Result |
| --- | --- |
| `Timeout` only | Throws `TimeoutRejectedException`, but inside the callback `CancellationToken.CanBeCanceled == false` |
| `AddTimeout` then `AddRetry` (timeout outer) | Throws `TimeoutRejectedException`, invoked only once |
| `AddRetry` then `AddTimeout` (timeout inner) | All three calls run ~110ms and succeed; `ShouldHandle` sees only successful responses—timeout completely ineffective |

The reason is that Polly does not forward the cancelable token derived by the `Timeout` strategy into the user callback, so an inner timeout neither cancels in-flight I/O nor enters `ShouldHandle` evaluation. Consequently, `AttemptTimeout` is also managed by the generated `__Send` helper, which creates a per-attempt CTS linked to the outer token with `CancelAfter`, catches `OperationCanceledException` when the outer token is not canceled, and throws `RestFetchTimeoutException` (making the attempt timeout visible to `ShouldHandle`). User-supplied Polly `TimeoutStrategyOptions` passed explicitly via `AddTimeout` remain untouched as the user's own composition.

**Status**: accepted.

**Consequences**:
- Remaining budget must be tracked explicitly (by recording a deadline timestamp) so backoff can check whether retrying is still worthwhile—something an outer Polly Timeout cannot provide (see `0005-backoff-scheduling.md`).
- Timeout and caller-initiated cancellation share the same token chain; distinguishing them relies on checking whether the deadline has elapsed rather than token origin.
- Serialization can also be interrupted by the total timeout, so an `OperationCanceledException` thrown by a serializer is semantically attributed to "total timeout" rather than "caller cancellation".
- Per-attempt timeout allocates one linked CTS per attempt (only when `AttemptTimeout` is configured); paths without timeouts allocate no `CancellationTokenSource` at all, preserving the zero-cost path.
- Because attempt timeouts surface as exceptions to `ShouldHandle`, the default predicate treats them as retryable failures; to disable this, users can filter by exception type in a custom `RetryOptions.ShouldHandle`.
- For streaming and ownership-transfer return shapes (`Task<Stream>`, `Task<TResponse>`, `IAsyncEnumerable<T>`, `IObservable<T>`), `TotalTimeout` covers only through receiving response headers (including retries) and preparing to hand off or start iteration. Once the connection succeeds, the total timeout timer is canceled/disposed and subsequent streaming consumption is governed solely by the caller's `CancellationToken`, preventing a class-level `[Timeout]` from killing long-lived SSE streams or large file downloads.
