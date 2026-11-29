using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using RestFetch.WebUtilities;

namespace RestFetch;

public static class ResponseBodyDeserializer {
	internal static readonly JsonSerializerOptions DefaultAotOptions = new() {
		IncludeFields = true,
		RespectRequiredConstructorParameters = true,
		RespectNullableAnnotations = true,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
		UnknownTypeHandling = JsonUnknownTypeHandling.JsonElement,
		Converters = {
			new EmptyStringToBoolConverter(),
			new EmptyStringToByteConverter(),
			new EmptyStringToSByteConverter(),
			new EmptyStringToShortConverter(),
			new EmptyStringToUInt16Converter(),
			new EmptyStringToIntConverter(),
			new EmptyStringToUInt32Converter(),
			new EmptyStringToLongConverter(),
			new EmptyStringToUInt64Converter(),
			new EmptyStringToDecimalConverter(),
			new EmptyStringToFloatConverter(),
			new EmptyStringToDoubleConverter(),
		}
	};

	// 反射默认配置放到独立嵌套类中按需初始化, 且仅在 JsonSerializer.IsReflectionEnabledByDefault 为 true 时访问,
	// 以便 Native AOT / IL Trimming 彻底裁掉反射回退路径与 JsonStringEnumConverter。
	private static class ReflectionDefaults {
		public static readonly JsonSerializerOptions Options = CreateReflectionOptions();

		private static JsonSerializerOptions CreateReflectionOptions() {
			var options = new JsonSerializerOptions(DefaultAotOptions);

			// 枚举序列化为字符串(默认是数字)。JsonStringEnumConverter 需要动态代码来构造 JsonStringEnumConverter<TEnum>,
			// 因此 AOT 下不注册; 需要"枚举写成字符串"时请在 JsonSerializerContext 上声明 JsonStringEnumConverter<MyEnum>。
			if (RuntimeFeature.IsDynamicCodeSupported) {
				options.Converters.Add(CreateEnumStringConverter());
			}

			return options;
		}

