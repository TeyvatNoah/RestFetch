# `ResourceManager` Manages Only Synchronous `IDisposable` Reference Objects

Both disposal points of `ResourceManager` (attempt-scope cleanup before backoff and the end of the request method) execute in synchronous contexts, so it accepts only reference-type `IDisposable` objects: registering a `struct` resource would box it and dispose a copy; accepting pure `IAsyncDisposable` would force sync-over-async (`DisposeAsync().AsTask().GetAwaiter().GetResult()`), which can deadlock under AOT, constrained thread pools, or synchronization contexts. Resources requiring asynchronous disposal (such as DB connections) are managed directly via `await using` inside hooks and do not enter the request lifetime.

**Status**: accepted.

**Consequences**:
- `HttpResponseMessage`, `HttpContent`, `Stream`, and `JsonBody<T>` all implement `IDisposable`, so practical scenarios are unaffected; only "async-disposable-only" types are excluded, and those properly belong to the hook itself anyway.
- Because no `struct` entry point exists, no runtime check for "is this object a value type" is needed, eliminating a defensive branch.
- An exception thrown by `Dispose()` during cleanup does not halt disposal of remaining resources: on the exception path it is swallowed (not aggregated, not added to `Exception.Data`, so `IOnError` sees only the original exception); on the normal return path the first exception is thrown. This is the only place in the entire library where exceptions are silently discarded.
