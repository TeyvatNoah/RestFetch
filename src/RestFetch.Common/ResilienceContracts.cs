using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

using Polly;
using Polly.Retry;

namespace RestFetch;

/// <summary>
/// Per-request mutable execution state stored inside Polly <see cref="ResilienceContext.Properties"/>.
/// Shared across <c>RestFetch.Common</c>, <c>RestFetch.Core</c>, and custom transport packages so
/// transport retry predicates can isolate non-transport hook/serializer failures without referencing <c>RestFetch.Core</c>.
/// </summary>
public sealed class AttemptExecutionState {
	public static readonly ResiliencePropertyKey<AttemptExecutionState> PropertyKey = new("RestFetch.AttemptState");

	public bool InTransport;
	public bool HasTotalTimeout;
	public long TotalDeadlineTimestamp;
	public TimeSpan TotalTimeout;
	public TimeSpan PendingDelay;
	public ResourceManager? AttemptResourceManager;
	public int AttemptNumber;
	public string BaseUrl = string.Empty;
	public bool HadInitialHeaders;
	public HeaderSnapshot HeaderSnapshot;
	public TimeoutOptions? TimeoutOptions;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool IsTotalTimeoutExpired()
		=> HasTotalTimeout && Stopwatch.GetTimestamp() >= TotalDeadlineTimestamp;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public TimeSpan GetRemainingTotalBudget() {
		if (!HasTotalTimeout) {
			return Timeout.InfiniteTimeSpan;
		}

		var now = Stopwatch.GetTimestamp();
		if (now >= TotalDeadlineTimestamp) {
			return TimeSpan.Zero;
		}

		return Stopwatch.GetElapsedTime(now, TotalDeadlineTimestamp);
	}
}

/// <summary>
/// Transport-agnostic contract implemented by <c>JsonBody&lt;T&gt;</c> so custom transports (e.g. Hyper / Impersonate)
/// can lazily serialize and reuse pooled JSON buffers without depending on <c>RestFetch.Core</c> or reflection.
/// </summary>
public interface IJsonBodyPayload: IDisposable {
	ReadOnlyMemory<byte> Serialize(JsonSerializerOptions options);
}

public sealed record TimeoutOptions(
	double? AttemptTimeout = null,
	double? TotalTimeout = null,
	bool Ignore = false
);

public sealed record RetryOptions<TResponse>(
	int? MaxRetryAttempts = null,
	double? Delay = null,
	double? MaxDelay = null,
	bool? UseJitter = null,
	DelayBackoffType BackoffType = DelayBackoffType.Constant,
	bool Ignore = false,
	bool AllowUnsafeHttpMethod = false,
	bool AllowUnsafeRequestBody = false,
	Func<RetryOptions<TResponse>?, HttpMethod, Func<RetryPredicateArguments<TResponse>, ValueTask<bool>>>? CreateShouldHandle = null,
	Func<OnRetryArguments<TResponse>, ValueTask>? OnRetry = null,
	Action<object?, RetryOptions<TResponse>?, ApiContext>? ValidateRequestBody = null,
	Action<HttpMethod, RetryOptions<TResponse>?, ApiContext>? ValidateHttpMethod = null,
	Func<TResponse, TimeSpan?>? RetryAfterExtractor = null
) where TResponse: IDisposable;

public interface IRetryPredicate<TResponse> where TResponse: IDisposable {
	static abstract Func<RetryPredicateArguments<TResponse>, ValueTask<bool>> CreateShouldHandle(
		RetryOptions<TResponse>? retryOptions,
		HttpMethod httpMethod);

	static virtual void ValidateHttpMethod(
		HttpMethod httpMethod,
		RetryOptions<TResponse>? retryOptions,
		ApiContext context) {
		if (!(retryOptions?.AllowUnsafeHttpMethod ?? false)
			&& (ReferenceEquals(httpMethod, HttpMethod.Post)
				|| ReferenceEquals(httpMethod, HttpMethod.Patch)
				|| ReferenceEquals(httpMethod, HttpMethod.Connect))) {
			ThrowHelper.ThrowUnsafeRetryHttpMethod(nameof(ValidateHttpMethod), httpMethod.Method, context.Id);
		}
	}

	static abstract void ValidateRequestBody<TRequestBody>(
		TRequestBody? body,
		RetryOptions<TResponse>? retryOptions,
		ApiContext context);

	static virtual TimeSpan? ExtractRetryAfter(TResponse response) => null;
}

public interface IRetryPredicate: IRetryPredicate<HttpResponseMessage>;

public interface IOnRetry<TResponse> where TResponse: IDisposable {
	static abstract ValueTask OnRetry(OnRetryArguments<TResponse> pollyOnRetryArgs);
}

public interface IOnRetry: IOnRetry<HttpResponseMessage>;

public sealed class NoOpRetryPredicate<TResponse>: IRetryPredicate<TResponse> where TResponse: IDisposable {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static Func<RetryPredicateArguments<TResponse>, ValueTask<bool>> CreateShouldHandle(
		RetryOptions<TResponse>? retryOptions,
		HttpMethod httpMethod)
		=> static _ => ValueTask.FromResult(false);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void ValidateRequestBody<TRequestBody>(
		TRequestBody? body,
		RetryOptions<TResponse>? retryOptions,
		ApiContext context) {
		if (body is Stream) {
			ThrowHelper.ThrowUnsafeRetryHttpRequestBody(nameof(ValidateRequestBody), typeof(TRequestBody).Name, context.Id);
		}
	}
}

public sealed class NoOpRetryHandler<TResponse>: IOnRetry<TResponse> where TResponse: IDisposable {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static ValueTask OnRetry(OnRetryArguments<TResponse> pollyOnRetryArgs) => ValueTask.CompletedTask;
}

public sealed class NoOpRetryHandler: IOnRetry {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static ValueTask OnRetry(OnRetryArguments<HttpResponseMessage> pollyOnRetryArgs) => ValueTask.CompletedTask;
}

public static class RetryPredicateHelper {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void ValidateHttpMethod<TPredicate, TResponse>(
		HttpMethod httpMethod,
		RetryOptions<TResponse>? retryOptions,
		ApiContext context)
		where TPredicate: IRetryPredicate<TResponse>
		where TResponse: IDisposable
		=> TPredicate.ValidateHttpMethod(httpMethod, retryOptions, context);
}
