using System.Text.Json;
using System.Text.Json.Serialization;

using Xunit;

namespace RestFetch.Tests;

public sealed class EmptyStringConverterTests {
	public sealed class Numbers {
		[JsonConverter(typeof(EmptyStringToIntConverter))]
		public int? Count { get; set; }

		[JsonConverter(typeof(EmptyStringToBoolConverter))]
		public bool? Enabled { get; set; }
	}

	[Fact]
	public void NullIsWrittenAsJsonNull() {
		var json = JsonSerializer.Serialize(new Numbers(), JsonSerializerOptions.Default);

		Assert.Equal("{\"Count\":null,\"Enabled\":null}", json);
	}

	[Fact]
	public void ValueIsWrittenAsNumberNotString() {
		var json = JsonSerializer.Serialize(new Numbers { Count = 42, Enabled = true }, JsonSerializerOptions.Default);

		Assert.Equal("{\"Count\":42,\"Enabled\":true}", json);
	}

	[Fact]
	public void WrittenNumbersRoundTrip() {
		var json = JsonSerializer.Serialize(new Numbers { Count = 42 }, JsonSerializerOptions.Default);
		var parsed = JsonSerializer.Deserialize<Numbers>(json, JsonSerializerOptions.Default);

		Assert.Equal(42, parsed!.Count);
	}

	[Fact]
	public void EmptyStringReadsAsNull() {
		var parsed = JsonSerializer.Deserialize<Numbers>("{\"Count\":\"\",\"Enabled\":\"\"}", JsonSerializerOptions.Default);

		Assert.Null(parsed!.Count);
		Assert.Null(parsed.Enabled);
	}

	[Fact]
	public void QuotedNumbersAreStillRejected() {
		var parsed = JsonSerializer.Deserialize<Numbers>("{\"Count\":\"42\"}", JsonSerializerOptions.Default);

		Assert.Null(parsed!.Count);
	}
}
