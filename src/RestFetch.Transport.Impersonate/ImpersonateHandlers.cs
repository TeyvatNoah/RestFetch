using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.Unicode;

using Polly.Retry;

namespace RestFetch.Transport.Impersonate;

internal static class ImpersonateJsonOptions {
	private static readonly JavaScriptEncoder s_cjkEncoder = JavaScriptEncoder.Create(
		UnicodeRanges.BasicLatin,
		UnicodeRanges.CjkUnifiedIdeographs,
		UnicodeRanges.Hiragana,
		UnicodeRanges.Katakana,
		UnicodeRanges.CjkSymbolsandPunctuation);

	internal static readonly JsonSerializerOptions DefaultSerializerAotOptions = new() {
		IncludeFields = true,
		Encoder = s_cjkEncoder,
		RespectNullableAnnotations = true,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
		ReferenceHandler = ReferenceHandler.IgnoreCycles,
		TypeInfoResolver = null
	};

	internal static readonly JsonSerializerOptions DefaultDeserializerAotOptions = new() {
		IncludeFields = true,
		RespectRequiredConstructorParameters = true,
		RespectNullableAnnotations = true,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
		UnknownTypeHandling = JsonUnknownTypeHandling.JsonElement
	};

	private static class ReflectionDefaults {
		public static readonly JsonSerializerOptions SerializerOptions = CreateWithEnumString(DefaultSerializerAotOptions);
		public static readonly JsonSerializerOptions DeserializerOptions = CreateWithEnumString(DefaultDeserializerAotOptions);

		private static JsonSerializerOptions CreateWithEnumString(JsonSerializerOptions baseOpts) {
			var opts = new JsonSerializerOptions(baseOpts);
			if (RuntimeFeature.IsDynamicCodeSupported) {
				opts.Converters.Add(CreateEnumStringConverter());
			}
			return opts;
		}

		[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported and JsonSerializer.IsReflectionEnabledByDefault.")]
		private static JsonStringEnumConverter CreateEnumStringConverter() => new(JsonNamingPolicy.CamelCase);
	}

	private static readonly ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions> s_defaultSerializerCache = new();
	private static readonly ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions> s_defaultDeserializerCache = new();
	private static readonly ConditionalWeakTable<JsonSerializerOptions, ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions>> s_customCache = new();

	internal static JsonSerializerOptions ResolveSerializer(ApiContext context, JsonSerializerContext? jsonContext) {
		var userOptions = (context.Options as ImpersonateClientOptions)?.SerializerOptions;
		if (jsonContext is not null) {
			if (userOptions is null) {
				return s_defaultSerializerCache.GetValue(jsonContext, static ctx => Combine(DefaultSerializerAotOptions, ctx));
			}

			return s_customCache
				.GetOrCreateValue(userOptions)
				.GetValue(jsonContext, ctx => Combine(userOptions, ctx));
		}

		if (userOptions is not null) {
			return userOptions;
		}

		return JsonSerializer.IsReflectionEnabledByDefault
			? ReflectionDefaults.SerializerOptions
			: DefaultSerializerAotOptions;
	}

	internal static JsonSerializerOptions ResolveDeserializer(ApiContext context, JsonSerializerContext? jsonContext) {
		var userOptions = (context.Options as ImpersonateClientOptions)?.DeserializerOptions;
		if (jsonContext is not null) {
			if (userOptions is null) {
				return s_defaultDeserializerCache.GetValue(jsonContext, static ctx => Combine(DefaultDeserializerAotOptions, ctx));
			}

			return s_customCache
				.GetOrCreateValue(userOptions)
				.GetValue(jsonContext, ctx => Combine(userOptions, ctx));
		}

		if (userOptions is not null) {
			return userOptions;
		}

		return JsonSerializer.IsReflectionEnabledByDefault
			? ReflectionDefaults.DeserializerOptions
			: DefaultDeserializerAotOptions;
	}

