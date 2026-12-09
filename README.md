# RestFetch

English | [简体中文](./README-zh.md)

**RestFetch** is a declarative HTTP client library powered by a C# Roslyn incremental source generator, purpose-built for **Native AOT**, **Full IL Trimming**, and **low/zero extra heap-allocation hot paths**.

By declaring request contracts with attributes on a `partial class` or `partial interface`, RestFetch generates strongly typed, statically dispatched, reflection-free HTTP client code at compile time, while completely decoupling the underlying transport implementation (built-in `HttpClientProxy` by default, with pluggable support for any custom transport layer).

## Core Features

- **Compile-Time Source Generation & Zero-Reflection Native AOT**: Generates all request construction, parameter encoding, serialization/deserialization, and hook dispatch code at compile time; verified under `PublishAot=true` + `TrimMode=full` + `JsonSerializerIsReflectionEnabledByDefault=false`.
- **Extreme Hot-Path Performance**: Static generic dispatch + zero-allocation query building via `ZString` / `IQueryStringAppender<T>` + static-prefix Copy-on-Write `HeaderCollection` + hardware SIMD-vectorized SSE parsing. In `.NET 11` benchmarks against **Refit 17.0.0 pure source-generator mode**, RestFetch achieves **28%–49% lower latency and 16%–68% fewer managed heap allocations** across core HTTP paths (see [Performance Benchmark Report](./docs/en-us/Benchmark-Report.md) and [URL Codec Benchmark Report](./docs/en-us/UrlCodec-Benchmark-Report.md)).
- **Fully Decoupled Transport Layer**: Abstracted via `IHttpClientProxy<TSelf, TResponse>` and `IHttpClientProxyService<TResponse>` without hard-binding to BCL `HttpClient` or `HttpResponseMessage`, enabling seamless integration with `SocketsHttpHandler`, `IHttpClientFactory`, or native FFI transports.
- **Fine-Grained Lifecycle & Resource Ownership**: Provides static hooks including `[BeforeSend]`, `[AfterResponse]`, `[ExceptionFactory]`, `[OnSuccess]`, `[OnError]`, and `[OnSseEventError]`, paired with a scoped synchronous `ResourceManager` to guarantee zero resource leaks across normal, retry, and exception paths.
- **Built-in Polly v8 Resilience Pipelines**: Supports `[Retry]` and `[Timeout]` (distinguishing per-attempt `AttemptTimeout` from global `TotalTimeout`) via both compile-time attributes and runtime fluent configuration, with built-in safeguards against non-idempotent methods and non-replayable bodies, `Retry-After` header parsing, and remaining-budget pruning.
- **First-Class Streaming & SSE**: Native support for `Stream`, `IAsyncEnumerable<T>` (JSON array streams / SSE), `SseEvent<T>`, `SseItem<T>`, and `IObservable<T>`, with per-event error isolation.

---

## Installation

Install the core package (aggregates the runtime, common contracts, source generator, and `RestFetch.WebUtilities`):

```shell
dotnet add package RestFetch.Core
```

For ASP.NET Core / Generic Host dependency injection and `IHttpClientFactory` integration:

```shell
dotnet add package RestFetch.Extensions
```

To use the standalone high-performance QueryString serializer and zero-copy `PipeReader` SSE parser:

```shell
dotnet add package RestFetch.WebUtilities
```

To swap the underlying transport for a native Rust engine (ships prebuilt native libraries for `win-x64` / `linux-x64` / `linux-arm64` / `osx-arm64`, all Native AOT ready):

```shell
# Lightweight & fast: Rust hyper 1.x + rustls (66%–77% lower managed allocations, zero C/C++ build dependencies)
dotnet add package RestFetch.Transport.Hyper

# Browser fingerprint emulation: Rust wreq + BoringSSL (JA3/JA4, Akamai H2, 100+ browser profiles, SOCKS5, zstd, Cookie Store)
dotnet add package RestFetch.Transport.Impersonate
```

> This repository targets `.NET 11` (`net11.0`), with the source generator targeting `netstandard2.0`.

---

## Quick Start

### 1. Declare an API with `partial class` (Recommended)

