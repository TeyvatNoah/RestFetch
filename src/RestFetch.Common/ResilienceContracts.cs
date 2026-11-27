using System.Runtime.CompilerServices;

using Polly;
using Polly.Retry;

namespace RestFetch;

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
}

public interface IRetryPredicate: IRetryPredicate<HttpResponseMessage>;

public interface IOnRetry<TResponse> where TResponse: IDisposable {
	static abstract ValueTask OnRetry(OnRetryArguments<TResponse> pollyOnRetryArgs);
}

public interface IOnRetry: IOnRetry<HttpResponseMessage>;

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
