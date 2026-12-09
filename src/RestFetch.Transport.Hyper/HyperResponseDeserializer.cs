using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using RestFetch.WebUtilities;

namespace RestFetch.Transport.Hyper;

/// <summary>
/// Full response deserializer suite for <see cref="HyperResponse"/> mirroring <c>RestFetch.ResponseBodyDeserializer</c>.
/// Registered via <see cref="TransportDefaultsAttribute"/> on <see cref="HyperProxy"/>.
/// </summary>
public static class HyperResponseDeserializer {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsEmptyBodyResponse(HyperResponse resp)
		=> resp.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotModified
			|| (!resp.IsStreaming && resp.BodyLength == 0)
			|| resp.ContentLength == 0;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsJsonMediaType(string? mediaType)
		=> mediaType is not null
			&& (string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase)
				|| mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase));

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsEventStreamMediaType(string? mediaType)
		=> string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase);

	public sealed class Json: IResponseBodyDeserializer<HyperResponse> {
		public static Task<TResponseBody?> Parse<TResponseBody>(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			if (IsEmptyBodyResponse(resp)) {
				return Task.FromResult<TResponseBody?>(default);
			}

			var mediaType = resp.MediaType;
			if (!IsJsonMediaType(mediaType)) {
				ThrowHelper.ThrowNotSupportedContentType(mediaType);
			}

			if (!resp.IsStreaming) {
				// Zero-copy fast path: deserialize directly from Rust native Bytes memory!
				if (jsonContext is not null && (context.Options as HyperClientOptions)?.DeserializerOptions is null) {
					if (jsonContext.GetTypeInfo(typeof(TResponseBody)) is JsonTypeInfo<TResponseBody> directTypeInfo) {
						return Task.FromResult(JsonSerializer.Deserialize(resp.BodySpan, directTypeInfo));
					}
				}

				var effectiveOptions = HyperJsonOptions.ResolveDeserializer(context, jsonContext);
				if (effectiveOptions.TryGetTypeInfo<TResponseBody>(out var typeInfo)) {
					return Task.FromResult(JsonSerializer.Deserialize(resp.BodySpan, typeInfo));
				}

				if (!JsonSerializer.IsReflectionEnabledByDefault) {
					ThrowHelper.ThrowAotReflectionUnavailable(typeof(TResponseBody));
				}

				return Task.FromResult(DeserializeSpanWithReflection<TResponseBody>(resp.BodySpan, effectiveOptions));
			}

			return ParseStreamingJsonAsync<TResponseBody>(resp, context, jsonContext, cancellationToken);
		}

		private static async Task<TResponseBody?> ParseStreamingJsonAsync<TResponseBody>(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken ct) {
			var effectiveOptions = HyperJsonOptions.ResolveDeserializer(context, jsonContext);
			var stream = resp.AsStream();
			try {
				if (effectiveOptions.TryGetTypeInfo<TResponseBody>(out var typeInfo)) {
					return await JsonSerializer.DeserializeAsync(stream, typeInfo, ct).ConfigureAwait(false);
				}

				if (!JsonSerializer.IsReflectionEnabledByDefault) {
					ThrowHelper.ThrowAotReflectionUnavailable(typeof(TResponseBody));
				}

				return await DeserializeStreamWithReflectionAsync<TResponseBody>(stream, effectiveOptions, ct).ConfigureAwait(false);
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static T? DeserializeSpanWithReflection<T>(ReadOnlySpan<byte> span, JsonSerializerOptions options)
			=> JsonSerializer.Deserialize<T>(span, options);

		[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection fallback guarded by JsonSerializer.IsReflectionEnabledByDefault.")]
		private static ValueTask<T?> DeserializeStreamWithReflectionAsync<T>(System.IO.Stream stream, JsonSerializerOptions options, CancellationToken ct)
			=> JsonSerializer.DeserializeAsync<T>(stream, options, ct);
	}

	public sealed class PlainText: IResponseBodyDeserializer<HyperResponse, string> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static Task<string?> Parse(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			if (IsEmptyBodyResponse(resp)) {
				return Task.FromResult<string?>(string.Empty);
			}

			return resp.IsStreaming
				? ReadAsync(resp, cancellationToken)
				: Task.FromResult<string?>(resp.ReadAsString());

			static async Task<string?> ReadAsync(HyperResponse r, CancellationToken ct)
				=> await r.ReadAsStringAsync(ct).ConfigureAwait(false);
		}
	}

	public sealed class ByteArray: IResponseBodyDeserializer<HyperResponse, byte[]> {
		private static readonly Task<byte[]?> s_empty = Task.FromResult<byte[]?>([]);

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static Task<byte[]?> Parse(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			if (IsEmptyBodyResponse(resp)) {
				return s_empty;
			}

			return resp.IsStreaming
				? ReadAsync(resp, cancellationToken)
				: Task.FromResult<byte[]?>(resp.ReadAsByteArray());

			static async Task<byte[]?> ReadAsync(HyperResponse r, CancellationToken ct)
				=> await r.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
		}
	}

	public sealed class Stream: IResponseBodyDeserializer<HyperResponse, System.IO.Stream> {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static Task<System.IO.Stream?> Parse(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken)
			=> Task.FromResult<System.IO.Stream?>(new ResponseStream(resp.AsStream(), resp));
	}

	public sealed class JsonNode: IResponseBodyDeserializer<HyperResponse, System.Text.Json.Nodes.JsonNode> {
		public static Task<System.Text.Json.Nodes.JsonNode?> Parse(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			if (IsEmptyBodyResponse(resp)) {
				return Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null);
			}

			var mediaType = resp.MediaType;
			if (!IsJsonMediaType(mediaType)) {
				ThrowHelper.ThrowNotSupportedContentType(mediaType);
			}

			if (!resp.IsStreaming) {
				var reader = new Utf8JsonReader(resp.BodySpan);
				return Task.FromResult(System.Text.Json.Nodes.JsonNode.Parse(ref reader));
			}

			return ParseStreamingAsync(resp, cancellationToken);

			static async Task<System.Text.Json.Nodes.JsonNode?> ParseStreamingAsync(HyperResponse r, CancellationToken ct) {
				var stream = r.AsStream();
				try {
					return await System.Text.Json.Nodes.JsonNode.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
				} finally {
					await stream.DisposeAsync().ConfigureAwait(false);
				}
			}
		}
	}

	public sealed class JsonDocument: IResponseBodyDeserializer<HyperResponse, System.Text.Json.JsonDocument> {
		public static Task<System.Text.Json.JsonDocument?> Parse(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			if (IsEmptyBodyResponse(resp)) {
				return Task.FromResult<System.Text.Json.JsonDocument?>(null);
			}

			var mediaType = resp.MediaType;
			if (!IsJsonMediaType(mediaType)) {
				ThrowHelper.ThrowNotSupportedContentType(mediaType);
			}

			if (!resp.IsStreaming) {
				var reader = new Utf8JsonReader(resp.BodySpan);
				return Task.FromResult<System.Text.Json.JsonDocument?>(System.Text.Json.JsonDocument.ParseValue(ref reader));
			}

			return ParseStreamingAsync(resp, cancellationToken);

			static async Task<System.Text.Json.JsonDocument?> ParseStreamingAsync(HyperResponse r, CancellationToken ct) {
				var stream = r.AsStream();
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
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			var content = await PlainText.Parse(resp, context, jsonContext, cancellationToken).ConfigureAwait(false);
			return new ApiResponse<string>(resp.StatusCode, resp.ReasonPhrase, context.Url, content, resp.SnapshotHeaders());
		}

		public static async Task<ApiResponse<byte[]>> ParseByteArray(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			var content = await ByteArray.Parse(resp, context, jsonContext, cancellationToken).ConfigureAwait(false);
			return new ApiResponse<byte[]>(resp.StatusCode, resp.ReasonPhrase, context.Url, content, resp.SnapshotHeaders());
		}

		public static async Task<ApiResponse<System.Text.Json.Nodes.JsonNode>> ParseJsonNode(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			var content = await JsonNode.Parse(resp, context, jsonContext, cancellationToken).ConfigureAwait(false);
			return new ApiResponse<System.Text.Json.Nodes.JsonNode>(resp.StatusCode, resp.ReasonPhrase, context.Url, content, resp.SnapshotHeaders());
		}

		public static async Task<ApiResponse<System.Text.Json.JsonDocument>> ParseJsonDocument(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			var content = await JsonDocument.Parse(resp, context, jsonContext, cancellationToken).ConfigureAwait(false);
			return new ApiResponse<System.Text.Json.JsonDocument>(resp.StatusCode, resp.ReasonPhrase, context.Url, content, resp.SnapshotHeaders());
		}

		public static async Task<ApiResponse<T>> ParseJson<T>(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			CancellationToken cancellationToken) {
			var content = await Json.Parse<T>(resp, context, jsonContext, cancellationToken).ConfigureAwait(false);
			return new ApiResponse<T>(resp.StatusCode, resp.ReasonPhrase, context.Url, content, resp.SnapshotHeaders());
		}
	}

	public static class AsyncEnumerable {
		public static async IAsyncEnumerable<SseEventResult<string?>> ParseSseString(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = resp.AsStream();
			try {
				await foreach (var item in SseEventParser.ParseDataAsync<string, StringSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item.IsError ? SseEventResult<string?>.Fail(item.Error) : SseEventResult<string?>.Ok(item.Value);
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<System.Text.Json.Nodes.JsonNode?>> ParseSseJsonNode(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = resp.AsStream();
			try {
				await foreach (var item in SseEventParser.ParseDataAsync<System.Text.Json.Nodes.JsonNode?, JsonNodeSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<System.Text.Json.JsonDocument?>> ParseSseJsonDocument(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = resp.AsStream();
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
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = resp.AsStream();
			try {
				await foreach (var item in SseEventParser.ParseEventsAsync(stream, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseEvent<string?>>> ParseSseEventString(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = resp.AsStream();
			try {
				await foreach (var item in SseEventParser.ParseEventsAsync<string?, StringNullableSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseEvent<System.Text.Json.Nodes.JsonNode?>>> ParseSseEventJsonNode(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = resp.AsStream();
			try {
				await foreach (var item in SseEventParser.ParseEventsAsync<System.Text.Json.Nodes.JsonNode?, JsonNodeSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseEvent<System.Text.Json.JsonDocument?>>> ParseSseEventJsonDocument(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = resp.AsStream();
			try {
				await foreach (var item in SseEventParser.ParseEventsAsync<System.Text.Json.JsonDocument?, JsonDocumentNullableSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseEvent<T?>>> ParseSseEventJson<T>(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var effectiveOptions = HyperJsonOptions.ResolveDeserializer(context, jsonContext);
			var stream = resp.AsStream();
			try {
				if (effectiveOptions.TryGetTypeInfo<T>(out var typeInfo)) {
					await foreach (var item in SseEventParser.ParseEventsAsync<T?, JsonTypeInfoSseDataMapper<T>>(
						stream,
						new(typeInfo),
						leaveOpen: true,
						cancellationToken).ConfigureAwait(false)) {
						yield return item;
					}
					yield break;
				}

				if (!JsonSerializer.IsReflectionEnabledByDefault) {
					ThrowHelper.ThrowAotReflectionUnavailable(typeof(T));
				}

				await foreach (var item in SseEventParser.ParseEventsAsync<T?, JsonOptionsSseDataMapper<T>>(
					stream,
					new(effectiveOptions),
					leaveOpen: true,
					cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseItem<string?>>> ParseSseItemString(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = resp.AsStream();
			try {
				await foreach (var item in SseEventParser.ParseSseItemsAsync<string?, StringNullableSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseItem<System.Text.Json.Nodes.JsonNode?>>> ParseSseItemJsonNode(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = resp.AsStream();
			try {
				await foreach (var item in SseEventParser.ParseSseItemsAsync<System.Text.Json.Nodes.JsonNode?, JsonNodeSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseItem<System.Text.Json.JsonDocument?>>> ParseSseItemJsonDocument(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var stream = resp.AsStream();
			try {
				await foreach (var item in SseEventParser.ParseSseItemsAsync<System.Text.Json.JsonDocument?, JsonDocumentNullableSseDataMapper>(stream, default, cancellationToken).ConfigureAwait(false)) {
					yield return item;
				}
			} finally {
				await stream.DisposeAsync().ConfigureAwait(false);
			}
		}

		public static async IAsyncEnumerable<SseEventResult<SseItem<T?>>> ParseSseItemJson<T>(
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			EnsureEventStream(resp);
			var effectiveOptions = HyperJsonOptions.ResolveDeserializer(context, jsonContext);
			var stream = resp.AsStream();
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
			HyperResponse resp,
			ApiContext context,
			JsonSerializerContext? jsonContext,
			[EnumeratorCancellation] CancellationToken cancellationToken) {
			var mediaType = resp.MediaType;
			var effectiveOptions = HyperJsonOptions.ResolveDeserializer(context, jsonContext);

			if (IsEventStreamMediaType(mediaType)) {
				var stream = resp.AsStream();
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

				var stream = resp.AsStream();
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
		private static void EnsureEventStream(HyperResponse resp) {
			var mediaType = resp.MediaType;
			if (!IsEventStreamMediaType(mediaType)) {
				ThrowHelper.ThrowNotSupportedContentType(mediaType);
			}
		}

		private readonly struct StringNullableSseDataMapper: ISseDataMapper<string?> {
			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public string? Map(in ReadOnlySequence<byte> utf8Data) => Encoding.UTF8.GetString(utf8Data);
		}

		private readonly struct JsonDocumentNullableSseDataMapper: ISseDataMapper<System.Text.Json.JsonDocument?> {
			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public System.Text.Json.JsonDocument? Map(in ReadOnlySequence<byte> utf8Data) => System.Text.Json.JsonDocument.Parse(utf8Data);
		}
	}
}
