# RestFetch

[English](./README.md) | 简体中文

**RestFetch** 是一个基于 C# Roslyn 增量源生成器的声明式 HTTP 客户端库，专为 **Native AOT**、**IL 裁剪（Full Trimming）** 以及**低/零额外堆分配热路径**设计。

通过在 `partial class` 或 `partial interface` 上使用特性声明请求契约，RestFetch 在编译期生成强类型、静态分发、无运行时反射的 HTTP 客户端代码，并彻底解耦底层传输实现（默认内置 `HttpClientProxy`，同时支持替换为任意自定义传输层）。

## 核心特性

- **编译期源生成 & Native AOT 零反射**：编译期生成全部请求构造、参数编码、序列化/反序列化与 Hook 调度代码，通过 `PublishAot=true` + `TrimMode=full` + `JsonSerializerIsReflectionEnabledByDefault=false` 全裁剪验证。
- **极致热路径性能**：静态泛型分发 + `ZString` / `IQueryStringAppender<T>` 零分配 Query 拼接 + `HeaderCollection` 静态前缀 Copy-on-Write + 硬件 SIMD 向量化 SSE 解析。在 `.NET 11` 实测中，相比 **Refit 17.0.0 纯源生成器模式**，各核心 HTTP 路径**延迟降低 28%–49%、托管堆分配减少 16%–68%**（详见 [性能基准测试报告](./docs/zh-cn/Benchmark-Report.md) 与 [URL 编解码基准报告](./docs/zh-cn/UrlCodec-Benchmark-Report.md)）。
- **底层传输完全解耦**：通过 `IHttpClientProxy<TSelf, TResponse>` 与 `IHttpClientProxyService<TResponse>` 抽象，不强绑定 BCL `HttpClient` 或 `HttpResponseMessage`，可自由接入 `SocketsHttpHandler`、`IHttpClientFactory` 或原生 FFI 传输层。
- **细粒度生命周期与资源托管**：提供 `[BeforeSend]`、`[AfterResponse]`、`[ExceptionFactory]`、`[OnSuccess]`、`[OnError]`、`[OnSseEventError]` 等静态 Hook，并通过分作用域同步 `ResourceManager` 保证正常/重试/异常路径下零资源泄漏。
- **内置 Polly v8 弹性管道**：同时支持编译期特性与运行时 Fluent 配置的 `[Retry]` 与 `[Timeout]`（区分单次 `AttemptTimeout` 与全局 `TotalTimeout`），内建非幂等方法/不可重放请求体防线、`Retry-After` 响应头解析与剩余预算剪枝。
- **一等流式与 SSE 支持**：原生支持 `Stream`、`IAsyncEnumerable<T>`（JSON 数组流 / SSE）、`SseEvent<T>`、`SseItem<T>` 与 `IObservable<T>`，支持逐事件错误隔离。

---

## 安装

安装核心包（聚合了运行时、公共契约、源生成器与 `RestFetch.WebUtilities`）：

```shell
dotnet add package RestFetch.Core
```

如需在 ASP.NET Core / Generic Host 中集成依赖注入与 `IHttpClientFactory`：

```shell
dotnet add package RestFetch.Extensions
```

如仅需独立使用高性能 QueryString 序列化器与零拷贝 `PipeReader` SSE 解析器：

```shell
dotnet add package RestFetch.WebUtilities
```

如需将底层传输替换为原生 Rust 引擎（自带 `win-x64` / `linux-x64` / `linux-arm64` / `osx-arm64` 原生库，均支持 Native AOT）：

```shell
# 轻量高速：Rust hyper 1.x + rustls（托管分配降低 66%–77%，零 C/C++ 构建依赖）
dotnet add package RestFetch.Transport.Hyper

# 浏览器指纹仿真：Rust wreq + BoringSSL（JA3/JA4、Akamai H2、100+ 浏览器 Profile、SOCKS5、zstd、Cookie Store）
dotnet add package RestFetch.Transport.Impersonate
```

> 当前仓库面向 `.NET 11`（`net11.0`），源生成器面向 `netstandard2.0`。

---

## 快速开始

### 1. 使用 `partial class` 声明 API（推荐）

