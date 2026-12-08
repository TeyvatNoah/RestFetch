using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace RestFetch;

public interface IHttpClientProxy: IHttpClientProxy<HttpClientProxy, HttpResponseMessage>;

public sealed class HttpClientProxy: IHttpClientProxy {
	private readonly Func<HttpClient>? _factory;
	private readonly HttpClient? _client;
	private readonly HttpCompletionOption _completionOption;

	public object? Options { get; init; }

	public string? BaseAddress {
		get => _client?.BaseAddress?.ToString() ?? field;
		set {
			if (_client is null) {
				field = string.IsNullOrEmpty(value) ? null : value;
			} else {
				_client.BaseAddress = string.IsNullOrEmpty(value) ? null : new Uri(value, new UriCreationOptions {
					DangerousDisablePathAndQueryCanonicalization = true
				});
			}
		}
	}

	public HttpClientProxy(HttpClientProxyOptions options) {
		Options = options;
		if (options.Value is HttpClientProxyOptions.HttpClientProxyFactoryOptions factoryOptions) {
			_factory = factoryOptions.Factory;
			_completionOption = factoryOptions.CompletionOption;
		} else if (options.Value is HttpClientProxyOptions.HttpClientProxyMessageHandlerOptions handlerOptions) {
			_client = new HttpClient(handlerOptions.Handler, !handlerOptions.SharedHandler);
			_completionOption = handlerOptions.CompletionOption;
		} else {
			_completionOption = HttpCompletionOption.ResponseHeadersRead;
		}
	}

	public HttpClientProxy(): this(new HttpClientProxyOptions.HttpClientProxyMessageHandlerOptions(
		new SocketsHttpHandler {
			AllowAutoRedirect = true,
			AutomaticDecompression = DecompressionMethods.All,
			PooledConnectionLifetime = TimeSpan.FromMinutes(2),
			MaxConnectionsPerServer = 100,
			UseCookies = false,
			SslOptions = new() {
				EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
				CertificateRevocationCheckMode = X509RevocationMode.Online
			}
		}) {
		SharedHandler = false
	}) { }

	public HttpClientProxy(HttpMessageHandler handler): this(new HttpClientProxyOptions.HttpClientProxyMessageHandlerOptions(handler) {
		SharedHandler = false
	}) { }

	public Task<HttpResponseMessage> SendAsync<TRequestBodyContent>(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token) {
		var msg = resourceManager.TakeOwnership(new HttpRequestMessage(context.HttpMethod, context.Url));

		if (body is HttpContent content) {
			msg.Content = content;
		} else if (body is not null) {
			ThrowHelper.ThrowContentException(body.GetType());
		}

		if (context.Headers is { Count: > 0 } headers) {
			foreach (var header in headers) {
				if (header.IsOverride && msg.Headers.NonValidated.Contains(header.Key)) {
					msg.Headers.Remove(header.Key);
				}

				if (msg.Headers.TryAddWithoutValidation(header.Key, header.Value)) {
					continue;
				}

				if (msg.Content is not null) {
					if (header.IsOverride) {
						msg.Content.Headers.Remove(header.Key);
					}

					if (msg.Content.Headers.TryAddWithoutValidation(header.Key, header.Value)) {
						continue;
					}
				}

				ThrowHelper.ThrowHeaderException(header.Key, header.Value);
			}
		}

		if (context.Metadata is { Count: > 0 } metadata) {
			foreach (var (key, value) in metadata) {
				msg.Options.Set(new HttpRequestOptionsKey<object?>(key), value);
			}
		}

		// IHttpClientFactory 产出的 HttpClient 不拥有底层 handler, 严禁注册进 ResourceManager 提前释放(ADR-0011)
		var client = _factory?.Invoke() ?? _client;
		if (client is null) {
			ThrowHelper.ThrowUnreachable("HttpClientProxy has neither a HttpClient nor a factory.");
		}

		return client.SendAsync(msg, _completionOption, token);
	}

	public static HttpClientProxy Create(string? baseAddress)
		=> new() {
			BaseAddress = baseAddress
		};

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Dispose() => _client?.Dispose();
}
