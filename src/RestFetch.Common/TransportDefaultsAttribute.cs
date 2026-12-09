namespace RestFetch;

/// <summary>
/// Declares transport-level default handlers on an <see cref="IHttpClientProxy{TSelf, TResponse}"/> implementation
/// so API groups using <c>[HttpClientProxy&lt;TProxy&gt;]</c> inherit default exception mapping, retry predicates,
/// body serialization, and response deserialization without repeating per-method handler attributes.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class TransportDefaultsAttribute: Attribute {
	/// <summary>
	/// Default exception factory type implementing <see cref="IExceptionFactory{TResponse}"/>.
	/// </summary>
	public Type? ExceptionFactory { get; init; }

	/// <summary>
	/// Default retry predicate type implementing <see cref="IRetryPredicate{TResponse}"/>.
	/// </summary>
	public Type? RetryPredicate { get; init; }

	/// <summary>
	/// Default request body serializer type implementing <see cref="IRequestBodySerializer{TRequestBodyContent}"/>.
	/// </summary>
	public Type? BodySerializer { get; init; }

	/// <summary>
	/// Default response deserializer type. May either be a full deserializer suite exposing nested
	/// <c>Stream</c>, <c>PlainText</c>, <c>ByteArray</c>, <c>JsonNode</c>, <c>JsonDocument</c>, <c>Json</c>, <c>ApiResponse</c>,
	/// and <c>AsyncEnumerable</c> types (mirroring <c>RestFetch.ResponseBodyDeserializer</c>), or a single
	/// <see cref="IResponseBodyDeserializer{TResponse}"/> implementation.
	/// </summary>
	public Type? ResponseDeserializer { get; init; }

	/// <summary>
	/// Optional default streaming deserializer type implementing <see cref="IResponseAsyncEnumerableDeserializer{TResponse}"/>
	/// when <see cref="ResponseDeserializer"/> does not provide a full nested <c>AsyncEnumerable</c> suite.
	/// </summary>
	public Type? AsyncEnumerableDeserializer { get; init; }
}