声明一个 `sealed partial class` 并实现 `IRestFetchApi<TSelf>`；在 Native AOT 环境下搭配 `System.Text.Json` 源生成上下文 `JsonSerializerContext`：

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

创建并构建客户端实例（**必须在首次发起请求前调用 `.Build()` 冻结配置**）：

```csharp
using var api = RestFetchService.For<UsersApi>().Build();

var user = await api.GetUser(42, include: "profile");
var created = await api.CreateUser(new User(7, 28, "Ada"));
```

也可以在运行时覆盖基地址，或传入自定义代理：

```csharp
using var api = RestFetchService.For<UsersApi>("https://staging.example.com").Build();
```

### 2. 使用 `partial interface` 声明 API（支持接口继承）

声明 `partial interface` 并实现 `IRestFetchApi<IUsersApi.Impl>`，源生成器会在接口内部生成嵌套实现类 `Impl`，支持继承基接口上的 `[BaseAddress]`、`[Header]`、Hook 与 HTTP 方法：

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

## 基本功能用法

### 1. HTTP 方法与基地址

支持全部标准 HTTP 动词特性：`[Get]`、`[Post]`、`[Put]`、`[Patch]`、`[Delete]`、`[Head]`、`[Options]`、`[Connect]`、`[Trace]`。

- 路径支持相对路径（如 `"/users/{id}"`）或完整绝对 URL（如 `"https://other.example.com/ping"`，此时忽略 `BaseAddress`）。
- 基地址生效优先级：**方法级 `[BaseAddress]` > 运行时 `Client.BaseAddress` > 类型级 `[BaseAddress]`**。

### 2. 参数映射：`[Param]`、`[Query]`、`[Header]`、`[Metadata]`、`[Body]`

请求方法的每个参数都必须显式标注角色特性，**只有 `CancellationToken` 允许免注解**；同一参数允许叠加多个角色特性（例如 `[Param][Metadata("uid")] int id`）：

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

- **`[Param]`**：替换路径模板中的 `{placeholder}`；支持指定别名 `[Param("tenant")]`、嵌套属性路径 `{order.Id}`，默认自动 URL 编码（可通过 `UrlEncode = false` 关闭）。
- **`[Query]`**：默认使用参数名作为键，可通过 `[Query("q")]` 指定别名；支持标量、数组、`IEnumerable<T>`、`IEnumerable<KeyValuePair<string, T>>`、`QueryString`、`FastQueryString`；`ValueOnly = true` 可仅输出值片段；静态路径中已有的 `?fixed=1` 会自动用 `&` 衔接动态参数。
- **`[Header]`**：
  - 类型级 / 方法级为静态请求头，方法级覆盖类型级同名头，传 `null`（`[Header("X-Key", null)]`）可显式取消继承的静态头。
  - 参数级支持 `[Header("X-Token")] string? token`、`MediaTypeHeaderValue` 或无参 `[Header] IEnumerable<KeyValuePair<string, string>>? headers`。
- **`[Metadata]`**：写入 `ApiContext.Metadata` 供 Hook / 代理使用（**不会作为 HTTP Header 发送**）；在默认 `HttpClientProxy` 中同步写入 `HttpRequestMessage.Options`。

### 3. 请求体 `[Body]`、重试复用 `JsonBody<T>` 与文件上传

每个请求方法最多声明一个 `[Body]` 参数。使用默认 `[Body]` 时，源生成器会根据参数类型自动路由到对应的内置转换器，也可通过 `[Body<TSerializer>]` 显式指定：

