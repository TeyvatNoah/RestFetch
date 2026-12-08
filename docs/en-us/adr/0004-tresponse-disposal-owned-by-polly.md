# `TResponse` Disposal During Retries Owned by Polly; Remaining Duplicate Disposals Rely on `Dispose()` Idempotency

When Polly v8's `RetryResilienceStrategy<T>.ExecuteCore` decides to retry, it invokes `DisposeHelper.TryDisposeSafeAsync` on the discarded result after `OnRetry` and before the backoff delay; when `isLastAttempt || !handle` is true, it returns the result directly without disposing it. Consequently, disposal of `TResponse` is owned by Polly (except for the final attempt's result, which is owned by the request lifetime), while other intermediate resources (`HttpRequestMessage`, `HttpContent`, `Stream`, etc.) are owned by the attempt-scoped `ResourceManager`. Duplicate disposal caused by registering the same resource in both places is permitted—the project relies on the C# contract that `IDisposable.Dispose()` is idempotent and performs no extra deduplication bookkeeping.

**Status**: accepted.

**Consequences**:
- The generic constraint is tightened to `TResponse : IDisposable`: Polly's `TryDisposeSafeAsync` uses interface pattern matching and silently skips disposal if `IDisposable` is not implemented, causing leaks—the compiler is the only place that can catch this.
- Idempotency guarantees only that "repeated calls do not throw", not that lifetimes are correct. **Premature disposal** remains strictly forbidden: any resource that must survive to `IOnSuccess`/`IExceptionFactory` must not be registered in the attempt scope (see `Promote` in ADR-0002).
- Users implementing a custom `TResponse` must ensure `Dispose()` is idempotent; this is elevated from a recommendation to a project precondition.
- No deduplication bookkeeping (reference counting, disposed-set tracking, etc.) is introduced—that would turn the idempotency contract back into runtime overhead.
- Whether the transport proxy (`IHttpClientProxy<TSelf, TResponse>`) is disposed is governed by `sharedClient` (i.e., the generated `_ownedClient`); whether the proxy's own `Dispose()` is idempotent and reentrant is the user's responsibility, with no post-hoc checks.
