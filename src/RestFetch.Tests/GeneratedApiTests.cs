using System.Net;
using System.Text;
using System.Text.Json.Serialization;

using Xunit;

namespace RestFetch.Tests;

public sealed record TestUser(int Id, int Age, string Name);

[JsonSerializable(typeof(TestUser))]
public sealed partial class TestJsonContext: JsonSerializerContext;

[BaseAddress("http://test.local")]
[Header("X-Static", "v1")]
public sealed partial class TestApi: IRestFetchApi<TestApi> {
	[Get("/user/{id}")]
	[Header("X-Method", "v2")]
	[Response(JsonContext = typeof(TestJsonContext))]
	public partial Task<TestUser?> GetUser(
		[Param] int id,
		[Query] string? name,
		[Header("X-Trace")] string? trace,
		CancellationToken cancellationToken = default
	);

	[Get("/retry")]
	[Retry(2, Delay = 0)]
	[Response(JsonContext = typeof(TestJsonContext))]
	public partial Task<TestUser?> GetWithRetry(CancellationToken cancellationToken = default);

	[Post("/user")]
	[Response(JsonContext = typeof(TestJsonContext))]
	public partial Task<TestUser?> PostUser([Body] TestUser user, CancellationToken cancellationToken = default);
}

public sealed class ScriptedProxy: IHttpClientProxy<ScriptedProxy, HttpResponseMessage> {
	public const string Json = "{\"id\":1,\"age\":2,\"name\":\"x\"}";

	public string? BaseAddress { get; set; }

	public object? Options { get; init; }

	public int Calls { get; private set; }

	public List<string> Urls { get; } = [];

	public Dictionary<string, string> Headers { get; } = [];

	public List<string> Bodies { get; } = [];

	public Queue<HttpStatusCode> Statuses { get; } = new();

	public static ScriptedProxy Create(string? baseAddress) => new() { BaseAddress = baseAddress };

	public async Task<HttpResponseMessage> SendAsync<TRequestBodyContent>(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token
	) {
		++this.Calls;
		this.Urls.Add(context.Url);
		foreach (var header in context.Headers ?? []) {
			this.Headers[header.Key] = header.Value;
		}

		if (body is HttpContent content) {
			this.Bodies.Add(await content.ReadAsStringAsync(token).ConfigureAwait(false));
		}

		var status = this.Statuses.Count > 0 ? this.Statuses.Dequeue() : HttpStatusCode.OK;
		return new HttpResponseMessage(status) {
			Content = new StringContent(Json, Encoding.UTF8, "application/json")
		};
	}

	public void Dispose() { }
}

public sealed class GeneratedApiTests {
	[Fact]
	public async Task PathQueryAndHeadersAreBuilt() {
		var proxy = new ScriptedProxy();
		using var api = TestApi.Create(proxy).Build();

		var user = await api.GetUser(114514, "a b", "t-1", TestContext.Current.CancellationToken);

		Assert.NotNull(user);
		Assert.Equal(1, user!.Id);
		Assert.Equal("http://test.local/user/114514?name=a%20b", proxy.Urls[0]);
		Assert.Equal("v1", proxy.Headers["X-Static"]);
		Assert.Equal("v2", proxy.Headers["X-Method"]);
		Assert.Equal("t-1", proxy.Headers["X-Trace"]);
	}

	[Fact]
	public async Task NullableHeaderIsSkipped() {
		var proxy = new ScriptedProxy();
		using var api = TestApi.Create(proxy).Build();

		_ = await api.GetUser(1, null, null, TestContext.Current.CancellationToken);

		Assert.False(proxy.Headers.ContainsKey("X-Trace"));
	}

	[Fact]
	public async Task JsonBodyIsSentWithJsonContentType() {
		var proxy = new ScriptedProxy();
		using var api = TestApi.Create(proxy).Build();

		_ = await api.PostUser(new TestUser(5, 6, "n"), TestContext.Current.CancellationToken);

		using var doc = System.Text.Json.JsonDocument.Parse(proxy.Bodies[0]);
		Assert.Equal(5, doc.RootElement.GetProperty("id").GetInt32());
		Assert.Equal(6, doc.RootElement.GetProperty("age").GetInt32());
		Assert.Equal("n", doc.RootElement.GetProperty("name").GetString());
	}

	[Fact]
	public async Task RetryPolicyRetriesServerErrors() {
		var proxy = new ScriptedProxy();
		proxy.Statuses.Enqueue(HttpStatusCode.InternalServerError);
		proxy.Statuses.Enqueue(HttpStatusCode.InternalServerError);
		using var api = TestApi.Create(proxy).Build();

		var user = await api.GetWithRetry(TestContext.Current.CancellationToken);

		Assert.Equal(3, proxy.Calls);
		Assert.NotNull(user);
	}

	[Fact]
	public async Task RetryPolicyGivesUpAfterMaxRetryAttempts() {
		var proxy = new ScriptedProxy();
		for (var i = 0; i < 5; ++i) {
			proxy.Statuses.Enqueue(HttpStatusCode.InternalServerError);
		}

		using var api = TestApi.Create(proxy).Build();

		await Assert.ThrowsAsync<RestFetchApiException>(() => api.GetWithRetry(TestContext.Current.CancellationToken));
		Assert.Equal(3, proxy.Calls);
	}

	[Fact]
	public async Task CallingWithoutBuildThrows() {
		using var api = TestApi.Create(new ScriptedProxy());

		var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => api.GetUser(1, null, null, TestContext.Current.CancellationToken));

		Assert.Contains("Build()", exception.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ConfigurationAfterBuildThrows() {
		var proxy = new ScriptedProxy();
		using var api = TestApi.Create(proxy).Build();

		Assert.Throws<InvalidOperationException>(() => api.AddRetry(new RetryOptions<HttpResponseMessage> { MaxRetryAttempts = 1 }));
		await Task.CompletedTask;
	}
}