```csharp
[BaseAddress("https://api.example.com")]
public sealed partial class ContentApi: IRestFetchApi<ContentApi> {
	// 默认路由为 RequestBodySerializer.Json (流式 JsonContent)
	[Post("/users")]
	public partial Task<User?> CreateUser([Body(JsonContext = typeof(AppJsonContext))] User user);

	// 显式指定内存缓冲 JSON 序列化 (带 Content-Length)
	[Post("/users/buffered")]
	public partial Task<User?> CreateBuffered(
		[Body<RequestBodySerializer.JsonBuffered>(JsonContext = typeof(AppJsonContext))] User user);

	// JsonBody<T>: 首次发送时延迟序列化到 ArrayPool<byte>, 重试时直接复用缓冲且自动归还
	[Put("/users/{id}")]
	[Retry(3)]
	public partial Task<User?> UpdateUser(
		[Param] int id,
		[Body(JsonContext = typeof(AppJsonContext))] JsonBody<User> user);

	// 表单提交 (application/x-www-form-urlencoded)
	[Post("/oauth/token")]
	public partial Task<string> ExchangeToken(
		[Body<RequestBodySerializer.Form>] Dictionary<string, string?> form);

	// 异步可重放流工厂 (支持重试时每次重新打开 Stream)
	[Post("/blobs")]
	[Retry(2, AllowUnsafeHttpMethod = true)]
	public partial Task<string> UploadStream([Body] IStreamFactory streamFactory);

	// Multipart 文件上传 (RestFetchFileInfo 为 FileInfo 附加表单字段名、文件名与可选 ContentType)
	// 构造方式: new RestFetchFileInfo("file", fileInfo.Name, fileInfo, "image/png") 或 new RestFetchFileInfo(fileInfo, "image/png")
	[Post("/files")]
	public partial Task<string> UploadFile(
		[Body<RequestBodySerializer.MultipartFormData>] RestFetchFileInfo file);
}
```

> **`JsonBody<T>` 所有权与构造提示**：`JsonBody<T>` 同时提供 `JsonBody(T value)`、`JsonBody(ReadOnlySpan<byte> utf8Json)` 以及从 `T` 的隐式转换（可直接传入 `await api.UpdateUser(1, user)`，或显式写成 `new JsonBody<User>(user)`；避免嵌套目标类型 `new(new(...))` 引发 `CS0121`）。请求方法默认接管其所有权并在请求结束时归还池化缓冲区，**切勿在外部再用 `using` 包裹或跨请求复用同一个 `JsonBody<T>` 实例**。

### 4. 响应类型与反序列化

RestFetch 根据方法返回类型自动选择内置反序列化器（支持 `Task`、`ValueTask`、`Task<T>`、`ValueTask<T>`、`IAsyncEnumerable<T>`、`IObservable<T>`）：

| 返回载荷类型 | 行为说明 |
|---|---|
| `Task` / `ValueTask` | 不反序列化响应体，自动校验状态码并释放响应 |
| `string` | 读取纯文本响应体（204/空体返回 `""`） |
| `byte[]` | 读取原始二进制字节数组（支持任意 `Content-Type`，204/空体返回空数组 `[]`；底层响应在返回前自动释放，无需调用方 `Dispose`） |
| `T`（自定义 POCO/Record） | 按 `application/json` / `*+json` 反序列化；**非空返回类型若遇 `204` 或 `null` 抛出 `ReturnTypeException`**（可用 `Task<T?>` 或 `[Response(SkipNullableCheck = true)]` 放行） |
| `JsonNode` / `JsonDocument` | 解析为 DOM（**`JsonDocument` 由调用方负责 `Dispose`**） |
| `Stream` | 返回 `ResponseStream`（调用方释放流时自动一并释放底层 `HttpResponseMessage`） |
| `HttpResponseMessage` | 返回原始响应对象，**自动跳过 `IExceptionFactory`**，关联的 `HttpRequestMessage` 与 `HttpContent` 一并豁免释放，由调用方负责释放 |
| `ApiResponse<T>` | 返回包含 `StatusCode`、`ReasonPhrase`、`Url`、`Content` 与只读 `Headers` 快照的包装对象（底层响应在返回前即释放） |

如需允许非 2xx 状态码进入正常反序列化流程，可在类或方法上标注 `[AllowAnyStatusCode]`；如需自定义解析器，可实现 `IResponseBodyDeserializer<TResponse, TResult>` 并通过 `[Response<TDeserializer>]` 挂载。

### 5. SSE 流式响应与 `IObservable<T>`

返回 `IAsyncEnumerable<T>` 时为**冷流（延迟执行）且单次消费**（二次迭代抛出 `InvalidOperationException`），并在迭代完成、提前 `break` 或异常退出时自动释放底层响应与流：

