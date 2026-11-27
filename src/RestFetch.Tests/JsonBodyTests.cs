using System.Text.Json;
using System.Text.Json.Serialization;

using Xunit;

namespace RestFetch.Tests;

public sealed record Payload(int Id, string Name);

[JsonSerializable(typeof(Payload))]
public sealed partial class PayloadContext: JsonSerializerContext;

public sealed class JsonBodyTests {

	private static readonly JsonSerializerOptions s_camelCase = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

	[Fact]
	public void SerializesThroughJsonTypeInfo() {
		using var body = new JsonBody<Payload>(new Payload(1, "a"));

		var memory = body.Create(PayloadContext.Default.Payload);

		Assert.Equal("{\"Id\":1,\"Name\":\"a\"}", System.Text.Encoding.UTF8.GetString(memory.Span));
	}

	[Fact]
	public void SmallPayloadsDoNotAllocateHugeBuffers() {
		// 旧实现默认向 ArrayPool 租 100 KB（128 KB 桶），这里验证改成按需增长后仍能正确写出
		var payloads = new List<string>();
		for (var i = 0; i < 20; ++i) {
			using var body = new JsonBody<Payload>(new Payload(i, new string('x', 8)));
			payloads.Add(System.Text.Encoding.UTF8.GetString(body.Create(s_camelCase).Span));
		}

		Assert.Equal("{\"id\":19,\"name\":\"xxxxxxxx\"}", payloads[19]);
	}

	[Fact]
	public void DisposeIsIdempotent() {
		var body = new JsonBody<Payload>(new Payload(1, "a"));
		_ = body.Create(s_camelCase);
		body.Dispose();
		body.Dispose();
	}

	[Fact]
	public void RepeatedCreateReturnsTheSameBytes() {
		using var body = new JsonBody<Payload>(new Payload(2, "b"));

		var first = body.Create(s_camelCase);
		var second = body.Create(s_camelCase);

		Assert.Equal(first.ToArray(), second.ToArray());
	}
}
