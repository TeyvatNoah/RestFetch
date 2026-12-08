# Keep Transport Request Body Type Parameter at `SendAsync` Method Level, Not `IHttpClientProxyService` Type Level

An `IHttpClientProxyService<TResponse>` instance has a one-to-one relationship with an API group and a one-to-many relationship with the request methods in that group. The default BCL `HttpClient` requires all request bodies to unify under `HttpContent`, but that is purely a BCL implementation constraint; other underlying transports (such as Rust Hyper FFI or custom protocol clients) may want different endpoints to pass distinct transport request body shapes directly without forcing them through a common base class. Therefore, `TRequestBodyContent` stays as a **method-level generic parameter** on `SendAsync<TRequestBodyContent>(...)` rather than a type-level generic parameter on `IHttpClientProxyService`, and the source generator does not hard-restrict custom `[Body<T>]` outputs to `HttpContent`.

**Status**: accepted.

**Considered Options**:
- Promote the interface to a three-parameter `IHttpClientProxyService<TRequestBodyContent, TResponse>` (eliminates the runtime `if (body is HttpContent)` check inside the default `HttpClientProxy.SendAsync` at compile time, but locks all endpoints in an API group into a single transport request body type—rejected).

**Consequences**:
- The default `HttpClientProxy.SendAsync<TRequestBodyContent>` retains a single runtime `body is HttpContent` type check (which the JIT can fold away after monomorphization for concrete reference types).
- Different methods within the same API group can produce different transport request body types; if an API group configures a class-level `IBeforeSendHook`, compatibility between the hook signature and each endpoint's `TRequestBodyContent` must be validated at compile time.