```csharp
using System.Net.ServerSentEvents;
using RestFetch.WebUtilities;

[BaseAddress("https://api.example.com")]
public sealed partial class StreamApi: IRestFetchApi<StreamApi> {
	// 自动按 Content-Type 路由: text/event-stream 走 SSE, application/json 走 JSON 数组流
	[Get("/chat/completions")]
	[Response(JsonContext = typeof(AppJsonContext))]
	public partial IAsyncEnumerable<User?> StreamTokens(CancellationToken cancellationToken = default);

	// 携带完整 SSE 元数据 (Id / Event / Retry / Data), 并自定义单条解析失败时的处理策略
	[Get("/events")]
	[OnSseEventError<MySseErrorHandler>]
	[Response(JsonContext = typeof(AppJsonContext))]
	public partial IAsyncEnumerable<SseEvent<User?>> WatchEvents(CancellationToken cancellationToken = default);

	// 响应式推流包装 (Subscribe 时发起请求, Dispose 订阅即取消请求)
	[Get("/events")]
	[Response(JsonContext = typeof(AppJsonContext))]
	public partial IObservable<User?> ObserveEvents();
}
```

- `SseEvent<T>`、`SseEvent`（纯字符串数据）和 BCL `SseItem<T>` 均开箱即用。
- `IOnSseEventError.OnSseEventError(...)` 返回 `true` 时跳过损坏事件继续消费（默认行为），返回 `false` 时中止流并转交 `IOnError`。

### 6. 生命周期 Hook

所有 Hook 均为无状态 `static abstract` 接口实现（零实例分配、零虚调用），可挂载在类/接口或方法级（方法级覆盖类型级）：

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

- 在重试场景下，`BeforeSend` 与 `AfterResponse` 在**每次尝试**都会执行，且每次重试开始前会自动回滚上一次尝试对 `context.Url` 和 `context.Headers` 的修改（例如重算签名时间戳不会重复追加参数）。
- `BeforeSend` / `AfterResponse` 中创建的临时 `IDisposable` 可调用 `resourceManager.TakeOwnership(...)` 托管给当前尝试作用域自动释放。

### 7. 重试与超时（Polly v8）

可在编译期通过 `[Retry]` / `[Timeout]` 声明，也可在运行期 `.Build()` 前覆盖或精细调整：

```csharp
[BaseAddress("https://api.example.com")]
[Retry(MaxRetryAttempts = 3, Delay = 0.5, MaxDelay = 5, UseJitter = true, BackoffType = Polly.DelayBackoffType.Exponential)]
[Timeout(AttemptTimeout = 2, TotalTimeout = 10)]
public sealed partial class ResilientApi: IRestFetchApi<ResilientApi> {
	[Get("/users/{id}")]
	public partial Task<User?> GetUser([Param] int id, CancellationToken ct = default);

	// 对非幂等 POST 显式放行重试, 并使用可重放的 JsonBody<T>
	[Post("/users")]
	[Retry(2, Delay = 0.2, AllowUnsafeHttpMethod = true)]
	public partial Task<User?> CreateUser([Body(JsonContext = typeof(AppJsonContext))] JsonBody<User> user);

	// 局部关闭继承的重试策略
	[Get("/fast-fail")]
	[Retry(Ignore = true)]
	public partial Task<string> FastFail();
}
```

运行时覆盖配置（`Add*For(nameof(...))` 可定向覆盖单个方法，也支持传入原生 Polly `RetryStrategyOptions<T>` / `TimeoutStrategyOptions` / `ResiliencePipeline<T>`）：

```csharp
using var api = RestFetchService.For<ResilientApi>()
	.AddRetryFor(nameof(ResilientApi.GetUser), new RetryOptions<HttpResponseMessage>(MaxRetryAttempts: 5, Delay: 0.2))
	.AddTimeout(new TimeoutOptions(AttemptTimeout: 3, TotalTimeout: 15))
	.Build();
```

