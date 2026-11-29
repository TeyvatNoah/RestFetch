using System.Net;

using BenchmarkDotNet.Attributes;

using RestFetch.Transport.Hyper;

namespace RestFetch.Benchmarks;

/// <summary>
/// 正式包 RestFetch.Transport.Hyper 零样板接入示例（依赖 [TransportDefaults] 自动绑定所有默认处理器）。
/// </summary>
[HttpClientProxy<HyperProxy>]
[Header("X-Static", "static-val")]
public sealed partial class HyperLoopbackApi: IRestFetchApi<HyperLoopbackApi, HyperResponse> {
	[Get("/users/{id}")]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial Task<BenchmarkUser> GetUserAsync([Param] int id, CancellationToken cancellationToken = default);

	[Post("/users")]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial Task<BenchmarkUser> CreateUserAsync(
		[Body(JsonContext = typeof(BenchmarkJsonContext))] BenchmarkUser user,
		CancellationToken cancellationToken = default);

	[Get("/large")]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial Task<List<BenchmarkUser>> GetLargeUsersAsync(CancellationToken cancellationToken = default);
}

[Header("X-Static", "static-val")]
public sealed partial class SocketsLoopbackApi: IRestFetchApi<SocketsLoopbackApi> {
	[Get("/users/{id}")]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial Task<BenchmarkUser> GetUserAsync([Param] int id, CancellationToken cancellationToken = default);

	[Post("/users")]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial Task<BenchmarkUser> CreateUserAsync(
		[Body(JsonContext = typeof(BenchmarkJsonContext))] BenchmarkUser user,
		CancellationToken cancellationToken = default);

	[Get("/large")]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial Task<List<BenchmarkUser>> GetLargeUsersAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// 让 SocketsHttpHandler 走 HTTP/2 h2c (prior knowledge) 的薄包装，确保与 Hyper http2_only 公平对比。
/// </summary>
internal sealed class ForceHttp2Handler(HttpMessageHandler inner): DelegatingHandler(inner) {
	protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
		request.Version = HttpVersion.Version20;
		request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
		return base.SendAsync(request, cancellationToken);
	}
}

[MemoryDiagnoser]
[BenchmarkCategory("HyperTransport", "SingleRequest")]
public class HyperVsSocketsSingleRequestBenchmark: IDisposable {
	private NativeBenchServer _server = null!;
	private SocketsLoopbackApi _socketsH1 = null!;
	private SocketsLoopbackApi _socketsH2 = null!;
	private HyperLoopbackApi _hyperH1 = null!;
	private HyperLoopbackApi _hyperH2 = null!;
	private HttpClientProxy _socketsH1Proxy = null!;
	private HttpClientProxy _socketsH2Proxy = null!;
	private HyperProxy _hyperH1Proxy = null!;
	private HyperProxy _hyperH2Proxy = null!;
	private readonly BenchmarkUser _payload = new(114514, 25, "restfetch-benchmark-user");

	[GlobalSetup]
	public void Setup() {
		_server = new NativeBenchServer();
		var baseAddr = _server.BaseAddress;

		var h1Handler = new SocketsHttpHandler {
			UseProxy = false,
			UseCookies = false,
			AutomaticDecompression = DecompressionMethods.None,
			MaxConnectionsPerServer = 128
		};
		_socketsH1Proxy = new HttpClientProxy(h1Handler) { BaseAddress = baseAddr };
		_socketsH1 = RestFetchService.For<SocketsLoopbackApi>(_socketsH1Proxy).Build();

		var h2Handler = new ForceHttp2Handler(new SocketsHttpHandler {
			UseProxy = false,
			UseCookies = false,
			AutomaticDecompression = DecompressionMethods.None,
			EnableMultipleHttp2Connections = true
		});
		_socketsH2Proxy = new HttpClientProxy(h2Handler) { BaseAddress = baseAddr };
		_socketsH2 = RestFetchService.For<SocketsLoopbackApi>(_socketsH2Proxy).Build();

		_hyperH1Proxy = new HyperProxy(new HyperClientOptions {
			WorkerThreads = 2,
			HttpVersionMode = HyperHttpVersionMode.Http1Only,
			AutomaticDecompression = false,
			AllowAutoRedirect = false
		}) { BaseAddress = baseAddr };
		_hyperH1 = RestFetchService<HyperResponse>.For<HyperLoopbackApi>(_hyperH1Proxy).Build();

		_hyperH2Proxy = new HyperProxy(new HyperClientOptions {
			WorkerThreads = 2,
			HttpVersionMode = HyperHttpVersionMode.Http2PriorKnowledge,
			AutomaticDecompression = false,
			AllowAutoRedirect = false
		}) { BaseAddress = baseAddr };
		_hyperH2 = RestFetchService<HyperResponse>.For<HyperLoopbackApi>(_hyperH2Proxy).Build();

		// Warm up connections so pool is hot before measurements
		_socketsH1.GetUserAsync(114514).GetAwaiter().GetResult();
		_socketsH2.GetUserAsync(114514).GetAwaiter().GetResult();
		_hyperH1.GetUserAsync(114514).GetAwaiter().GetResult();
		_hyperH2.GetUserAsync(114514).GetAwaiter().GetResult();
	}

	[GlobalCleanup]
	public void Cleanup() => Dispose();

	public void Dispose() {
		_socketsH1?.Dispose();
		_socketsH2?.Dispose();
		_hyperH1?.Dispose();
		_hyperH2?.Dispose();
		_socketsH1Proxy?.Dispose();
		_socketsH2Proxy?.Dispose();
		_hyperH1Proxy?.Dispose();
		_hyperH2Proxy?.Dispose();
		_server?.Dispose();
		GC.SuppressFinalize(this);
	}

