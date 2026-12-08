# RestFetch.Common

English | [简体中文](./README-zh.md)

Shared contracts, transport abstractions, lifecycle hooks, resilience options, and exception hierarchy for [RestFetch](https://github.com/TeyvatNoah/RestFetch).

> For application usage, install **[RestFetch.Core](https://www.nuget.org/packages/RestFetch.Core)** instead — it transitively includes `RestFetch.Common`, `RestFetch.SourceGenerator`, and `RestFetch.WebUtilities`. Reference `RestFetch.Common` directly when authoring custom transports, shared hook libraries, or contract-only assemblies.

## Key Abstractions

- **Transport Decoupling**: `IHttpClientProxy<TSelf, TResponse>`, `IHttpClientProxyService<TResponse>`, `[TransportDefaults]`, `HttpClientProxy`, and `HttpClientProxyOptions`.
- **Request & Resource Lifecycle**: `ApiContext`, copy-on-write `HeaderCollection`, scoped synchronous `ResourceManager`, `ResponseStream`, `RequestId`, and `RestFetchFileInfo` / `IStreamFactory`.
- **Static Lifecycle Hooks & Serializers**: `IBeforeSend`, `IAfterResponse`, `IOnSuccess`, `IOnError`, `IExceptionFactory`, `IOnSseEventError`, `IRequestBodySerializer<TBody>`, `IResponseBodyDeserializer<TResponse>`, `IRequestBodyConverter`, `IParamSerializer`, and `IRetryPredicate` / `IOnRetry`.
- **Resilience & Exceptions**: `RetryOptions`, `TimeoutOptions`, `ApiResponse<T>`, `HttpStatusException`, `HttpRetryException`, `UnsafeRetryHTTPMethodException`, `UnsafeRetryHTTPRequestBodyException`, and `HttpTimeoutException`.

## Documentation

- [Repository README](https://github.com/TeyvatNoah/RestFetch/blob/main/README.md)
- [API Reference](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/en-us/API.md)
- [HTTP Client Design Document](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/en-us/HTTP-Client-Design.md)
