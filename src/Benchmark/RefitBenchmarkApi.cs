using Refit;

using RestFetch.Benchmarks;

namespace Benchmarks.RefitComparison;

[Headers("X-Static: static-val")]
public interface IRefitBenchmarkApi {
	[Get("/users/{id}")]
	Task<BenchmarkUser> GetUserAsync(int id, CancellationToken cancellationToken = default);

	[Get("/users/{id}")]
	Task<BenchmarkUser> GetUserWithQueryAndHeadersAsync(
		int id,
		[Query] int page,
		[Query] string tag,
		[Query] bool active,
		[Header("X-Token")] string token,
		CancellationToken cancellationToken = default);

	[Post("/users")]
	Task<BenchmarkUser> CreateUserAsync([Body] BenchmarkUser user, CancellationToken cancellationToken = default);

	[Get("/text/{id}")]
	Task<string> GetTextAsync(int id, CancellationToken cancellationToken = default);

	[Delete("/users/{id}")]
	Task DeleteUserAsync(int id, CancellationToken cancellationToken = default);
}
