# Pipeline Slots Allocated Per Method Declaration; Runtime Configuration Keys Use Request Method Name

Resilience pipelines are pre-built during `Build()` into `ResiliencePipeline<TResponse>?[]`, indexed by each **request method declaration's compile-time ordinal**. Any configuration attempt after `Build()` throws `InvalidOperationException`; consequently, compile-time `[Retry]`/`[Timeout]`/`HttpMethod`/`Predicate`/`OnRetry` settings on same-name overloads remain completely isolated and never pollute one another. Meanwhile, runtime configuration APIs (`AddRetryFor(nameof(X))`, `AddTimeoutFor(nameof(X))`, `AddResiliencePipelineFor(nameof(X))`) continue to key by the "request method name" and **broadcast** the configuration across all overload slots named `X` during `Build()`. Distinct monomorphizations of a generic request method share the same method-declaration slot.

## Why Not a More Precise Key

An alternative would be to key by a closed generic's fully qualified name (e.g., `"Ns.IFoo`1.Get[T]"`). That would turn the runtime configuration API into strings that cannot be expressed with `nameof` or written reliably by hand, imposing higher discoverability and maintainability costs on users than the cost of sharing. Sharing itself is controllable by design, provided the following two constraints hold.

## Constraints Making Sharing Semantically Equivalent

1. `IRetryPredicate.CreateShouldHandle(RetryOptions<TResponse>? retryOptions, HttpMethod httpMethod)` has had `<TRequestBody>` and the `body` parameter removed and runs only once during `Build()`, completely decoupled from generic method monomorphization and request arguments. Body safety is handled uniformly by the per-request `ValidateRequestBody` (invoked directly by generated code for the current monomorphization), and HTTP method safety is handled uniformly by the per-request `ValidateHttpMethod` (included in `IRetryPredicate` with a `static virtual` default implementation).
2. The predicate returned by `CreateShouldHandle` should be declared `static`, using only `args` and compile-time constants/frozen configuration without capturing any request-scoped mutable state.

With these two constraints satisfied, slots for all methods (**including generic methods**) are built once inside `Build()`. The shared predicate is semantically equivalent across all monomorphizations, completely eliminating runtime lazy construction and CAS contention for generic methods.

## Accompanying Constraint

`TResponse` must be independent of method type parameters: the slot array `ResiliencePipeline<TResponse>?[]` is declared on the API group instance, so if `TResponse` varied with a method type parameter, the field could not be declared. Under the default transport, `TResponse = HttpResponseMessage` always holds; custom `IHttpClientProxy<TSelf, TResponse>` implementations must uphold this constraint.

## Polly Pipelines Are Not Disposable (Verified)

In Polly 8.9.0, `ResiliencePipeline` and `ResiliencePipeline<T>` implement no interfaces—`GetInterfaces()` is empty, so they are neither `IDisposable` nor `IAsyncDisposable`. Disposal lives inside the `internal` `ComponentDisposeHelper`, which only `ResiliencePipelineRegistry` can invoke. Therefore:

- The lifetime of pipelines in slots is bound to the API group instance; there is no `Dispose()` to call, and they are reclaimed solely by GC. Retry and Timeout hold no timers or handles, so there is no leak under current strategies.
- Because `CreateShouldHandle` is non-generic, all slots are constructed once inside `Build()`, eliminating any risk of leaking discarded pipelines from lost multi-threaded lazy-init CAS races (even if stateful strategies holding `IDisposable` resources, such as `CircuitBreaker`, are introduced in the future).

## Status

accepted (revised: `CreateShouldHandle` de-genericized and runtime lazy construction for generic methods removed)

## Consequences

- Compile-time `[Retry]`/`[Timeout]`/`HttpMethod`/`Predicate`/`OnRetry` settings on same-name overloads have independent slots and never interfere with one another; however, runtime per-method configuration (`AddRetryFor(nameof(X))`, etc.) broadcasts to all same-name overloads and cannot distinguish individual overloads, which is surfaced via a compile-time warning diagnostic.
- Slots for all methods (including generic methods) are built once in `Build()`. The hot path reduces to `Volatile.Read(ref _config)` plus a constant-index array lookup—no lazy-init branch, no locks, no `Lazy<T>`.
- Generic methods with an invalid body only throw during `ValidateRequestBody` right before the request is sent—one step later than pipeline construction—but the verdict always pertains to the current call and is never misattributed.
- The configuration phase is single-threaded (lock-free, checked via `_config is null`), throwing `InvalidOperationException` on configuration after `Build()`; passing a nonexistent method name to `AddRetryFor` throws `ArgumentException` during `Build()`.
- State is published via a single immutable `BuiltConfig` reference (`Volatile.Write`/`Volatile.Read`) rather than two separate stores (`bool _isBuilt` + separate array); calling a request method before `Build()` throws `InvalidOperationException` rather than using `Debug.Assert` (which is stripped in Release).
- Unconfigured methods have a `null` slot, taking a direct `SendAsync` fast path with no `ResilienceContext` allocation (zero-cost path).
