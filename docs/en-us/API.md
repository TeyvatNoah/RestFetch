# RestFetch API Reference

This document provides the complete reference for all public APIs, attributes, configuration options, extension contracts, exceptions, utility types, and compile-time diagnostic codes in **RestFetch**. All signatures and default values strictly align with the current implementation.

## Table of Contents

- [1. Attributes](#1-attributes)
  - [1.1 HTTP Method Attributes](#11-http-method-attributes)
  - [1.2 Address and Transport Proxy Attributes](#12-address-and-transport-proxy-attributes)
  - [1.3 Parameter Mapping Attributes](#13-parameter-mapping-attributes)
  - [1.4 Response and Status Code Attributes](#14-response-and-status-code-attributes)
  - [1.5 Lifecycle Hook and ID Generation Attributes](#15-lifecycle-hook-and-id-generation-attributes)
  - [1.6 Retry and Timeout Attributes](#16-retry-and-timeout-attributes)
- [2. Client Entry Points and Core Interfaces](#2-client-entry-points-and-core-interfaces)
  - [2.1 `RestFetchService`](#21-restfetchservice)
  - [2.2 `IRestFetchApi` and `IRestFetchApiService`](#22-irestfetchapi-and-irestfetchapiservice)
  - [2.3 `IHttpClientProxy` and `HttpClientProxy`](#23-ihttpclientproxy-and-httpclientproxy)
  - [2.4 `HttpClientProxyOptions`](#24-httpclientproxyoptions)
- [3. Request Context, Return Values, and Resource Management](#3-request-context-return-values-and-resource-management)
  - [3.1 `ApiContext` and `ApiResponse<T>`](#31-apicontext-and-apiresponset)
  - [3.2 `RequestId` and `IRequestIdGenerator`](#32-requestid-and-irequestidgenerator)
  - [3.3 `ReturnTypeInfo`](#33-returntypeinfo)
  - [3.4 `HeaderCollection` and `HeaderEntry`](#34-headercollection-and-headerentry)
  - [3.5 `ResourceManager`](#35-resourcemanager)
  - [3.6 Request Body and Streaming Helper Types](#36-request-body-and-streaming-helper-types)
- [4. Serializers and Deserializers](#4-serializers-and-deserializers)
  - [4.1 Path Parameter Serializer (`IParamSerializer` / `ParamSerializer`)](#41-path-parameter-serializer-iparamserializer--paramserializer)
  - [4.2 Request Body Serializer (`IRequestBodySerializer` / `RequestBodySerializer`)](#42-request-body-serializer-irequestbodyserializer--requestbodyserializer)
  - [4.3 Response Deserializer (`IResponseBodyDeserializer` / `ResponseBodyDeserializer`)](#43-response-deserializer-iresponsebodydeserializer--responsebodydeserializer)
  - [4.4 Helper JSON Converters](#44-helper-json-converters)
- [5. Lifecycle Hooks and Resilience Contracts](#5-lifecycle-hooks-and-resilience-contracts)
  - [5.1 Hook Interfaces and Default Implementations](#51-hook-interfaces-and-default-implementations)
  - [5.2 Retry and Timeout Configuration Models](#52-retry-and-timeout-configuration-models)
  - [5.3 Request Execution Timeline](#53-request-execution-timeline)
- [6. Exception Hierarchy](#6-exception-hierarchy)
- [7. Dependency Injection Extensions (`RestFetch.Extensions`)](#7-dependency-injection-extensions-restfetchextensions)
- [8. HTTP Utilities (`RestFetch.WebUtilities`)](#8-http-utilities-restfetchwebutilities)
- [9. Compile-Time Diagnostics Reference](#9-compile-time-diagnostics-reference)
- [10. Native Rust Hyper Transport (`RestFetch.Transport.Hyper`)](#10-native-rust-hyper-transport-restfetchtransporthyper)
- [11. Browser Fingerprint Impersonation Transport (`RestFetch.Transport.Impersonate`)](#11-browser-fingerprint-impersonation-transport-restfetchtransportimpersonate)

---

## 1. Attributes

All attributes are injected at compile time by `RestFetch.SourceGenerator` into the `RestFetch` namespace of the user assembly with `[EmbeddedAttribute]` (`internal` visibility), incurring zero runtime reflection metadata bloat.

### 1.1 HTTP Method Attributes

All inherit from `HttpMethodAttribute(string method, string path = "/")` and apply only to methods (`AllowMultiple = false`):

| Attribute | HTTP Verb | Constructor Signature | Description |
|---|---|---|---|
| `[Get(path)]` | `GET` | `GetAttribute(string path = "/")` | `path` supports relative paths, path templates with `{placeholder}`, static query strings (e.g., `"/items?v=1"`), or full absolute URLs (`http://`/`https://`) |
| `[Post(path)]` | `POST` | `PostAttribute(string path = "/")` | Treated as a non-idempotent verb by `DefaultRetryPredicate` by default |
| `[Put(path)]` | `PUT` | `PutAttribute(string path = "/")` | |
| `[Patch(path)]` | `PATCH` | `PatchAttribute(string path = "/")` | Treated as a non-idempotent verb by `DefaultRetryPredicate` by default |
| `[Delete(path)]` | `DELETE` | `DeleteAttribute(string path = "/")` | |
| `[Head(path)]` | `HEAD` | `HeadAttribute(string path = "/")` | |
| `[Options(path)]` | `OPTIONS` | `OptionsAttribute(string path = "/")` | |
| `[Connect(path)]` | `CONNECT` | `ConnectAttribute(string path = "/")` | Treated as a non-idempotent verb by `DefaultRetryPredicate` by default |
| `[Trace(path)]` | `TRACE` | `TraceAttribute(string path = "/")` | |

### 1.2 Address and Transport Proxy Attributes

#### `[BaseAddress]`
- **Valid targets**: `Class | Interface | Method` (`AllowMultiple = false`)
- **Constructor**: `BaseAddressAttribute(string baseAddress)` (`null` is disallowed and triggers `RF0005`)
- **Members**: `public readonly string BaseAddress`
- **Precedence**: Method-level `[BaseAddress]` > runtime `Client.BaseAddress` > type-level `[BaseAddress]`. If the method route itself is an absolute URL, the base address is ignored completely.

#### `[HttpClientProxy<TProxy>]`
- **Valid targets**: `Class | Interface` (`AllowMultiple = false`)
- **Generic parameter**: `TProxy` must implement `IHttpClientProxy<TProxy, TResponse>` (defaults to `RestFetch.HttpClientProxy` when omitted).
- **Members**:
  | Member | Type | Default | Description |
  |---|---|---|---|
  | `Proxy` | `Type` | `typeof(TProxy)` | Read-only proxy type |
  | `ConfigureAwait` | `bool` | `false` | Controls `await Client.SendAsync(...).ConfigureAwait(...)` in generated code |

#### `[TransportDefaults]`
- **Defined in**: `RestFetch.Common` (`RestFetch.TransportDefaultsAttribute`, public so standalone transport packages can reference it)
- **Valid targets**: `Class` (`AllowMultiple = false`, `Inherited = true`), applied to custom `IHttpClientProxy<TSelf, TResponse>` implementation classes.
- **Purpose**: Declares a default handler suite for a custom non-`HttpResponseMessage` transport proxy so all API groups using `[HttpClientProxy<TProxy>]` automatically inherit default exception factories, retry predicates, request body serializers, and response deserializers without repeating attributes on every method (and avoiding `RF0026`). Explicit method-level and class-level attributes always take precedence over `[TransportDefaults]`.
- **Members**:
  | Member | Type | Default | Description |
  |---|---|---|---|
  | `ExceptionFactory` | `Type?` | `null` | Default exception factory (must implement `IExceptionFactory<TResponse>`) |
  | `RetryPredicate` | `Type?` | `null` | Default retry predicate (must implement `IRetryPredicate<TResponse>`) |
  | `BodySerializer` | `Type?` | `null` | Default request body serializer (must implement `IRequestBodySerializer<TRequestBodyContent>`) |
  | `ResponseDeserializer` | `Type?` | `null` | Default response deserializer: may point either to a full suite exposing nested `Stream`/`PlainText`/`ByteArray`/`JsonNode`/`JsonDocument`/`Json`/`ApiResponse`/`AsyncEnumerable` types (mirroring `RestFetch.ResponseBodyDeserializer`), or to a single `IResponseBodyDeserializer<TResponse>` |
  | `AsyncEnumerableDeserializer` | `Type?` | `null` | Default streaming deserializer (`IResponseAsyncEnumerableDeserializer<TResponse>`) when `ResponseDeserializer` does not provide a nested `AsyncEnumerable` suite |

### 1.3 Parameter Mapping Attributes

> **Parameter rules**: Every parameter on a request method must be annotated with one of the attributes below; the sole exempt parameter is `CancellationToken` (at most one per method, otherwise `RF0007`). `ref`/`in`/`out` modifiers are not supported (`RF0008`). A single parameter may combine multiple non-mutually-exclusive role attributes (e.g., `[Param][Metadata("uid")] int id`).

#### `[Param]` / `[Param<TSerializer>]`
- **Valid targets**: `Parameter` (`AllowMultiple = false`)
- **Default serializer**: `RestFetch.ParamSerializer`
- **Constructors**:
  - `ParamAttribute()` — matches the path placeholder `{paramName}` or nested property `{paramName.Prop}` using the C# parameter name
  - `ParamAttribute(string alias)` — specifies a placeholder alias
- **Members**:
  | Member | Type | Default | Description |
  |---|---|---|---|
  | `Serializer` | `Type` | `typeof(TSerializer)` | Custom path serializer (must implement `IParamSerializer<T, TReturn>` or `IParamEncodeSerializer<T, TReturn>`) |
  | `Alias` | `string?` | `null` | Path placeholder alias |
  | `UrlEncode` | `bool` | `true` | Whether to URL-encode the substituted value |

#### `[Query]` / `[Query<TSerializer>]`
- **Valid targets**: `Parameter` (`AllowMultiple = false`)
- **Default serializer**: `RestFetch.WebUtilities.QueryString`
- **Constructors**:
  - `QueryAttribute()` — uses the C# parameter name as the query key
  - `QueryAttribute(string alias)` — specifies the query key alias (empty string is disallowed and triggers `RF0013`)
- **Members**:
  | Member | Type | Default | Description |
  |---|---|---|---|
  | `Serializer` | `Type` | `typeof(TSerializer)` | Custom query serializer (prefers the zero-allocation `IQueryStringAppender<T>` fast path, falling back to `IAliasQueryStringSerializer<T>` / `IQueryStringSerializer<T>`) |
  | `Alias` | `string?` | `null` | Query key name |
  | `ValueOnly` | `bool` | `false` | When `true`, omits the `key=` prefix and serializes only the value fragment |

#### `[Header]`
- **Valid targets**: `Class | Interface | Method | Parameter` (`AllowMultiple = true`)
- **Constructors**:
  - `HeaderAttribute()` — parameter-level only; annotates a dynamic header collection parameter implementing `IEnumerable<KeyValuePair<string, string>>`
  - `HeaderAttribute(string key)` — parameter-level only; annotates a `string` or `MediaTypeHeaderValue` parameter
  - `HeaderAttribute(string key, string? value)` — class/interface/method-level only; declares a static request header. **Passing `value: null` explicitly suppresses a static header with the same name inherited from a base interface or type level**
- **Override precedence**: Dynamic parameter Header > method-level static Header > type-level static Header > base-interface static Header.

#### `[Metadata]`
- **Valid targets**: `Method | Parameter` (`AllowMultiple = true`)
- **Constructors**:
  - `MetadataAttribute()` — parameter-level only; annotates an `IEnumerable<KeyValuePair<string, object?>>` collection parameter
  - `MetadataAttribute(string key)` — parameter-level only; writes the parameter value into `ApiContext.Metadata[key]` (a `null` value still writes `key: null`)
  - `MetadataAttribute(string key, object? value)` — method-level only; writes static metadata
- **Semantics**: Uses `StringComparer.OrdinalIgnoreCase` for keys; never sent as HTTP headers; forwarded to `HttpRequestMessage.Options` by the default `HttpClientProxy`.

#### `[Body]` / `[Body<TSerializer>]`
- **Valid targets**: `Parameter` (at most one per method, otherwise `RF0009`)
- **Default serializer**: When no generic argument is specified, the source generator routes automatically by parameter type to a built-in converter (see [Section 4.2](#42-request-body-serializer-irequestbodyserializer--requestbodyserializer)), falling back to `RequestBodySerializer.Json` for general objects.
- **Constructors**:
  - `BodyAttribute()`
  - `BodyAttribute(Type context)` — directly sets `JsonContext`
- **Members**:
  | Member | Type | Default | Description |
  |---|---|---|---|
  | `Serializer` | `Type` | `typeof(TSerializer)` | Request body converter type |
  | `JsonContext` | `Type?` | `null` | `System.Text.Json.Serialization.JsonSerializerContext`-derived type (recommended for AOT; used purely as an `IJsonTypeInfoResolver` metadata source—serialization options are controlled uniformly by runtime `SerializerOptions` or RestFetch defaults, and `[JsonSourceGenerationOptions]` does not take effect) |
  | `ConfigureAwait` | `bool` | `false` | Controls `await TSerializer.Serialize(...).ConfigureAwait(...)` |
  | `TakeOwnershipOfSerializeResult` | `bool` | `false` | Whether to register an `IDisposable` returned by the converter into the attempt-scoped `ResourceManager` for automatic disposal (newly created `HttpContent` from built-in converters is taken over automatically; `RequestBodySerializer.Raw` passes through an external `HttpContent` and does not dispose it unless this flag is enabled explicitly) |
  | `TakeOwnershipOfArgument` | `bool` | `false` | Whether to register the original request body argument itself into the request-scoped `ResourceManager` upon method entry (**automatically enforced as `true` for `JsonBody<T>` parameters**) |

### 1.4 Response and Status Code Attributes

#### `[Response]` / `[Response<TDeserializer>]`
- **Valid targets**: `Method` (`AllowMultiple = false`)
- **Constructors**:
  - `ResponseAttribute()`
  - `ResponseAttribute(Type context)` — directly sets `JsonContext`
- **Members**:
  | Member | Type | Default | Description |
  |---|---|---|---|
  | `Deserializer` | `Type` | `typeof(TDeserializer)` | Response deserializer type; routed automatically by return type when no generic argument is specified (see [Section 4.3](#43-response-deserializer-iresponsebodydeserializer--responsebodydeserializer)) |
  | `JsonContext` | `Type?` | `null` | `JsonSerializerContext`-derived type (recommended for AOT; used purely as an `IJsonTypeInfoResolver` metadata source—deserialization options are controlled uniformly by runtime `DeserializerOptions` or RestFetch defaults, and `[JsonSourceGenerationOptions]` does not take effect) |
  | `ConfigureAwait` | `bool` | `false` | Controls `ConfigureAwait` on deserialization `await`s |
  | `SkipNullableCheck` | `bool` | `false` | When `true`, disables the runtime check that throws `ReturnTypeException` when a non-nullable return type receives `null` |

#### `[AllowAnyStatusCode]`
- **Valid targets**: `Class | Interface | Method` (`AllowMultiple = false`)
- **Purpose**: Skips the `IExceptionFactory` status-code check so non-2xx responses also proceed directly to deserialization and `OnSuccess`.

### 1.5 Lifecycle Hook and ID Generation Attributes

All attributes below apply to `Class | Interface | Method` (`AllowMultiple = false`), with method-level overriding type-level, and all include `public bool ConfigureAwait = false` (except `IdGenerator`):

| Attribute | Generic Constraint / Contract | Description |
|---|---|---|
| `[BeforeSend<THook>]` | `IBeforeSendHook<TBody>`, `IBeforeSendHook`, or `IBeforeSendHookAny` | Invoked before each send attempt (may mutate `Url`/`Headers`/`Metadata`) |
| `[AfterResponse<THook>]` | `IAfterResponseHook<TResponse>` or `IAfterResponseHook` | Invoked after receiving a response on each attempt (inside the Polly pipeline) |
| `[ExceptionFactory<TFactory>]` | `IExceptionFactory<TResponse>` or `IExceptionFactory` | Maps a response to an exception; defaults to `DefaultExceptionFactory`; returning `null` allows the response through |
| `[OnSuccess<THook>]` | `IOnSuccess` | Invoked after the request and deserialization succeed (`body` is `null` for streaming/raw responses) |
| `[OnError<THook>]` | `IOnError` | Invoked when any stage of the request throws (secondary exceptions inside the hook are swallowed to preserve the original exception) |
| `[OnSseEventError<THook>]` | `IOnSseEventError` | Invoked when parsing a single SSE event fails; defaults to `DefaultOnSseEventError` (skip) |
| `[IdGenerator<TGenerator>]` | `IRequestIdGenerator` | Generates `ApiContext.Id` for each request; defaults to `RequestIdGenerator` (atomically incrementing `long`) |

### 1.6 Retry and Timeout Attributes

#### `[Retry]`
- **Valid targets**: `Class | Interface | Method` (`AllowMultiple = false`)
- **Constructors**: `RetryAttribute()`, `RetryAttribute(int maxRetryAttempts)`
- **Members**:
  | Member | Type | Attribute Default | Effective Default | Description |
  |---|---|---|---|---|
  | `MaxRetryAttempts` | `int` | `-1` (unset) | `3` | Maximum retry attempts (excluding the initial attempt) |
  | `Delay` | `double` | `-1` (unset) | `2.0` (seconds) | Base backoff delay in seconds |
  | `MaxDelay` | `double` | `-1` (unset) | Unbounded | Upper bound on backoff delay in seconds; if server `Retry-After` exceeds this value, retries are aborted immediately |
  | `UseJitter` | `bool` | `false` | `false` | Whether to enable ±25% random jitter |
  | `BackoffType` | `Polly.DelayBackoffType` | `Constant` | `Constant` | Backoff curve: `Constant` / `Linear` / `Exponential` |
  | `Ignore` | `bool` | `false` | `false` | When `true`, disables retry configuration inherited from the type level |
  | `AllowUnsafeHttpMethod` | `bool` | `false` | `false` | Whether to permit retrying `POST` / `PATCH` / `CONNECT` |
  | `AllowUnsafeRequestBody` | `bool` | `false` | `false` | Whether to permit retrying `HttpContent` / `HttpRequestMessage` (`Stream` is never permitted) |
  | `Predicate` | `Type?` | `null` | `DefaultRetryPredicate` | Custom retry predicate (must implement `IRetryPredicate<TResponse>`, validated by `RF0020`) |
  | `OnRetry` | `Type?` | `null` | `NoOpRetryHandler<TResponse>` | Retry callback (must implement `IOnRetry<TResponse>`, validated by `RF0021`) |

#### `[Timeout]`
- **Valid targets**: `Class | Interface | Method` (`AllowMultiple = false`)
- **Constructors**: `TimeoutAttribute()`, `TimeoutAttribute(double totalTimeout)`
- **Members**:
  | Member | Type | Default | Description |
  |---|---|---|---|
  | `AttemptTimeout` | `double` | `-1` (unset) | Per-attempt timeout in seconds; wrapped as `RestFetchTimeoutException(IsAttemptTimeout = true)` and retryable by the default retry predicate |
  | `TotalTimeout` | `double` | `-1` (unset) | Total request budget timeout in seconds; covers through deserialization for regular requests, and through connection + response headers for streaming/raw responses; wrapped as `RestFetchTimeoutException(IsAttemptTimeout = false)` |
  | `Ignore` | `bool` | `false` | When `true`, disables timeout configuration inherited from the type level |

---

## 2. Client Entry Points and Core Interfaces

### 2.1 `RestFetchService`

Located in the `RestFetch` namespace, used to instantiate generated API groups via static generics:

```csharp
// Default HttpResponseMessage response type
RestFetchService.For<TApi>()
RestFetchService.For<TApi>(string baseAddress)
RestFetchService.For<TApi>(IHttpClientProxyService<HttpResponseMessage> client) // sharedClient = true
RestFetchService.For<TApi>(bool sharedClient, IHttpClientProxyService<HttpResponseMessage> client)

// Custom TResponse response type
RestFetchService<TResponse>.For<TApi>(...)
RestFetchService<THttpClient, TResponse>.For<TApi>(...)
```

- `sharedClient: true` (default when passing an external `client`): `Dispose()` on the API group **does not** dispose `client`.
- `sharedClient: false` (parameterless or passing only `baseAddress`): the API group owns the internally created `client` and disposes it when the API group itself is disposed.

### 2.2 `IRestFetchApi` and `IRestFetchApiService`

Every generated API group (`partial class` or the nested `Impl` of a `partial interface`) implements `IRestFetchApi<TSelf, TResponse>` (default specialization `IRestFetchApi<TSelf>`) and `IDisposable`, and generates the static field `public static readonly ResiliencePropertyKey<ApiContext> ApiContextKey` for reading context inside Polly callbacks.

**Runtime configuration methods** (**all must be called before `.Build()`**, otherwise `InvalidOperationException` is thrown; issuing requests before calling `.Build()` likewise throws `InvalidOperationException`):

| Method | Description |
|---|---|
| `AddRetry(RetryOptions<TResponse>? options)` | Sets or overrides API-group-level retry configuration |
| `AddRetry(RetryStrategyOptions<TResponse>? options)` | Supplies native Polly v8 `RetryStrategyOptions<TResponse>` |
| `AddRetryFor(string methodName, RetryOptions<TResponse>? options)` | Sets retry configuration for a single method by name (throws `ArgumentException` if the method does not exist; broadcasts to all same-name overloads and triggers `RF0027` warning if overloads exist) |
| `AddRetryFor(string methodName, RetryStrategyOptions<TResponse>? options)` | Supplies a native Polly retry strategy for a single method |
| `AddTimeout(TimeoutOptions? options)` | Sets or overrides API-group-level timeout configuration |
| `AddTimeout(TimeoutStrategyOptions? options)` | Supplies native Polly v8 `TimeoutStrategyOptions` |
| `AddTimeoutFor(string methodName, TimeoutOptions? options)` | Sets timeout configuration for a single method by name |
| `AddTimeoutFor(string methodName, TimeoutStrategyOptions? options)` | Supplies a native Polly timeout strategy for a single method |
| `AddResiliencePipeline(ResiliencePipeline<TResponse> pipeline)` | Injects a complete hand-written Polly pipeline (**mutually exclusive with `Retry`/`Timeout` configuration**; conflicts throw `InvalidOperationException` at `Build()`) |
| `AddResiliencePipelineFor(string methodName, ResiliencePipeline<TResponse> pipeline)` | Injects a complete hand-written Polly pipeline for a single method |
| `Build()` | Freezes configuration and precompiles the per-method resilience pipeline array, returning `this`; safe for concurrent multi-threaded invocation afterward |

**Configuration precedence** (highest to lowest):
1. Runtime method-level `Add*For(methodName, ...)`
2. Compile-time method-level `[Retry]` / `[Timeout]`
3. Runtime type-level `Add*(...)`
4. Compile-time type-level `[Retry]` / `[Timeout]`

### 2.3 `IHttpClientProxy` and `HttpClientProxy`

```csharp
public interface IHttpClientProxyService<TResponse>: IDisposable where TResponse: IDisposable {
	string? BaseAddress { get; set; }
	object? Options { get; init; }
	Task<TResponse> SendAsync<TRequestBodyContent>(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token);
}

public interface IHttpClientProxy<TSelf, TResponse>: IHttpClientProxyService<TResponse>
	where TResponse: IDisposable
	where TSelf: IHttpClientProxyService<TResponse> {
	static abstract TSelf Create(string? baseAddress);
}
```

Constructors of the default `HttpClientProxy`:
- `HttpClientProxy()` — creates a built-in tuned `SocketsHttpHandler` (`AllowAutoRedirect = true`, `AutomaticDecompression = All`, `PooledConnectionLifetime = 2min`, `MaxConnectionsPerServer = 100`, `UseCookies = false`, TLS 1.2/1.3)
- `HttpClientProxy(HttpMessageHandler handler)` — takes ownership of the provided `handler` (`SharedHandler = false`)
- `HttpClientProxy(HttpClientProxyOptions options)` — full customization via union options

### 2.4 `HttpClientProxyOptions`

A C# 15 `readonly union` supporting two variants:

- **`HttpClientProxyCommonOptions`** (shared base class):
  | Field | Type | Default | Description |
  |---|---|---|---|
  | `SerializerOptions` | `JsonSerializerOptions?` | `null` | Global JSON request body serialization options (automatically combined with method-level `JsonContext` and cached in `JsonOptionsCache`) |
  | `DeserializerOptions` | `JsonSerializerOptions?` | `null` | Global JSON response body deserialization options |
  | `CompletionOption` | `HttpCompletionOption` | `ResponseHeadersRead` | Completion mode passed to `HttpClient.SendAsync` |
- **`HttpClientProxyMessageHandlerOptions(HttpMessageHandler handler)`**:
  - `Handler`: underlying message handler
  - `SharedHandler` (default `false`): when `true`, `HttpClientProxy.Dispose()` does not dispose `Handler`
- **`HttpClientProxyFactoryOptions(Func<HttpClient> factory)`**:
  - `Factory`: per-request `HttpClient` factory delegate (for `IHttpClientFactory`; **not** prematurely disposed by `ResourceManager`)

---

## 3. Request Context, Return Values, and Resource Management

### 3.1 `ApiContext` and `ApiResponse<T>`

#### `ApiContext` (`sealed class`)
| Member | Type | Description |
|---|---|---|
| `Id` | `RequestId` | Unique ID for the current request (preserved across retries) |
| `Client` | `object` | Current `IHttpClientProxyService<TResponse>` instance |
| `Options` | `object?` | Snapshot of `Client.Options` |
| `MethodName` | `string` | C# request method name |
| `ClassName` | `string` | Full type name of the API group |
| `HttpMethod` | `HttpMethod` | HTTP verb |
| `Metadata` | `Dictionary<string, object?>?` | Request metadata dictionary (case-insensitive; `null` when no metadata is present) |
| `ReturnsAsyncEnumerable` | `bool` | Whether the method is a streaming/Observable method |
| `Url` | `string` | Full request URL (readable/writable in `BeforeSend`; automatically restored to baseline before each retry) |
| `Headers` | `HeaderCollection?` | Request header collection (`null` when empty; lazily created via `EnsureHeaders()`) |
| `ReturnTypeInfo` | `ReturnTypeInfo` | Compile-time cached return type metadata |
| `EnsureHeaders()` | `HeaderCollection` | Ensures `Headers` is non-null and returns it |

#### `ApiResponse<T>` (`sealed record`)
```csharp
public sealed record ApiResponse<T>(
	HttpStatusCode StatusCode,
	string? ReasonPhrase,
	string Url,
	T? Content,
	IEnumerable<KeyValuePair<string, IEnumerable<string>>>? Headers
);
```

### 3.2 `RequestId` and `IRequestIdGenerator`

- `RequestId` (`readonly struct`): supports both boxing-free `long` (`IsNumeric == true`) and `string` IDs, with implicit conversions and value equality.
- `IRequestIdGenerator`: `static abstract RequestId NextId();`
- `RequestIdGenerator`: built-in thread-safe numeric ID generator backed by `Interlocked.Increment`.

### 3.3 `ReturnTypeInfo`

Describes the return shape of a method (cached as `static readonly` on the API group for non-generic methods, zero per-request allocation):
- `ReturnType` (`Type`): unwrapped payload type
- `IsNullable` (`bool`), `SkipNullableCheck` (`bool`), `IsGenericParameter` (`bool`)
- `ReturnTypeKind`: `Other`, `Void`, `Text`, `Stream`, `RawResponse`, `JsonNode`, `JsonDocument`, `ApiResponse`, `SseEvent`, `SseItem`, `SseData`, `ByteArray`
- `WrapperKind`: `Task`, `TaskT`, `ValueTask`, `ValueTaskT`, `AsyncEnumerable`, `Observable`

### 3.4 `HeaderCollection` and `HeaderEntry`

- `HeaderEntry(string key, string value, bool isOverride = true)`: immutable value-type request header entry.
- `HeaderCollection`: supports copy-on-write sharing of static read-only arrays plus 2 inline dynamic slots (zero `List` allocation for typical requests):
  - `Add(string key, string value)` / `Add(HeaderEntry entry)`: appends a header (`IsOverride = false`)
  - `Set(string key, string value)`: case-insensitively replaces all headers with the same name and marks `IsOverride = true`
  - `Remove(string key)`: case-insensitively removes headers with the same name
  - `CaptureSnapshot()` / `RestoreSnapshot(in HeaderSnapshot)`: lossless baseline restoration before each attempt in the retry pipeline

### 3.5 `ResourceManager`

Synchronous, lock-free, deterministic LIFO resource manager with 4 inline slots (zero overflow `List` allocation for small requests):
- `TakeOwnership<T>(T resource)`: takes ownership of a resource and returns it (immediately disposes the passed resource if the manager is already disposed)
- `Absolve(IDisposable resource)` / `Release(IDisposable resource)`: transfers ownership out (e.g., returning a `Stream` or raw `HttpResponseMessage` to the caller)
- `Promote<T>(T resource)`: promotes an attempt-scoped resource to the parent (request-scoped) `ResourceManager`
- `Reset(bool swallowExceptions = false)`: disposes currently managed resources in reverse order and clears the manager for reuse on the next retry attempt
- `Dispose()` / `DisposeOnError()`: disposes all resources in reverse order; `DisposeOnError()` swallows disposal exceptions so they do not mask business exceptions

### 3.6 Request Body and Streaming Helper Types

- **`JsonBody<T>`**: implements `IDisposable`; provides `JsonBody(T value)` and pre-encoded UTF-8 byte constructor `JsonBody(ReadOnlySpan<byte> utf8Json)`; supports implicit conversion from `T`; on the first `Create(...)`, reuses a `[ThreadStatic]` `Utf8JsonWriter` to write JSON into an `ArrayPool<byte>` buffer, reuses the exact same byte slice on subsequent retries, and returns the buffer to the pool in `Dispose()`.
- **`RestFetchFileInfo`**: `readonly struct` encapsulating form field name `Name`, upload filename `FileName`, `FileInfo File`, and optional media type `string? ContentType`; provides constructors `(string name, string fileName, FileInfo file, string? contentType = null)` and `(FileInfo fileInfo, string? contentType = null)`, plus bidirectional implicit conversions with `FileInfo`.
- **`IStreamFactory`**: `string ContentType { get; }` + `ValueTask<Stream> CreateAsync(CancellationToken cancellationToken = default)`, used to asynchronously open a fresh stream on each retry attempt.
- **`ResponseStream(Stream inner, IDisposable response)`**: `Stream` wrapper whose `Dispose`/`DisposeAsync` disposes the inner stream first and then the underlying response object.
- **`SingleUseAsyncEnumerable<T>`**: guards streaming methods so they can only be iterated once, automatically linking the method-level and `WithCancellation(...)` `CancellationToken`s.
- **`AsyncEnumerableObservable<T>`**: adapts a cold stream into `IObservable<T>`, where calling `Dispose()` on the subscription handle cancels the request.

---

## 4. Serializers and Deserializers

### 4.1 Path Parameter Serializer (`IParamSerializer` / `ParamSerializer`)

- `IParamSerializer<in TValue, out TReturn>`: `static abstract TReturn Serialize(string aliasKey, TValue value);`
- `IParamEncodeSerializer<in TValue, out TReturn>`: `static abstract TReturn Encode(string aliasKey, TValue value);` (preferred when `[Param(UrlEncode = true)]`)
- `ParamSerializer`: built-in support for `string`, all primitive numeric types, `bool` (`"true"`/`"false"`), and `Guid`; for built-in scalars the source generator also formats directly onto the stack via `ISpanFormattable` to eliminate temporary string allocations.

### 4.2 Request Body Serializer (`IRequestBodySerializer` / `RequestBodySerializer`)

Custom converter interfaces:
- `IRequestBodySerializer<TRequestBodyContent>` (open generic `Serialize<TRequestBody>(...)`)
- `IRequestBodySerializer<in TRequestBody, TRequestBodyContent>` (concrete type `Serialize(TRequestBody? ...)`)
- `IRequestBodySerializer` (shorthand for `TRequestBodyContent = HttpContent`)

All 12 built-in converters on `RequestBodySerializer` and default `[Body]` auto-routing rules:

| Built-in Converter | Supported Parameter Types | Output `Content-Type` | Default `[Body]` Auto-Routing |
|---|---|---|---|
| `RequestBodySerializer.Json` | Any `T` | `application/json; charset=utf-8` (streaming `JsonContent`) | Default fallback |
| `RequestBodySerializer.JsonBuffered` | Any `T` | `application/json; charset=utf-8` (`ByteArrayContent`) | Must be specified explicitly |
| `RequestBodySerializer.JsonBody` | `JsonBody<T>` | `application/json; charset=utf-8` (`ReadOnlyMemoryContent` + `Content-Length`) | Auto-routed |
| `RequestBodySerializer.Form` | `IEnumerable<KeyValuePair<string, string?>>` | `application/x-www-form-urlencoded` | Must be specified explicitly |
| `RequestBodySerializer.SystemString` | `string` | `text/plain; charset=utf-8` | Auto-routed |
| `RequestBodySerializer.ByteArray` | `byte[]` | None by default (can pair with `[Header]`) | Auto-routed |
| `RequestBodySerializer.ByteMemory` | `ReadOnlyMemory<byte>` | None by default | Auto-routed |
| `RequestBodySerializer.Stream` | `Stream` | None by default | Auto-routed |
| `RequestBodySerializer.OctetStream` | `Stream` | `application/octet-stream` | Must be specified explicitly |
| `RequestBodySerializer.StreamFactory` | `IStreamFactory` | `factory.ContentType` | Auto-routed |
| `RequestBodySerializer.MultipartFormData` | `FileInfo`, `RestFetchFileInfo`, and their `IEnumerable<>` forms | `multipart/form-data` | Auto-routed |
| `RequestBodySerializer.Raw` | `HttpContent` | Preserves original `HttpContent` | Auto-routed |

### 4.3 Response Deserializer (`IResponseBodyDeserializer` / `ResponseBodyDeserializer`)

Custom deserializer interfaces:
- Non-streaming: `IResponseBodyDeserializer<TResponse>`, `IResponseBodyDeserializer<TResponse, TReturn>`, `IResponseBodyDeserializer`
- Streaming: `IResponseAsyncEnumerableDeserializer<TResponse>`, `IResponseAsyncEnumerableDeserializer<TResponse, TReturn>`, `IResponseAsyncEnumerableDeserializer` (yields `IAsyncEnumerable<SseEventResult<TReturn?>>`)

Built-in routing rules on `ResponseBodyDeserializer`:
- `string` -> `ResponseBodyDeserializer.PlainText`
- `byte[]` -> `ResponseBodyDeserializer.ByteArray` (accepts any `Content-Type`, returns an empty `byte[]` on `204`/`304`/`ContentLength == 0`; underlying response is disposed automatically before returning)
- `Stream` -> `ResponseBodyDeserializer.Stream` (wrapped in `ResponseStream`)
- `JsonNode` -> `ResponseBodyDeserializer.JsonNode`
- `JsonDocument` -> `ResponseBodyDeserializer.JsonDocument`
- `ApiResponse<T>` -> `ResponseBodyDeserializer.ApiResponse.ParseString` / `ParseByteArray` / `ParseJsonNode` / `ParseJsonDocument` / `ParseJson<T>`
- Other `T` -> `ResponseBodyDeserializer.Json` (validates `application/json` or `*+json`, direct UTF-8 read fast path)
- `IAsyncEnumerable<SseEvent>` / `SseEvent<T>` / `SseItem<T>` / `T` -> `ResponseBodyDeserializer.AsyncEnumerable.ParseSse*` or `ParseJsonOrSse<T>`

### 4.4 Helper JSON Converters

All 12 built-in empty-string-tolerant converters (deserializing JSON empty string `""` or `null` to `null` for nullable primitives while still rejecting quoted numbers such as `"42"`, and serializing the raw value or `null` normally), registered by default in `ResponseBodyDeserializer.DefaultAotOptions`:

- `EmptyStringToSByteConverter` (`JsonConverter<sbyte?>`)
- `EmptyStringToByteConverter` (`JsonConverter<byte?>`)
- `EmptyStringToShortConverter` (`JsonConverter<short?>`)
- `EmptyStringToUInt16Converter` (`JsonConverter<ushort?>`)
- `EmptyStringToIntConverter` (`JsonConverter<int?>`)
- `EmptyStringToUInt32Converter` (`JsonConverter<uint?>`)
- `EmptyStringToLongConverter` (`JsonConverter<long?>`)
- `EmptyStringToUInt64Converter` (`JsonConverter<ulong?>`)
- `EmptyStringToDecimalConverter` (`JsonConverter<decimal?>`)
- `EmptyStringToFloatConverter` (`JsonConverter<float?>`)
- `EmptyStringToDoubleConverter` (`JsonConverter<double?>`)
- `EmptyStringToBoolConverter` (`JsonConverter<bool?>`)

---

## 5. Lifecycle Hooks and Resilience Contracts

### 5.1 Hook Interfaces and Default Implementations

| Interface | Static Method Signature | Default Implementation |
|---|---|---|
| `IBeforeSendHook<TBody>` / `IBeforeSendHook` | `Task BeforeSend(TBody? body, ApiContext context, ResourceManager resourceManager, CancellationToken token)` | None |
| `IBeforeSendHookAny` | `Task BeforeSend<TBody>(TBody? body, ApiContext context, ResourceManager resourceManager, CancellationToken token)` | None |
| `IAfterResponseHook<TResponse>` / `IAfterResponseHook` | `Task AfterResponse(TResponse resp, ApiContext context, ResourceManager resourceManager, CancellationToken token)` | None |
| `IExceptionFactory<TResponse>` / `IExceptionFactory` | `ValueTask<Exception?> CreateException(TResponse resp, ApiContext context, CancellationToken token)` | `DefaultExceptionFactory` (reads error body on non-2xx and produces `RestFetchApiException`) |
| `IOnSuccess` | `Task OnSuccess<TResponseBody>(TResponseBody? body, ApiContext context, CancellationToken token)` | None |
| `IOnError` | `Task OnError(Exception? e, ApiContext context, CancellationToken token)` | None |
| `IOnSseEventError` | `Task<bool> OnSseEventError(Exception exp, ApiContext context, CancellationToken cancellationToken)` | `DefaultOnSseEventError` (returns `true` to skip the malformed event) |

### 5.2 Retry and Timeout Configuration Models

#### `RetryOptions<TResponse>` (`sealed record`)
| Parameter | Type | Default | Description |
|---|---|---|---|
| `MaxRetryAttempts` | `int?` | `null` (effective `3`) | Maximum number of retries |
| `Delay` | `double?` | `null` (effective `2.0`) | Base delay in seconds |
| `MaxDelay` | `double?` | `null` | Maximum delay cap in seconds, bounding both backoff and `Retry-After` |
| `UseJitter` | `bool?` | `null` (effective `false`) | Whether to enable ±25% random jitter |
| `BackoffType` | `DelayBackoffType` | `Constant` | Backoff strategy |
| `Ignore` | `bool` | `false` | Disables retries |
| `AllowUnsafeHttpMethod` | `bool` | `false` | Permits retrying `POST`/`PATCH`/`CONNECT` |
| `AllowUnsafeRequestBody` | `bool` | `false` | Permits retrying `HttpContent`/`HttpRequestMessage` |
| `CreateShouldHandle` | `Func<...>?>` | `null` | Runtime override for `IRetryPredicate.CreateShouldHandle` |
| `OnRetry` | `Func<OnRetryArguments<TResponse>, ValueTask>?` | `null` | Runtime override for retry callback |
| `ValidateRequestBody` | `Action<object?, RetryOptions<TResponse>?, ApiContext>?` | `null` | Runtime override for request body safety validation |
| `ValidateHttpMethod` | `Action<HttpMethod, RetryOptions<TResponse>?, ApiContext>?` | `null` | Runtime override for HTTP method safety validation |
| `RetryAfterExtractor` | `Func<TResponse, TimeSpan?>?` | `null` (default for `HttpResponseMessage` extracts `Headers.RetryAfter`) | Custom `Retry-After` extractor |

#### `TimeoutOptions` (`sealed record`)
- `AttemptTimeout` (`double? = null`): per-attempt timeout in seconds
- `TotalTimeout` (`double? = null`): total request budget timeout in seconds
- `Ignore` (`bool = false`): disables timeouts

#### `DefaultRetryPredicate`
- **Default retryable status codes**: `408`, `429`, `500`, `502`, `503`, `504`.
- **Default retryable exceptions**: `HttpRequestException`, `HttpIOException`, `SocketException`, `TimeoutRejectedException`, `RestFetchTimeoutException { IsAttemptTimeout: true }`, and cancellation exceptions whose inner exception is `TimeoutException`.
- **Exception isolation**: if an exception occurs during `BeforeSend` / `AfterResponse` / request body serialization (`AttemptExecutionState.InTransport == false`), the default predicate **does not trigger a retry**.

### 5.3 Request Execution Timeline

```text
Entry guard (_disposed / _config)
  └─> Register request-owned arguments (e.g. JsonBody<T>) in ResourceManager
  └─> Initialize TotalTimeout linked CTS
  └─> Generate RequestId, construct ApiContext / URL / Headers / Metadata
  └─> If Retry enabled: pre-validate HttpMethod and RequestBody safety
  └─> [Single attempt or Polly resilience attempt loop]
        ├─ Before retry: Reset attempt-scoped ResourceManager, restore Url and HeaderSnapshot
        ├─ Start AttemptTimeout linked CTS
        ├─ Request body serialization (IRequestBodySerializer)
        ├─ BeforeSend Hook
        ├─ Client.SendAsync(...)  <-- InTransport = true
        ├─ AfterResponse Hook
        └─ Polly retry evaluation (including Retry-After <= MaxDelay and remaining TotalTimeout budget check)
  └─> (Streaming / raw responses dispose TotalTimeout CTS here)
  └─> ExceptionFactory status-code check (skipped for RawResponse / [AllowAnyStatusCode])
  └─> ResponseBodyDeserializer deserialization (regular responses enforce non-null check here)
  └─> OnSuccess Hook
  └─> (If any stage fails: TotalTimeout attribution wrap -> OnError Hook -> rethrow original exception)
  └─> finally: dispose CTS and ResourceManager (Stream/RawResponse already Absolve'd to caller)
```

---

## 6. Exception Hierarchy

All library-specific exceptions inherit from the abstract base class `RestFetchException`:

| Exception Type | Key Members | Trigger Scenario |
|---|---|---|
| `RestFetchApiException` | `MethodName`, `RequestId`, `HttpVersion`, `ReasonPhrase`, `StatusCode`, `ResponseBody` | `DefaultExceptionFactory` receives a non-2xx HTTP status code |
| `RestFetchTimeoutException` | `MethodName`, `RequestId`, `Timeout`, `IsAttemptTimeout` | `AttemptTimeout` (`true`) or `TotalTimeout` (`false`) expires |
| `ReturnTypeException` | `MethodName`, `ClassName` | A non-nullable return type receives `null` (e.g., `204 No Content`) without `SkipNullableCheck = true` |
| `RestFetchHeaderException` | `Key`, `Value` | `HttpClientProxy` writes an invalid header, or writes a content header such as `Content-Type` when no request body is present |
| `RestFetchRetryException` | `Message` | Retry safety validation rejects a non-idempotent verb or non-replayable request body |
| `RestFetchContentException` | `Message` | `HttpClientProxy` receives a request body content that is not an `HttpContent` |

---

## 7. Dependency Injection Extensions (`RestFetch.Extensions`)

Provided via a C# extension block `extension(IServiceCollection services)`. All **`Add*` methods follow standard .NET Last-Write-Wins (override semantics)**: each call allocates an isolated internal `proxyKey` and named `HttpClient`, ensuring that repeated registrations or test host overrides (e.g., `ConfigureTestServices`) atomically replace the proxy, API, and `IHttpClientBuilder` configuration without the split-brain configuration caused by combining `TryAdd*` with `AddHttpClient`. Only `TryAddDefaultHttpClientProxyService` uses explicit idempotent registration:

```csharp
// Default HttpClientProxy API registration (override semantics)
IHttpClientBuilder AddRestFetchApi<TApiImpl>(
	string? baseAddress = null,
	string? httpClientName = null,
	Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
	HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
	where TApiImpl: class, IRestFetchApi<TApiImpl, HttpResponseMessage>;

IHttpClientBuilder AddRestFetchApi<TApi, TApiImpl>(
	string? baseAddress = null,
	string? httpClientName = null,
	Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
	HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HttpResponseMessage>;

// Modern Keyed API registration (override semantics, isolated by object serviceKey)
IHttpClientBuilder AddKeyedRestFetchApi<TApiImpl>(
	object serviceKey,
	string? baseAddress = null,
	string? httpClientName = null,
	Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
	HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
	where TApiImpl: class, IRestFetchApi<TApiImpl, HttpResponseMessage>;

IHttpClientBuilder AddKeyedRestFetchApi<TApi, TApiImpl>(
	object serviceKey,
	string? baseAddress = null,
	string? httpClientName = null,
	Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
	HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HttpResponseMessage>;

// Bind to any pre-registered Keyed IHttpClientProxyService<TResponse> (generic, compatible with any custom transport)
IServiceCollection AddRestFetchApiWithProxy<TApiImpl, TResponse>(
	object proxyKey,
	Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
	where TResponse: IDisposable
	where TApiImpl: class, IRestFetchApi<TApiImpl, TResponse>;

IServiceCollection AddRestFetchApiWithProxy<TApi, TApiImpl, TResponse>(
	object proxyKey,
	Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
	where TResponse: IDisposable
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, TResponse>;

IServiceCollection AddKeyedRestFetchApiWithProxy<TApiImpl, TResponse>(
	object serviceKey,
	object proxyKey,
	Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
	where TResponse: IDisposable
	where TApiImpl: class, IRestFetchApi<TApiImpl, TResponse>;

IServiceCollection AddKeyedRestFetchApiWithProxy<TApi, TApiImpl, TResponse>(
	object serviceKey,
	object proxyKey,
	Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
	where TResponse: IDisposable
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, TResponse>;

// Keyed HttpClientProxy service registration and idempotent fallback
IHttpClientBuilder AddKeyedHttpClientProxyService(
	object proxyKey,
	string? baseAddress = null,
	string? httpClientName = null,
	HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null);

IHttpClientBuilder TryAddDefaultHttpClientProxyService(string? httpClientName = null);
```

- `AddRestFetchApi<TApi, TApiImpl>` / `AddKeyedRestFetchApi<TApi, TApiImpl>`: binds both the pure business contract interface `TApi` and concrete class `TApiImpl` to the same singleton instance. **Note**: due to C# `CS8920` (interfaces with `static abstract` members cannot be used directly as generic type arguments), `TApi` must be a pure contract interface that does not inherit `IRestFetchApi<,>`.
- `Add*WithProxy`: reuses any `IHttpClientProxyService<TResponse>` pre-registered as a Keyed Singleton (including custom transport proxies).
- The returned `IHttpClientBuilder` supports chaining standard extensions such as `ConfigureHttpClient` and `AddHttpMessageHandler`.

---

## 8. HTTP Utilities (`RestFetch.WebUtilities`)

Can be installed and used completely standalone without `RestFetch.Core`:

### QueryString and Zero-Allocation Encoding
- **`QueryString`** / **`QueryString<TEncoder>`**: mutable query-string collection supporting `Parse` / `TryParse`, `Add` / `Set` / `Remove`, `ToUriComponent()`, `Value` (with leading `?`), and `Serialize(...)`.
- **`FastQueryString`** / **`FastQueryString<TEncoder>`**: lightweight one-shot query-string builder backed by `Utf16ValueStringBuilder` (`IDisposable`).
- **Zero-allocation serialization contracts**:
  - `IQueryStringWriter`: `AppendEncoded(ReadOnlySpan<char>)`, `AppendRaw(ReadOnlySpan<char>)`, `AppendRaw(char)`
  - `IQueryStringAppender<in T>`: `static abstract void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, T value)`
  - `QueryStringBuilderWriter`: `ref struct` combining `SearchValues<char>` SIMD encoding bypass + `stackalloc char[256]` stack encoding + `ISpanFormattable` `AppendFormatted<T>`
- **URL encoding/decoding**:
  - `IURLEncoder` / `UrlHelper`: Encode uses `UrlEncoder.Default` (fastest in benchmarks); Decode uses SIMD `IndexOf('%')` + `stackalloc byte[256]` lookup-table decoding (outperforms `Uri.UnescapeDataString` across all scenarios with zero extra allocations).

### SSE Streaming Parser
- **`SseEventParser`**: zero-copy SSE parser built on `PipeReader` + SIMD line/colon scanning (supports UTF-8 BOM, `\r\n`/`\r`/`\n`, cross-message `id`/`retry` persistence, zero `List` allocation for single-line `data:`, and zero-copy `ReadOnlySequence<byte>` assembly for multi-line `data:`):
  - `ParseDataAsync<T, TMapper>(Stream/PipeReader, mapper, [bool leaveOpen = true], ct)`
  - `ParseEventsAsync<T, TMapper>(Stream/PipeReader, mapper, [bool leaveOpen = true], ct)`
  - `ParseEventsAsync(Stream, [bool leaveOpen = true], ct)`
  - `ParseSseItemsAsync<T, TMapper>(Stream, mapper, [bool leaveOpen = true], ct)`
- **`SseEvent<T>`** / **`SseEvent`**: `readonly struct` containing `Id`, `Event`, `Retry`, and `Data`.
- **`SseEventResult<T>`**: `readonly struct` wrapping each event's success value (`IsSuccess` / `Value`) or isolated error (`IsError` / `Error`).
- **`ISseDataMapper<out TReturn>`**: built-in `StringSseDataMapper`, `JsonNodeSseDataMapper`, `JsonDocumentSseDataMapper`, `JsonTypeInfoSseDataMapper<T>`, `JsonOptionsSseDataMapper<T>`, and `DelegateSseDataMapper<T>`.

---

## 9. Compile-Time Diagnostics Reference

| Diagnostic ID | Severity | Cause | Suggested Fix |
|---|---|---|---|
| `RF0001` | Error | API group declared on a `struct` | Only `partial class` and `partial interface` are supported |
| `RF0002` | Error | API group or an enclosing nested type is missing the `partial` modifier | Add `partial` to the type and all enclosing containing types |
| `RF0003` | Error | Invalid `[Header]` usage (e.g., missing value on static target, mismatched parameter type) | Verify the constructor matches the attribute target |
| `RF0004` | Error | Invalid `[Metadata]` usage | Verify the constructor matches the attribute target |
| `RF0005` | Error | `null` passed to `[BaseAddress]` | Provide a non-null base address string |
| `RF0006` | Error | Request method parameter has no role attribute | Add `[Param]`/`[Query]`/`[Header]`/`[Metadata]`/`[Body]` (only `CancellationToken` is exempt) |
| `RF0007` | Error | Method declares multiple `CancellationToken` parameters | Keep at most one `CancellationToken` per method |
| `RF0008` | Error | Parameter uses `ref`/`in`/`out` modifier | Pass by value instead |
| `RF0009` | Error | Method declares multiple `[Body]` parameters | Keep at most one `[Body]` parameter per method |
| `RF0010` | Error | Invalid `[Body]` parameter type or option | Check the parameter type and converter constraints |
| `RF0011` | Error | Invalid `[Param]` usage (e.g., nonexistent nested property path) | Verify the alias and accessibility of nested members |
| `RF0012` | Error | No matching `{placeholder}` found in route template for `[Param]` | Align the route placeholder name with the parameter name or alias |
| `RF0013` | Error | `[Query]` alias is `null` or empty string | Provide a non-empty query key name, or use `ValueOnly = true` |
| `RF0014` | Error | Duplicate `[Param]` alias on a method | Ensure every path placeholder alias is unique |
| `RF0015` | Error | `[Query<TSerializer>]` serializer is incompatible with the parameter type or `ValueOnly` | Implement a matching `IQueryStringAppender<T>` / `IAliasQueryStringSerializer<T>` / `IQueryStringSerializer<T>` |
| `RF0016` | Error | `[Body<TSerializer>]` converter does not implement a compatible `IRequestBodySerializer` | Check the converter generic parameters against the request body / transport body types |
| `RF0017` | Error | Unsupported method return type | Use `Task` / `ValueTask` / `Task<T>` / `ValueTask<T>` / `IAsyncEnumerable<T>` / `IObservable<T>` |
| `RF0018` | Error | `[Response<TDeserializer>]` deserializer does not implement a compatible interface | Implement the corresponding `IResponseBodyDeserializer` or `IResponseAsyncEnumerableDeserializer` |
| `RF0019` | Error | `JsonContext` does not inherit from `JsonSerializerContext` | Pass a `JsonSerializerContext` subclass annotated with `[JsonSerializable]` |
| `RF0020` | Error | `[Retry(Predicate = ...)]` does not implement `IRetryPredicate<TResponse>` | Implement a matching `IRetryPredicate<TResponse>` |
| `RF0021` | Error | `[Retry(OnRetry = ...)]` does not implement `IOnRetry<TResponse>` | Implement a matching `IOnRetry<TResponse>` |
| `RF0022` | Error | `[Param<TSerializer>]` does not implement a compatible `IParamSerializer` / `IParamEncodeSerializer` | Implement a matching path parameter serializer interface |
| `RF0023` | Error | Hook type does not implement the required contract interface | Check the implemented hook interface and `TResponse`/`TRequestBodyContent` type arguments |
| `RF0024` | Error | Conflicting attribute declarations inherited from multiple interfaces (e.g., two base interfaces declare different `[BaseAddress]`) | Re-declare the attribute explicitly on the derived interface to disambiguate |
| `RF0025` | Error | `partial interface` API group contains an abstract method with neither an HTTP attribute nor a default implementation | Add an HTTP attribute to the method or provide a default interface implementation |
| `RF0026` | Error | Custom non-`HttpResponseMessage` `TResponse` lacks default or explicit handlers | Annotate the custom proxy class with `[TransportDefaults(...)]`, or explicitly specify `[Response<...>]`, `[ExceptionFactory<...>]`, etc. on the API methods |
| `RF0027` | Warning | Same-name overloaded methods share the runtime `Add*For(nameof(Method))` configuration key | Compile-time attributes are independent per overload; runtime `Add*For` broadcasts to all same-name overloads (including those inheriting `[Retry]`/`[Timeout]` from the type level). Use distinct method names if independent runtime policies are needed |
| `RF0028` | Error | Mutually exclusive attributes duplicated on the same method or parameter | Remove duplicate `HttpMethod` attributes, `[Response]`/`[Response<T>]`, or duplicate `[Param]`/`[Query]`/`[Header]`/`[Metadata]` on the same parameter |
| `RF0029` | Error | Invalid `[Timeout]` configuration (negative/non-finite value, or `AttemptTimeout > TotalTimeout`) | Set valid non-negative finite timeout values and ensure `AttemptTimeout <= TotalTimeout` |
| `RF0030` | Warning | `AttemptTimeout * (MaxRetryAttempts + 1) > TotalTimeout` | Increase `TotalTimeout` or reduce retry attempts / per-attempt timeout so later retries are not cut short by the total timeout |
| `RF0031` | Error | Invalid `[Retry]` configuration (negative/non-finite value, or `MaxDelay < Delay`) | Set valid non-negative finite values for attempts, delay, and max delay, and ensure `MaxDelay >= Delay` |
| `RestFetch0100` | Info | JSON serialization/deserialization without `JsonContext` specified | If targeting Native AOT, add `JsonContext = typeof(...)` to avoid reflection fallback failures |

---

## 10. Native Rust Hyper Transport (`RestFetch.Transport.Hyper`)

A high-throughput, low-managed-allocation transport package built on pure Rust `hyper 1.x` + `rustls 0.23` (`ring`) + `flate2` / `brotli-decompressor` (depends only on `RestFetch.Common`, bundling native dynamic library `restfetch_hyper` for `win-x64` / `linux-x64` / `linux-arm64` / `osx-arm64`).

### 10.1 `HyperProxy` and Default Handler Suite

`HyperProxy` implements `IHttpClientProxy<HyperProxy, HyperResponse>` and includes built-in `[TransportDefaults]`:
- `ExceptionFactory = typeof(HyperExceptionFactory)` (maps non-2xx to `RestFetchApiException`)
- `RetryPredicate = typeof(HyperRetryPredicate)` (retries `408`/`429`/`500`/`502`/`503`/`504` and transient transport / attempt-timeout exceptions by default, parsing `Retry-After`)
- `BodySerializer = typeof(HyperRequestBodySerializer)` (supports `HyperRequestBody`, `string`, `byte[]`, `ReadOnlyMemory<byte>`, `Stream`, `IStreamFactory`, `FileInfo`/`RestFetchFileInfo` multipart file uploads, and AOT/reflection pooled JSON serialization; form submissions require explicit `[Body<HyperRequestBodySerializer.Form>]`)
- `ResponseDeserializer = typeof(HyperResponseDeserializer)` (full nested suite: `Stream`, `PlainText`, `ByteArray`, `JsonNode`, `JsonDocument`, `Json`, `ApiResponse`, `AsyncEnumerable`)

Constructors:
- `HyperProxy()` — uses default `HyperClientOptions`
- `HyperProxy(HyperClientOptions options)` — snapshots configuration and initializes an isolated Tokio runtime and connection pool
- `HyperProxy.Create(string? baseAddress)` — `IHttpClientProxy` static factory

### 10.2 `HyperClientOptions` and `HyperHttpVersionMode`

| Property | Type | Default | Description |
|---|---|---|---|
| `HttpVersionMode` | `HyperHttpVersionMode` | `Auto` | Protocol negotiation: `Auto` (HTTPS ALPN auto H2/H1), `Http1Only`, `Http2PriorKnowledge` (including cleartext `h2c`) |
| `AutomaticDecompression` | `bool` | `true` | Transparent automatic decompression for `gzip`, `deflate`, `br` |
| `AllowAutoRedirect` | `bool` | `true` | Automatically follows 301/302/303/307/308 redirects (strips `Authorization`/`Cookie` on cross-origin hops) |
| `MaxAutomaticRedirections` | `byte` | `10` | Maximum redirect hops |
| `DangerAcceptInvalidCertificates` | `bool` | `false` | Skips TLS certificate validation (development/testing with self-signed certificates only) |
| `MaxIdleConnectionsPerHost` | `int` | `64` | Maximum idle connections per host |
| `PooledConnectionIdleTimeout` | `TimeSpan` | `90s` | Idle connection eviction timeout |
| `ConnectTimeout` | `TimeSpan?` | `null` | TCP/TLS connect timeout |
| `WorkerThreads` | `int` | `0` | Number of Tokio worker threads (`0` auto-selects 2–4 workers via `available_parallelism().clamp(2, 4)`) |
| `ProxyAddress` | `string?` | `null` | Explicit `http://` / `https://` proxy address (when unset, respects `HTTP_PROXY` / `HTTPS_PROXY` / `NO_PROXY` automatically) |
| `DefaultUserAgent` | `string?` | `null` | Default `User-Agent` |
| `SerializerOptions` | `JsonSerializerOptions?` | `null` | Transport-level JSON request body serialization options |
| `DeserializerOptions` | `JsonSerializerOptions?` | `null` | Transport-level JSON response body deserialization options |

### 10.3 `HyperResponse`, `HyperRequestBody`, and `HyperTransportException`

- **`HyperResponse`** (`sealed class : IDisposable`):
  - Status & metadata: `StatusCode`, `IsSuccessStatusCode`, `IsStreaming`, `Version`, `ReasonPhrase`, `BodyLength`, `HeaderCount`, `ContentType`, `MediaType`, `ContentLength`
  - Zero-copy reads: `ReadOnlySpan<byte> BodySpan` (points directly into Rust `Bytes` memory in buffered mode, valid only before `Dispose()`), `TryGetHeaderValue(string name)` (allocation-free case-insensitive ASCII scan), `SnapshotHeaders()`, `ReadAsString()`, `ReadAsStringAsync(CancellationToken)`, `ReadAsByteArray()`, `ReadAsByteArrayAsync(CancellationToken)`, `AsStream()` (returns a backpressured pull-mode `Stream` in streaming mode)
- **`HyperRequestBody`** (`sealed class : IDisposable`): pooled byte buffer automatically returned to `ArrayPool<byte>.Shared`; static factories `FromString(string text, string contentType = "text/plain; charset=utf-8")`, `FromBytes(ReadOnlyMemory<byte> bytes, string contentType = "application/octet-stream")`; members `ContentType`, `Length`, `AsMemory()`, `AsSpan()`.
- **`HyperTransportException(int errorCode, string message) : HttpRequestException`**: carries native C-ABI error code `ErrorCode`.

### 10.4 Keyed DI Extensions (`HyperServiceCollectionExtensions`)

```csharp
IServiceCollection TryAddDefaultHyperTransport(Action<HyperClientOptions>? configure = null);
IServiceCollection AddHyperTransport(Action<HyperClientOptions>? configure = null);
IServiceCollection AddKeyedHyperTransport(object transportKey, Action<HyperClientOptions>? configure = null);

IServiceCollection AddHyperRestFetchApi<TApiImpl>(
	string? baseAddress = null,
	object? transportKey = null,
	Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
	where TApiImpl: class, IRestFetchApi<TApiImpl, HyperResponse>;

IServiceCollection AddHyperRestFetchApi<TApi, TApiImpl>(
	string? baseAddress = null,
	object? transportKey = null,
	Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HyperResponse>;

IServiceCollection AddKeyedHyperRestFetchApi<TApiImpl>(
	object serviceKey,
	string? baseAddress = null,
	object? transportKey = null,
	Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
	where TApiImpl: class, IRestFetchApi<TApiImpl, HyperResponse>;

IServiceCollection AddKeyedHyperRestFetchApi<TApi, TApiImpl>(
	object serviceKey,
	string? baseAddress = null,
	object? transportKey = null,
	Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HyperResponse>;
```

- When `transportKey` is omitted, the default shared `HyperProxy` (single Tokio runtime) is reused automatically, with each API isolated to its own `BaseAddress` via a lightweight `ScopedBaseAddressHyperProxy` view; all `Add*` methods follow Last-Write-Wins override semantics.

---

## 11. Browser Fingerprint Impersonation Transport (`RestFetch.Transport.Impersonate`)

A browser-grade TLS (JA3/JA4, GREASE, Cert Compression, ALPS, Post-Quantum `X25519MLKEM768`, extension permutation) and HTTP/2 (Akamai SETTINGS/WINDOW_UPDATE/pseudo-header and header wire order) impersonation transport package built on Rust `wreq 6` + `wreq-util 3` + **BoringSSL** (depends only on `RestFetch.Common`, bundling 4-RID native library `restfetch_impersonate` that coexists with `restfetch_hyper` in-process with zero symbol conflicts).

### 11.1 `ImpersonateProxy` and Default Handler Suite

`ImpersonateProxy` implements `IHttpClientProxy<ImpersonateProxy, ImpersonateResponse>` with built-in `[TransportDefaults]` (`ImpersonateExceptionFactory`, `ImpersonateRetryPredicate`, `ImpersonateRequestBodySerializer`, and the full nested `ImpersonateResponseDeserializer` suite; form submissions require explicit `[Body<ImpersonateRequestBodySerializer.Form>]`).

Constructors:
- `ImpersonateProxy()` — emulates `BrowserProfile.Chrome149` by default
- `ImpersonateProxy(BrowserProfile profile, BrowserPlatform platform = default)` — shorthand constructor
- `ImpersonateProxy(ImpersonateClientOptions options)` — full options constructor
- `ImpersonateProxy.Create(string? baseAddress)` — `IHttpClientProxy` static factory

### 11.2 `BrowserProfile`, `BrowserPlatform`, and `ImpersonateClientOptions`

- **`BrowserProfile`** (`readonly record struct BrowserProfile(string Name)`):
  - Special modes: `None` (disables fingerprint impersonation, using plain BoringSSL defaults), `Random` (uniform random), `WeightedRandom` (weighted random by real-world browser market share)
  - Built-in static profiles: `Chrome120`/`Chrome131`/`Chrome136`/`Chrome142`/`Chrome145`/`Chrome147`/`Chrome148`/`Chrome149`, `Edge131`/`Edge136`/`Edge142`/`Edge147`/`Edge148`, `Firefox128`/`Firefox136`/`Firefox142`/`Firefox148`/`Firefox150`/`Firefox151`/`FirefoxAndroid135`, `Safari17Dot6`/`Safari18`/`Safari18Dot5`/`Safari26`/`Safari26Dot2`/`Safari26Dot4`/`SafariIos18Dot1Dot1`/`SafariIos26Dot2`, `Opera120`/`Opera130`/`Opera131`, `OkHttp4Dot12`/`OkHttp5`
  - Escape hatch: `BrowserProfile.FromName(string name)` accepts any of the 100+ valid `emulation-serde` profile names in `wreq-util` (e.g., `"chrome_100"`, `"safari_ipad_18"`)
- **`BrowserPlatform`** (`readonly record struct BrowserPlatform(string Name)`): `Default`, `Windows`, `MacOS`, `Linux`, `Android`, `Ios` (controls the emulated `Sec-Ch-Ua-Platform` and `User-Agent` OS markers).
- **`ImpersonateClientOptions`** (additions/differences compared to `HyperClientOptions`):
  | Property | Type | Default | Description |
  |---|---|---|---|
  | `Profile` | `BrowserProfile` | `BrowserProfile.Chrome149` | Target browser TLS/HTTP2/Header fingerprint profile |
  | `Platform` | `BrowserPlatform` | `BrowserPlatform.Default` | Target OS platform |
  | `EmulateHttp2` | `bool` | `true` | Whether to enable browser HTTP/2 frame settings and pseudo-header ordering emulation |
  | `EmulateHeaders` | `bool` | `true` | Whether to automatically inject the target browser's default headers in exact wire order |
  | `HttpVersionMode` | `ImpersonateHttpVersionMode` | `Auto` | `Auto` / `Http1Only` / `Http2PriorKnowledge` |
  | `AutomaticDecompression` | `bool` | `true` | Transparent automatic decompression for `gzip`, `deflate`, `br`, and **`zstd`** |
  | `EnableCookieStore` | `bool` | `false` | Enables the built-in cross-redirect / cross-request session cookie store (disabled by default to preserve stateless safety) |
  | `ProxyAddress` | `string?` | `null` | Supports `http://`, `https://`, **`socks5://`**, and **`socks5h://`** (remote DNS resolution) |
  | `DefaultUserAgent` | `string?` | `null` | Explicitly overrides `User-Agent`; leave empty to retain the emulated browser's built-in `User-Agent` |
  | Remaining connection pool & serialization properties | Same as `HyperClientOptions` | — | `AllowAutoRedirect` (`true`), `MaxAutomaticRedirections` (`10`), `DangerAcceptInvalidCertificates` (`false`), `MaxIdleConnectionsPerHost` (`64`), `PooledConnectionIdleTimeout` (`90s`), `ConnectTimeout` (`null`), `WorkerThreads` (`0`), `SerializerOptions`, `DeserializerOptions` |

### 11.3 `ImpersonateResponse`, `ImpersonateRequestBody`, and Keyed DI Extensions

- **`ImpersonateResponse`**, **`ImpersonateRequestBody`**, and **`ImpersonateTransportException`** mirror the exact zero-copy `BodySpan`, pull-mode `AsStream()`, pooled byte buffer, and native `ErrorCode` contracts of `Hyper*`.
- **`ImpersonateServiceCollectionExtensions`** provides full parity of modern Keyed DI registration methods (all supporting `ScopedBaseAddressImpersonateProxy` for `BaseAddress` isolation and Last-Write-Wins override semantics):
  - `TryAddDefaultImpersonateTransport(Action<ImpersonateClientOptions>? configure = null)`
  - `AddImpersonateTransport(Action<ImpersonateClientOptions>? configure = null)`
  - `AddKeyedImpersonateTransport(object transportKey, Action<ImpersonateClientOptions>? configure = null)`
  - `AddImpersonateRestFetchApi<TApiImpl>(...)` / `AddImpersonateRestFetchApi<TApi, TApiImpl>(...)`
  - `AddKeyedImpersonateRestFetchApi<TApiImpl>(...)` / `AddKeyedImpersonateRestFetchApi<TApi, TApiImpl>(...)`
