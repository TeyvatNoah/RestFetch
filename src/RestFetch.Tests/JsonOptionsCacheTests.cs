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
}
