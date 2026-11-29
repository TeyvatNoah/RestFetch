using System.Text.Json;
using System.Text.Json.Serialization;

namespace RestFetch;

public sealed class EmptyStringToSByteConverter: JsonConverter<sbyte?> {
	public override sbyte? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType is JsonTokenType.Number ? reader.GetSByte() : null;

	public override void Write(Utf8JsonWriter writer, sbyte? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToByteConverter: JsonConverter<byte?> {
	public override byte? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType is JsonTokenType.Number ? reader.GetByte() : null;

	public override void Write(Utf8JsonWriter writer, byte? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToShortConverter: JsonConverter<short?> {
	public override short? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType is JsonTokenType.Number ? reader.GetInt16() : null;

	public override void Write(Utf8JsonWriter writer, short? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToUInt16Converter: JsonConverter<ushort?> {
	public override ushort? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType is JsonTokenType.Number ? reader.GetUInt16() : null;

	public override void Write(Utf8JsonWriter writer, ushort? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToIntConverter: JsonConverter<int?> {
	public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType is JsonTokenType.Number ? reader.GetInt32() : null;

	public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToUInt32Converter: JsonConverter<uint?> {
	public override uint? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType is JsonTokenType.Number ? reader.GetUInt32() : null;

	public override void Write(Utf8JsonWriter writer, uint? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToLongConverter: JsonConverter<long?> {
	public override long? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType is JsonTokenType.Number ? reader.GetInt64() : null;

	public override void Write(Utf8JsonWriter writer, long? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToUInt64Converter: JsonConverter<ulong?> {
	public override ulong? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType is JsonTokenType.Number ? reader.GetUInt64() : null;

	public override void Write(Utf8JsonWriter writer, ulong? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToDecimalConverter: JsonConverter<decimal?> {
	public override decimal? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType is JsonTokenType.Number ? reader.GetDecimal() : null;

	public override void Write(Utf8JsonWriter writer, decimal? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToFloatConverter: JsonConverter<float?> {
	public override float? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType is JsonTokenType.Number ? reader.GetSingle() : null;

	public override void Write(Utf8JsonWriter writer, float? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue((double)value.Value);
		}
	}
}

public sealed class EmptyStringToDoubleConverter: JsonConverter<double?> {
	public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType is JsonTokenType.Number ? reader.GetDouble() : null;

	public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToBoolConverter: JsonConverter<bool?> {
	public override bool? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch {
		JsonTokenType.True => true,
		JsonTokenType.False => false,
		_ => null
	};

	public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteBooleanValue(value.Value);
		}
	}
}

