using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Serialization;

using Microsoft.Extensions.DependencyInjection;

using RestFetch.Transport.Impersonate;
using RestFetch.WebUtilities;

using Xunit;

namespace RestFetch.Tests;

public sealed record ImpersonateTestUser(int Id, string Name);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ImpersonateTestUser))]
public sealed partial class ImpersonateTestJsonContext: JsonSerializerContext;

public interface IImpersonateTestContract {
	Task<string> EchoFingerprintHeadersAsync(CancellationToken ct = default);
}

[HttpClientProxy<ImpersonateProxy>]
public sealed partial class ImpersonateTestApi: IImpersonateTestContract, IRestFetchApi<ImpersonateTestApi, ImpersonateResponse> {
	[Get("/users/{id}")]
	[Response(typeof(ImpersonateTestJsonContext))]
	public partial Task<ImpersonateTestUser> GetUserAsync([Param] int id, CancellationToken ct = default);

	[Post("/users")]
	[Response(typeof(ImpersonateTestJsonContext))]
	public partial Task<ImpersonateTestUser> CreateUserAsync(
		[Body(typeof(ImpersonateTestJsonContext))] ImpersonateTestUser user,
		CancellationToken ct = default);

	[Get("/echo-fp")]
	public partial Task<string> EchoFingerprintHeadersAsync(CancellationToken ct = default);

	[Get("/bytes")]
	public partial Task<byte[]> GetBytesAsync(CancellationToken ct = default);

	[Get("/bytes")]
	public partial ValueTask<byte[]> GetBytesValueTaskAsync(CancellationToken ct = default);

	[Get("/bytes")]
	public partial Task<ApiResponse<byte[]>> GetBytesApiResponseAsync(CancellationToken ct = default);

	[Get("/empty")]
	public partial Task<byte[]> GetEmptyBytesAsync(CancellationToken ct = default);

	[Get("/set-cookie")]
	public partial Task<string> SetCookieAsync(CancellationToken ct = default);

	[Get("/check-cookie")]
	public partial Task<string> CheckCookieAsync(CancellationToken ct = default);

	[Get("/gzip")]
	[Response(typeof(ImpersonateTestJsonContext))]
	public partial Task<ImpersonateTestUser> GetGzipAsync(CancellationToken ct = default);

	[Get("/redirect")]
	[Response(typeof(ImpersonateTestJsonContext))]
	public partial Task<ImpersonateTestUser> GetRedirectedAsync(CancellationToken ct = default);

	[Get("/flaky")]
	[Retry(2, Delay = 0.01)]
	[Response(typeof(ImpersonateTestJsonContext))]
	public partial Task<ImpersonateTestUser> GetFlakyAsync(CancellationToken ct = default);

	[Get("/sse")]
	[Response(typeof(ImpersonateTestJsonContext))]
	public partial IAsyncEnumerable<SseEvent<ImpersonateTestUser>> StreamSseAsync(CancellationToken ct = default);

	[Get("/slow")]
	public partial Task<string> GetSlowAsync(CancellationToken ct = default);
}

[Trait("Category", "Native")]
public sealed class ImpersonateTransportTests: IAsyncLifetime {
	private ImpersonateLoopbackServer _server = null!;
	private ImpersonateProxy _chromeProxy = null!;
	private ImpersonateTestApi _api = null!;

	public ValueTask InitializeAsync() {
		_server = new ImpersonateLoopbackServer();
		_server.Start();
		_chromeProxy = new ImpersonateProxy(new ImpersonateClientOptions {
			Profile = BrowserProfile.Chrome149,
			Platform = BrowserPlatform.Windows,
			HttpVersionMode = ImpersonateHttpVersionMode.Http1Only,
			EnableCookieStore = true
		}) {
			BaseAddress = _server.BaseAddress
		};
		_api = ImpersonateTestApi.Create(sharedClient: true, _chromeProxy).Build();
		return ValueTask.CompletedTask;
	}

