# RestFetch.Common

[English](./README.md) | 简体中文

[RestFetch](https://github.com/TeyvatNoah/RestFetch) 的公共抽象契约、传输层接口、静态 Hook 协议、弹性配置选项与异常体系。

> 普通业务项目请直接安装 **[RestFetch.Core](https://www.nuget.org/packages/RestFetch.Core)**（已自动传递包含 `RestFetch.Common`、`RestFetch.SourceGenerator` 与 `RestFetch.WebUtilities`）。在编写自定义 HTTP 传输层、共享 Hook 组件或纯契约类库时，可单独引用本包。

## 核心抽象

- **传输层解耦契约**：`IHttpClientProxy<TSelf, TResponse>`、`IHttpClientProxyService<TResponse>`、`[TransportDefaults]`、`HttpClientProxy` 与 `HttpClientProxyOptions`。
- **请求上下文与资源托管**：`ApiContext`、Copy-on-Write `HeaderCollection`、分作用域同步 `ResourceManager`、`ResponseStream`、`RequestId` 与 `RestFetchFileInfo` / `IStreamFactory`。
- **静态生命周期 Hook 与序列化契约**：`IBeforeSend`、`IAfterResponse`、`IOnSuccess`、`IOnError`、`IExceptionFactory`、`IOnSseEventError`、`IRequestBodySerializer<TBody>`、`IResponseBodyDeserializer<TResponse>`、`IRequestBodyConverter`、`IParamSerializer` 与 `IRetryPredicate` / `IOnRetry`。
- **弹性策略与异常体系**：`RetryOptions`、`TimeoutOptions`、`ApiResponse<T>`、`HttpStatusException`、`HttpRetryException`、`UnsafeRetryHTTPMethodException`、`UnsafeRetryHTTPRequestBodyException` 与 `HttpTimeoutException`。

## 相关文档

- [项目主页](https://github.com/TeyvatNoah/RestFetch/blob/main/README-zh.md)
- [API 参考手册](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/zh-cn/API.md)
- [HTTP 请求库设计文档](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/zh-cn/HTTP请求库设计文档.md)
