using System.Text.Json;
using System.Text.Json.Serialization;

namespace RestFetch;

public sealed class EmptyStringToIntConverter: JsonConverter<int?> {
	public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType switch {
			JsonTokenType.Number => reader.GetInt32(),
			JsonTokenType.Null => null,
			JsonTokenType.String => null,
			_ => null
		};

	public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options) {
		if (value is int v) {
			writer.WriteNumberValue(v);
		} else {
			writer.WriteNullValue();
		}
	}
}

public sealed class EmptyStringToBoolConverter: JsonConverter<bool?> {
	public override bool? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType switch {
			JsonTokenType.True => true,
			JsonTokenType.False => false,
			JsonTokenType.Null => null,
			JsonTokenType.String => null,
			_ => null
		};

	public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options) {
		if (value is bool v) {
			writer.WriteBooleanValue(v);
		} else {
			writer.WriteNullValue();
		}
	}
}
