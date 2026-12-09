# RestFetch.Transport.Hyper

[English](./README.md) | 简体中文

面向 [RestFetch](https://github.com/TeyvatNoah/RestFetch) 的高性能原生 HTTP/1.1、HTTP/2 与 TLS（`rustls`）传输层，底层由 Rust `hyper 1.x` 驱动。

## 核心亮点

- **零拷贝缓冲热路径**：直接基于 Rust 原生 `Bytes` 内存（`HyperResponse.BodySpan`）执行 JSON 反序列化，相比 `SocketsHttpHandler` 将托管堆分配降低 **66%–77%**，Gen0 GC 压力降低最高 **75%**。
- **零样板接入**：`HyperProxy` 内置 `[TransportDefaults(...)]` 标注，切换 API 组传输层仅需声明 `[HttpClientProxy<HyperProxy>]` 与 `IRestFetchApi<TSelf, HyperResponse>`。
- **完整 RestFetch 特性对齐**：完整支持 `Task<T>`、`Task<string>`、`Task<byte[]>`、`Task<Stream>`、`Task<ApiResponse<T>>`、`Task<JsonNode>`、`Task<JsonDocument>`、拉模式流式 SSE（`IAsyncEnumerable<SseEvent<T>>`）、`[Retry]`、`[Timeout]`、`gzip`/`deflate`/`br` 自动解压、重定向、HTTP/HTTPS 代理隧道以及代际安全的跨 FFI `CancellationToken` 取消。
- **Native AOT 与多 RID 开箱即用**：配合 `System.Text.Json` 源生成实现零运行时反射；内置 `win-x64`、`linux-x64`、`linux-arm64` 与 `osx-arm64` 预编译原生库。

## 快速开始

```csharp
using RestFetch;
using RestFetch.Transport.Hyper;

[HttpClientProxy<HyperProxy>]
[BaseAddress("https://api.example.com")]
public sealed partial class UsersApi: IRestFetchApi<UsersApi, HyperResponse> {
	[Get("/users/{id}")]
	[Response(typeof(AppJsonContext))]
	public partial Task<User> GetUserAsync([Param] int id, CancellationToken ct = default);

	[Post("/users")]
	[Response(typeof(AppJsonContext))]
	public partial Task<User> CreateUserAsync(
		[Body(typeof(AppJsonContext))] User user,
		CancellationToken ct = default);
}

using var api = UsersApi.Create().Build();
var user = await api.GetUserAsync(42);
```

## 自定义客户端配置

```csharp
using var proxy = new HyperProxy(new HyperClientOptions {
	HttpVersionMode = HyperHttpVersionMode.Auto,
	AutomaticDecompression = true,
	AllowAutoRedirect = true,
	ConnectTimeout = TimeSpan.FromSeconds(5),
	ProxyAddress = "http://127.0.0.1:8080"
}) {
	BaseAddress = "https://api.example.com"
};

using var api = UsersApi.Create(sharedClient: false, proxy).Build();
```

## 依赖注入（Keyed Services）

```csharp
using Microsoft.Extensions.DependencyInjection;
using RestFetch.Transport.Hyper;

// 多个 API 共享同一底层 Tokio runtime 与连接池，同时各自保持独立的 BaseAddress：
// 注意：按接口注册时，TApi 必须为不继承 IRestFetchApi<,> 的纯契约接口（避免触发 C# CS8920）。
services.AddHyperTransport(opts => {
	opts.ConnectTimeout = TimeSpan.FromSeconds(5);
	opts.DefaultUserAgent = "MyService/1.0";
});
services.AddHyperRestFetchApi<IUsersContract, UsersApi>(baseAddress: "https://users.example.com");
services.AddHyperRestFetchApi<BillingApi>(baseAddress: "https://billing.example.com");

// 或隔离独立的 Keyed 传输池（例如代理 / 自定义 TLS）：
services.AddKeyedHyperTransport("proxied", opts => opts.ProxyAddress = "http://127.0.0.1:8080");
services.AddKeyedHyperRestFetchApi<IUsersContract, UsersApi>(
	serviceKey: "users-proxied",
	baseAddress: "https://users.example.com",
	transportKey: "proxied");
```
