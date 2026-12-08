using System.Text.Json;
using System.Text.Json.Serialization;

using Xunit;

namespace RestFetch.Tests;

[JsonSerializable(typeof(string))]
public sealed partial class StringContext: JsonSerializerContext;

public sealed class JsonOptionsCacheTests {

	[Fact]
	public void SameBaseOptionsAndContextReturnTheSameInstance() {
		var baseOptions = new JsonSerializerOptions();

		var first = JsonOptionsCache.Get(baseOptions, StringContext.Default);
		var second = JsonOptionsCache.Get(baseOptions, StringContext.Default);

		Assert.Same(first, second);
	}

	[Fact]
	public void DifferentBaseOptionsReturnDifferentInstances() {
		var first = JsonOptionsCache.Get(new JsonSerializerOptions(), StringContext.Default);
		var second = JsonOptionsCache.Get(new JsonSerializerOptions { WriteIndented = true }, StringContext.Default);

		Assert.NotSame(first, second);
	}

	[Fact]
	public void CachedOptionsAreReadOnly() {
		var options = JsonOptionsCache.Get(new JsonSerializerOptions(), StringContext.Default);

		Assert.Throws<InvalidOperationException>(() => options.WriteIndented = true);
	}

	[Fact]
	public void DefaultSerializerAndDeserializerFastPathsAreIsolatedAndCached() {
		var ser1 = JsonOptionsCache.GetForDefaultSerializer(StringContext.Default);
		var ser2 = JsonOptionsCache.Get(RequestBodySerializer.DefaultAotOptions, StringContext.Default);
		var deser1 = JsonOptionsCache.GetForDefaultDeserializer(StringContext.Default);
		var deser2 = JsonOptionsCache.Get(ResponseBodyDeserializer.DefaultAotOptions, StringContext.Default);

		Assert.Same(ser1, ser2);
		Assert.Same(deser1, deser2);
		Assert.NotSame(ser1, deser1);
		Assert.Same(StringContext.Default, ser1.TypeInfoResolver);
		Assert.Same(StringContext.Default, deser1.TypeInfoResolver);
		Assert.Equal(JsonIgnoreCondition.WhenWritingNull, ser1.DefaultIgnoreCondition);
		Assert.Contains(deser1.Converters, static c => c is EmptyStringToIntConverter);
	}

	[Fact]
	public async Task JitFallbackSerializesAndDeserializesWithoutJsonContext() {
		var retInfo = new ReturnTypeInfo(typeof(SampleReflectionPayload), false, false, false, default, default);
		var apiCtx = new ApiContext(default, new object(), "Test", "http://test", false, HttpMethod.Post, null, null, retInfo);

		using var content = await RequestBodySerializer.Json.Serialize(new SampleReflectionPayload("中文", 7), null, apiCtx, TestContext.Current.CancellationToken);
		var json = await content.ReadAsStringAsync(TestContext.Current.CancellationToken);
		Assert.Contains("中文", json, StringComparison.Ordinal);

		using var resp = new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
			Content = new StringContent("{\"text\":\"中文\",\"count\":\"\"}", System.Text.Encoding.UTF8, "application/json")
		};
		var parsed = await ResponseBodyDeserializer.Json.Parse<SampleReflectionPayload>(resp, apiCtx, null, TestContext.Current.CancellationToken);
		Assert.NotNull(parsed);
		Assert.Equal("中文", parsed.Text);
		Assert.Null(parsed.Count);
	}

	private sealed record SampleReflectionPayload(string Text, int? Count);
}