内置默认安全与调度保障：
- **默认拒绝非幂等动词**（`POST` / `PATCH` / `CONNECT`）与**不可重放请求体**（`Stream` 永不允许；`HttpContent`/`HttpRequestMessage` 需 `AllowUnsafeRequestBody = true`），违规则前置抛出 `RestFetchRetryException`。
- **尊重服务端 `Retry-After` 响应头**：当 `Retry-After > MaxDelay` 或 `TotalTimeout` 剩余预算不足以等待退避时间时，立即放弃重试并将响应交由 `IExceptionFactory`。
- **零配置零开销**：未配置重试/Polly 超时的方法走直连快速路径，完全不触碰 Polly 管道与 `ResilienceContextPool`。

### 8. 配置 `HttpClientProxy` 与自定义传输层

通过 `HttpClientProxyOptions`（C# 15 `union`）配置自定义 `HttpMessageHandler`、`Func<HttpClient>` 及全局 `SerializerOptions` / `DeserializerOptions`：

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
// 传入外部 proxy 时默认 sharedClient = true, api.Dispose() 不会释放外部 proxy
using var api = RestFetchService.For<UsersApi>(proxy).Build();
```

如需完全替换底层传输（包括使用非 `HttpResponseMessage` 的自定义响应类型），实现 `IHttpClientProxy<TMyProxy, TMyResponse>` 并在代理类上标注 `[TransportDefaults(...)]`（或在 API 组上标注 `[HttpClientProxy<TMyProxy>]`）即可零样板接入。

#### 官方原生 Rust 传输层：`RestFetch.Transport.Hyper` 与 `RestFetch.Transport.Impersonate`

两个官方原生传输包均标注了 `[TransportDefaults]`，切换传输引擎只需一行 `[HttpClientProxy<...>]`，所有 `Task<T>`、`Task<string>`、`Task<byte[]>`、`Task<ApiResponse<T>>`、`Task<Stream>`、`IAsyncEnumerable<SseEvent<T>>` 与 `[Retry]` / `[Timeout]` 均开箱即用：

```csharp
using RestFetch;
using RestFetch.Transport.Hyper;
using RestFetch.Transport.Impersonate;

// 1) 轻量高并发：Rust hyper 1.x + rustls（零拷贝 BodySpan 反序列化 + 拉模式流式背压）
[BaseAddress("https://api.example.com")]
[HttpClientProxy<HyperProxy>]
public sealed partial class FastUsersApi: IRestFetchApi<FastUsersApi, HyperResponse> {
	[Get("/users/{id}")]
	[Response(JsonContext = typeof(AppJsonContext))]
	public partial Task<User?> GetUser([Param] int id, CancellationToken ct = default);
}

using var hyperApi = RestFetchService<HyperResponse>.For<FastUsersApi>().Build();

// 2) 浏览器 TLS/HTTP2 指纹模拟：Rust wreq + BoringSSL（默认 Chrome 149，支持 Chrome/Edge/Firefox/Safari/Opera/OkHttp）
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

> 两个原生包使用独立的 C-ABI 符号前缀（`rf_hyper_*` 与 `rf_imp_*`），可在同一 .NET 进程内无冲突共存。详见 [RestFetch.Transport.Hyper README](./src/RestFetch.Transport.Hyper/README-zh.md) 与 [RestFetch.Transport.Impersonate README](./src/RestFetch.Transport.Impersonate/README-zh.md)。

### 9. 依赖注入（`RestFetch.Extensions` 与原生传输 Keyed DI）

所有 `Add*` 扩展方法均遵循 .NET 标准 **Last-Write-Wins（覆盖语义）**，可安全在测试宿主（如 `ConfigureTestServices`）中覆写而不产生配置脑裂；仅显式命名为 `TryAddDefault*` 的方法采用幂等注册：

