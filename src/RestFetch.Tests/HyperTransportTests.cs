using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using RestFetch;
using RestFetch.Transport.Hyper;
using RestFetch.WebUtilities;

using Xunit;

namespace RestFetch.Tests;

public sealed record HyperTestUser(int Id, string Name);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(HyperTestUser))]
public sealed partial class HyperTestJsonContext: JsonSerializerContext;

// Zero-boilerplate API group powered entirely by [TransportDefaults] on HyperProxy!
[HttpClientProxy<HyperProxy>]
public sealed partial class HyperTestApi: IRestFetchApi<HyperTestApi, HyperResponse> {
	[Get("/users/{id}")]
	[Response(typeof(HyperTestJsonContext))]
	public partial Task<HyperTestUser> GetUserAsync([Param] int id, CancellationToken ct = default);

	[Post("/users")]
	[Response(typeof(HyperTestJsonContext))]
	public partial Task<HyperTestUser> CreateUserAsync(
		[Body(typeof(HyperTestJsonContext))] HyperTestUser user,
		CancellationToken ct = default);

	[Get("/text")]
	public partial Task<string> GetTextAsync(CancellationToken ct = default);

	[Get("/bytes")]
	public partial Task<byte[]> GetBytesAsync(CancellationToken ct = default);

	[Get("/bytes")]
	public partial ValueTask<byte[]> GetBytesValueTaskAsync(CancellationToken ct = default);

	[Get("/bytes")]
	public partial Task<ApiResponse<byte[]>> GetBytesApiResponseAsync(CancellationToken ct = default);

	[Get("/empty")]
	public partial Task<byte[]> GetEmptyBytesAsync(CancellationToken ct = default);

	[Get("/users/{id}")]
	public partial Task<JsonNode> GetJsonNodeAsync([Param] int id, CancellationToken ct = default);

	[Get("/users/{id}")]
	public partial Task<JsonDocument> GetJsonDocumentAsync([Param] int id, CancellationToken ct = default);

	[Get("/echo-headers")]
	[Response(typeof(HyperTestJsonContext))]
	public partial Task<ApiResponse<HyperTestUser>> GetWithHeadersAsync(
		[Header("X-Test-Header")] string testHeader,
		CancellationToken ct = default);

	[Get("/gzip")]
	[Response(typeof(HyperTestJsonContext))]
	public partial Task<HyperTestUser> GetGzipUserAsync(CancellationToken ct = default);

	[Get("/redirect")]
	[Response(typeof(HyperTestJsonContext))]
	public partial Task<HyperTestUser> GetRedirectedUserAsync(CancellationToken ct = default);

	[Get("/status/500")]
	[Response(typeof(HyperTestJsonContext))]
	public partial Task<HyperTestUser> GetServerErrorAsync(CancellationToken ct = default);

	[Get("/status/500")]
	[AllowAnyStatusCode]
	public partial Task<string> GetServerErrorAllowedAsync(CancellationToken ct = default);

	[Get("/flaky")]
	[Retry(2, Delay = 0.01)]
	[Response(typeof(HyperTestJsonContext))]
	public partial Task<HyperTestUser> GetFlakyWithRetryAsync(CancellationToken ct = default);

	[Get("/stream")]
	public partial Task<Stream> GetStreamAsync(CancellationToken ct = default);

	[Get("/sse")]
	[Response(typeof(HyperTestJsonContext))]
	public partial IAsyncEnumerable<SseEvent<HyperTestUser>> StreamSseEventsAsync(CancellationToken ct = default);

	[Get("/slow")]
	public partial Task<string> GetSlowAsync(CancellationToken ct = default);
}

[Trait("Category", "Native")]
public sealed class HyperTransportTests: IAsyncLifetime {
	private LoopbackHttpServer _server = null!;
	private HyperProxy _proxy = null!;
	private HyperTestApi _api = null!;

	public ValueTask InitializeAsync() {
		_server = new LoopbackHttpServer();
		_server.Start();
		_proxy = new HyperProxy(new HyperClientOptions {
			HttpVersionMode = HyperHttpVersionMode.Http1Only,
			AutomaticDecompression = true,
			AllowAutoRedirect = true,
			DefaultUserAgent = "RestFetch-Hyper-Test/1.0"
		}) {
			BaseAddress = _server.BaseAddress
		};
		_api = HyperTestApi.Create(sharedClient: true, _proxy).Build();
		return ValueTask.CompletedTask;
	}

