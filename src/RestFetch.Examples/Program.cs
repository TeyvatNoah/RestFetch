using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RestFetch.Examples;

// 审计用入口: 不依赖网络, 用假代理直接返回构造好的响应,
// 这样既可以观察生成的 URL, 也可以在没有服务端的环境下做 AOT 冒烟.
[BaseAddress("http://127.0.0.1:5099")]
public sealed partial class DemoApi: IRestFetchApi<DemoApi> {
	[Get("/user")]
	[Response(JsonContext = typeof(DemoJsonContext))]
	public partial Task<User> GetUser([Query] int id, [Query] string? name, [Header("X-Trace")] string? trace = null, CancellationToken cancellationToken = default);

	[Post("/user")]
	[Response(JsonContext = typeof(DemoJsonContext))]
	public partial Task<User> CreateUser([Body(JsonContext = typeof(DemoJsonContext))] User user, CancellationToken cancellationToken = default);

	[Get("/user/{id}")]
	public partial Task<string> GetRaw([Param] int id, CancellationToken cancellationToken = default);
}

[JsonSerializable(typeof(User))]
public sealed partial class DemoJsonContext: JsonSerializerContext;

public sealed class DemoProxy(string? baseAddress): IHttpClientProxy<DemoProxy, HttpResponseMessage> {
	public static Func<HttpRequestMessage, HttpResponseMessage>? Responder;

	private static readonly byte[] s_payload = Encoding.UTF8.GetBytes("""{"id":114514,"age":25,"name":"demo"}""");

	public string? BaseAddress { get; set; } = baseAddress;

	public object? Options { get; init; }

	public static DemoProxy Create(string? baseAddress) => new(baseAddress);

	public void Dispose() { }

	public Task<HttpResponseMessage> SendAsync<TRequestBodyContent>(TRequestBodyContent? body, ApiContext context, ResourceManager resourceManager, CancellationToken token) {
		var request = new HttpRequestMessage(context.HttpMethod, context.Url);
		Console.WriteLine($"    [proxy] {context.HttpMethod} {context.Url}");
		if (Responder is { } responder) {
			return Task.FromResult(responder(request));
		}

		var response = new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new ByteArrayContent(s_payload)
		};
		response.Content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
		return Task.FromResult(response);
	}
}

public static class Program {
	public static async Task Main() {
		using var client = RestFetchService.For<DemoApi>(new DemoProxy("http://127.0.0.1:5099")).Build();

		var user = await client.GetUser(114514, "a b&c", "t-1");
		Console.WriteLine($"GetUser -> {user.Id} {user.Name}");

		var created = await client.CreateUser(new User(7, 30, "new-user"));
		Console.WriteLine($"CreateUser -> {created.Id} {created.Name}");

		var raw = await client.GetRaw(42);
		Console.WriteLine($"GetRaw -> {raw}");
	}
}
