# Resource Ownership Split by Lifetime Under Retries

Retries cause a single request to execute multiple "attempts", and intermediate resources cannot all be deferred until the end of the request (streams produced by `IStreamFactory` on each attempt would accumulate). Resource ownership is therefore split into two tiers: **Request Lifetime** (from request method entry until the return-value holder takes ownership) and **Attempt Lifetime** (a single attempt until its intermediate resources are disposed). The attempt scope owns a dedicated `ResourceManager` instance (reused via `Reset()` rather than replaced, so hooks retain a stable reference). When an attempt succeeds, resources that must survive through `IOnSuccess`/`IExceptionFactory` are explicitly moved up to the request scope via `Promote`; on a failed attempt, attempt resources are disposed and `Reset()` after `IOnRetry` and before the backoff delay. Tier assignment is governed by the replay mechanism: resources that rewrap the same buffer (such as `JsonBody<T>`'s `ArrayPool` buffer) belong to the request lifetime, while resources newly produced by a factory per attempt (`IStreamFactory`'s `Stream`) belong to the attempt lifetime.

**Status**: accepted.

**Consequences**:
- Only explicitly `Promote`d resources survive across attempts; a response that was forgotten to be `Promote`d is disposed before the next attempt and fails immediately when accessed in `OnSuccess`—a deterministic, detectable error that is strictly better than silently leaking until request completion.
- `Reset()` must return any `ArrayPool`-rented buffer and clear the tracking list; otherwise reusing the instance would dispose resources from the previous attempt a second time.
- `TResponse` does not participate in this split (see ADR-0004).
