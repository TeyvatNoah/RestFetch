using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RestFetch;

internal static class EmptyStringConverterHelper {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static bool IsNullOrEmptyString(ref Utf8JsonReader reader) {
		if (reader.TokenType == JsonTokenType.Null) {
			return true;
		}

		if (reader.TokenType == JsonTokenType.String && reader.ValueTextEquals(ReadOnlySpan<byte>.Empty)) {
			return true;
		}

		return false;
	}

	public static T? ThrowUnexpectedToken<T>(JsonTokenType tokenType)
		=> throw new JsonException($"Cannot convert JSON token '{tokenType}' to '{typeof(T).Name}'. Expected a compatible value, null, or empty string.");
}

public sealed class EmptyStringToSByteConverter: JsonConverter<sbyte?> {
	public override sbyte? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.Number
			? reader.GetSByte()
			: EmptyStringConverterHelper.IsNullOrEmptyString(ref reader)
				? null
				: EmptyStringConverterHelper.ThrowUnexpectedToken<sbyte?>(reader.TokenType);

	public override void Write(Utf8JsonWriter writer, sbyte? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToByteConverter: JsonConverter<byte?> {
	public override byte? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.Number
			? reader.GetByte()
			: EmptyStringConverterHelper.IsNullOrEmptyString(ref reader)
				? null
				: EmptyStringConverterHelper.ThrowUnexpectedToken<byte?>(reader.TokenType);

	public override void Write(Utf8JsonWriter writer, byte? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToShortConverter: JsonConverter<short?> {
	public override short? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.Number
			? reader.GetInt16()
			: EmptyStringConverterHelper.IsNullOrEmptyString(ref reader)
				? null
				: EmptyStringConverterHelper.ThrowUnexpectedToken<short?>(reader.TokenType);

	public override void Write(Utf8JsonWriter writer, short? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToUInt16Converter: JsonConverter<ushort?> {
	public override ushort? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.Number
			? reader.GetUInt16()
			: EmptyStringConverterHelper.IsNullOrEmptyString(ref reader)
				? null
				: EmptyStringConverterHelper.ThrowUnexpectedToken<ushort?>(reader.TokenType);

	public override void Write(Utf8JsonWriter writer, ushort? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToIntConverter: JsonConverter<int?> {
	public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.Number
			? reader.GetInt32()
			: EmptyStringConverterHelper.IsNullOrEmptyString(ref reader)
				? null
				: EmptyStringConverterHelper.ThrowUnexpectedToken<int?>(reader.TokenType);

	public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToUInt32Converter: JsonConverter<uint?> {
	public override uint? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.Number
			? reader.GetUInt32()
			: EmptyStringConverterHelper.IsNullOrEmptyString(ref reader)
				? null
				: EmptyStringConverterHelper.ThrowUnexpectedToken<uint?>(reader.TokenType);

	public override void Write(Utf8JsonWriter writer, uint? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToLongConverter: JsonConverter<long?> {
	public override long? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.Number
			? reader.GetInt64()
			: EmptyStringConverterHelper.IsNullOrEmptyString(ref reader)
				? null
				: EmptyStringConverterHelper.ThrowUnexpectedToken<long?>(reader.TokenType);

	public override void Write(Utf8JsonWriter writer, long? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToUInt64Converter: JsonConverter<ulong?> {
	public override ulong? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.Number
			? reader.GetUInt64()
			: EmptyStringConverterHelper.IsNullOrEmptyString(ref reader)
				? null
				: EmptyStringConverterHelper.ThrowUnexpectedToken<ulong?>(reader.TokenType);

	public override void Write(Utf8JsonWriter writer, ulong? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToDecimalConverter: JsonConverter<decimal?> {
	public override decimal? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.Number
			? reader.GetDecimal()
			: EmptyStringConverterHelper.IsNullOrEmptyString(ref reader)
				? null
				: EmptyStringConverterHelper.ThrowUnexpectedToken<decimal?>(reader.TokenType);

	public override void Write(Utf8JsonWriter writer, decimal? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToFloatConverter: JsonConverter<float?> {
	public override float? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.Number
			? reader.GetSingle()
			: EmptyStringConverterHelper.IsNullOrEmptyString(ref reader)
				? null
				: EmptyStringConverterHelper.ThrowUnexpectedToken<float?>(reader.TokenType);

	public override void Write(Utf8JsonWriter writer, float? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue((double)value.Value);
		}
	}
}

public sealed class EmptyStringToDoubleConverter: JsonConverter<double?> {
	public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType == JsonTokenType.Number
			? reader.GetDouble()
			: EmptyStringConverterHelper.IsNullOrEmptyString(ref reader)
				? null
				: EmptyStringConverterHelper.ThrowUnexpectedToken<double?>(reader.TokenType);

	public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteNumberValue(value.Value);
		}
	}
}

public sealed class EmptyStringToBoolConverter: JsonConverter<bool?> {
	public override bool? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		=> reader.TokenType switch {
			JsonTokenType.True => true,
			JsonTokenType.False => false,
			_ when EmptyStringConverterHelper.IsNullOrEmptyString(ref reader) => null,
			_ => EmptyStringConverterHelper.ThrowUnexpectedToken<bool?>(reader.TokenType)
		};

	public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options) {
		if (value is null) {
			writer.WriteNullValue();
		} else {
			writer.WriteBooleanValue(value.Value);
		}
	}
}
