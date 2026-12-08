using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RestFetch.Benchmarks;

public sealed record BenchmarkUser(int Id, int Age, string Name);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(BenchmarkUser))]
[JsonSerializable(typeof(List<BenchmarkUser>))]
public sealed partial class BenchmarkJsonContext: JsonSerializerContext;

internal static class BenchmarkPayloads {
	public static readonly ReadOnlyMemory<byte> UserJsonBytes =
		Encoding.UTF8.GetBytes("""{"id":114514,"age":25,"name":"restfetch-benchmark-user"}""");

	public static readonly ReadOnlyMemory<byte> PlainTextBytes =
		Encoding.UTF8.GetBytes("hello-restfetch-benchmark-plain-text");

	public static readonly ReadOnlyMemory<byte> SseStreamBytes = BuildSsePayload(20);

	public static readonly MediaTypeHeaderValue JsonMediaType = new("application/json") { CharSet = "utf-8" };
	public static readonly MediaTypeHeaderValue TextMediaType = new("text/plain") { CharSet = "utf-8" };
	public static readonly MediaTypeHeaderValue SseMediaType = new("text/event-stream") { CharSet = "utf-8" };

	private static ReadOnlyMemory<byte> BuildSsePayload(int count) {
		var sb = new StringBuilder(count * 96);
		for (var i = 1; i <= count; ++i) {
			sb.Append("id: ").Append(i).Append('\n');
			sb.Append("event: user\n");
			sb.Append("data: {\"id\":").Append(i).Append(",\"age\":").Append(20 + i).Append(",\"name\":\"user-").Append(i).Append("\"}\n\n");
		}
		return Encoding.UTF8.GetBytes(sb.ToString());
	}
}

internal enum StubResponseKind: byte {
	JsonUser,
	PlainText,
	NoContent,
	SseStream
}

internal sealed class StubHttpMessageHandler(StubResponseKind kind): HttpMessageHandler {
	protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
		return Task.FromResult(CreateResponse(kind));
	}

	internal static HttpResponseMessage CreateResponse(StubResponseKind kind) {
		switch (kind) {
			case StubResponseKind.JsonUser: {
				var content = new ReadOnlyMemoryContent(BenchmarkPayloads.UserJsonBytes);
				content.Headers.ContentType = BenchmarkPayloads.JsonMediaType;
				return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
			}
			case StubResponseKind.PlainText: {
				var content = new ReadOnlyMemoryContent(BenchmarkPayloads.PlainTextBytes);
				content.Headers.ContentType = BenchmarkPayloads.TextMediaType;
				return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
			}
			case StubResponseKind.NoContent:
				return new HttpResponseMessage(HttpStatusCode.NoContent);
			case StubResponseKind.SseStream: {
				var content = new ReadOnlyMemoryContent(BenchmarkPayloads.SseStreamBytes);
				content.Headers.ContentType = BenchmarkPayloads.SseMediaType;
				return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
			}
			default:
				throw new ArgumentOutOfRangeException(nameof(kind));
		}
	}
}

/// <summary>
/// 绕过 BCL HttpClient / HttpRequestMessage 的直连 Proxy, 用于将 RestFetch 生成框架自身开销与 HttpClient 传输开销拆分量化。
/// </summary>
internal sealed class DirectStubProxy(StubResponseKind kind): IHttpClientProxy<DirectStubProxy, HttpResponseMessage> {
	public string? BaseAddress { get; set; }
	public object? Options { get; init; }

	public static DirectStubProxy Create(string? baseAddress) => throw new NotSupportedException();

	public Task<HttpResponseMessage> SendAsync<TRequestBodyContent>(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token)
		=> Task.FromResult(StubHttpMessageHandler.CreateResponse(kind));

	public void Dispose() { }
}
