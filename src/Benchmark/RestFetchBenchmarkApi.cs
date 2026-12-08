using RestFetch;
using RestFetch.WebUtilities;

namespace RestFetch.Benchmarks;

[BaseAddress("http://127.0.0.1:5099")]
[Header("X-Static", "static-val")]
public sealed partial class RestFetchBenchmarkApi: IRestFetchApi<RestFetchBenchmarkApi> {
	[Get("/users/{id}")]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial Task<BenchmarkUser> GetUserAsync([Param] int id, CancellationToken cancellationToken = default);

	[Get("/users/{id}")]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial Task<BenchmarkUser> GetUserWithQueryAndHeadersAsync(
		[Param] int id,
		[Query] int page,
		[Query] string tag,
		[Query] bool active,
		[Header("X-Token")] string token,
		CancellationToken cancellationToken = default);

	[Post("/users")]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial Task<BenchmarkUser> CreateUserAsync(
		[Body(JsonContext = typeof(BenchmarkJsonContext))] BenchmarkUser user,
		CancellationToken cancellationToken = default);

	[Post("/users")]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial Task<BenchmarkUser> CreateUserWithJsonBodyAsync(
		[Body(JsonContext = typeof(BenchmarkJsonContext))] JsonBody<BenchmarkUser> user,
		CancellationToken cancellationToken = default);

	[Get("/text/{id}")]
	public partial Task<string> GetTextAsync([Param] int id, CancellationToken cancellationToken = default);

	[Delete("/users/{id}")]
	public partial Task DeleteUserAsync([Param] int id, CancellationToken cancellationToken = default);

	[Get("/users/{id}")]
	[Retry(2, Delay = 0)]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial Task<BenchmarkUser> GetUserWithRetryAsync([Param] int id, CancellationToken cancellationToken = default);

	[Get("/sse")]
	[Response(JsonContext = typeof(BenchmarkJsonContext))]
	public partial IAsyncEnumerable<SseEvent<BenchmarkUser?>> StreamUsersAsync(CancellationToken cancellationToken = default);
}