	private static JsonSerializerOptions Combine(JsonSerializerOptions baseOptions, JsonSerializerContext jsonContext) {
		var combined = new JsonSerializerOptions(baseOptions);
		combined.TypeInfoResolverChain.Insert(0, jsonContext);
		combined.MakeReadOnly();
		return combined;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	internal static JsonWriterOptions CreateWriterOptions(JsonSerializerOptions options) => new() {
		Encoder = options.Encoder,
		Indented = options.WriteIndented,
		MaxDepth = options.MaxDepth,
		IndentCharacter = options.IndentCharacter,
		IndentSize = options.IndentSize,
		NewLine = options.NewLine
	};
}

public sealed class ImpersonateExceptionFactory: IExceptionFactory<ImpersonateResponse> {
	public static ValueTask<Exception?> CreateException(
		ImpersonateResponse resp,
		ApiContext context,
		CancellationToken token) {
		if (resp.IsSuccessStatusCode) {
			return ValueTask.FromResult<Exception?>(null);
		}

		if (!resp.IsStreaming) {
			return ValueTask.FromResult<Exception?>(new RestFetchApiException(
				context.MethodName,
				context.Id,
				resp.Version,
				resp.ReasonPhrase,
				resp.StatusCode) {
				ResponseBody = resp.ReadAsString()
			});
		}

		return CreateStreamingExceptionAsync(resp, context, token);

		static async ValueTask<Exception?> CreateStreamingExceptionAsync(
			ImpersonateResponse response,
			ApiContext ctx,
			CancellationToken ct) {
			string? body = null;
			try {
				body = await response.ReadAsStringAsync(ct).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				throw;
			} catch {
				// Preserve status code exception if body read fails.
			}

			return new RestFetchApiException(
				ctx.MethodName,
				ctx.Id,
				response.Version,
				response.ReasonPhrase,
				response.StatusCode) {
				ResponseBody = body
			};
		}
	}
}

public sealed class ImpersonateRetryPredicate: IRetryPredicate<ImpersonateResponse> {
	public static Func<RetryPredicateArguments<ImpersonateResponse>, ValueTask<bool>> CreateShouldHandle(
		RetryOptions<ImpersonateResponse>? retryOptions,
		HttpMethod httpMethod) {
		return static args => {
			if (args.Context.CancellationToken.IsCancellationRequested) {
				return ValueTask.FromResult(false);
			}

			if (args.Outcome.Exception is { } ex) {
				if (args.Context.Properties.TryGetValue(AttemptExecutionState.PropertyKey, out var state)
					&& !state.InTransport) {
					return ValueTask.FromResult(false);
				}

				return ValueTask.FromResult(IsTransientException(ex));
			}

			if (args.Outcome.Result is { } resp) {
				return ValueTask.FromResult(IsTransientStatusCode(resp.StatusCode));
			}

			return ValueTask.FromResult(false);
		};
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void ValidateRequestBody<TRequestBody>(
		TRequestBody? body,
		RetryOptions<ImpersonateResponse>? retryOptions,
		ApiContext context) {
		if (body is Stream) {
			ThrowHelper.ThrowUnsafeRetryHttpRequestBody(nameof(ValidateRequestBody), typeof(TRequestBody).Name, context.Id);
		}
	}

	public static TimeSpan? ExtractRetryAfter(ImpersonateResponse resp) {
		if (resp.TryGetHeaderValue("retry-after") is { Length: > 0 } raw) {
			if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0) {
				return TimeSpan.FromSeconds(seconds);
			}

			if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var date)) {
				var delta = date - DateTimeOffset.UtcNow;
				return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
			}
		}

		return null;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsTransientException(Exception ex)
		=> ex is HttpRequestException
			or TimeoutException
			or Polly.Timeout.TimeoutRejectedException
			or RestFetchTimeoutException { IsAttemptTimeout: true }
			or OperationCanceledException { InnerException: TimeoutException };

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsTransientStatusCode(HttpStatusCode statusCode)
		=> statusCode is HttpStatusCode.RequestTimeout
			or HttpStatusCode.TooManyRequests
			or HttpStatusCode.InternalServerError
			or HttpStatusCode.BadGateway
			or HttpStatusCode.ServiceUnavailable
			or HttpStatusCode.GatewayTimeout;
}

public sealed class ImpersonateRequestBodySerializer: IRequestBodySerializer<ImpersonateRequestBody> {
	[ThreadStatic]
	private static PooledByteBufferWriter? t_writer;

