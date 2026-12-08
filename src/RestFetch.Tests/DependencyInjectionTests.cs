using System.Net;
using System.Net.Sockets;
using System.Text;

using Microsoft.Extensions.DependencyInjection;

using RestFetch.Extensions;
using RestFetch.Transport.Hyper;

using Xunit;

namespace RestFetch.Tests;

public interface IDiSampleContract {
	Task<string> Hello();
}

public sealed partial class DiSampleApi: IDiSampleContract, IRestFetchApi<DiSampleApi> {
	[Get("/hello")]
	public partial Task<string> Hello();
}

public interface IHyperDiContract {
	Task<string> PingAsync(CancellationToken ct = default);
}

[HttpClientProxy<HyperProxy>]
public sealed partial class HyperDiApiA: IHyperDiContract, IRestFetchApi<HyperDiApiA, HyperResponse> {
	[Get("/a")]
	public partial Task<string> PingAsync(CancellationToken ct = default);
}

[HttpClientProxy<HyperProxy>]
public sealed partial class HyperDiApiB: IRestFetchApi<HyperDiApiB, HyperResponse> {
	[Get("/b")]
	public partial Task<string> PingAsync(CancellationToken ct = default);
}

public enum HyperTransportPoolKey {
	Primary,
	Secondary
}

public sealed class DependencyInjectionTests {
	[Fact]
	public async Task AddRestFetchApiInterfaceAndImplResolveSameSingletonAndApplyConfigure() {
		var services = new ServiceCollection();
		services.AddRestFetchApi<IDiSampleContract, DiSampleApi>(
			baseAddress: "http://di.local",
			configure: static (_, proxy) => proxy.BaseAddress = "http://configured.local")
			.ConfigurePrimaryHttpMessageHandler(() => new StubMessageHandler("ok:"));

		using var provider = services.BuildServiceProvider();
		var asInterface = provider.GetRequiredService<IDiSampleContract>();
		var asImpl = provider.GetRequiredService<DiSampleApi>();

		Assert.Same(asInterface, asImpl);

		var result = await asInterface.Hello();
		Assert.Equal("ok:http://configured.local/hello", result);
	}

	[Fact]
	public async Task AddRestFetchApiOverwriteReplacesProxyApiAndHttpClientAtomically() {
		var services = new ServiceCollection();
		services.AddRestFetchApi<IDiSampleContract, DiSampleApi>(baseAddress: "http://prod.local")
			.ConfigurePrimaryHttpMessageHandler(() => new StubMessageHandler("prod:"));

		// Simulates ASP.NET Core ConfigureTestServices overriding a production registration.
		services.AddRestFetchApi<IDiSampleContract, DiSampleApi>(baseAddress: "http://test.local")
			.ConfigurePrimaryHttpMessageHandler(() => new StubMessageHandler("test:"));

		using var provider = services.BuildServiceProvider();
		var asInterface = provider.GetRequiredService<IDiSampleContract>();
		var asImpl = provider.GetRequiredService<DiSampleApi>();

		Assert.Same(asInterface, asImpl);
		Assert.Equal("test:http://test.local/hello", await asInterface.Hello());
	}

	[Fact]
	public async Task AddKeyedRestFetchApiIsolatesInstancesByServiceKey() {
		var services = new ServiceCollection();
		services.AddKeyedRestFetchApi<IDiSampleContract, DiSampleApi>("v1", baseAddress: "http://v1.local")
			.ConfigurePrimaryHttpMessageHandler(() => new StubMessageHandler("v1:"));
		services.AddKeyedRestFetchApi<IDiSampleContract, DiSampleApi>("v2", baseAddress: "http://v2.local")
			.ConfigurePrimaryHttpMessageHandler(() => new StubMessageHandler("v2:"));

		using var provider = services.BuildServiceProvider();
		Assert.Null(provider.GetService<DiSampleApi>());

		var v1Contract = provider.GetRequiredKeyedService<IDiSampleContract>("v1");
		var v1Impl = provider.GetRequiredKeyedService<DiSampleApi>("v1");
		var v2Contract = provider.GetRequiredKeyedService<IDiSampleContract>("v2");

		Assert.Same(v1Contract, v1Impl);
		Assert.NotSame(v1Contract, v2Contract);
		Assert.Equal("v1:http://v1.local/hello", await v1Contract.Hello());
		Assert.Equal("v2:http://v2.local/hello", await v2Contract.Hello());
	}

