# Do Not Pool `ApiContext`

`ApiContext` is a `class`, but it escapes the control boundary of the request method: it is stored in `ResilienceContext.Properties`, captured by user hooks (typically for asynchronous logging), and for methods returning `IAsyncEnumerable<T>` it outlives the request method itself until iteration completes. Pooling requires a well-defined return point, and no safe return point exists here—returning an instance while user code still holds a reference causes use-after-free, and for `IAsyncEnumerable<T>` there is no definable return moment at all. We therefore explicitly decline object pooling and instead pursue "shrinking + sharing immutable parts": request-invariant fields such as `Id`/`ClassName`/`MethodName` are moved to a read-only object shareable across instances, keeping only genuinely per-request mutable state on `ApiContext`.

**Status**: accepted. This decision explicitly supersedes the "implement as an object pool" TODO in `docs/en-us/HTTP-Client-Design.md:1733-1735`.

**Consequences**:
- Each request still incurs one small object allocation; trading that allocation for ownership correctness is an explicit project priority (where "zero allocation first" yields to provable correctness on conflict).
- If eliminating this allocation is ever needed in the future, the right direction is shrinking the object and reusing its shared immutable references, not pooling an escaping object.