	public async ValueTask DisposeAsync() {
		_api.Dispose();
		_chromeProxy.Dispose();
		await _server.DisposeAsync();
	}

	[Fact]
	public async Task EmulatedChromeAndFirefoxProfilesEmitAuthenticBrowserHeaders() {
		var chromeHeaders = await _api.EchoFingerprintHeadersAsync(TestContext.Current.CancellationToken);
		Assert.Contains("Chrome/", chromeHeaders, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("Windows", chromeHeaders, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("sec-ch-ua:", chromeHeaders, StringComparison.OrdinalIgnoreCase);

		using var firefoxProxy = new ImpersonateProxy(new ImpersonateClientOptions {
			Profile = BrowserProfile.Firefox151,
			Platform = BrowserPlatform.Linux,
			HttpVersionMode = ImpersonateHttpVersionMode.Http1Only
		}) {
			BaseAddress = _server.BaseAddress
		};
		using var firefoxApi = ImpersonateTestApi.Create(sharedClient: true, firefoxProxy).Build();
		var firefoxHeaders = await firefoxApi.EchoFingerprintHeadersAsync(TestContext.Current.CancellationToken);
		Assert.Contains("Firefox/", firefoxHeaders, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("Linux", firefoxHeaders, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("sec-ch-ua:", firefoxHeaders, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task ZeroBoilerplateJsonCookieStoreGzipRedirectRetryAndSseWork() {
		var user = await _api.GetUserAsync(42, TestContext.Current.CancellationToken);
		Assert.Equal(42, user.Id);
		Assert.Equal("User-42", user.Name);

		var created = await _api.CreateUserAsync(new ImpersonateTestUser(7, "Grace"), TestContext.Current.CancellationToken);
		Assert.Equal(7, created.Id);
		Assert.Equal("Grace", created.Name);

		byte[] expectedBytes = [0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0xFF];
		Assert.Equal(expectedBytes, await _api.GetBytesAsync(TestContext.Current.CancellationToken));
		Assert.Equal(expectedBytes, await _api.GetBytesValueTaskAsync(TestContext.Current.CancellationToken));
		var bytesResp = await _api.GetBytesApiResponseAsync(TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, bytesResp.StatusCode);
		Assert.Equal(expectedBytes, bytesResp.Content);
		Assert.Empty(await _api.GetEmptyBytesAsync(TestContext.Current.CancellationToken));

		// Cookie store persists Set-Cookie across requests
		Assert.Equal("cookie-set", await _api.SetCookieAsync(TestContext.Current.CancellationToken));
		Assert.Contains("sid=rf-imp-42", await _api.CheckCookieAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

		var gz = await _api.GetGzipAsync(TestContext.Current.CancellationToken);
		Assert.Equal("GzipImp", gz.Name);

		var redir = await _api.GetRedirectedAsync(TestContext.Current.CancellationToken);
		Assert.Equal(42, redir.Id);

		_server.ResetFlaky();
		var recovered = await _api.GetFlakyAsync(TestContext.Current.CancellationToken);
		Assert.Equal("Recovered", recovered.Name);

		var events = new List<SseEvent<ImpersonateTestUser>>();
		await foreach (var ev in _api.StreamSseAsync(TestContext.Current.CancellationToken)) {
			events.Add(ev);
		}
		Assert.Equal(2, events.Count);
		Assert.Equal("Alice", events[0].Data.Name);
		Assert.Equal("Bob", events[1].Data.Name);
	}

	[Fact]
	public async Task CrossFfiCancellationAndBoringSslTlsWork() {
		using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _api.GetSlowAsync(cts.Token));

		// Real BoringSSL TLS handshake against ephemeral local self-signed X.509 cert
		using var rsa = RSA.Create(2048);
		var certReq = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
		var san = new SubjectAlternativeNameBuilder();
		san.AddIpAddress(IPAddress.Loopback);
		san.AddDnsName("localhost");
		certReq.CertificateExtensions.Add(san.Build());
		using var rawCert = certReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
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

			var buf = new byte[4096];
			_ = await ssl.ReadAsync(buf, serverCts.Token);
			var response = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 32\r\nConnection: close\r\n\r\n{\"id\":888,\"name\":\"BoringSslTls\"}"u8.ToArray();
			await ssl.WriteAsync(response, serverCts.Token);
			await ssl.FlushAsync(serverCts.Token);
		}, serverCts.Token);

		try {
			using var tlsProxy = new ImpersonateProxy(new ImpersonateClientOptions {
				Profile = BrowserProfile.Chrome149,
				HttpVersionMode = ImpersonateHttpVersionMode.Http1Only,
				DangerAcceptInvalidCertificates = true
			}) {
				BaseAddress = $"https://127.0.0.1:{tlsPort}"
			};
			using var tlsApi = ImpersonateTestApi.Create(sharedClient: true, tlsProxy).Build();
			var user = await tlsApi.GetUserAsync(888, TestContext.Current.CancellationToken);
			Assert.Equal(888, user.Id);
			Assert.Equal("BoringSslTls", user.Name);
			await serverTask;
		} finally {
			tlsListener.Stop();
		}
	}

	[Fact]
	public async Task KeyedDiIsolatesChromeAndFirefoxTransportPools() {
		var services = new ServiceCollection();
		services.AddImpersonateTransport(opts => {
			opts.Profile = BrowserProfile.Chrome149;
			opts.Platform = BrowserPlatform.Windows;
			opts.HttpVersionMode = ImpersonateHttpVersionMode.Http1Only;
		});
		services.AddKeyedImpersonateTransport("firefox", opts => {
			opts.Profile = BrowserProfile.Firefox151;
			opts.Platform = BrowserPlatform.MacOS;
			opts.HttpVersionMode = ImpersonateHttpVersionMode.Http1Only;
		});

		services.AddImpersonateRestFetchApi<IImpersonateTestContract, ImpersonateTestApi>(baseAddress: _server.BaseAddress);
		services.AddKeyedImpersonateRestFetchApi<IImpersonateTestContract, ImpersonateTestApi>(
			serviceKey: "ff-api",
			baseAddress: _server.BaseAddress,
			transportKey: "firefox");

		await using var provider = services.BuildServiceProvider();
		var defaultApi = provider.GetRequiredService<IImpersonateTestContract>();
		var defaultImpl = provider.GetRequiredService<ImpersonateTestApi>();
		var ffApi = provider.GetRequiredKeyedService<IImpersonateTestContract>("ff-api");

		Assert.Same(defaultApi, defaultImpl);
		Assert.NotSame(defaultApi, ffApi);

		Assert.Contains("Chrome/", await defaultApi.EchoFingerprintHeadersAsync(TestContext.Current.CancellationToken), StringComparison.OrdinalIgnoreCase);
		Assert.Contains("Firefox/", await ffApi.EchoFingerprintHeadersAsync(TestContext.Current.CancellationToken), StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task OfflineTlsClientHelloMatchesExpectedBrowserFingerprintFeatures() {
		var chrome = await CaptureClientHelloAsync(async url => {
			using var proxy = new ImpersonateProxy(new ImpersonateClientOptions {
				Profile = BrowserProfile.Chrome149,
				Platform = BrowserPlatform.Windows
			}) { BaseAddress = url };
			using var api = ImpersonateTestApi.Create(sharedClient: true, proxy).Build();
			await SendAndIgnoreTlsCloseAsync(() => api.EchoFingerprintHeadersAsync());
		});

		var firefox = await CaptureClientHelloAsync(async url => {
			using var proxy = new ImpersonateProxy(new ImpersonateClientOptions {
				Profile = BrowserProfile.Firefox151,
				Platform = BrowserPlatform.Linux
			}) { BaseAddress = url };
			using var api = ImpersonateTestApi.Create(sharedClient: true, proxy).Build();
			await SendAndIgnoreTlsCloseAsync(() => api.EchoFingerprintHeadersAsync());
		});

		var safari = await CaptureClientHelloAsync(async url => {
			using var proxy = new ImpersonateProxy(new ImpersonateClientOptions {
				Profile = BrowserProfile.Safari26Dot4,
				Platform = BrowserPlatform.MacOS
			}) { BaseAddress = url };
			using var api = ImpersonateTestApi.Create(sharedClient: true, proxy).Build();
			await SendAndIgnoreTlsCloseAsync(() => api.EchoFingerprintHeadersAsync());
		});

		var plain = await CaptureClientHelloAsync(async url => {
			using var proxy = new ImpersonateProxy(new ImpersonateClientOptions {
				Profile = BrowserProfile.None
			}) { BaseAddress = url };
			using var api = ImpersonateTestApi.Create(sharedClient: true, proxy).Build();
			await SendAndIgnoreTlsCloseAsync(() => api.EchoFingerprintHeadersAsync());
		});

		// Chrome 149: GREASE + compress_certificate (0x001b) + ALPS (0x4469 / 0x44cd) + post-quantum X25519MLKEM768 (0x11ec) + h2 ALPN
		Assert.True(chrome.HasGreaseCipher, "Chrome149 should emit a GREASE cipher suite");
		Assert.True(chrome.HasGreaseExtension, "Chrome149 should emit GREASE TLS extensions");
		Assert.True(chrome.HasCertCompression, "Chrome149 should emit compress_certificate (0x001b)");
		Assert.True(chrome.HasAlps, "Chrome149 should emit ALPS (application_settings)");
		Assert.Contains((ushort)0x11EC, chrome.SupportedGroups);
		Assert.Contains("h2", chrome.AlpnProtocols);

		// Firefox 151: NO GREASE, NO ALPS, YES compress_certificate + X25519MLKEM768 + h2 ALPN
		Assert.False(firefox.HasGreaseCipher, "Firefox151 must not emit GREASE ciphers");
		Assert.False(firefox.HasAlps, "Firefox151 must not emit Google ALPS");
		Assert.True(firefox.HasCertCompression, "Firefox151 should emit compress_certificate");
		Assert.Contains((ushort)0x11EC, firefox.SupportedGroups);
		Assert.Contains("h2", firefox.AlpnProtocols);

		// Safari 26.4: YES GREASE + compress_certificate, NO ALPS, YES h2 ALPN
		Assert.True(safari.HasGreaseCipher, "Safari26.4 should emit GREASE ciphers");
		Assert.True(safari.HasCertCompression, "Safari26.4 should emit compress_certificate");
		Assert.False(safari.HasAlps, "Safari26.4 must not emit Google ALPS");
		Assert.Contains("h2", safari.AlpnProtocols);

		// Plain un-emulated BoringSSL baseline: NO GREASE, NO CertComp, NO ALPS
		Assert.False(plain.HasGreaseCipher);
		Assert.False(plain.HasCertCompression);
		Assert.False(plain.HasAlps);

		// All 4 profiles must produce distinct non-GREASE ClientHello structural signatures.
		var signatures = new HashSet<string>(StringComparer.Ordinal) {
			chrome.CanonicalSignature,
			firefox.CanonicalSignature,
			safari.CanonicalSignature,
			plain.CanonicalSignature
		};
		Assert.Equal(4, signatures.Count);
	}

	private static async Task SendAndIgnoreTlsCloseAsync(Func<Task<string>> send) {
		try {
			_ = await send();
		} catch {
			// The capture socket intentionally closes right after receiving ClientHello.
		}
	}

	private static async Task<ParsedClientHello> CaptureClientHelloAsync(Func<string, Task> triggerClient) {
		var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		try {
			var captureTask = Task.Run(async () => {
				using var tcp = await listener.AcceptTcpClientAsync(cts.Token);
				using var stream = tcp.GetStream();
				var recordHeader = new byte[5];
				await stream.ReadExactlyAsync(recordHeader, cts.Token);
				Assert.Equal(0x16, recordHeader[0]); // TLS Handshake record
				var payloadLen = BinaryPrimitives.ReadUInt16BigEndian(recordHeader.AsSpan(3, 2));
				var payload = new byte[payloadLen];
				await stream.ReadExactlyAsync(payload, cts.Token);
				return ParseClientHello(payload);
			}, cts.Token);

			await Task.WhenAll(captureTask, triggerClient($"https://127.0.0.1:{port}"));
			return await captureTask;
		} finally {
			listener.Stop();
		}
	}

	private static ParsedClientHello ParseClientHello(ReadOnlySpan<byte> handshake) {
		// Handshake header: 1 byte type (0x01 = ClientHello) + 3 bytes length
		Assert.Equal(0x01, handshake[0]);
		var pos = 4;

		// client_version (2) + random (32)
		pos += 2 + 32;

		// session_id
		var sessionIdLen = handshake[pos++];
		pos += sessionIdLen;

		// cipher_suites
		var cipherBytes = BinaryPrimitives.ReadUInt16BigEndian(handshake.Slice(pos, 2));
		pos += 2;
		var ciphers = new List<ushort>(cipherBytes / 2);
		var hasGreaseCipher = false;
		for (var i = 0; i < cipherBytes; i += 2) {
			var cs = BinaryPrimitives.ReadUInt16BigEndian(handshake.Slice(pos + i, 2));
			if (IsGrease(cs)) {
				hasGreaseCipher = true;
			} else {
				ciphers.Add(cs);
			}
		}
		pos += cipherBytes;

		// compression_methods
		var compLen = handshake[pos++];
		pos += compLen;

		// extensions
		var extTotalLen = BinaryPrimitives.ReadUInt16BigEndian(handshake.Slice(pos, 2));
		pos += 2;
		var extEnd = pos + extTotalLen;

		var extensions = new List<ushort>();
		var supportedGroups = new List<ushort>();
		var alpnProtocols = new List<string>();
		var hasGreaseExt = false;
		var hasCertCompression = false;
		var hasAlps = false;

		while (pos + 4 <= extEnd) {
			var extType = BinaryPrimitives.ReadUInt16BigEndian(handshake.Slice(pos, 2));
			var extLen = BinaryPrimitives.ReadUInt16BigEndian(handshake.Slice(pos + 2, 2));
			pos += 4;
			var extData = handshake.Slice(pos, extLen);
			pos += extLen;

			if (IsGrease(extType)) {
				hasGreaseExt = true;
				continue;
			}

			extensions.Add(extType);
			switch (extType) {
				case 0x001B: // compress_certificate (RFC 8879)
					hasCertCompression = true;
					break;
				case 0x4469: // application_settings (old ALPS)
				case 0x44CD: // application_settings_new (ALPS)
					hasAlps = true;
					break;
				case 0x000A when extData.Length >= 2: // supported_groups
					var grpLen = BinaryPrimitives.ReadUInt16BigEndian(extData[..2]);
					for (var g = 2; g + 2 <= Math.Min(extData.Length, 2 + grpLen); g += 2) {
						var group = BinaryPrimitives.ReadUInt16BigEndian(extData.Slice(g, 2));
						if (!IsGrease(group)) {
							supportedGroups.Add(group);
						}
					}
					break;
				case 0x0010 when extData.Length >= 2: // ALPN
					var alpnEnd = Math.Min(extData.Length, 2 + BinaryPrimitives.ReadUInt16BigEndian(extData[..2]));
					var a = 2;
					while (a < alpnEnd) {
						var protoLen = extData[a++];
						if (a + protoLen <= alpnEnd) {
							alpnProtocols.Add(Encoding.ASCII.GetString(extData.Slice(a, protoLen)));
						}
						a += protoLen;
					}
					break;
			}
		}

		extensions.Sort();
		var signature = string.Join(',', ciphers.Select(static c => $"{c:X4}"))
			+ "|" + string.Join(',', extensions.Select(static e => $"{e:X4}"))
			+ "|" + string.Join(',', supportedGroups.Select(static g => $"{g:X4}"));

		return new ParsedClientHello(hasGreaseCipher, hasGreaseExt, hasCertCompression, hasAlps, supportedGroups, alpnProtocols, signature);
	}

	private static bool IsGrease(ushort value)
		=> (value & 0x0F0F) == 0x0A0A && (value >> 8) == (value & 0xFF);

	private sealed record ParsedClientHello(
		bool HasGreaseCipher,
		bool HasGreaseExtension,
		bool HasCertCompression,
		bool HasAlps,
		List<ushort> SupportedGroups,
		List<string> AlpnProtocols,
		string CanonicalSignature);

	private sealed class ImpersonateLoopbackServer: IAsyncDisposable {
		private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
		private readonly CancellationTokenSource _cts = new();
		private Task? _acceptLoop;
		private int _flaky;

		public string BaseAddress => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

		public void ResetFlaky() => Interlocked.Exchange(ref _flaky, 0);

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
				} catch {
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
						var req = await ReadRequestAsync(stream, ct).ConfigureAwait(false);
						if (req is null) {
							break;
						}
						await WriteResponseAsync(stream, req.Value, ct).ConfigureAwait(false);
					}
				} catch {
					// Connection closed or cancelled.
				}
			}
		}

		private static async Task<(string Method, string Path, Dictionary<string, string> Headers, byte[] Body)?> ReadRequestAsync(
			NetworkStream stream,
			CancellationToken ct) {
			var ms = new MemoryStream();
			var one = new byte[1];
			var tail = 0;
			while (true) {
				var n = await stream.ReadAsync(one.AsMemory(), ct).ConfigureAwait(false);
				if (n == 0) {
					return null;
				}
				ms.WriteByte(one[0]);
				tail = (tail << 8) | one[0];
				if (tail == 0x0D0A0D0A) {
					break;
				}
			}

			var text = Encoding.ASCII.GetString(ms.ToArray());
			var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
			if (lines.Length == 0) {
				return null;
			}
			var parts = lines[0].Split(' ');
			var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			for (var i = 1; i < lines.Length; ++i) {
				var c = lines[i].IndexOf(':');
				if (c > 0) {
					headers[lines[i][..c].Trim()] = lines[i][(c + 1)..].Trim();
				}
			}

			var body = Array.Empty<byte>();
			if (headers.TryGetValue("Content-Length", out var clStr) && int.TryParse(clStr, out var cl) && cl > 0) {
				body = new byte[cl];
				await stream.ReadExactlyAsync(body.AsMemory(), ct).ConfigureAwait(false);
			}

			return (parts[0], parts[1], headers, body);
		}

		private async Task WriteResponseAsync(
			NetworkStream stream,
			(string Method, string Path, Dictionary<string, string> Headers, byte[] Body) req,
			CancellationToken ct) {
			if (req.Path == "/slow") {
				await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
				await WriteSimpleAsync(stream, 200, "OK", "text/plain", Encoding.UTF8.GetBytes("done"), null, ct).ConfigureAwait(false);
				return;
			}

			if (req.Path == "/echo-fp") {
				var sb = new StringBuilder();
				foreach (var kv in req.Headers) {
					sb.Append(kv.Key.ToLowerInvariant()).Append(": ").AppendLine(kv.Value);
				}
				await WriteSimpleAsync(stream, 200, "OK", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(sb.ToString()), null, ct).ConfigureAwait(false);
				return;
			}

			if (req.Path == "/bytes") {
				await WriteSimpleAsync(stream, 200, "OK", "application/octet-stream", [0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0xFF], null, ct).ConfigureAwait(false);
				return;
			}

			if (req.Path == "/empty") {
				await WriteSimpleAsync(stream, 204, "No Content", "application/octet-stream", [], null, ct).ConfigureAwait(false);
				return;
			}

			if (req.Path == "/set-cookie") {
				await WriteSimpleAsync(stream, 200, "OK", "text/plain", Encoding.UTF8.GetBytes("cookie-set"), "Set-Cookie: sid=rf-imp-42; Path=/\r\n", ct).ConfigureAwait(false);
				return;
			}

			if (req.Path == "/check-cookie") {
				req.Headers.TryGetValue("Cookie", out var cookie);
				await WriteSimpleAsync(stream, 200, "OK", "text/plain", Encoding.UTF8.GetBytes(cookie ?? ""), null, ct).ConfigureAwait(false);
				return;
			}

			if (req.Path == "/gzip") {
				using var ms = new MemoryStream();
				using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true)) {
					gz.Write("{\"id\":10,\"name\":\"GzipImp\"}"u8);
				}
				await WriteSimpleAsync(stream, 200, "OK", "application/json", ms.ToArray(), "Content-Encoding: gzip\r\n", ct).ConfigureAwait(false);
				return;
			}

			if (req.Path == "/redirect") {
				await WriteSimpleAsync(stream, 302, "Found", "text/plain", [], "Location: /users/42\r\n", ct).ConfigureAwait(false);
				return;
			}

			if (req.Path == "/flaky") {
				if (Interlocked.Increment(ref _flaky) == 1) {
					await WriteSimpleAsync(stream, 503, "Service Unavailable", "text/plain", Encoding.UTF8.GetBytes("retry"), null, ct).ConfigureAwait(false);
				} else {
					await WriteSimpleAsync(stream, 200, "OK", "application/json", Encoding.UTF8.GetBytes("{\"id\":200,\"name\":\"Recovered\"}"), null, ct).ConfigureAwait(false);
				}
				return;
			}

			if (req.Path == "/sse") {
				var header = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream; charset=utf-8\r\nTransfer-Encoding: chunked\r\n\r\n"u8.ToArray();
				await stream.WriteAsync(header, ct).ConfigureAwait(false);
				foreach (var frame in new[] {
					"id: 1\nevent: message\ndata: {\"id\":1,\"name\":\"Alice\"}\n\n",
					"id: 2\nevent: done\ndata: {\"id\":2,\"name\":\"Bob\"}\n\n"
				}) {
					var bytes = Encoding.UTF8.GetBytes(frame);
					await stream.WriteAsync(Encoding.ASCII.GetBytes($"{bytes.Length:X}\r\n"), ct).ConfigureAwait(false);
					await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
					await stream.WriteAsync("\r\n"u8.ToArray(), ct).ConfigureAwait(false);
					await stream.FlushAsync(ct).ConfigureAwait(false);
				}
				await stream.WriteAsync("0\r\n\r\n"u8.ToArray(), ct).ConfigureAwait(false);
				return;
			}

			if (req.Method == "POST" && req.Path == "/users") {
				await WriteSimpleAsync(stream, 200, "OK", "application/json", req.Body, null, ct).ConfigureAwait(false);
				return;
			}

			if (req.Path.StartsWith("/users/", StringComparison.Ordinal)) {
				var id = req.Path["/users/".Length..];
				await WriteSimpleAsync(stream, 200, "OK", "application/json", Encoding.UTF8.GetBytes($"{{\"id\":{id},\"name\":\"User-{id}\"}}"), null, ct).ConfigureAwait(false);
				return;
			}

			await WriteSimpleAsync(stream, 404, "Not Found", "text/plain", Encoding.UTF8.GetBytes("not found"), null, ct).ConfigureAwait(false);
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