	[Fact]
	public async Task AddRestFetchApiWithProxyBindsToExplicitKeyedProxy() {
		var customProxy = new TrackingProxy((ctx, _, _)
			=> Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("custom:" + ctx.Url) })) {
			BaseAddress = "http://shared-proxy.local"
		};

		var services = new ServiceCollection();
		services.AddKeyedSingleton<IHttpClientProxyService<HttpResponseMessage>>("shared", customProxy);
		services.AddRestFetchApiWithProxy<IDiSampleContract, DiSampleApi, HttpResponseMessage>("shared");

		using var provider = services.BuildServiceProvider();
		var api = provider.GetRequiredService<IDiSampleContract>();
		Assert.Equal("custom:http://shared-proxy.local/hello", await api.Hello());
	}

	[Fact]
	[Trait("Category", "Native")]
	public async Task HyperKeyedDiSharesDefaultRuntimeWithIsolatedBaseAddressesAndSupportsKeyedPools() {
		await using var server1 = new TinyEchoServer("s1");
		await using var server2 = new TinyEchoServer("s2");
		server1.Start();
		server2.Start();

		var services = new ServiceCollection();

		// Register APIs first, then override default Hyper transport options (order-independent!).
		services.AddHyperRestFetchApi<IHyperDiContract, HyperDiApiA>(baseAddress: server1.BaseAddress);
		services.AddHyperRestFetchApi<HyperDiApiB>(baseAddress: server2.BaseAddress);
		services.AddHyperTransport(opts => {
			opts.HttpVersionMode = HyperHttpVersionMode.Http1Only;
			opts.DefaultUserAgent = "DefaultPool/1.0";
		});

		// Register an isolated keyed Hyper transport pool using an enum key + keyed API services.
		services.AddKeyedHyperTransport(HyperTransportPoolKey.Secondary, opts => {
			opts.HttpVersionMode = HyperHttpVersionMode.Http1Only;
			opts.DefaultUserAgent = "SecondaryPool/2.0";
		});
		services.AddKeyedHyperRestFetchApi<IHyperDiContract, HyperDiApiA>(
			serviceKey: "secondary-a",
			baseAddress: server2.BaseAddress,
			transportKey: HyperTransportPoolKey.Secondary);

		await using var provider = services.BuildServiceProvider();

		var apiAInterface = provider.GetRequiredService<IHyperDiContract>();
		var apiAImpl = provider.GetRequiredService<HyperDiApiA>();
		var apiB = provider.GetRequiredService<HyperDiApiB>();
		var secondaryAInterface = provider.GetRequiredKeyedService<IHyperDiContract>("secondary-a");
		var secondaryAImpl = provider.GetRequiredKeyedService<HyperDiApiA>("secondary-a");

		Assert.Same(apiAInterface, apiAImpl);
		Assert.Same(secondaryAInterface, secondaryAImpl);
		Assert.NotSame(apiAInterface, secondaryAInterface);

		// apiA and apiB hit two completely different servers while sharing the single default HyperProxy runtime.
		Assert.Equal("s1:/a:DefaultPool/1.0", await apiAInterface.PingAsync(TestContext.Current.CancellationToken));
		Assert.Equal("s2:/b:DefaultPool/1.0", await apiB.PingAsync(TestContext.Current.CancellationToken));

		// Keyed transport pool carries its own isolated User-Agent & Tokio runtime.
		Assert.Equal("s2:/a:SecondaryPool/2.0", await secondaryAInterface.PingAsync(TestContext.Current.CancellationToken));
	}

	[Fact]
	[Trait("Category", "Native")]
	public async Task HyperDiAddApiOverwriteReplacesPreviousRegistration() {
		await using var server1 = new TinyEchoServer("old");
		await using var server2 = new TinyEchoServer("new");
		server1.Start();
		server2.Start();

		var services = new ServiceCollection();
		services.AddHyperTransport(opts => opts.HttpVersionMode = HyperHttpVersionMode.Http1Only);
		services.AddHyperRestFetchApi<IHyperDiContract, HyperDiApiA>(baseAddress: server1.BaseAddress);
		services.AddHyperRestFetchApi<IHyperDiContract, HyperDiApiA>(baseAddress: server2.BaseAddress);

		await using var provider = services.BuildServiceProvider();
		var api = provider.GetRequiredService<IHyperDiContract>();
		Assert.StartsWith("new:/a:", await api.PingAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
	}

	private sealed class StubMessageHandler(string prefix): HttpMessageHandler {
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			=> Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
				Content = new StringContent(prefix + request.RequestUri)
			});
	}

	private sealed class TinyEchoServer(string tag): IAsyncDisposable {
		private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
		private readonly CancellationTokenSource _cts = new();
		private Task? _loop;

		public string BaseAddress => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

		public void Start() {
			_listener.Start();
			_loop = Task.Run(AcceptAsync);
		}

		private async Task AcceptAsync() {
			var ct = _cts.Token;
			while (!ct.IsCancellationRequested) {
				TcpClient tcp;
				try {
					tcp = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
				} catch {
					break;
				}

				_ = Task.Run(async () => {
					using (tcp) {
						var stream = tcp.GetStream();
						var buf = new byte[4096];
						var n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
						if (n <= 0) {
							return;
						}

						var reqText = Encoding.ASCII.GetString(buf, 0, n);
						var lines = reqText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
						var path = lines.Length > 0 ? lines[0].Split(' ')[1] : "/";
						var ua = "";
						foreach (var line in lines) {
							if (line.StartsWith("user-agent:", StringComparison.OrdinalIgnoreCase)) {
								ua = line["user-agent:".Length..].Trim();
								break;
							}
						}

						var body = Encoding.UTF8.GetBytes($"{tag}:{path}:{ua}");
						var resp = Encoding.ASCII.GetBytes(
							$"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
						await stream.WriteAsync(resp, ct).ConfigureAwait(false);
						await stream.WriteAsync(body, ct).ConfigureAwait(false);
					}
				}, ct);
			}
		}

		public async ValueTask DisposeAsync() {
			await _cts.CancelAsync().ConfigureAwait(false);
			_listener.Stop();
			if (_loop is not null) {
				try {
					await _loop.ConfigureAwait(false);
				} catch {
					// Ignore shutdown cancellation.
				}
			}
			_cts.Dispose();
		}
	}
}