	public static ValueTask<ImpersonateRequestBody> Serialize<TRequestBody>(
		TRequestBody? value,
		JsonSerializerContext? jsonContext,
		ApiContext context,
		CancellationToken cancellationToken) {
		if (value is null) {
			return ValueTask.FromResult<ImpersonateRequestBody>(null!);
		}

		if (typeof(TRequestBody) == typeof(ImpersonateRequestBody)) {
			return ValueTask.FromResult((ImpersonateRequestBody)(object)value);
		}

		if (typeof(TRequestBody) == typeof(string)) {
			return ValueTask.FromResult(ImpersonateRequestBody.FromString((string)(object)value));
		}

		if (typeof(TRequestBody) == typeof(byte[])) {
			return ValueTask.FromResult(ImpersonateRequestBody.FromBytes((byte[])(object)value));
		}

		if (typeof(TRequestBody) == typeof(ReadOnlyMemory<byte>)) {
			return ValueTask.FromResult(ImpersonateRequestBody.FromBytes((ReadOnlyMemory<byte>)(object)value));
		}

		if (value is Stream stream) {
			return ReadStreamBodyAsync(stream, "application/octet-stream", leaveOpen: true, cancellationToken);
		}

		if (value is IStreamFactory streamFactory) {
			return ReadStreamFactoryBodyAsync(streamFactory, cancellationToken);
		}

		if (value is IJsonBodyPayload jsonBody) {
			var opts = ImpersonateJsonOptions.ResolveSerializer(context, jsonContext);
			return ValueTask.FromResult(ImpersonateRequestBody.FromBytes(jsonBody.Serialize(opts), "application/json; charset=utf-8"));
		}

		if (value is FileInfo singleFile) {
			return SerializeMultipartFilesAsync([new RestFetchFileInfo(singleFile)], cancellationToken);
		}

		if (value is RestFetchFileInfo singleRfFile) {
			return SerializeMultipartFilesAsync([singleRfFile], cancellationToken);
		}

		if (value is IEnumerable<RestFetchFileInfo> rfFiles) {
			return SerializeMultipartFilesAsync(rfFiles, cancellationToken);
		}

		if (value is IEnumerable<FileInfo> files) {
			return SerializeMultipartFilesAsync(ToRestFetchFileInfos(files), cancellationToken);
		}

		var effectiveOptions = ImpersonateJsonOptions.ResolveSerializer(context, jsonContext);
		if (effectiveOptions.TryGetTypeInfo<TRequestBody>(out var typeInfo)) {
			return ValueTask.FromResult(SerializeJsonToPooledBody(value, typeInfo, effectiveOptions));
		}

		if (!JsonSerializer.IsReflectionEnabledByDefault) {
			ThrowHelper.ThrowAotReflectionUnavailable(typeof(TRequestBody));
		}

		return ValueTask.FromResult(SerializeJsonWithReflection(value, effectiveOptions));
	}

	private static IEnumerable<RestFetchFileInfo> ToRestFetchFileInfos(IEnumerable<FileInfo> files) {
		foreach (var file in files) {
			yield return new RestFetchFileInfo(file);
		}
	}

