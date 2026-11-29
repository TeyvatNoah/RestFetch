using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RestFetch;

internal static class JsonOptionsCache {
	private static readonly ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions> s_defaultSerializerContextCache = new();
	private static readonly ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions> s_defaultDeserializerContextCache = new();
	private static readonly ConditionalWeakTable<JsonSerializerOptions, ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions>> s_cache = new();

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static JsonSerializerOptions GetForDefaultSerializer(JsonSerializerContext jsonContext) {
		if (s_defaultSerializerContextCache.TryGetValue(jsonContext, out var cached)) {
			return cached;
		}

		return GetOrCreateSlow(s_defaultSerializerContextCache, RequestBodySerializer.DefaultAotOptions, jsonContext);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static JsonSerializerOptions GetForDefaultDeserializer(JsonSerializerContext jsonContext) {
		if (s_defaultDeserializerContextCache.TryGetValue(jsonContext, out var cached)) {
			return cached;
		}

		return GetOrCreateSlow(s_defaultDeserializerContextCache, ResponseBodyDeserializer.DefaultAotOptions, jsonContext);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static JsonSerializerOptions Get(JsonSerializerOptions baseOptions, JsonSerializerContext jsonContext) {
		if (ReferenceEquals(baseOptions, RequestBodySerializer.DefaultAotOptions)) {
			return GetForDefaultSerializer(jsonContext);
		}

		if (ReferenceEquals(baseOptions, ResponseBodyDeserializer.DefaultAotOptions)) {
			return GetForDefaultDeserializer(jsonContext);
		}

		var perBase = s_cache.GetValue(baseOptions, static _ => new ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions>());
		if (perBase.TryGetValue(jsonContext, out var cached)) {
			return cached;
		}

		return GetOrCreateSlow(perBase, baseOptions, jsonContext);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static JsonSerializerOptions GetOrCreateSlow(
		ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions> table,
		JsonSerializerOptions baseOptions,
		JsonSerializerContext jsonContext) {
		var created = new JsonSerializerOptions(baseOptions) {
			TypeInfoResolver = jsonContext
		};
		created.MakeReadOnly();
		return table.GetValue(jsonContext, _ => created);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static JsonSerializerOptions GetOrCreate(JsonSerializerOptions baseOptions, JsonSerializerContext jsonContext)
		=> Get(baseOptions, jsonContext);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static JsonSerializerOptions? ExtractSerializerOptions(object? contextOptions)
		=> contextOptions switch {
			HttpClientProxyOptions proxyOptions when proxyOptions.Value is HttpClientProxyOptions.HttpClientProxyCommonOptions common => common.SerializerOptions,
			HttpClientProxyOptions.HttpClientProxyCommonOptions common => common.SerializerOptions,
			_ => null
		};

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static JsonSerializerOptions? ExtractDeserializerOptions(object? contextOptions)
		=> contextOptions switch {
			HttpClientProxyOptions proxyOptions when proxyOptions.Value is HttpClientProxyOptions.HttpClientProxyCommonOptions common => common.DeserializerOptions,
			HttpClientProxyOptions.HttpClientProxyCommonOptions common => common.DeserializerOptions,
			_ => null
		};
}