	public async ValueTask DisposeAsync() {
		_api.Dispose();
		_proxy.Dispose();
		await _server.DisposeAsync();
	}

	[Fact]
	public async Task GetAndPostJsonZeroBoilerplateWorksEndToEnd() {
		var user = await _api.GetUserAsync(42, TestContext.Current.CancellationToken);
		Assert.Equal(42, user.Id);
		Assert.Equal("User-42", user.Name);

		var created = await _api.CreateUserAsync(new HyperTestUser(99, "Ada"), TestContext.Current.CancellationToken);
		Assert.Equal(99, created.Id);
		Assert.Equal("Ada", created.Name);
	}

	[Fact]
	public async Task TextJsonNodeJsonDocumentAndApiResponseHeadersWork() {
		var text = await _api.GetTextAsync(TestContext.Current.CancellationToken);
		Assert.Equal("hello-hyper-plain", text);

		byte[] expectedBytes = [0x00, 0x01, 0x7F, 0x80, 0xFE, 0xFF];
		var bytes = await _api.GetBytesAsync(TestContext.Current.CancellationToken);
		Assert.Equal(expectedBytes, bytes);
		var vtBytes = await _api.GetBytesValueTaskAsync(TestContext.Current.CancellationToken);
		Assert.Equal(expectedBytes, vtBytes);
		var bytesApiResp = await _api.GetBytesApiResponseAsync(TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, bytesApiResp.StatusCode);
		Assert.Equal(expectedBytes, bytesApiResp.Content);
		var emptyBytes = await _api.GetEmptyBytesAsync(TestContext.Current.CancellationToken);
		Assert.Empty(emptyBytes);

		var node = await _api.GetJsonNodeAsync(7, TestContext.Current.CancellationToken);
		Assert.Equal(7, node["id"]?.GetValue<int>());

		using var doc = await _api.GetJsonDocumentAsync(8, TestContext.Current.CancellationToken);
		Assert.Equal("User-8", doc.RootElement.GetProperty("name").GetString());

		var apiResp = await _api.GetWithHeadersAsync("trace-123", TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, apiResp.StatusCode);
		Assert.NotNull(apiResp.Content);
		Assert.Equal("trace-123", apiResp.Content.Name);
		Assert.NotNull(apiResp.Headers);
		Assert.Contains(apiResp.Headers, h =>
			string.Equals(h.Key, "x-server-tag", StringComparison.OrdinalIgnoreCase)
			&& h.Value.Contains("hyper-ok"));
	}

	[Fact]
	public async Task GzipDecompressionAndRedirectFollowingWork() {
		var gzipUser = await _api.GetGzipUserAsync(TestContext.Current.CancellationToken);
		Assert.Equal(100, gzipUser.Id);
		Assert.Equal("GzipUser", gzipUser.Name);

		var redirected = await _api.GetRedirectedUserAsync(TestContext.Current.CancellationToken);
		Assert.Equal(42, redirected.Id);
		Assert.Equal("User-42", redirected.Name);
	}

	[Fact]
	public async Task ExceptionFactoryAllowAnyStatusCodeAndRetryPredicateWork() {
		var ex = await Assert.ThrowsAsync<RestFetchApiException>(() => _api.GetServerErrorAsync(TestContext.Current.CancellationToken));
		Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
		Assert.Equal("boom-500", ex.ResponseBody);

		var rawBody = await _api.GetServerErrorAllowedAsync(TestContext.Current.CancellationToken);
		Assert.Equal("boom-500", rawBody);

		_server.ResetFlakyCounter();
		var recovered = await _api.GetFlakyWithRetryAsync(TestContext.Current.CancellationToken);
		Assert.Equal(200, recovered.Id);
		Assert.Equal("Recovered", recovered.Name);
		Assert.Equal(2, _server.FlakyCalls);
	}

	[Fact]
	public async Task StreamingBodyAndPullBasedSseWork() {
		var stream = await _api.GetStreamAsync(TestContext.Current.CancellationToken);
		try {
			using var reader = new StreamReader(stream, Encoding.UTF8);
			var content = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
			Assert.Equal(16 * 1024, content.Length);
			Assert.StartsWith("CHUNK-", content, StringComparison.Ordinal);
		} finally {
			await stream.DisposeAsync();
		}

		var events = new List<SseEvent<HyperTestUser>>();
		await foreach (var ev in _api.StreamSseEventsAsync(TestContext.Current.CancellationToken)) {
			events.Add(ev);
		}

		Assert.Equal(3, events.Count);
		Assert.Equal("1", events[0].Id);
		Assert.Equal("Alice", events[0].Data.Name);
		Assert.Equal("2", events[1].Id);
		Assert.Equal("Bob", events[1].Data.Name);
		Assert.Equal("done", events[2].Event);
		Assert.Equal("Carol", events[2].Data.Name);
	}

