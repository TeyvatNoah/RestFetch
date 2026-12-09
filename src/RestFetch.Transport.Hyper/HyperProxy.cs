using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace RestFetch.Transport.Hyper;

/// <summary>
/// High-performance <see cref="IHttpClientProxy{TSelf, TResponse}"/> backed by the native Rust <c>hyper 1.x</c>
/// HTTP/1.1 + HTTP/2 + <c>rustls</c> engine.
/// </summary>
[TransportDefaults(
	ExceptionFactory = typeof(HyperExceptionFactory),
	RetryPredicate = typeof(HyperRetryPredicate),
	BodySerializer = typeof(HyperRequestBodySerializer),
	ResponseDeserializer = typeof(HyperResponseDeserializer))]
public sealed unsafe class HyperProxy: IHttpClientProxy<HyperProxy, HyperResponse> {
	private readonly HyperClientHandle _client;

	public string? BaseAddress { get; set; }

	public object? Options { get; init; }

	public HyperClientOptions ClientOptions { get; }

	public HyperProxy(): this(new HyperClientOptions()) { }

	public HyperProxy(HyperClientOptions options) {
		NativeMethods.EnsureAbiCompatible();
		ClientOptions = options;
		Options = options;

		byte[]? proxyUtf8 = string.IsNullOrEmpty(options.ProxyAddress) ? null : Encoding.UTF8.GetBytes(options.ProxyAddress);
		byte[]? uaUtf8 = string.IsNullOrEmpty(options.DefaultUserAgent) ? null : Encoding.UTF8.GetBytes(options.DefaultUserAgent);

		var errBuf = stackalloc byte[512];
		fixed (byte* proxyPtr = proxyUtf8)
		fixed (byte* uaPtr = uaUtf8) {
			var cfg = new NativeMethods.RfHyperClientConfig {
				StructSize = (uint)sizeof(NativeMethods.RfHyperClientConfig),
				HttpVersionMode = (byte)options.HttpVersionMode,
				AutoDecompress = options.AutomaticDecompression ? (byte)1 : (byte)0,
				FollowRedirects = options.AllowAutoRedirect ? (byte)1 : (byte)0,
				MaxRedirects = options.MaxAutomaticRedirections,
				DangerAcceptInvalidCerts = options.DangerAcceptInvalidCertificates ? (byte)1 : (byte)0,
				PoolMaxIdlePerHost = (uint)Math.Max(0, options.MaxIdleConnectionsPerHost),
				PoolIdleTimeoutMs = (ulong)Math.Max(0, (long)options.PooledConnectionIdleTimeout.TotalMilliseconds),
				ConnectTimeoutMs = options.ConnectTimeout is { } ct ? (ulong)Math.Max(0, (long)ct.TotalMilliseconds) : 0UL,
				WorkerThreads = (uint)Math.Max(0, options.WorkerThreads),
				ProxyUrlPtr = proxyPtr,
				ProxyUrlLen = (nuint)(proxyUtf8?.Length ?? 0),
				UserAgentPtr = uaPtr,
				UserAgentLen = (nuint)(uaUtf8?.Length ?? 0)
			};

			var rawClient = NativeMethods.ClientCreate(&cfg, errBuf, 512);
			if (rawClient == 0) {
				var len = 0;
				while (len < 512 && errBuf[len] != 0) {
					++len;
				}

				var msg = len > 0 ? Encoding.UTF8.GetString(errBuf, len) : "Unknown native Hyper client creation error.";
				throw new InvalidOperationException($"Failed to initialize HyperProxy: {msg}");
			}

			_client = new HyperClientHandle(rawClient);
		}
	}

