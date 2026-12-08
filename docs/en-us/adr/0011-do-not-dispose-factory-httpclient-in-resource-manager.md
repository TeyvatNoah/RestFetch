# Do Not Dispose `IHttpClientFactory`-Produced `HttpClient` in `ResourceManager`

In dependency injection (`IHttpClientFactory`) mode, `HttpClientProxy` obtains an `HttpClient` instance per request by invoking `_factory()` (which calls `IHttpClientFactory.CreateClient()`). This `HttpClient` **must not** be registered with `ResourceManager` for disposal at the end of the request method.

There are two reasons:
1. By design of .NET's `IHttpClientFactory`, the `HttpClient` returned by `CreateClient()` uses `disposeHandler: false` internally and does not own the underlying `HttpMessageHandler` (the handler's connection pool and rotation lifecycle are managed independently by the factory). `HttpClient` itself is a thin managed wrapper, so letting GC reclaim it leaks no native handles.
2. `HttpClient.Dispose()` immediately cancels its internal `_pendingRequestsCts`. Because the default transport prefers streaming via `HttpCompletionOption.ResponseHeadersRead`, for endpoints returning `Task<Stream>` or `Task<HttpResponseMessage>` the underlying response body stream has not been fully consumed when the method returns; disposing `HttpClient` in `ResourceManager` at that point risks prematurely canceling the active response stream.

**Status**: accepted.

**Considered Options**:
- Keep registering `HttpClient` in `ResourceManager`, defer disposal onto `ResponseStream` for `Task<Stream>`, and special-case skip it for `Task<HttpResponseMessage>` (introduces multiple fragile special cases and contradicts official `IHttpClientFactory` guidance—rejected).

**Consequences**:
- Only the self-created `_client` under `HttpClientProxyMessageHandlerOptions` is disposed with `HttpClientProxy.Dispose()`; under `HttpClientProxyFactoryOptions`, `HttpClientProxy.Dispose()` is a no-op and the request-scoped `ResourceManager` does not take ownership of factory-produced `HttpClient` instances.
- Future maintainers seeing `_factory()` without `using` or `TakeOwnership` must not "opportunistically fix" it by registering it for disposal.