	[Fact]
	public async Task CrossFfiCancellationCancelsPromptlyWithoutLeaks() {
		var tasks = new Task[8];
		for (var i = 0; i < tasks.Length; ++i) {
			tasks[i] = Task.Run(async () => {
				using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
				await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _api.GetSlowAsync(cts.Token));
			}, TestContext.Current.CancellationToken);
		}

		await Task.WhenAll(tasks);

		// Verify client remains healthy after concurrent cancellations.
		var user = await _api.GetUserAsync(12, TestContext.Current.CancellationToken);
		Assert.Equal(12, user.Id);
	}

	[Fact]
	public async Task HttpsRustlsWithSelfSignedCertificateWorks() {
		using var rsa = RSA.Create(2048);
		var certReq = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
		var sanBuilder = new SubjectAlternativeNameBuilder();
		sanBuilder.AddIpAddress(IPAddress.Loopback);
		sanBuilder.AddDnsName("localhost");
		certReq.CertificateExtensions.Add(sanBuilder.Build());
		using var rawCert = certReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
		// Re-import with Exportable/EphemeralKeySet so Windows SChannel SslStream can use the private key cleanly.
		using var serverCert = X509CertificateLoader.LoadPkcs12(rawCert.Export(X509ContentType.Pfx), password: null);

		var tlsListener = new TcpListener(IPAddress.Loopback, 0);
		tlsListener.Start();
		var tlsPort = ((IPEndPoint)tlsListener.LocalEndpoint).Port;

		using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var serverTask = Task.Run(async () => {
			using var tcp = await tlsListener.AcceptTcpClientAsync(serverCts.Token);
			await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
			await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
				ServerCertificate = serverCert,
				EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
				ClientCertificateRequired = false
			}, serverCts.Token);

			var buf = new byte[2048];
			_ = await ssl.ReadAsync(buf, serverCts.Token);
			var response = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 27\r\nConnection: close\r\n\r\n{\"id\":777,\"name\":\"TlsUser\"}"u8.ToArray();
			await ssl.WriteAsync(response, serverCts.Token);
			await ssl.FlushAsync(serverCts.Token);
		}, serverCts.Token);

		try {
			using var tlsProxy = new HyperProxy(new HyperClientOptions {
				HttpVersionMode = HyperHttpVersionMode.Http1Only,
				DangerAcceptInvalidCertificates = true
			}) {
				BaseAddress = $"https://127.0.0.1:{tlsPort}"
			};
			using var tlsApi = HyperTestApi.Create(sharedClient: true, tlsProxy).Build();
			var user = await tlsApi.GetUserAsync(777, TestContext.Current.CancellationToken);
			Assert.Equal(777, user.Id);
			Assert.Equal("TlsUser", user.Name);
			await serverTask;
		} finally {
			tlsListener.Stop();
		}
	}

	private sealed class LoopbackHttpServer: IAsyncDisposable {
		private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
		private readonly CancellationTokenSource _cts = new();
		private Task? _acceptLoop;
		private int _flakyCalls;

		public string BaseAddress => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

		public int FlakyCalls => Volatile.Read(ref _flakyCalls);

		public void ResetFlakyCounter() => Interlocked.Exchange(ref _flakyCalls, 0);

		public void Start() {
			_listener.Start();
			_acceptLoop = Task.Run(AcceptLoopAsync);
		}

		private async Task AcceptLoopAsync() {
			var ct = _cts.Token;
			while (!ct.IsCancellationRequested) {
				TcpClient client;
				try {
					client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
				} catch (OperationCanceledException) {
					break;
				} catch (ObjectDisposedException) {
					break;
				}

				_ = Task.Run(() => HandleClientAsync(client, ct), ct);
			}
		}

		private async Task HandleClientAsync(TcpClient client, CancellationToken ct) {
			using (client) {
				client.NoDelay = true;
				var stream = client.GetStream();
				try {
					while (!ct.IsCancellationRequested) {
						var request = await ReadHttpRequestAsync(stream, ct).ConfigureAwait(false);
						if (request is null) {
							break;
						}

						var keepAlive = await WriteHttpResponseAsync(stream, request.Value, ct).ConfigureAwait(false);
						if (!keepAlive) {
							break;
						}
					}
				} catch {
					// Client closed or cancelled cleanly.
				}
			}
		}

		private static async Task<(string Method, string Path, Dictionary<string, string> Headers, byte[] Body)?> ReadHttpRequestAsync(
			NetworkStream stream,
			CancellationToken ct) {
			var headerBytes = new MemoryStream();
			var one = new byte[1];
			var tail = 0;

			while (true) {
				var n = await stream.ReadAsync(one.AsMemory(), ct).ConfigureAwait(false);
				if (n == 0) {
					return null;
				}

				var b = one[0];
				headerBytes.WriteByte(b);
				tail = (tail << 8) | b;
				if (tail == 0x0D0A0D0A) {
					break;
				}
			}

			var headerText = Encoding.ASCII.GetString(headerBytes.ToArray());
			var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
			if (lines.Length == 0) {
				return null;
			}

			var parts = lines[0].Split(' ');
			if (parts.Length < 2) {
				return null;
			}

			var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			for (var i = 1; i < lines.Length; ++i) {
				var colon = lines[i].IndexOf(':');
				if (colon > 0) {
					headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
				}
			}

			var body = Array.Empty<byte>();
			if (headers.TryGetValue("Content-Length", out var clStr) && int.TryParse(clStr, out var contentLength) && contentLength > 0) {
				body = new byte[contentLength];
				await stream.ReadExactlyAsync(body.AsMemory(), ct).ConfigureAwait(false);
			}

			return (parts[0], parts[1], headers, body);
		}

		private async Task<bool> WriteHttpResponseAsync(
			NetworkStream stream,
			(string Method, string Path, Dictionary<string, string> Headers, byte[] Body) req,
			CancellationToken ct) {
			if (req.Path == "/slow") {
				await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
				await WriteSimpleAsync(stream, 200, "OK", "text/plain", Encoding.UTF8.GetBytes("done"), null, ct).ConfigureAwait(false);
				return true;
			}

			if (req.Path == "/text") {
				await WriteSimpleAsync(stream, 200, "OK", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("hello-hyper-plain"), null, ct).ConfigureAwait(false);
				return true;
			}

			if (req.Path == "/bytes") {
				await WriteSimpleAsync(stream, 200, "OK", "application/octet-stream", [0x00, 0x01, 0x7F, 0x80, 0xFE, 0xFF], null, ct).ConfigureAwait(false);
				return true;
			}

			if (req.Path == "/empty") {
				await WriteSimpleAsync(stream, 204, "No Content", "application/octet-stream", [], null, ct).ConfigureAwait(false);
				return true;
			}

			if (req.Path == "/echo-headers") {
				req.Headers.TryGetValue("X-Test-Header", out var hdr);
				var json = Encoding.UTF8.GetBytes($"{{\"id\":1,\"name\":\"{hdr ?? ""}\"}}");
				await WriteSimpleAsync(stream, 200, "OK", "application/json", json, "X-Server-Tag: hyper-ok\r\n", ct).ConfigureAwait(false);
				return true;
			}

			if (req.Path == "/gzip") {
				using var ms = new MemoryStream();
				using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true)) {
					gz.Write(Encoding.UTF8.GetBytes("{\"id\":100,\"name\":\"GzipUser\"}"));
				}

				await WriteSimpleAsync(stream, 200, "OK", "application/json", ms.ToArray(), "Content-Encoding: gzip\r\n", ct).ConfigureAwait(false);
				return true;
			}

			if (req.Path == "/redirect") {
				await WriteSimpleAsync(stream, 302, "Found", "text/plain", [], "Location: /users/42\r\n", ct).ConfigureAwait(false);
				return true;
			}

			if (req.Path == "/status/500") {
				await WriteSimpleAsync(stream, 500, "Internal Server Error", "text/plain", Encoding.UTF8.GetBytes("boom-500"), null, ct).ConfigureAwait(false);
				return true;
			}

			if (req.Path == "/flaky") {
				var attempt = Interlocked.Increment(ref _flakyCalls);
				if (attempt == 1) {
					await WriteSimpleAsync(stream, 503, "Service Unavailable", "text/plain", Encoding.UTF8.GetBytes("try again"), "Retry-After: 0\r\n", ct).ConfigureAwait(false);
				} else {
					await WriteSimpleAsync(stream, 200, "OK", "application/json", Encoding.UTF8.GetBytes("{\"id\":200,\"name\":\"Recovered\"}"), null, ct).ConfigureAwait(false);
				}
				return true;
			}

			if (req.Path == "/stream") {
				var header = Encoding.ASCII.GetBytes(
					"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nTransfer-Encoding: chunked\r\n\r\n");
				await stream.WriteAsync(header, ct).ConfigureAwait(false);
				var chunk1 = Encoding.ASCII.GetBytes("CHUNK-" + new string('A', 8192 - 6));
				var chunk2 = Encoding.ASCII.GetBytes(new string('B', 8192));
				await WriteChunkAsync(stream, chunk1, ct).ConfigureAwait(false);
				await WriteChunkAsync(stream, chunk2, ct).ConfigureAwait(false);
				await stream.WriteAsync("0\r\n\r\n"u8.ToArray(), ct).ConfigureAwait(false);
				return true;
			}

			if (req.Path == "/sse") {
				var header = Encoding.ASCII.GetBytes(
					"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream; charset=utf-8\r\nTransfer-Encoding: chunked\r\n\r\n");
				await stream.WriteAsync(header, ct).ConfigureAwait(false);
				string[] frames = [
					"id: 1\nevent: message\ndata: {\"id\":1,\"name\":\"Alice\"}\n\n",
					"id: 2\nevent: message\ndata: {\"id\":2,\"name\":\"Bob\"}\n\n",
					"id: 3\nevent: done\ndata: {\"id\":3,\"name\":\"Carol\"}\n\n"
				];
				foreach (var frame in frames) {
					await WriteChunkAsync(stream, Encoding.UTF8.GetBytes(frame), ct).ConfigureAwait(false);
					await stream.FlushAsync(ct).ConfigureAwait(false);
					await Task.Delay(10, ct).ConfigureAwait(false);
				}
				await stream.WriteAsync("0\r\n\r\n"u8.ToArray(), ct).ConfigureAwait(false);
				return true;
			}

			if (req.Method == "POST" && req.Path == "/users") {
				await WriteSimpleAsync(stream, 200, "OK", "application/json", req.Body, null, ct).ConfigureAwait(false);
				return true;
			}

			if (req.Path.StartsWith("/users/", StringComparison.Ordinal)) {
				var idStr = req.Path["/users/".Length..];
				var payload = Encoding.UTF8.GetBytes($"{{\"id\":{idStr},\"name\":\"User-{idStr}\"}}");
				await WriteSimpleAsync(stream, 200, "OK", "application/json", payload, null, ct).ConfigureAwait(false);
				return true;
			}

			await WriteSimpleAsync(stream, 404, "Not Found", "text/plain", Encoding.UTF8.GetBytes("not found"), null, ct).ConfigureAwait(false);
			return true;
		}

		private static async Task WriteSimpleAsync(
			NetworkStream stream,
			int status,
			string reason,
			string contentType,
			byte[] body,
			string? extraHeaders,
			CancellationToken ct) {
			var header = Encoding.ASCII.GetBytes(
				$"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\n{extraHeaders ?? ""}\r\n");
			await stream.WriteAsync(header, ct).ConfigureAwait(false);
			if (body.Length > 0) {
				await stream.WriteAsync(body, ct).ConfigureAwait(false);
			}
		}

		private static async Task WriteChunkAsync(NetworkStream stream, byte[] chunk, CancellationToken ct) {
			var prefix = Encoding.ASCII.GetBytes($"{chunk.Length:X}\r\n");
			await stream.WriteAsync(prefix, ct).ConfigureAwait(false);
			await stream.WriteAsync(chunk, ct).ConfigureAwait(false);
			await stream.WriteAsync("\r\n"u8.ToArray(), ct).ConfigureAwait(false);
		}

		public async ValueTask DisposeAsync() {
			await _cts.CancelAsync().ConfigureAwait(false);
			_listener.Stop();
			if (_acceptLoop is not null) {
				try {
					await _acceptLoop.ConfigureAwait(false);
				} catch {
					// Ignore shutdown cancellation.
				}
			}
			_cts.Dispose();
		}
	}
}
