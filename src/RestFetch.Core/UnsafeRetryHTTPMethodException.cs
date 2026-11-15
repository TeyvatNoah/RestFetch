namespace RestFetch;

public sealed class UnsafeRetryHttpMethodException(HttpMethod httpMethod, string msg): Exception(msg) {
	public readonly HttpMethod HttpMethod = httpMethod;
}