		[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported and JsonSerializer.IsReflectionEnabledByDefault.")]
		private static JsonStringEnumConverter CreateEnumStringConverter() => new(JsonNamingPolicy.CamelCase);
	}


	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsEmptyBodyResponse(HttpResponseMessage resp)
		=> resp.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotModified
			|| resp.Content.Headers.ContentLength == 0;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsJsonMediaType(string? mediaType)
		=> mediaType is not null
			&& (string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase)
				|| mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase));

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsEventStreamMediaType(string? mediaType)
		=> string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase);

	private static JsonSerializerOptions ResolveEffectiveOptions(ApiContext context, JsonSerializerContext? jsonContext) {
		var userOptions = JsonOptionsCache.ExtractDeserializerOptions(context.Options);
		if (jsonContext is not null) {
			return userOptions is null
				? JsonOptionsCache.GetForDefaultDeserializer(jsonContext)
				: JsonOptionsCache.Get(userOptions, jsonContext);
		}

		if (userOptions is not null) {
			return userOptions;
		}

		return JsonSerializer.IsReflectionEnabledByDefault
			? ReflectionDefaults.Options
			: DefaultAotOptions;
	}

	private static KeyValuePair<string, IEnumerable<string>>[] SnapshotHeaders(HttpResponseMessage resp) {
		var list = new List<KeyValuePair<string, IEnumerable<string>>>(8);
		foreach (var header in resp.Headers) {
			list.Add(new(header.Key, [.. header.Value]));
		}

		if (resp.Content is not null) {
			foreach (var header in resp.Content.Headers) {
				list.Add(new(header.Key, [.. header.Value]));
			}
		}

		return [.. list];
	}

	public sealed class Json: IResponseBodyDeserializer {
		public static Task<TResponseBody?> Parse<TResponseBody>(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			if (IsEmptyBodyResponse(resp)) {
				return Task.FromResult<TResponseBody?>(default);
			}

			var contentType = resp.Content.Headers.ContentType;
			var mediaType = contentType?.MediaType;
			if (!IsJsonMediaType(mediaType)) {
				ThrowHelper.ThrowNotSupportedContentType(mediaType);
			}

			var effectiveOptions = ResolveEffectiveOptions(context, jsonContext);
			if (effectiveOptions.TryGetTypeInfo<TResponseBody>(out var typeInfo)) {
				var charSet = contentType?.CharSet;
				if (charSet is null
					|| string.Equals(charSet, "utf-8", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(charSet, "\"utf-8\"", StringComparison.OrdinalIgnoreCase)) {
					return ReadUtf8Async(resp.Content, typeInfo, cancellationToken);
				}

				return resp.Content.ReadFromJsonAsync(typeInfo, cancellationToken);
			}

			if (!JsonSerializer.IsReflectionEnabledByDefault) {
				ThrowHelper.ThrowAotReflectionUnavailable(typeof(TResponseBody));
			}

			return ReadWithReflection<TResponseBody>(resp, effectiveOptions, cancellationToken);
		}

		private static async Task<TResponseBody?> ReadUtf8Async<TResponseBody>(
			HttpContent content,
			System.Text.Json.Serialization.Metadata.JsonTypeInfo<TResponseBody> typeInfo,
			CancellationToken cancellationToken) {
			var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				return await JsonSerializer.DeserializeAsync(stream, typeInfo, cancellationToken).ConfigureAwait(false);
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		private static Task<TResponseBody?> ReadWithReflection<TResponseBody>(
			HttpResponseMessage resp,
			JsonSerializerOptions options,
			CancellationToken cancellationToken)
			=> resp.Content.ReadFromJsonAsync<TResponseBody>(options, cancellationToken);
	}

	public sealed class PlainText: IResponseBodyDeserializer<HttpResponseMessage, string> {
		public static Task<string?> Parse(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			if (IsEmptyBodyResponse(resp)) {
				return Task.FromResult<string?>(string.Empty);
			}

			return resp.Content.ReadAsStringAsync(cancellationToken)!;
		}
	}

	public sealed class Stream: IResponseBodyDeserializer<HttpResponseMessage, System.IO.Stream> {
		public static Task<System.IO.Stream?> Parse(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			return ReadStreamAsync(resp, cancellationToken);

			static async Task<System.IO.Stream?> ReadStreamAsync(HttpResponseMessage r, CancellationToken ct) {
				var inner = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
				return new ResponseStream(inner, r);
			}
		}
	}

	public sealed class JsonNode: IResponseBodyDeserializer<HttpResponseMessage, System.Text.Json.Nodes.JsonNode> {
		public static Task<System.Text.Json.Nodes.JsonNode?> Parse(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			if (IsEmptyBodyResponse(resp)) {
				return Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null);
			}

			var mediaType = resp.Content.Headers.ContentType?.MediaType;
			if (!IsJsonMediaType(mediaType)) {
				ThrowHelper.ThrowNotSupportedContentType(mediaType);
			}

			return ReadNodeAsync(resp, cancellationToken);

			static async Task<System.Text.Json.Nodes.JsonNode?> ReadNodeAsync(HttpResponseMessage r, CancellationToken ct) {
				var stream = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
				try {
					return await System.Text.Json.Nodes.JsonNode.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
				} finally {
					await stream.DisposeAsync().ConfigureAwait(false);
				}
			}
		}
	}

	public sealed class JsonDocument: IResponseBodyDeserializer<HttpResponseMessage, System.Text.Json.JsonDocument> {
		public static Task<System.Text.Json.JsonDocument?> Parse(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			if (IsEmptyBodyResponse(resp)) {
				return Task.FromResult<System.Text.Json.JsonDocument?>(null);
			}

			var mediaType = resp.Content.Headers.ContentType?.MediaType;
			if (!IsJsonMediaType(mediaType)) {
				ThrowHelper.ThrowNotSupportedContentType(mediaType);
			}

			return ReadDocAsync(resp, cancellationToken);

			static async Task<System.Text.Json.JsonDocument?> ReadDocAsync(HttpResponseMessage r, CancellationToken ct) {
				var stream = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
				try {
					return await System.Text.Json.JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
				} finally {
					await stream.DisposeAsync().ConfigureAwait(false);
				}
			}
		}
	}

	public static class ApiResponse {
		public static async Task<ApiResponse<string>> ParseString(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			var content = await PlainText.Parse(resp, context, jsonContext, cancellationToken).ConfigureAwait(false);
			return new ApiResponse<string>(resp.StatusCode, resp.ReasonPhrase, context.Url, content, SnapshotHeaders(resp));
		}

		public static async Task<ApiResponse<System.Text.Json.Nodes.JsonNode>> ParseJsonNode(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			var content = await JsonNode.Parse(resp, context, jsonContext, cancellationToken).ConfigureAwait(false);
			return new ApiResponse<System.Text.Json.Nodes.JsonNode>(resp.StatusCode, resp.ReasonPhrase, context.Url, content, SnapshotHeaders(resp));
		}

		public static async Task<ApiResponse<System.Text.Json.JsonDocument>> ParseJsonDocument(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			var content = await JsonDocument.Parse(resp, context, jsonContext, cancellationToken).ConfigureAwait(false);
			return new ApiResponse<System.Text.Json.JsonDocument>(resp.StatusCode, resp.ReasonPhrase, context.Url, content, SnapshotHeaders(resp));
		}

		public static async Task<ApiResponse<T>> ParseJson<T>(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			var content = await Json.Parse<T>(resp, context, jsonContext, cancellationToken).ConfigureAwait(false);
			return new ApiResponse<T>(resp.StatusCode, resp.ReasonPhrase, context.Url, content, SnapshotHeaders(resp));
		}
	}

	public static class AsyncEnumerable {
		public static async IAsyncEnumerable<SseEventResult<string?>> ParseSseString(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				await foreach (var item in SseEventParser.ParseDataAsync<string, StringSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item.IsError ? SseEventResult<string?>.Fail(item.Error) : SseEventResult<string?>.Ok(item.Value);
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<System.Text.Json.Nodes.JsonNode?>> ParseSseJsonNode(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				await foreach (var item in SseEventParser.ParseDataAsync<System.Text.Json.Nodes.JsonNode?, JsonNodeSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<System.Text.Json.JsonDocument?>> ParseSseJsonDocument(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				await foreach (var item in SseEventParser.ParseDataAsync<System.Text.Json.JsonDocument, JsonDocumentSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item.IsError
						? SseEventResult<System.Text.Json.JsonDocument?>.Fail(item.Error)
						: SseEventResult<System.Text.Json.JsonDocument?>.Ok(item.Value);
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseEvent>> ParseSseEvent(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				await foreach (var item in SseEventParser.ParseEventsAsync(stream, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseEvent<string?>>> ParseSseEventString(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				await foreach (var item in SseEventParser.ParseEventsAsync<string?, StringNullableSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseEvent<System.Text.Json.Nodes.JsonNode?>>> ParseSseEventJsonNode(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				await foreach (var item in SseEventParser.ParseEventsAsync<System.Text.Json.Nodes.JsonNode?, JsonNodeSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseEvent<System.Text.Json.JsonDocument?>>> ParseSseEventJsonDocument(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				await foreach (var item in SseEventParser.ParseEventsAsync<System.Text.Json.JsonDocument?, JsonDocumentNullableSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static IAsyncEnumerable<SseEventResult<SseEvent<T?>>> ParseSseEventJson<T>(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var effectiveOptions = ResolveEffectiveOptions(context, jsonContext);
			var streamTask = resp.Content.ReadAsStreamAsync(cancellationToken);
			if (streamTask.IsCompletedSuccessfully) {
				if (effectiveOptions.TryGetTypeInfo<T>(out var typeInfo)) {
					return SseEventParser.ParseEventsAsync<T?, JsonTypeInfoSseDataMapper<T>>(
						streamTask.Result,
						new(typeInfo),
						leaveOpen: false,
						cancellationToken);
				}

				if (!JsonSerializer.IsReflectionEnabledByDefault) {
					streamTask.Result.Dispose();
					ThrowHelper.ThrowAotReflectionUnavailable(typeof(T));
				}

				return SseEventParser.ParseEventsAsync<T?, JsonOptionsSseDataMapper<T>>(
					streamTask.Result,
					new(effectiveOptions),
					leaveOpen: false,
					cancellationToken);
			}

			return ParseSseEventJsonSlowAsync<T>(streamTask, effectiveOptions, cancellationToken);
		}

		private static async IAsyncEnumerable<SseEventResult<SseEvent<T?>>> ParseSseEventJsonSlowAsync<T>(
			Task<System.IO.Stream> streamTask,
			JsonSerializerOptions effectiveOptions,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			var stream = await streamTask.ConfigureAwait(false);
			try {
				if (effectiveOptions.TryGetTypeInfo<T>(out var typeInfo)) {
					await foreach (var item in SseEventParser.ParseEventsAsync<T?, JsonTypeInfoSseDataMapper<T>>(stream, new(typeInfo), cancellationToken).ConfigureAwait(false)) {
						yield return item;
					}
				} else {
					if (!JsonSerializer.IsReflectionEnabledByDefault) {
						ThrowHelper.ThrowAotReflectionUnavailable(typeof(T));
					}

					await foreach (var item in SseEventParser.ParseEventsAsync<T?, JsonOptionsSseDataMapper<T>>(stream, new(effectiveOptions), cancellationToken).ConfigureAwait(false)) {
						yield return item;
					}
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseItem<string?>>> ParseSseItemString(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				await foreach (var item in SseEventParser.ParseSseItemsAsync<string?, StringNullableSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseItem<System.Text.Json.Nodes.JsonNode?>>> ParseSseItemJsonNode(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				await foreach (var item in SseEventParser.ParseSseItemsAsync<System.Text.Json.Nodes.JsonNode?, JsonNodeSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseItem<System.Text.Json.JsonDocument?>>> ParseSseItemJsonDocument(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				await foreach (var item in SseEventParser.ParseSseItemsAsync<System.Text.Json.JsonDocument?, JsonDocumentNullableSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseItem<T?>>> ParseSseItemJson<T>(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var effectiveOptions = ResolveEffectiveOptions(context, jsonContext);
			var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
			try {
				if (effectiveOptions.TryGetTypeInfo<T>(out var typeInfo)) {
					await foreach (var item in SseEventParser.ParseSseItemsAsync<T?, JsonTypeInfoSseDataMapper<T>>(stream, new(typeInfo), cancellationToken).ConfigureAwait(false)) {
						yield return item;
					}
				} else {
					if (!JsonSerializer.IsReflectionEnabledByDefault) {
						ThrowHelper.ThrowAotReflectionUnavailable(typeof(T));
					}

					await foreach (var item in SseEventParser.ParseSseItemsAsync<T?, JsonOptionsSseDataMapper<T>>(stream, new(effectiveOptions), cancellationToken).ConfigureAwait(false)) {
						yield return item;
					}
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<T?>> ParseJsonOrSse<T>(
			HttpResponseMessage resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			var mediaType = resp.Content.Headers.ContentType?.MediaType;
			var effectiveOptions = ResolveEffectiveOptions(context, jsonContext);

			if (IsEventStreamMediaType(mediaType)) {
				var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
				try {
					if (effectiveOptions.TryGetTypeInfo<T>(out var typeInfo)) {
						await foreach (var item in SseEventParser.ParseDataAsync<T?, JsonTypeInfoSseDataMapper<T>>(stream, new(typeInfo), cancellationToken).ConfigureAwait(false)) {
							yield return item;
						}
					} else {
						if (!JsonSerializer.IsReflectionEnabledByDefault) {
							ThrowHelper.ThrowAotReflectionUnavailable(typeof(T));
						}

						await foreach (var item in SseEventParser.ParseDataAsync<T?, JsonOptionsSseDataMapper<T>>(stream, new(effectiveOptions), cancellationToken).ConfigureAwait(false)) {
							yield return item;
						}
					}
				} finally {
					await stream.DisposeAsync().ConfigureAwait(false);
				}

				yield break;
			}

			if (IsJsonMediaType(mediaType)) {
				if (IsEmptyBodyResponse(resp)) {
					yield break;
				}

				var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
				try {
					if (effectiveOptions.TryGetTypeInfo<T>(out var typeInfo)) {
						await foreach (var item in JsonSerializer.DeserializeAsyncEnumerable(stream, typeInfo, cancellationToken).ConfigureAwait(false)) {
							yield return SseEventResult<T?>.Ok(item);
						}
					} else {
						if (!JsonSerializer.IsReflectionEnabledByDefault) {
							ThrowHelper.ThrowAotReflectionUnavailable(typeof(T));
						}

						await foreach (var item in DeserializeArrayWithReflection<T>(stream, effectiveOptions, cancellationToken).ConfigureAwait(false)) {
							yield return SseEventResult<T?>.Ok(item);
						}
					}
				} finally {
					await stream.DisposeAsync().ConfigureAwait(false);
				}

				yield break;
			}

			ThrowHelper.ThrowNotSupportedContentType(mediaType);
		}

		[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		private static IAsyncEnumerable<T?> DeserializeArrayWithReflection<T>(
			System.IO.Stream stream,
			JsonSerializerOptions options,
			CancellationToken cancellationToken)
			=> JsonSerializer.DeserializeAsyncEnumerable<T>(stream, options, cancellationToken);

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static void EnsureEventStream(HttpResponseMessage resp) {
			var mediaType = resp.Content.Headers.ContentType?.MediaType;
			if (!IsEventStreamMediaType(mediaType)) {
				ThrowHelper.ThrowNotSupportedContentType(mediaType);
			}
		}

		private readonly struct StringNullableSseDataMapper: ISseDataMapper<string?> {
			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public string? Map(in System.Buffers.ReadOnlySequence<byte> utf8Data)
				=> System.Text.Encoding.UTF8.GetString(utf8Data);
		}

		private readonly struct JsonDocumentNullableSseDataMapper: ISseDataMapper<System.Text.Json.JsonDocument?> {
			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public System.Text.Json.JsonDocument? Map(in System.Buffers.ReadOnlySequence<byte> utf8Data)
				=> System.Text.Json.JsonDocument.Parse(utf8Data);
		}
	}
}