	public static HyperProxy Create(string? baseAddress) => new() { BaseAddress = baseAddress };

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	internal HyperClientHandle GetNativeHandleOrThrow() {
		ObjectDisposedException.ThrowIf(_client.IsClosed || _client.IsInvalid, this);
		return _client;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public Task<HyperResponse> SendAsync<TRequestBodyContent>(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token)
		=> SendWithBaseAddressAsync(BaseAddress, body, context, resourceManager, token);

	internal Task<HyperResponse> SendWithBaseAddressAsync<TRequestBodyContent>(
		string? baseAddress,
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token) {
		var client = GetNativeHandleOrThrow();
		token.ThrowIfCancellationRequested();

		var url = ResolveFullUrl(baseAddress, context.Url);
		var methodStr = context.HttpMethod.Method;
		var streamMode = ShouldStreamResponse(context);

		ReadOnlySpan<byte> bodySpan = default;
		string? bodyContentType = null;
		if (body is HyperRequestBody hyperBody) {
			bodySpan = hyperBody.AsSpan();
			bodyContentType = hyperBody.ContentType;
		} else if (body is not null) {
			ThrowHelper.ThrowContentException(body.GetType());
		}

		// Stack-allocate UTF-8 bytes for typical short URLs/methods/headers to keep managed allocations near zero.
		var methodLen = Encoding.UTF8.GetByteCount(methodStr);
		var urlLen = Encoding.UTF8.GetByteCount(url);
		Span<byte> methodStack = methodLen <= 32 ? stackalloc byte[methodLen] : new byte[methodLen];
		Span<byte> urlStack = urlLen <= 512 ? stackalloc byte[urlLen] : new byte[urlLen];
		Encoding.UTF8.GetBytes(methodStr, methodStack);
		Encoding.UTF8.GetBytes(url, urlStack);

		var headers = context.Headers;
		var headerCount = headers?.Count ?? 0;
		var hasExplicitContentType = false;
		var totalHeaderBytes = 0;
		if (headers is { Count: > 0 }) {
			foreach (var h in headers) {
				if (string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)) {
					hasExplicitContentType = true;
				}
				totalHeaderBytes += Encoding.UTF8.GetByteCount(h.Key) + Encoding.UTF8.GetByteCount(h.Value);
			}
		}

		var injectContentType = !hasExplicitContentType && !string.IsNullOrEmpty(bodyContentType);
		if (injectContentType) {
			++headerCount;
			totalHeaderBytes += "Content-Type".Length + Encoding.UTF8.GetByteCount(bodyContentType!);
		}

		byte[]? rentedHeaderBytes = null;
		NativeMethods.RfHyperHeader[]? rentedHeaderStructs = null;
		Span<byte> headerBytesSpan = totalHeaderBytes <= 1024
			? stackalloc byte[totalHeaderBytes]
			: (rentedHeaderBytes = ArrayPool<byte>.Shared.Rent(totalHeaderBytes));
		Span<NativeMethods.RfHyperHeader> headerStructsSpan = headerCount <= 16
			? stackalloc NativeMethods.RfHyperHeader[headerCount]
			: (rentedHeaderStructs = ArrayPool<NativeMethods.RfHyperHeader>.Shared.Rent(headerCount));

		var slot = InflightOperationTable.RentSendSlot(this, client, token, out var gen, out var tcs);
		var userHandle = InflightOperationTable.SendSlot.MakeHandle(slot.Index, gen);
		var addedRef = false;

		try {
			client.DangerousAddRef(ref addedRef);
			var rawClient = client.DangerousGetHandle();

			fixed (byte* methodPtr = methodStack)
			fixed (byte* urlPtr = urlStack)
			fixed (byte* bodyPtr = bodySpan)
			fixed (byte* headerBytesBase = headerBytesSpan)
			fixed (NativeMethods.RfHyperHeader* headersPtr = headerStructsSpan) {
				var offset = 0;
				var hIdx = 0;

				if (headers is { Count: > 0 }) {
					foreach (var h in headers) {
						var kLen = Encoding.UTF8.GetBytes(h.Key, headerBytesSpan[offset..]);
						var kPtr = headerBytesBase + offset;
						offset += kLen;

						var vLen = Encoding.UTF8.GetBytes(h.Value, headerBytesSpan[offset..]);
						var vPtr = headerBytesBase + offset;
						offset += vLen;

						headersPtr[hIdx++] = new NativeMethods.RfHyperHeader {
							NamePtr = kPtr,
							NameLen = (nuint)kLen,
							ValuePtr = vPtr,
							ValueLen = (nuint)vLen
						};
					}
				}

				if (injectContentType) {
					var kLen = Encoding.ASCII.GetBytes("Content-Type", headerBytesSpan[offset..]);
					var kPtr = headerBytesBase + offset;
					offset += kLen;

					var vLen = Encoding.UTF8.GetBytes(bodyContentType!, headerBytesSpan[offset..]);
					var vPtr = headerBytesBase + offset;
					offset += vLen;

					headersPtr[hIdx++] = new NativeMethods.RfHyperHeader {
						NamePtr = kPtr,
						NameLen = (nuint)kLen,
						ValuePtr = vPtr,
						ValueLen = (nuint)vLen
					};
				}

				var req = new NativeMethods.RfHyperRequest {
					MethodPtr = methodPtr,
					MethodLen = (nuint)methodLen,
					UrlPtr = urlPtr,
					UrlLen = (nuint)urlLen,
					HeadersPtr = hIdx > 0 ? headersPtr : null,
					HeadersCount = (nuint)hIdx,
					BodyPtr = bodySpan.IsEmpty ? null : bodyPtr,
					BodyLen = (nuint)bodySpan.Length,
					StreamMode = streamMode ? (byte)1 : (byte)0,
					TimeoutMs = 0
				};

				ulong opId = 0;
				var rc = NativeMethods.Send(
					rawClient,
					&req,
					&opId,
					&InflightOperationTable.OnSendComplete,
					userHandle);

				if (rc != NativeMethods.RfOk) {
					slot.ResetAndRecycle(gen);
					return Task.FromException<HyperResponse>(
						new HyperTransportException(rc, $"rf_hyper_send rejected request (code {rc})."));
				}

				slot.AttachOpId(gen, opId);
			}
		} catch {
			slot.ResetAndRecycle(gen);
			throw;
		} finally {
			if (addedRef) {
				client.DangerousRelease();
			}

			if (rentedHeaderBytes is not null) {
				ArrayPool<byte>.Shared.Return(rentedHeaderBytes);
			}

			if (rentedHeaderStructs is not null) {
				ArrayPool<NativeMethods.RfHyperHeader>.Shared.Return(rentedHeaderStructs);
			}
		}

		return tcs.Task;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool ShouldStreamResponse(ApiContext context) {
		if (context.ReturnsAsyncEnumerable) {
			return true;
		}

		return context.ReturnTypeInfo.ReturnTypeKind is ReturnTypeKind.Stream
			or ReturnTypeKind.SseEvent
			or ReturnTypeKind.SseItem
			or ReturnTypeKind.SseData;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static string ResolveFullUrl(string? baseAddress, string? url) {
		if (string.IsNullOrEmpty(url)) {
			return baseAddress ?? string.Empty;
		}

		if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
			|| url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) {
			return url;
		}

		if (string.IsNullOrEmpty(baseAddress)) {
			return url;
		}

		var baseHasSlash = baseAddress[^1] == '/';
		var urlHasSlash = url[0] == '/';
		return (baseHasSlash, urlHasSlash) switch {
			(true, true) => string.Concat(baseAddress.AsSpan(0, baseAddress.Length - 1), url),
			(false, false) => string.Concat(baseAddress, "/", url),
			_ => string.Concat(baseAddress, url)
		};
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Dispose() => _client.Dispose();
}
