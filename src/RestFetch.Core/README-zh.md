# RestFetch.Core

[English](./README.md) | 简体中文

**RestFetch.Core** 是 [RestFetch](https://github.com/TeyvatNoah/RestFetch) 的主 NuGet 包——一个基于 Roslyn 增量源生成器的声明式 C# HTTP 客户端库，专为 **Native AOT**、**Full IL Trimming** 以及**近零额外分配热路径**而设计。

安装 `RestFetch.Core` 会自动传递引入 `RestFetch.Common`、`RestFetch.SourceGenerator` 与 `RestFetch.WebUtilities`。

## 安装

```shell
dotnet add package RestFetch.Core
```

## 核心特性

- **编译期源生成与 Native AOT 零反射**：编译期生成强类型、静态分发的请求管道，全面通过 `PublishAot=true`、`TrimMode=full` 与 `JsonSerializerIsReflectionEnabledByDefault=false` 验证。
- **极致热路径性能**：静态泛型分发、`ZString` / `IQueryStringAppender<T>` 零分配 Query 拼接、`HeaderCollection` Copy-on-Write、`JsonBody<T>` 池化序列化与 SIMD 硬件加速 SSE 解析。
- **内置 Polly v8 弹性管道**：原生支持声明式 `[Retry]` / `[Timeout]`（区分单次 `AttemptTimeout` 与全局 `TotalTimeout`）、非幂等方法与不可重放请求体防线以及 `Retry-After` 响应头解析。
- **传输层完全解耦**：默认内置 `HttpClientProxy`，可零样板切换至原生 Rust 传输层（`RestFetch.Transport.Hyper`、`RestFetch.Transport.Impersonate`）或自定义 `IHttpClientProxy<TSelf, TResponse>` 实现。
- **一等流式与 SSE 支持**：原生支持 `byte[]`、`Stream`、`IAsyncEnumerable<T>`（JSON 流 / SSE）、`SseEvent<T>`、`SseItem<T>`、`ApiResponse<T>`、`JsonNode`、`JsonDocument` 与全生命周期静态 Hook（`[BeforeSend]`、`[AfterResponse]`、`[OnSuccess]`、`[OnError]`、`[ExceptionFactory]`）。

## 快速开始

```csharp
using System.Text.Json.Serialization;
using RestFetch;

public sealed record User(int Id, string Name);

[JsonSerializable(typeof(User))]
public sealed partial class AppJsonContext: JsonSerializerContext;

[BaseAddress("https://api.example.com")]
[Retry(MaxRetryAttempts = 3, Delay = 0.5)]
[Timeout(AttemptTimeout = 5, TotalTimeout = 15)]
public sealed partial class UsersApi: IRestFetchApi<UsersApi> {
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

## 相关包与文档

- **依赖注入集成**：[RestFetch.Extensions](https://www.nuget.org/packages/RestFetch.Extensions)
- **原生 Rust 传输层**：[RestFetch.Transport.Hyper](https://www.nuget.org/packages/RestFetch.Transport.Hyper) · [RestFetch.Transport.Impersonate](https://www.nuget.org/packages/RestFetch.Transport.Impersonate)
- **OpenAPI 3.0 / 3.1 代码生成**：[RestFetch.OpenApi](https://www.nuget.org/packages/RestFetch.OpenApi) · [RestFetch.OpenApi.Cli (`rfapi`)](https://www.nuget.org/packages/RestFetch.OpenApi.Cli)
- **完整文档**：[项目主页](https://github.com/TeyvatNoah/RestFetch/blob/main/README-zh.md) · [API 参考手册](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/zh-cn/API.md) · [性能基准报告](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/zh-cn/Benchmark-Report.md)