	private static async ValueTask<ImpersonateRequestBody> SerializeMultipartFilesAsync(
		IEnumerable<RestFetchFileInfo> files,
		CancellationToken ct) {
		var boundary = $"----RestFetchBoundary{Guid.NewGuid():N}";
		using var ms = new MemoryStream();
		var boundaryBytes = Encoding.ASCII.GetBytes($"--{boundary}\r\n");
		var crlf = "\r\n"u8.ToArray();

		foreach (var file in files) {
			ms.Write(boundaryBytes);
			var contentType = string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType;
			var header = $"Content-Disposition: form-data; name=\"{file.Name}\"; filename=\"{file.FileName}\"\r\nContent-Type: {contentType}\r\n\r\n";
			ms.Write(Encoding.UTF8.GetBytes(header));

			var fs = file.File.OpenRead();
			try {
				await fs.CopyToAsync(ms, ct).ConfigureAwait(false);
			} finally {
				await fs.DisposeAsync().ConfigureAwait(false);
			}

			ms.Write(crlf);
		}

		ms.Write(Encoding.ASCII.GetBytes($"--{boundary}--\r\n"));
		var len = (int)ms.Length;
		var rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, len));
		ms.GetBuffer().AsSpan(0, len).CopyTo(rented);
		return new ImpersonateRequestBody(rented, len, $"multipart/form-data; boundary={boundary}");
	}

	private static ImpersonateRequestBody SerializeJsonToPooledBody<T>(T value, JsonTypeInfo<T> typeInfo, JsonSerializerOptions options) {
		var writer = t_writer ??= new PooledByteBufferWriter();
		writer.Reset();
		using (var jsonWriter = new Utf8JsonWriter(writer, ImpersonateJsonOptions.CreateWriterOptions(options))) {
			JsonSerializer.Serialize(jsonWriter, value, typeInfo);
		}

		var (rented, length) = writer.DetachBuffer();
		return new ImpersonateRequestBody(rented, length, "application/json; charset=utf-8");
	}

	[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
	[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
	private static ImpersonateRequestBody SerializeJsonWithReflection<T>(T value, JsonSerializerOptions options) {
		var writer = t_writer ??= new PooledByteBufferWriter();
		writer.Reset();
		using (var jsonWriter = new Utf8JsonWriter(writer, ImpersonateJsonOptions.CreateWriterOptions(options))) {
			JsonSerializer.Serialize(jsonWriter, value, options);
		}

		var (rented, length) = writer.DetachBuffer();
		return new ImpersonateRequestBody(rented, length, "application/json; charset=utf-8");
	}

	/// <summary>
	/// Explicit <c>application/x-www-form-urlencoded</c> body serializer for <see cref="ImpersonateProxy"/>.
	/// Use via <c>[Body&lt;ImpersonateRequestBodySerializer.Form&gt;]</c> (aligned with <c>RequestBodySerializer.Form</c>).
	/// </summary>
	public sealed class Form: IRequestBodySerializer<IEnumerable<KeyValuePair<string, string>>, ImpersonateRequestBody> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static ValueTask<ImpersonateRequestBody> Serialize(
			IEnumerable<KeyValuePair<string, string>>? value,
			JsonSerializerContext? jsonContext,
			ApiContext context,
			CancellationToken cancellationToken) {
			if (value is null) {
				return ValueTask.FromResult<ImpersonateRequestBody>(null!);
			}

			return ValueTask.FromResult(SerializeFormUrlEncoded(value));
		}
	}

	private static ImpersonateRequestBody SerializeFormUrlEncoded(IEnumerable<KeyValuePair<string, string>> pairs) {
		var sb = new StringBuilder(128);
		var first = true;
		foreach (var kv in pairs) {
			if (!first) {
				sb.Append('&');
			}
			first = false;
			sb.Append(Uri.EscapeDataString(kv.Key));
			sb.Append('=');
			sb.Append(Uri.EscapeDataString(kv.Value ?? string.Empty));
		}

		return ImpersonateRequestBody.FromString(sb.ToString(), "application/x-www-form-urlencoded");
	}

	private static async ValueTask<ImpersonateRequestBody> ReadStreamFactoryBodyAsync(IStreamFactory factory, CancellationToken ct) {
		var stream = await factory.CreateAsync(ct).ConfigureAwait(false);
		try {
			return await ReadStreamBodyAsync(stream, factory.ContentType, leaveOpen: false, ct).ConfigureAwait(false);
		} finally {
			await stream.DisposeAsync().ConfigureAwait(false);
		}
	}

	private static async ValueTask<ImpersonateRequestBody> ReadStreamBodyAsync(
		Stream stream,
		string contentType,
		bool leaveOpen,
		CancellationToken ct) {
		using var ms = new MemoryStream();
		await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
		if (!leaveOpen) {
			await stream.DisposeAsync().ConfigureAwait(false);
		}

		var len = (int)ms.Length;
		var rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, len));
		ms.GetBuffer().AsSpan(0, len).CopyTo(rented);
		return new ImpersonateRequestBody(rented, len, contentType);
	}

	private sealed class PooledByteBufferWriter: IBufferWriter<byte> {
		private byte[]? _buffer;
		private int _written;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public void Reset() {
			if (_buffer is not null) {
				ArrayPool<byte>.Shared.Return(_buffer);
				_buffer = null;
			}
			_written = 0;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public (byte[] Buffer, int Length) DetachBuffer() {
			var buf = _buffer ?? ArrayPool<byte>.Shared.Rent(64);
			var len = _written;
			_buffer = null;
			_written = 0;
			return (buf, len);
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public void Advance(int count) => _written += count;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public Memory<byte> GetMemory(int sizeHint = 0) {
			EnsureCapacity(sizeHint);
			return _buffer!.AsMemory(_written);
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public Span<byte> GetSpan(int sizeHint = 0) {
			EnsureCapacity(sizeHint);
			return _buffer!.AsSpan(_written);
		}

		private void EnsureCapacity(int sizeHint) {
			var required = _written + Math.Max(sizeHint, 256);
			if (_buffer is null) {
				_buffer = ArrayPool<byte>.Shared.Rent(required);
			} else if (_buffer.Length < required) {
				var next = ArrayPool<byte>.Shared.Rent(Math.Max(required, _buffer.Length * 2));
				_buffer.AsSpan(0, _written).CopyTo(next);
				ArrayPool<byte>.Shared.Return(_buffer);
				_buffer = next;
			}
		}
	}
}