Declare a `sealed partial class` implementing `IRestFetchApi<TSelf>`; for Native AOT, pair it with a `System.Text.Json` source-generated `JsonSerializerContext`:

```csharp
using System.Text.Json.Serialization;
using RestFetch;

public sealed record User(int Id, int Age, string Name);

[JsonSerializable(typeof(User))]
public sealed partial class AppJsonContext: JsonSerializerContext;

[BaseAddress("https://api.example.com")]
[Header("Accept", "application/json")]
public sealed partial class UsersApi: IRestFetchApi<UsersApi> {
	[Get("/users/{id}")]
	[Response(JsonContext = typeof(AppJsonContext))]
	public partial Task<User?> GetUser(
		[Param] int id,
		[Query("include")] string? include = null,
		CancellationToken cancellationToken = default);

	[Post("/users")]
	[Response(JsonContext = typeof(AppJsonContext))]
	public partial Task<User> CreateUser(
		[Body(JsonContext = typeof(AppJsonContext))] User user,
		CancellationToken cancellationToken = default);
}
```

Create and build the client instance (**you must call `.Build()` to freeze configuration before sending the first request**):

```csharp
using var api = RestFetchService.For<UsersApi>().Build();

var user = await api.GetUser(42, include: "profile");
var created = await api.CreateUser(new User(7, 28, "Ada"));
```

You can also override the base address at runtime or supply a custom proxy:

```csharp
using var api = RestFetchService.For<UsersApi>("https://staging.example.com").Build();
```

### 2. Declare an API with `partial interface` (Supports Interface Inheritance)

Declare a `partial interface` implementing `IRestFetchApi<IUsersApi.Impl>`. The source generator emits a nested implementation class `Impl` inside the interface, inheriting `[BaseAddress]`, `[Header]`, hooks, and HTTP methods from base interfaces:

```csharp
[BaseAddress("https://api.example.com")]
[Header("X-App", "RestFetch")]
public partial interface IBaseApi {
	[Get("/health")]
	Task<string> HealthAsync();
}

[Header("X-Module", "Users")]
public partial interface IUsersApi: IBaseApi, IRestFetchApi<IUsersApi.Impl> {
	[Get("/users/{id}")]
	[Response(JsonContext = typeof(AppJsonContext))]
	Task<User?> GetUserAsync([Param] int id, CancellationToken cancellationToken = default);
}

using var api = RestFetchService.For<IUsersApi.Impl>().Build();
var health = await api.HealthAsync();
var user = await api.GetUserAsync(42);
```

---

## Core Usage

### 1. HTTP Methods & Base Address

Supports all standard HTTP verb attributes: `[Get]`, `[Post]`, `[Put]`, `[Patch]`, `[Delete]`, `[Head]`, `[Options]`, `[Connect]`, and `[Trace]`.

- Paths accept relative routes (e.g., `"/users/{id}"`) or full absolute URLs (e.g., `"https://other.example.com/ping"`, in which case `BaseAddress` is ignored).
- Base address precedence: **Method-level `[BaseAddress]` > Runtime `Client.BaseAddress` > Type-level `[BaseAddress]`**.

### 2. Parameter Mapping: `[Param]`, `[Query]`, `[Header]`, `[Metadata]`, `[Body]`

Every parameter on a request method must be explicitly annotated with a role attribute — **only `CancellationToken` may be unannotated**. Multiple role attributes can be stacked on the same parameter (e.g., `[Param][Metadata("uid")] int id`):

```csharp
[BaseAddress("https://api.example.com")]
public sealed partial class OrdersApi: IRestFetchApi<OrdersApi> {
	[Get("/tenants/{tenant}/orders/{order.Id}?status=open")]
	[Header("X-Client", "restfetch")]
	[Metadata("scope", "orders")]
	[Response(JsonContext = typeof(AppJsonContext))]
	public partial Task<User?> QueryOrders(
		[Param("tenant")] string tenantSlug,
		[Param(UrlEncode = false)] OrderRef order,
		[Query] int page,
		[Query("tag")] string[]? tags,
		[Header("Authorization")] string bearerToken,
		[Metadata("traceId")] string traceId,
		CancellationToken cancellationToken = default);
}
```

