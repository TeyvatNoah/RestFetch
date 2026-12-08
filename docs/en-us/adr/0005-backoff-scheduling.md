# Backoff Scheduling: `Retry-After` Takes Precedence, Budget-Aware Abort

The backoff delay is `max(computed backoff delay, Retry-After)`. However, `Retry-After` is a server directive rather than a suggestion: if it exceeds the user-configured `MaxDelay`, the library **aborts the retry** and returns the last attempt's result to `IExceptionFactory` instead of clamping and retrying early—retrying early exacerbates server-side rate limiting, whereas `MaxDelay` is the user's upper-bound commitment on wait time; when the two conflict, stopping is the right choice. Likewise, before sleeping for backoff, the remaining `TotalTimeout` budget is checked: if the remaining budget cannot cover the backoff delay, the last attempt's result is returned directly instead of letting the outer timeout abort mid-sleep and replace the original 503 or network error with a timeout exception.

**Status**: accepted.

**Consequences**:
- "Retry attempts exhausted" and "insufficient budget / server requested a longer wait" surface identically to the caller: the final attempt's result flows through the normal failure path (`IExceptionFactory`).
- `Retry-After` applies only to response outcomes carrying that header, not to exception outcomes.
- The total timeout budget must expose queryable remaining time rather than relying solely on an outer timeout guard.
