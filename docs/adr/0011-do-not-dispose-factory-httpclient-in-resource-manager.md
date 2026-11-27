# `IHttpClientFactory` 产出的 `HttpClient` 不交由 `ResourceManager` 提前释放

在依赖注入（`IHttpClientFactory`）模式下，`HttpClientProxy` 每次请求通过 `_factory()` 调用 `IHttpClientFactory.CreateClient()` 获取 `HttpClient` 实例。该 `HttpClient` **不得**注册进 `ResourceManager` 在请求方法末尾 `Dispose()`。

原因是双重的：
1. 按 .NET `IHttpClientFactory` 的设计，`CreateClient()` 返回的 `HttpClient` 内部使用 `disposeHandler: false`，并不拥有底层 `HttpMessageHandler`（handler 的连接池与轮换生命周期由 factory 内部独立托管），`HttpClient` 本身只是薄托管包装，交由 GC 回收不造成句柄泄漏；
2. `HttpClient.Dispose()` 会立即取消其内部 `_pendingRequestsCts`。由于默认传输采用 `HttpCompletionOption.ResponseHeadersRead` 流式优先，对于返回 `Task<Stream>` 或 `Task<HttpResponseMessage>` 的端点，方法返回时底层响应体流尚未读完，若 `ResourceManager` 在此时释放 `HttpClient`，会带来挂起请求流被提前取消的中断风险。

**Status**: accepted。

**Considered Options**:
- 继续把 `HttpClient` 注册进 `ResourceManager`，但对 `Task<Stream>` 挂到 `ResponseStream` 延迟释放、对 `Task<HttpResponseMessage>` 特殊跳过（引入多处脆弱特判且违背 `IHttpClientFactory` 官方实践，拒绝）。

**Consequences**:
- 仅 `HttpClientProxyMessageHandlerOptions` 自建的 `_client` 随 `HttpClientProxy.Dispose()` 释放；`HttpClientProxyFactoryOptions` 路径下 `HttpClientProxy.Dispose()` 为 no-op，请求级 `ResourceManager` 也不接管 factory 产出的 `HttpClient`。
- 未来维护者看到 `_factory()` 未包 `using` 或未调用 `TakeOwnership` 时不得“顺手修复”为注册释放。