- **`[Param]`**: Substitutes `{placeholder}` in the path template; supports custom aliases `[Param("tenant")]` and nested property paths `{order.Id}`. Automatically URL-encoded by default (disable with `UrlEncode = false`).
- **`[Query]`**: Uses the parameter name as the key by default, or an alias via `[Query("q")]`; supports scalars, arrays, `IEnumerable<T>`, `IEnumerable<KeyValuePair<string, T>>`, `QueryString`, and `FastQueryString`; `ValueOnly = true` emits only the value fragment; existing static query strings like `?fixed=1` are automatically joined with `&`.
- **`[Header]`**:
  - Type-level / method-level attributes define static headers; method-level overrides same-named type-level headers, and passing `null` (`[Header("X-Key", null)]`) explicitly removes an inherited static header.
  - Parameter-level supports `[Header("X-Token")] string? token`, `MediaTypeHeaderValue`, or parameterless `[Header] IEnumerable<KeyValuePair<string, string>>? headers`.
- **`[Metadata]`**: Writes entries into `ApiContext.Metadata` for hooks/proxies (**never sent as an HTTP header**); the default `HttpClientProxy` also mirrors them into `HttpRequestMessage.Options`.

### 3. Request Body `[Body]`, Replayable `JsonBody<T>`, and File Uploads

Each request method may declare at most one `[Body]` parameter. With plain `[Body]`, the source generator automatically routes to the matching built-in serializer based on parameter type, or you can specify one explicitly via `[Body<TSerializer>]`:

```csharp
[BaseAddress("https://api.example.com")]
public sealed partial class ContentApi: IRestFetchApi<ContentApi> {
	// Routes by default to RequestBodySerializer.Json (streaming JsonContent)
	[Post("/users")]
	public partial Task<User?> CreateUser([Body(JsonContext = typeof(AppJsonContext))] User user);

	// Explicitly use buffered JSON serialization (includes Content-Length)
	[Post("/users/buffered")]
	public partial Task<User?> CreateBuffered(
		[Body<RequestBodySerializer.JsonBuffered>(JsonContext = typeof(AppJsonContext))] User user);

	// JsonBody<T>: lazily serializes into ArrayPool<byte> on first send, reuses buffer on retries, and returns it automatically
	[Put("/users/{id}")]
	[Retry(3)]
	public partial Task<User?> UpdateUser(
		[Param] int id,
		[Body(JsonContext = typeof(AppJsonContext))] JsonBody<User> user);

	// Form submission (application/x-www-form-urlencoded)
	[Post("/oauth/token")]
	public partial Task<string> ExchangeToken(
		[Body<RequestBodySerializer.Form>] Dictionary<string, string?> form);

	// Async replayable stream factory (reopens a fresh Stream on each retry attempt)
	[Post("/blobs")]
	[Retry(2, AllowUnsafeHttpMethod = true)]
	public partial Task<string> UploadStream([Body] IStreamFactory streamFactory);

	// Multipart file upload (RestFetchFileInfo attaches form field name, file name, and optional ContentType to FileInfo)
	// Constructors: new RestFetchFileInfo("file", fileInfo.Name, fileInfo, "image/png") or new RestFetchFileInfo(fileInfo, "image/png")
	[Post("/files")]
	public partial Task<string> UploadFile(
		[Body<RequestBodySerializer.MultipartFormData>] RestFetchFileInfo file);
}
```

> **`JsonBody<T>` Ownership & Construction Note**: `JsonBody<T>` provides `JsonBody(T value)`, `JsonBody(ReadOnlySpan<byte> utf8Json)`, and an implicit conversion from `T` (you can pass `await api.UpdateUser(1, user)` directly or write `new JsonBody<User>(user)` explicitly; avoid nested target-typed `new(new(...))` which triggers `CS0121`). The request method takes ownership by default and returns the pooled buffer when the request finishes — **never wrap it in an outer `using` or reuse the same `JsonBody<T>` instance across requests**.

### 4. Response Types & Deserialization

RestFetch automatically selects a built-in deserializer based on the method return type (supporting `Task`, `ValueTask`, `Task<T>`, `ValueTask<T>`, `IAsyncEnumerable<T>`, and `IObservable<T>`):

