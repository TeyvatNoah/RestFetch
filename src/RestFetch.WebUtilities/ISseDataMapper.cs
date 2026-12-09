using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace RestFetch.WebUtilities;

public interface ISseDataMapper<out TReturn> {
	TReturn Map(in ReadOnlySequence<byte> utf8Data);
}

public readonly struct StringSseDataMapper: ISseDataMapper<string> {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public string Map(in ReadOnlySequence<byte> utf8Data) => Encoding.UTF8.GetString(utf8Data);
}

public readonly struct JsonNodeSseDataMapper: ISseDataMapper<JsonNode?> {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public JsonNode? Map(in ReadOnlySequence<byte> utf8Data) {
		var reader = new Utf8JsonReader(utf8Data);
		return JsonNode.Parse(ref reader);
	}
}

public readonly struct JsonDocumentSseDataMapper: ISseDataMapper<JsonDocument> {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public JsonDocument Map(in ReadOnlySequence<byte> utf8Data) => JsonDocument.Parse(utf8Data);
}

public readonly struct JsonTypeInfoSseDataMapper<T>(JsonTypeInfo<T> typeInfo): ISseDataMapper<T?> {
	private readonly JsonTypeInfo<T> _typeInfo = typeInfo;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public T? Map(in ReadOnlySequence<byte> utf8Data) {
		var reader = new Utf8JsonReader(utf8Data);
		return JsonSerializer.Deserialize(ref reader, _typeInfo);
	}
}

public readonly struct JsonOptionsSseDataMapper<T>(JsonSerializerOptions options): ISseDataMapper<T?> {
	private readonly JsonSerializerOptions _options = options;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection fallback used only when no JsonSerializerContext is supplied.")]
	[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection fallback used only when no JsonSerializerContext is supplied.")]
	public T? Map(in ReadOnlySequence<byte> utf8Data) {
		var reader = new Utf8JsonReader(utf8Data);
		return JsonSerializer.Deserialize<T>(ref reader, _options);
	}
}

public readonly struct DelegateSseDataMapper<T>(Func<ReadOnlySequence<byte>, T> mapper): ISseDataMapper<T> {
	private readonly Func<ReadOnlySequence<byte>, T> _mapper = mapper;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public T Map(in ReadOnlySequence<byte> utf8Data) => _mapper(utf8Data);
}
