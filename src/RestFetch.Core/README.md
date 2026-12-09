# RestFetch.Core

English | [简体中文](./README-zh.md)

**RestFetch.Core** is the primary NuGet package for [RestFetch](https://github.com/TeyvatNoah/RestFetch) — a declarative C# HTTP client library powered by Roslyn incremental source generation, designed from the ground up for **Native AOT**, **Full IL Trimming**, and **near-zero-allocation hot paths**.

Installing `RestFetch.Core` transitively brings in `RestFetch.Common`, `RestFetch.SourceGenerator`, and `RestFetch.WebUtilities`.

## Installation

```shell
dotnet add package RestFetch.Core
```

## Highlights

- **Compile-Time Source Generation & Native AOT**: Generates strongly typed, statically dispatched request pipelines with zero runtime reflection (`PublishAot=true`, `TrimMode=full`, `JsonSerializerIsReflectionEnabledByDefault=false`).
- **High-Performance Hot Paths**: Static generic dispatch, `ZString` / `IQueryStringAppender<T>` zero-allocation query building, copy-on-write `HeaderCollection`, `JsonBody<T>` pooled serialization, and SIMD-accelerated SSE parsing.
- **Built-In Polly v8 Resilience**: Supports declarative `[Retry]` / `[Timeout]` (separating per-attempt `AttemptTimeout` and end-to-end `TotalTimeout`), non-idempotent method and non-replayable body guards, and `Retry-After` header parsing.
- **Transport-Agnostic**: Uses `HttpClientProxy` by default and seamlessly swaps to native Rust transports (`RestFetch.Transport.Hyper`, `RestFetch.Transport.Impersonate`) or custom `IHttpClientProxy<TSelf, TResponse>` implementations.
- **First-Class Streaming & SSE**: Native support for `byte[]`, `Stream`, `IAsyncEnumerable<T>` (JSON streams & SSE), `SseEvent<T>`, `SseItem<T>`, `ApiResponse<T>`, `JsonNode`, `JsonDocument`, and lifecycle hooks (`[BeforeSend]`, `[AfterResponse]`, `[OnSuccess]`, `[OnError]`, `[ExceptionFactory]`).

## Quick Start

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

## Related Packages & Documentation

- **Dependency Injection**: [RestFetch.Extensions](https://www.nuget.org/packages/RestFetch.Extensions)
- **Native Rust Transports**: [RestFetch.Transport.Hyper](https://www.nuget.org/packages/RestFetch.Transport.Hyper) · [RestFetch.Transport.Impersonate](https://www.nuget.org/packages/RestFetch.Transport.Impersonate)
- **OpenAPI 3.0 / 3.1 Code Generation**: [RestFetch.OpenApi](https://www.nuget.org/packages/RestFetch.OpenApi) · [RestFetch.OpenApi.Cli (`rfapi`)](https://www.nuget.org/packages/RestFetch.OpenApi.Cli)
- **Full Documentation**: [Repository README](https://github.com/TeyvatNoah/RestFetch/blob/main/README.md) · [API Reference](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/en-us/API.md) · [Benchmarks](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/en-us/Benchmark-Report.md)
