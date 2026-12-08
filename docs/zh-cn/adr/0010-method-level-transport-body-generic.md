# 传输请求体类型参数保留在 `SendAsync` 方法级，而非 `IHttpClientProxyService` 类型级

一个 `IHttpClientProxyService<TResponse>` 实例与 HTTP 接口组一对一、与组内的请求方法一对多。默认 BCL `HttpClient` 要求所有请求体统一为 `HttpContent`，但这只是 BCL 的实现约束；其他底层传输实现（如 Rust Hyper FFI 或自定义协议客户端）可能希望不同端点直接传入不同形态的传输请求体，而不必强行包装成统一的公共基类。因此 `TRequestBodyContent` 保留为 `SendAsync<TRequestBodyContent>(...)` 的**方法级泛型参数**，而非 `IHttpClientProxyService` 的类型级泛型参数；源生成器也不把自定义 `[Body<T>]` 的产物硬限制为 `HttpContent`。

**Status**: accepted。

**Considered Options**:
- 将接口升级为三参 `IHttpClientProxyService<TRequestBodyContent, TResponse>`（可在编译期消灭默认 `HttpClientProxy.SendAsync` 内的 `if (body is HttpContent)` 检查，但把同一接口组下所有端点锁死在单一传输请求体类型上，拒绝）。

**Consequences**:
- 默认 `HttpClientProxy.SendAsync<TRequestBodyContent>` 保留一次运行时 `body is HttpContent` 类型检查（JIT 在单态化后对具体引用类型可折叠）。
- 同一接口组内的不同方法可以产出不同类型的传输请求体；若接口组配置了类级 `IBeforeSendHook`，钩子签名与不同端点的 `TRequestBodyContent` 之间的匹配规则需在编译期校验。