| Payload Return Type | Behavior |
|---|---|
| `Task` / `ValueTask` | Does not deserialize the body; validates status code and disposes the response automatically |
| `string` | Reads plain-text response body (returns `""` for 204 / empty body) |
| `byte[]` | Reads raw binary bytes (accepts any `Content-Type`, returns an empty `byte[]` for 204 / empty body; underlying response is disposed automatically before returning) |
| `T` (custom POCO/Record) | Deserializes `application/json` / `*+json`; **non-nullable return types throw `ReturnTypeException` on `204` or `null`** (use `Task<T?>` or `[Response(SkipNullableCheck = true)]` to allow null) |
| `JsonNode` / `JsonDocument` | Parses as JSON DOM (**caller owns and must `Dispose` `JsonDocument`**) |
| `Stream` | Returns `ResponseStream` (disposing the stream automatically disposes the underlying `HttpResponseMessage`) |
| `HttpResponseMessage` | Returns the raw response object, **automatically skips `IExceptionFactory`**, and exempts the associated `HttpRequestMessage` and `HttpContent` from auto-disposal (caller owns disposal) |
| `ApiResponse<T>` | Returns a wrapper containing `StatusCode`, `ReasonPhrase`, `Url`, `Content`, and a read-only `Headers` snapshot (underlying response is disposed before returning) |

To allow non-2xx status codes into normal deserialization, annotate the class or method with `[AllowAnyStatusCode]`. For custom deserialization logic, implement `IResponseBodyDeserializer<TResponse, TResult>` and attach it via `[Response<TDeserializer>]`.

### 5. SSE Streaming Responses & `IObservable<T>`

Returning `IAsyncEnumerable<T>` produces a **cold (lazily executed), single-consumption stream** (a second iteration throws `InvalidOperationException`), automatically disposing the underlying response and stream upon completion, early `break`, or exception exit:

```csharp
using System.Net.ServerSentEvents;
using RestFetch.WebUtilities;

[BaseAddress("https://api.example.com")]
public sealed partial class StreamApi: IRestFetchApi<StreamApi> {
	// Automatically routes by Content-Type: text/event-stream -> SSE, application/json -> JSON array stream
	[Get("/chat/completions")]
	[Response(JsonContext = typeof(AppJsonContext))]
	public partial IAsyncEnumerable<User?> StreamTokens(CancellationToken cancellationToken = default);

	// Carries full SSE metadata (Id / Event / Retry / Data) with custom per-event parse-error handling
	[Get("/events")]
	[OnSseEventError<MySseErrorHandler>]
	[Response(JsonContext = typeof(AppJsonContext))]
	public partial IAsyncEnumerable<SseEvent<User?>> WatchEvents(CancellationToken cancellationToken = default);

	// Reactive push wrapper (initiates request on Subscribe, cancels request when subscription is disposed)
	[Get("/events")]
	[Response(JsonContext = typeof(AppJsonContext))]
	public partial IObservable<User?> ObserveEvents();
}
```

- `SseEvent<T>`, `SseEvent` (plain string data), and BCL `SseItem<T>` work out of the box.
- Returning `true` from `IOnSseEventError.OnSseEventError(...)` skips the malformed event and continues consuming (default behavior); returning `false` aborts the stream and forwards the error to `IOnError`.

### 6. Lifecycle Hooks

All hooks are stateless `static abstract` interface implementations (zero instance allocation, zero virtual dispatch), mountable at either the type/interface level or method level (method-level overrides type-level):