```csharp
using Microsoft.Extensions.DependencyInjection;
using RestFetch.Extensions;
using RestFetch.Transport.Hyper;
using RestFetch.Transport.Impersonate;

// 1) 默认 HttpClientProxy + IHttpClientFactory（支持非 Keyed 与现代 Keyed 注册）
services.AddRestFetchApi<UsersApi>(
	baseAddress: "https://api.example.com",
	configure: (api, proxy) => {
		api.AddTimeout(new TimeoutOptions(AttemptTimeout: 5, TotalTimeout: 20));
	})
	.ConfigureHttpClient(client => client.DefaultRequestHeaders.Add("X-Env", "prod"));

// 如需按纯契约接口注入 (注意: TApi 不能继承含 static abstract 的 IRestFetchApi<,>)
services.AddRestFetchApi<IUsersContract, UsersApi>("https://api.example.com");

// Keyed 注册（如多区域/多租户客户端）
services.AddKeyedRestFetchApi<IUsersContract, UsersApi>("eu-west", baseAddress: "https://eu.api.example.com");

// 2) 原生 Hyper 传输层 Keyed DI：多 API 默认共享同一 Tokio runtime 与连接池，各自 BaseAddress 独立隔离
services.AddHyperTransport(o => o.MaxIdleConnectionsPerHost = 128);
services.AddHyperRestFetchApi<FastUsersApi>(baseAddress: "https://api.example.com");
services.AddKeyedHyperTransport("internal-proxy", o => o.ProxyAddress = "http://127.0.0.1:8080");
services.AddKeyedHyperRestFetchApi<FastUsersApi>("proxied", baseAddress: "https://internal.example.com", transportKey: "internal-proxy");

// 3) 浏览器指纹传输层 Keyed DI：按 Profile / Proxy / CookieStore 隔离独立传输池
services.AddKeyedImpersonateTransport("chrome-us", o => {
	o.Profile = BrowserProfile.Chrome149;
	o.Platform = BrowserPlatform.Windows;
	o.EnableCookieStore = true;
});
services.AddKeyedImpersonateRestFetchApi<BrowserApi>("us-crawler", transportKey: "chrome-us");
```

### 10. Native AOT、裁剪与默认 JSON 策略

- 为所有涉及 JSON 序列化/反序列化的方法显式提供 `[Body(JsonContext = typeof(...))]` 与 `[Response(JsonContext = typeof(...))]`（未提供时源生成器会发出 `RestFetch0100` Info 提示）。
- **双默认 `JsonSerializerOptions` 隔离**：
  - 传入 `JsonContext` 时，走 `RequestBodySerializer.DefaultAotOptions` / `ResponseBodyDeserializer.DefaultAotOptions` + `JsonOptionsCache` 双单层快速路径（零反射、CamelCase、忽略 null 写入、保留中日韩 CJK 字符不转义，反序列化内置全部 12 种 `EmptyStringTo*Converter` 将 `""` 转为 `null`）。
  - 未传入 `JsonContext` 时，在 JIT 环境下自动按需回退反射路径（并附加 `JsonStringEnumConverter`）；在 Native AOT（`JsonSerializerIsReflectionEnabledByDefault=false`）下反射默认配置会被 ILLink 彻底裁剪，且运行时立即抛出带修复指引的 `InvalidOperationException`。

### 11. 从 OpenAPI 3.0 / 3.1 生成客户端（`rfapi` / `RestFetch.OpenApi`）

无需手写 DTO、`JsonSerializerContext` 与 API 声明，使用官方 Native AOT 工具 `rfapi` 或 MSBuild 编译前置集成直接从 OpenAPI JSON/YAML（兼容 Swagger 2.0）生成零反射 RestFetch 客户端：

```bash
dotnet tool install -g RestFetch.OpenApi.Cli

# 单文件/目录直出（支持远程 URL、鉴权头 ${ENV_VAR} 展开、Tag/Path 过滤与 DTO Tree-shaking）
rfapi generate -i ./openapi.yaml -o ./Generated -n MyApp.Clients --include-tag Pets --no-unused-schemas --clean

# 或初始化多客户端项目配置 rfapi.json（JSONC 注释/尾逗号）后一键批量生成
rfapi init
rfapi generate
```