	[Benchmark(Baseline = true)]
	public Task<BenchmarkUser> SocketsH1GetSmall() => _socketsH1.GetUserAsync(114514);

	[Benchmark]
	public Task<BenchmarkUser> HyperH1GetSmall() => _hyperH1.GetUserAsync(114514);

	[Benchmark]
	public Task<BenchmarkUser> SocketsH2GetSmall() => _socketsH2.GetUserAsync(114514);

	[Benchmark]
	public Task<BenchmarkUser> HyperH2GetSmall() => _hyperH2.GetUserAsync(114514);

	[Benchmark]
	public Task<BenchmarkUser> SocketsH1PostSmall() => _socketsH1.CreateUserAsync(_payload);

	[Benchmark]
	public Task<BenchmarkUser> HyperH1PostSmall() => _hyperH1.CreateUserAsync(_payload);

	[Benchmark]
	public Task<List<BenchmarkUser>> SocketsH1GetLarge58KB() => _socketsH1.GetLargeUsersAsync();

	[Benchmark]
	public Task<List<BenchmarkUser>> HyperH1GetLarge58KB() => _hyperH1.GetLargeUsersAsync();
}

[MemoryDiagnoser]
[BenchmarkCategory("HyperTransport", "Concurrency")]
public class HyperVsSocketsConcurrencyBenchmark: IDisposable {
	private const int Concurrency = 32;

	private NativeBenchServer _server = null!;
	private SocketsLoopbackApi _socketsH1 = null!;
	private SocketsLoopbackApi _socketsH2 = null!;
	private HyperLoopbackApi _hyperH1 = null!;
	private HyperLoopbackApi _hyperH2 = null!;
	private HttpClientProxy _socketsH1Proxy = null!;
	private HttpClientProxy _socketsH2Proxy = null!;
	private HyperProxy _hyperH1Proxy = null!;
	private HyperProxy _hyperH2Proxy = null!;
	private Task<BenchmarkUser>[] _tasks = null!;

	[GlobalSetup]
	public void Setup() {
		_server = new NativeBenchServer();
		var baseAddr = _server.BaseAddress;
		_tasks = new Task<BenchmarkUser>[Concurrency];

		_socketsH1Proxy = new HttpClientProxy(new SocketsHttpHandler {
			UseProxy = false,
			UseCookies = false,
			AutomaticDecompression = DecompressionMethods.None,
			MaxConnectionsPerServer = 128
		}) { BaseAddress = baseAddr };
		_socketsH1 = RestFetchService.For<SocketsLoopbackApi>(_socketsH1Proxy).Build();

		_socketsH2Proxy = new HttpClientProxy(new ForceHttp2Handler(new SocketsHttpHandler {
			UseProxy = false,
			UseCookies = false,
			AutomaticDecompression = DecompressionMethods.None,
			EnableMultipleHttp2Connections = true
		})) { BaseAddress = baseAddr };
		_socketsH2 = RestFetchService.For<SocketsLoopbackApi>(_socketsH2Proxy).Build();

		_hyperH1Proxy = new HyperProxy(new HyperClientOptions {
			WorkerThreads = 2,
			HttpVersionMode = HyperHttpVersionMode.Http1Only,
			AutomaticDecompression = false,
			AllowAutoRedirect = false
		}) { BaseAddress = baseAddr };
		_hyperH1 = RestFetchService<HyperResponse>.For<HyperLoopbackApi>(_hyperH1Proxy).Build();

		_hyperH2Proxy = new HyperProxy(new HyperClientOptions {
			WorkerThreads = 2,
			HttpVersionMode = HyperHttpVersionMode.Http2PriorKnowledge,
			AutomaticDecompression = false,
			AllowAutoRedirect = false
		}) { BaseAddress = baseAddr };
		_hyperH2 = RestFetchService<HyperResponse>.For<HyperLoopbackApi>(_hyperH2Proxy).Build();

		// Warm up connection pools
		RunBatch(_socketsH1).GetAwaiter().GetResult();
		RunBatch(_socketsH2).GetAwaiter().GetResult();
		RunBatch(_hyperH1).GetAwaiter().GetResult();
		RunBatch(_hyperH2).GetAwaiter().GetResult();
	}

	[GlobalCleanup]
	public void Cleanup() => Dispose();

	public void Dispose() {
		_socketsH1?.Dispose();
		_socketsH2?.Dispose();
		_hyperH1?.Dispose();
		_hyperH2?.Dispose();
		_socketsH1Proxy?.Dispose();
		_socketsH2Proxy?.Dispose();
		_hyperH1Proxy?.Dispose();
		_hyperH2Proxy?.Dispose();
		_server?.Dispose();
		GC.SuppressFinalize(this);
	}

	private Task<BenchmarkUser[]> RunBatch(SocketsLoopbackApi api) {
		for (var i = 0; i < Concurrency; ++i) {
			_tasks[i] = api.GetUserAsync(114514);
		}
		return Task.WhenAll(_tasks);
	}

	private Task<BenchmarkUser[]> RunBatch(HyperLoopbackApi api) {
		for (var i = 0; i < Concurrency; ++i) {
			_tasks[i] = api.GetUserAsync(114514);
		}
		return Task.WhenAll(_tasks);
	}

	[Benchmark(Baseline = true)]
	public Task<BenchmarkUser[]> SocketsH1Concurrent32() => RunBatch(_socketsH1);

	[Benchmark]
	public Task<BenchmarkUser[]> HyperH1Concurrent32() => RunBatch(_hyperH1);

	[Benchmark]
	public Task<BenchmarkUser[]> SocketsH2Concurrent32() => RunBatch(_socketsH2);

	[Benchmark]
	public Task<BenchmarkUser[]> HyperH2Concurrent32() => RunBatch(_hyperH2);
}