```csharp
public sealed class AuthAndLoggingHooks: IBeforeSendHookAny, IAfterResponseHook, IOnSuccess, IOnError {
	public static Task BeforeSend<TBody>(TBody? body, ApiContext context, ResourceManager rm, CancellationToken ct) {
		context.EnsureHeaders().Set("X-Request-Id", context.Id.ToString());
		return Task.CompletedTask;
	}

	public static Task AfterResponse(HttpResponseMessage resp, ApiContext context, ResourceManager rm, CancellationToken ct) {
		Console.WriteLine($"[{context.Id}] {(int)resp.StatusCode} {context.Url}");
		return Task.CompletedTask;
	}

	public static Task OnSuccess<TBody>(TBody? body, ApiContext context, CancellationToken ct)
		=> Task.CompletedTask;

	public static Task OnError(Exception? ex, ApiContext context, CancellationToken ct) {
		Console.Error.WriteLine($"[{context.Id}] {ex?.Message}");
		return Task.CompletedTask;
	}
}

[BaseAddress("https://api.example.com")]
[BeforeSend<AuthAndLoggingHooks>]
[AfterResponse<AuthAndLoggingHooks>]
[OnSuccess<AuthAndLoggingHooks>]
[OnError<AuthAndLoggingHooks>]
public sealed partial class MonitoredApi: IRestFetchApi<MonitoredApi> {
	[Get("/ping")]
	public partial Task<string> Ping();
}
```

- During retries, `BeforeSend` and `AfterResponse` run on **every attempt**, and mutations to `context.Url` and `context.Headers` from the previous attempt are automatically rolled back before the next retry starts (so recomputing signed timestamps will never duplicate parameters).
- Temporary `IDisposable` objects created inside `BeforeSend` / `AfterResponse` can be handed off via `resourceManager.TakeOwnership(...)` for automatic disposal at the end of the current attempt scope.

### 7. Retries & Timeouts (Polly v8)

Declare policies at compile time via `[Retry]` / `[Timeout]`, or override and fine-tune them at runtime before calling `.Build()`:

```csharp
[BaseAddress("https://api.example.com")]
[Retry(MaxRetryAttempts = 3, Delay = 0.5, MaxDelay = 5, UseJitter = true, BackoffType = Polly.DelayBackoffType.Exponential)]
[Timeout(AttemptTimeout = 2, TotalTimeout = 10)]
public sealed partial class ResilientApi: IRestFetchApi<ResilientApi> {
	[Get("/users/{id}")]
	public partial Task<User?> GetUser([Param] int id, CancellationToken ct = default);

	// Explicitly allow retries on non-idempotent POST with a replayable JsonBody<T>
	[Post("/users")]
	[Retry(2, Delay = 0.2, AllowUnsafeHttpMethod = true)]
	public partial Task<User?> CreateUser([Body(JsonContext = typeof(AppJsonContext))] JsonBody<User> user);

	// Locally disable inherited retry policy
	[Get("/fast-fail")]
	[Retry(Ignore = true)]
	public partial Task<string> FastFail();
}
```

Runtime overrides (`Add*For(nameof(...))` targets a specific method; native Polly `RetryStrategyOptions<T>`, `TimeoutStrategyOptions`, and `ResiliencePipeline<T>` are also accepted):

```csharp
using var api = RestFetchService.For<ResilientApi>()
	.AddRetryFor(nameof(ResilientApi.GetUser), new RetryOptions<HttpResponseMessage>(MaxRetryAttempts: 5, Delay: 0.2))
	.AddTimeout(new TimeoutOptions(AttemptTimeout: 3, TotalTimeout: 15))
	.Build();
```

Built-in safety and scheduling guarantees:
- **Rejects non-idempotent verbs by default** (`POST` / `PATCH` / `CONNECT`) and **non-replayable request bodies** (`Stream` is never allowed; `HttpContent` / `HttpRequestMessage` require `AllowUnsafeRequestBody = true`), throwing `RestFetchRetryException` up front on violation.
- **Honors server `Retry-After` headers**: if `Retry-After > MaxDelay` or the remaining `TotalTimeout` budget cannot cover the backoff delay, retries stop immediately and the response is forwarded to `IExceptionFactory`.
- **Zero-config, zero-overhead**: methods without retry or Polly timeout configuration execute on a direct fast path without touching Polly pipelines or `ResilienceContextPool`.

### 8. Configuring `HttpClientProxy` & Custom Transports