- **现代 OpenAPI 3.0 / 3.1 完整映射**：支持 `allOf` 组合展平、`discriminator` STJ AOT 多态（`[JsonPolymorphic]` / `[JsonDerivedType]`）、无 `discriminator` 联合与 OpenAPI 3.1 多类型 Schema 自动映射为 **C# 15 `union`**（多对象分支自动附加 `JsonUnionTypeStructuralClassifier`）、`text/event-stream` SSE 流（`IAsyncEnumerable<SseEvent<T?>>`）、`multipart/form-data` 上传（`RestFetchFileInfo[]`）以及可选 `Task<ApiResponse<T?>>` 包装。
- **工业级真实规范验证**：已通过 **GitHub REST API（13.62 MB / 8,003 文件 / 1,281 端点，含线上实调）** 与 **OpenAI OpenAPI 3.1（1,280 文件 / 148 端点）** 全量零反射编译 `0 Warning(s), 0 Error(s)` 压测。
- **MSBuild 增量集成**：在 `.csproj` 中引入 `<PackageReference Include="RestFetch.OpenApi" PrivateAssets="all" />` 并声明 `<RestFetchOpenApi Include="openapi.yaml" Namespace="MyApp.Clients" IncludeTags="Pets" IncludeUnusedSchemas="false" />`，即可在 `dotnet build` 编译前自动增量生成并无缝喂给 `RestFetch.SourceGenerator` 与 `System.Text.Json` 源生成。
- 支持 `rfapi completion bash|zsh|fish|powershell` 自动补全；也可直接引用 [RestFetch.OpenApi](./src/RestFetch.OpenApi/README-zh.md) 编程调用。详见 [CLI 使用说明](./src/RestFetch.OpenApi.Cli/README-zh.md) 与 [OpenAPI 边缘情况与实战踩坑手册](./docs/zh-cn/OpenApi-Edge-Cases-and-Pitfalls.md)。

---

## 文档与参考

- **[完整 API 参考手册（API.md）](./docs/zh-cn/API.md)** — 全部 Attribute、选项默认值、Hook/序列化器契约、异常体系、原生传输层、`RestFetch.WebUtilities` 与编译期诊断码
- **[AI Agent Skill（skills/restfetch）](./skills/restfetch/SKILL.md)** — 遵循 `agentskills.io` 规范的英文 Agent Skill（渐进披露参考手册，涵盖核心 API、原生传输层、OpenAPI 生成与 `RestFetch.WebUtilities`）
- **[贡献者与构建发布指南（CONTRIBUTING.md）](./CONTRIBUTING.md)** — 各子项目工具链 Requirements、开发/测试/打包命令参数、Lockfile 管理与多平台发布流程
- **[原生 Rust 传输层：RestFetch.Transport.Hyper](./src/RestFetch.Transport.Hyper/README-zh.md)** 与 **[RestFetch.Transport.Impersonate](./src/RestFetch.Transport.Impersonate/README-zh.md)**
- **[原生传输层架构决策、指纹实测与踩坑记录](./docs/zh-cn/Native-Transports-Decisions-and-Pitfalls.md)** — Hyper vs Impersonate 方案 B 选型、`[TransportDefaults]`、Keyed DI、线上 JA4/Akamai H2 对比与 9 类实战踩坑
- **[Rust Hyper FFI PoC 与性能评估报告](./docs/zh-cn/Hyper-Transport-PoC-Report.md)** — Hyper FFI 对标 `SocketsHttpHandler` 的 BenchmarkDotNet 实测结论
- **[OpenAPI 代码生成引擎（RestFetch.OpenApi）](./src/RestFetch.OpenApi/README-zh.md)** 与 **[CLI 工具（rfapi）](./src/RestFetch.OpenApi.Cli/README-zh.md)**
- **[OpenAPI 边缘情况与实战踩坑手册](./docs/zh-cn/OpenApi-Edge-Cases-and-Pitfalls.md)** — GitHub / OpenAI 全量压测踩坑、C# 15 `union` / STJ / AOT 与 MSBuild 打包避坑指南
- **[HTTP 请求库设计文档](./docs/zh-cn/HTTP请求库设计文档.md)** — 完整架构设计与执行契约
- **[架构决策记录（ADR）](./docs/zh-cn/adr/)** 与 **[领域术语表](./docs/zh-cn/GLOSSARY.md)**
- **[性能基准测试报告](./docs/zh-cn/Benchmark-Report.md)** — 对标 Refit 17.0.0 纯源生成器与裸 `HttpClient` 的 6 路径实测
- **[URL 编解码基准报告](./docs/zh-cn/UrlCodec-Benchmark-Report.md)** — 6 种 URL Encode/Decode 实现对比与选型依据
- **[示例代码](./src/RestFetch.Examples/)** — 涵盖各核心特性的独立运行示例
