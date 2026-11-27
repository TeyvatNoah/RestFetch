using System.Net;
using System.Runtime.CompilerServices;

namespace RestFetch;

public sealed class ApiContext(
	RequestId id,
	object client,
	string methodName,
	string className,
	bool returnsAsyncEnumerable,
	HttpMethod httpMethod,
	object? options,
	Dictionary<string, object?>? metadata,
	ReturnTypeInfo returnTypeInfo) {
	public readonly RequestId Id = id;

	public readonly object Client = client;

	public readonly object? Options = options;

	public readonly string MethodName = methodName;

	public readonly string ClassName = className;

	public readonly HttpMethod HttpMethod = httpMethod;

	public Dictionary<string, object?>? Metadata = metadata;

	public readonly bool ReturnsAsyncEnumerable = returnsAsyncEnumerable;

	public string Url = default!;

	public HeaderCollection? Headers;

	public readonly ReturnTypeInfo ReturnTypeInfo = returnTypeInfo;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public HeaderCollection EnsureHeaders() => Headers ??= [];
}

public sealed record ApiResponse<T>(
	HttpStatusCode StatusCode,
	string? ReasonPhrase,
	string Url,
	T? Content,
	IEnumerable<KeyValuePair<string, IEnumerable<string>>>? Headers
);