Use `HttpClientProxyOptions` (C# 15 `union`) to configure a custom `HttpMessageHandler`, `Func<HttpClient>`, and global `SerializerOptions` / `DeserializerOptions`:

```csharp
var handler = new SocketsHttpHandler {
	PooledConnectionLifetime = TimeSpan.FromMinutes(2),
	AutomaticDecompression = System.Net.DecompressionMethods.All
};

var options = new HttpClientProxyOptions.HttpClientProxyMessageHandlerOptions(handler) {
	SharedHandler = false,
	CompletionOption = HttpCompletionOption.ResponseHeadersRead,
	DeserializerOptions = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
};

using var proxy = new HttpClientProxy(options) { BaseAddress = "https://api.example.com" };
// Passing an external proxy defaults to sharedClient = true, so api.Dispose() does not dispose the external proxy
using var api = RestFetchService.For<UsersApi>(proxy).Build();
```

To replace the underlying transport completely (including using a custom response type instead of `HttpResponseMessage`), implement `IHttpClientProxy<TMyProxy, TMyResponse>` and annotate the proxy with `[TransportDefaults(...)]` (or annotate the API group with `[HttpClientProxy<TMyProxy>]`) for zero-boilerplate integration.

#### Official Native Rust Transports: `RestFetch.Transport.Hyper` & `RestFetch.Transport.Impersonate`

Both official native transport packages declare `[TransportDefaults]`, so switching transport engines takes just one `[HttpClientProxy<...>]` attribute — `Task<T>`, `Task<string>`, `Task<byte[]>`, `Task<ApiResponse<T>>`, `Task<Stream>`, `IAsyncEnumerable<SseEvent<T>>`, `[Retry]`, and `[Timeout]` all work out of the box:

```csharp
using RestFetch;
using RestFetch.Transport.Hyper;
using RestFetch.Transport.Impersonate;

// 1) Lightweight high-concurrency: Rust hyper 1.x + rustls (zero-copy BodySpan deserialization + pull-based streaming backpressure)
[BaseAddress("https://api.example.com")]
[HttpClientProxy<HyperProxy>]
public sealed partial class FastUsersApi: IRestFetchApi<FastUsersApi, HyperResponse> {
	[Get("/users/{id}")]
	[Response(JsonContext = typeof(AppJsonContext))]
	public partial Task<User?> GetUser([Param] int id, CancellationToken ct = default);
}

using var hyperApi = RestFetchService<HyperResponse>.For<FastUsersApi>().Build();

// 2) Browser TLS/HTTP2 fingerprint emulation: Rust wreq + BoringSSL (defaults to Chrome 149; supports Chrome/Edge/Firefox/Safari/Opera/OkHttp)
[BaseAddress("https://target.example.com")]
[HttpClientProxy<ImpersonateProxy>]
public sealed partial class BrowserApi: IRestFetchApi<BrowserApi, ImpersonateResponse> {
	[Get("/api/feed")]
	public partial Task<string> GetFeed(CancellationToken ct = default);
}

using var impProxy = new ImpersonateProxy(new ImpersonateClientOptions {
	Profile = BrowserProfile.Firefox151,
	Platform = BrowserPlatform.Linux,
	EnableCookieStore = true,
	ProxyAddress = "socks5h://127.0.0.1:1080"
});
using var browserApi = RestFetchService<ImpersonateResponse>.For<BrowserApi>(impProxy).Build();
```

> Both native packages use distinct C-ABI symbol prefixes (`rf_hyper_*` and `rf_imp_*`), allowing conflict-free coexistence in the same .NET process. See [RestFetch.Transport.Hyper README](./src/RestFetch.Transport.Hyper/README.md) and [RestFetch.Transport.Impersonate README](./src/RestFetch.Transport.Impersonate/README.md).

### 9. Dependency Injection (`RestFetch.Extensions` & Native Transport Keyed DI)

All `Add*` extension methods follow standard .NET **Last-Write-Wins (override semantics)**, making overrides in test hosts (such as `ConfigureTestServices`) safe without split-brain configuration; only methods explicitly named `TryAddDefault*` use idempotent registration:

```csharp
using Microsoft.Extensions.DependencyInjection;
using RestFetch.Extensions;
using RestFetch.Transport.Hyper;
using RestFetch.Transport.Impersonate;

// 1) Default HttpClientProxy + IHttpClientFactory (supports both unkeyed and modern Keyed registration)
services.AddRestFetchApi<UsersApi>(
	baseAddress: "https://api.example.com",
	configure: (api, proxy) => {
		api.AddTimeout(new TimeoutOptions(AttemptTimeout: 5, TotalTimeout: 20));
	})
	.ConfigureHttpClient(client => client.DefaultRequestHeaders.Add("X-Env", "prod"));

// Inject by pure contract interface (Note: TApi must NOT inherit IRestFetchApi<,> which has static abstract members)
services.AddRestFetchApi<IUsersContract, UsersApi>("https://api.example.com");

// Keyed registration (e.g., multi-region / multi-tenant clients)
services.AddKeyedRestFetchApi<IUsersContract, UsersApi>("eu-west", baseAddress: "https://eu.api.example.com");

// 2) Native Hyper transport Keyed DI: multiple APIs share one Tokio runtime & connection pool by default with isolated BaseAddresses
services.AddHyperTransport(o => o.MaxIdleConnectionsPerHost = 128);
services.AddHyperRestFetchApi<FastUsersApi>(baseAddress: "https://api.example.com");
services.AddKeyedHyperTransport("internal-proxy", o => o.ProxyAddress = "http://127.0.0.1:8080");
services.AddKeyedHyperRestFetchApi<FastUsersApi>("proxied", baseAddress: "https://internal.example.com", transportKey: "internal-proxy");

// 3) Browser fingerprint transport Keyed DI: isolate dedicated transport pools by Profile / Proxy / CookieStore
services.AddKeyedImpersonateTransport("chrome-us", o => {
	o.Profile = BrowserProfile.Chrome149;
	o.Platform = BrowserPlatform.Windows;
	o.EnableCookieStore = true;
});
services.AddKeyedImpersonateRestFetchApi<BrowserApi>("us-crawler", transportKey: "chrome-us");
```

### 10. Native AOT, Trimming & Default JSON Policy

- Explicitly supply `[Body(JsonContext = typeof(...))]` and `[Response(JsonContext = typeof(...))]` on all methods involving JSON serialization/deserialization (omitting them emits the `RestFetch0100` Info diagnostic).
- **Dual Default `JsonSerializerOptions` Isolation**:
  - When `JsonContext` is provided, requests take the zero-reflection `RequestBodySerializer.DefaultAotOptions` / `ResponseBodyDeserializer.DefaultAotOptions` + `JsonOptionsCache` dual single-layer fast path (CamelCase, omit nulls on write, unescaped CJK characters, plus all 12 built-in `EmptyStringTo*Converter` instances on deserialization converting `""` to `null`).
  - When `JsonContext` is omitted, JIT environments lazily fall back to the reflection path (with `JsonStringEnumConverter` attached); under Native AOT (`JsonSerializerIsReflectionEnabledByDefault=false`), the reflection defaults are completely trimmed away by ILLink, and runtime execution immediately throws an `InvalidOperationException` with remediation guidance.

### 11. Generate Clients from OpenAPI 3.0 / 3.1 (`rfapi` / `RestFetch.OpenApi`)

Skip hand-writing DTOs, `JsonSerializerContext`, and API declarations: use the official Native AOT CLI `rfapi` or pre-compile MSBuild integration to generate reflection-free RestFetch clients directly from OpenAPI JSON/YAML (Swagger 2.0 compatible):

```bash
dotnet tool install -g RestFetch.OpenApi.Cli

# Direct single-file / multi-file generation (supports remote URLs, ${ENV_VAR} auth headers, Tag/Path filtering, and DTO tree-shaking)
rfapi generate -i ./openapi.yaml -o ./Generated -n MyApp.Clients --include-tag Pets --no-unused-schemas --clean

# Or initialize a multi-client project config rfapi.json (JSONC comments / trailing commas) and batch-generate
rfapi init
rfapi generate
```

- **Complete Modern OpenAPI 3.0 / 3.1 Mapping**: Supports `allOf` composition flattening, `discriminator`-based STJ AOT polymorphism (`[JsonPolymorphic]` / `[JsonDerivedType]`), automatic mapping of discriminator-less unions and OpenAPI 3.1 multi-type schemas to **C# 15 `union`** (with `JsonUnionTypeStructuralClassifier` auto-attached for multi-object variants), `text/event-stream` SSE streams (`IAsyncEnumerable<SseEvent<T?>>`), `multipart/form-data` uploads (`RestFetchFileInfo[]`), and optional `Task<ApiResponse<T?>>` wrapping.
- **Battle-Tested Against Real-World Specs**: Stress-tested at full scale with zero reflection and `0 Warning(s), 0 Error(s)` against the **GitHub REST API (13.62 MB / 8,003 files / 1,281 endpoints, including live API calls)** and **OpenAI OpenAPI 3.1 (1,280 files / 148 endpoints)**.
- **Incremental MSBuild Integration**: Reference `<PackageReference Include="RestFetch.OpenApi" PrivateAssets="all" />` in your `.csproj` and declare `<RestFetchOpenApi Include="openapi.yaml" Namespace="MyApp.Clients" IncludeTags="Pets" IncludeUnusedSchemas="false" />` to automatically run incremental code generation before `dotnet build` and feed directly into `RestFetch.SourceGenerator` and `System.Text.Json` source generation.
- Supports shell autocompletion via `rfapi completion bash|zsh|fish|powershell`, or programmatic invocation by referencing [RestFetch.OpenApi](./src/RestFetch.OpenApi/README.md). See [CLI Usage Guide](./src/RestFetch.OpenApi.Cli/README.md) and [OpenAPI Edge Cases and Pitfalls](./docs/en-us/OpenApi-Edge-Cases-and-Pitfalls.md).

---

## Documentation & References

- **[Complete API Reference (API.md)](./docs/en-us/API.md)** — All attributes, option defaults, hook/serializer contracts, exception hierarchy, native transports, `RestFetch.WebUtilities`, and compile-time diagnostics
- **[AI Agent Skill (skills/restfetch)](./skills/restfetch/SKILL.md)** — English Agent Skill following the `agentskills.io` specification (progressive-disclosure reference covering core APIs, native transports, OpenAPI generation, and `RestFetch.WebUtilities`)
- **[Contributor & Build/Release Guide (CONTRIBUTING.md)](./CONTRIBUTING.md)** — Per-subproject toolchain requirements, dev/test/pack command options, lockfile management, and multi-platform release workflows
- **[Native Rust Transports: RestFetch.Transport.Hyper](./src/RestFetch.Transport.Hyper/README.md)** & **[RestFetch.Transport.Impersonate](./src/RestFetch.Transport.Impersonate/README.md)**
- **[Native Transports Architecture Decisions, Fingerprint Verification & Pitfalls](./docs/en-us/Native-Transports-Decisions-and-Pitfalls.md)** — Hyper vs Impersonate Option B architecture, `[TransportDefaults]`, Keyed DI, live JA4/Akamai H2 comparisons, and 9 real-world pitfalls
- **[Rust Hyper FFI PoC & Performance Evaluation Report](./docs/en-us/Hyper-Transport-PoC-Report.md)** — BenchmarkDotNet evaluation of Hyper FFI vs `SocketsHttpHandler`
- **[OpenAPI Code Generation Engine (RestFetch.OpenApi)](./src/RestFetch.OpenApi/README.md)** & **[CLI Tool (rfapi)](./src/RestFetch.OpenApi.Cli/README.md)**
- **[OpenAPI Edge Cases and Pitfalls](./docs/en-us/OpenApi-Edge-Cases-and-Pitfalls.md)** — Full-scale GitHub / OpenAI stress-test findings, C# 15 `union` / STJ / AOT, and MSBuild packaging gotchas
- **[HTTP Request Library Design Document](./docs/en-us/HTTP-Client-Design.md)** — Complete architectural design and execution contracts
- **[Architecture Decision Records (ADR)](./docs/en-us/adr/)** & **[Domain Glossary](./docs/en-us/GLOSSARY.md)**
- **[Performance Benchmark Report](./docs/en-us/Benchmark-Report.md)** — 6-path benchmarks comparing RestFetch against Refit 17.0.0 pure source generator and bare `HttpClient`
- **[URL Codec Benchmark Report](./docs/en-us/UrlCodec-Benchmark-Report.md)** — Comparison and selection rationale across 6 URL Encode/Decode implementations
- **[Example Code](./src/RestFetch.Examples/)** — Standalone runnable examples covering core features
