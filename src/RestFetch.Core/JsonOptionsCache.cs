using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RestFetch;

internal static class JsonOptionsCache {
	private static readonly ConditionalWeakTable<JsonSerializerOptions, ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions>> s_cache = new();

	public static readonly JsonSerializerOptions DefaultOptions = CreateDefaultOptions();

	private static JsonSerializerOptions CreateDefaultOptions() {
		var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
		return options;
	}

	public static JsonSerializerOptions Get(JsonSerializerOptions baseOptions, JsonSerializerContext jsonContext) {
		var perBase = s_cache.GetValue(baseOptions, static _ => new ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions>());
		if (perBase.TryGetValue(jsonContext, out var cached)) {
			return cached;
		}

		var created = new JsonSerializerOptions(baseOptions) {
			TypeInfoResolver = jsonContext
		};
		created.MakeReadOnly();
		return perBase.GetValue(jsonContext, _ => created);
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
