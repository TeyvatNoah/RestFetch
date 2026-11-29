using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace RestFetch;

public abstract class RestFetchException(string message, Exception? innerException = null): Exception(message, innerException);

public sealed class RestFetchApiException(
	string methodName,
	RequestId requestId,
	Version? httpVersion,
	string? reasonPhrase,
	HttpStatusCode? statusCode = null,
	string? message = null,
	Exception? innerException = null): RestFetchException(
		message ?? $"Request '{methodName}' (Id: {requestId}) failed with status {(statusCode is { } sc ? ((int)sc).ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown")} ({reasonPhrase}).",
		innerException) {
	public readonly string MethodName = methodName;

	public readonly RequestId RequestId = requestId;

	public readonly Version? HttpVersion = httpVersion;

	public readonly string? ReasonPhrase = reasonPhrase;

	public readonly HttpStatusCode? StatusCode = statusCode;

	public string? ResponseBody { get; init; }
}

public sealed class RestFetchTimeoutException(
	string methodName,
	RequestId requestId,
	TimeSpan timeout,
	bool isAttemptTimeout,
	Exception? innerException = null): RestFetchException(
		isAttemptTimeout
			? $"Request '{methodName}' (Id: {requestId}) attempt timed out after {timeout.TotalSeconds:0.###}s."
			: $"Request '{methodName}' (Id: {requestId}) exceeded total timeout of {timeout.TotalSeconds:0.###}s.",
		innerException) {
	public readonly string MethodName = methodName;

	public readonly RequestId RequestId = requestId;

	public readonly TimeSpan Timeout = timeout;

	public readonly bool IsAttemptTimeout = isAttemptTimeout;
}

public sealed class ReturnTypeException(string methodName, string className): RestFetchException(
	$"Deserializer returned null for non-nullable return type on '{className}.{methodName}'.") {
	public readonly string MethodName = methodName;

	public readonly string ClassName = className;

	[DoesNotReturn]
	public static void Throw(string methodName, string className) => throw new ReturnTypeException(methodName, className);
}

public sealed class RestFetchHeaderException(string key, string? value): RestFetchException(
	$"Failed to apply HTTP header '{key}' with value '{value}'.") {
	public readonly string Key = key;

	public readonly string? Value = value;
}

public sealed class RestFetchRetryException(string message): RestFetchException(message);

public sealed class RestFetchContentException(string message): RestFetchException(message);

public static class ThrowHelper {
	[DoesNotReturn]
	public static void Throw(Exception exception) => ExceptionDispatchInfo.Capture(exception).Throw();

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string EnsureBaseAddress(string? baseAddress) {
		if (string.IsNullOrEmpty(baseAddress)) {
			ThrowMissingBaseAddress();
		}

		return baseAddress;
	}

	[DoesNotReturn]
	public static void ThrowMissingBaseAddress()
		=> throw new InvalidOperationException("BaseAddress must be configured via [BaseAddress] or at runtime before sending requests.");

	[DoesNotReturn]
	public static void ThrowNotBuilt(string className, string methodName)
		=> throw new InvalidOperationException($"The API group '{className}' must call Build() before invoking '{methodName}'.");

	[DoesNotReturn]
	public static void ThrowConfigurationFrozen(string className)
		=> throw new InvalidOperationException($"The configuration of '{className}' must be completed before calling Build().");

	[DoesNotReturn]
	public static void ThrowObjectDisposed(string className)
		=> throw new ObjectDisposedException(className);

	[DoesNotReturn]
	public static void ThrowMethodNameNotFound(string className, string methodName, string paramName)
		=> throw new ArgumentException($"Method '{methodName}' does not exist on API group '{className}'.", paramName);

	[DoesNotReturn]
	public static void ThrowPipelineConflict(string className, string target)
		=> throw new InvalidOperationException($"Conflicting resilience configuration on '{className}.{target}': AddResiliencePipeline cannot be combined with Retry or Timeout options.");

	[DoesNotReturn]
	public static void ThrowHeaderException(string key, string? value)
		=> throw new RestFetchHeaderException(key, value);

	[DoesNotReturn]
	public static void ThrowContentException(Type actualType)
		=> throw new RestFetchContentException($"HttpClientProxy expected HttpContent body, but received '{actualType.FullName}'.");

	[DoesNotReturn]
	public static void ThrowNotSupportedContentType(string? mediaType)
		=> throw new NotSupportedException($"Unsupported response Content-Type '{mediaType ?? "<null>"}'.");

	[DoesNotReturn]
	public static void ThrowUnsafeRetryHttpMethod(string caller, string httpMethod, RequestId requestId)
		=> throw new RestFetchRetryException($"[{caller}] HTTP method '{httpMethod}' is not idempotent and cannot be retried without AllowUnsafeHttpMethod = true (RequestId: {requestId}).");

	[DoesNotReturn]
	public static void ThrowUnsafeRetryHttpRequestBody(string caller, string bodyTypeName, RequestId requestId)
		=> throw new RestFetchRetryException($"[{caller}] Request body type '{bodyTypeName}' cannot be safely replayed during retry (RequestId: {requestId}).");

	[DoesNotReturn]
	public static void ThrowSingleUseAsyncEnumerable(string methodName)
		=> throw new InvalidOperationException($"The IAsyncEnumerable returned by '{methodName}' can only be iterated once.");

	[DoesNotReturn]
	public static void ThrowTimeout(string methodName, RequestId requestId, TimeSpan timeout, bool isAttemptTimeout, Exception? innerException = null)
		=> throw new RestFetchTimeoutException(methodName, requestId, timeout, isAttemptTimeout, innerException);

	[DoesNotReturn]
	public static void ThrowAotReflectionUnavailable(Type targetType)
		=> throw new InvalidOperationException($"JSON reflection serialization is disabled (Native AOT). Specify a JsonSerializerContext containing '{targetType.FullName}' via [Body(JsonContext = ...)] or [Response(JsonContext = ...)].");

	[DoesNotReturn]
	public static void ThrowArgumentOutOfRange(string paramName, object? actualValue, string message)
		=> throw new ArgumentOutOfRangeException(paramName, actualValue, message);

	[DoesNotReturn]
	public static void ThrowUnreachable(string detail)
		=> throw new UnreachableException(detail);
}
