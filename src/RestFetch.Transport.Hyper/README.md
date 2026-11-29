# RestFetch.Transport.Hyper

High-performance native HTTP/1.1, HTTP/2, and TLS (`rustls`) transport for [RestFetch](https://github.com/TeyvatNoah/RestFetch), backed by Rust `hyper 1.x`.

## Highlights

- **Zero-Copy Buffered Hot Path**: Deserializes JSON directly from Rust native `Bytes` memory (`HyperResponse.BodySpan`), cutting managed heap allocations by **66%–77%** and Gen0 GC pressure by up to **75%** compared to `SocketsHttpHandler`.
- **Zero-Boilerplate Integration**: `HyperProxy` declares `[TransportDefaults(...)]`, so switching an API group requires only `[HttpClientProxy<HyperProxy>]` and `IRestFetchApi<TSelf, HyperResponse>`.
- **Full RestFetch Feature Parity**: Supports `Task<T>`, `Task<string>`, `Task<Stream>`, `Task<ApiResponse<T>>`, `Task<JsonNode>`, `Task<JsonDocument>`, pull-based streaming SSE (`IAsyncEnumerable<SseEvent<T>>`), `[Retry]`, `[Timeout]`, automatic `gzip`/`deflate`/`br` decompression, redirects, HTTP/HTTPS proxy tunneling, and generation-safe cross-FFI `CancellationToken` cancellation.
- **Native AOT & Multi-RID Ready**: Zero runtime reflection when paired with `System.Text.Json` source generation; bundles native libraries for `win-x64`, `linux-x64`, `linux-arm64`, and `osx-arm64`.

## Quick Start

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

## Custom Client Options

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
