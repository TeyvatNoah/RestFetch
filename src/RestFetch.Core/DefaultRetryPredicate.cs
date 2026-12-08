using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

using Polly.Retry;
using Polly.Timeout;

namespace RestFetch;

public sealed class DefaultRetryPredicate: IRetryPredicate {
	public static Func<RetryPredicateArguments<HttpResponseMessage>, ValueTask<bool>> CreateShouldHandle(
		RetryOptions<HttpResponseMessage>? retryOptions,
		HttpMethod httpMethod) {
		return static args => {
			if (args.Context.CancellationToken.IsCancellationRequested) {
				return ValueTask.FromResult(false);
			}

			var ex = args.Outcome.Exception;
			if (ex is not null) {
				// 隔离非传输异常: Hook / 请求体转换器自身抛出的异常不触发默认重试
				if (args.Context.Properties.TryGetValue(ResilienceHelper.AttemptStateKey, out var state) && !state.InTransport) {
					return ValueTask.FromResult(false);
				}

				var isRetryException = ex is HttpRequestException
					or HttpIOException
					or SocketException
					or TimeoutRejectedException
					or RestFetchTimeoutException { IsAttemptTimeout: true }
					or OperationCanceledException { InnerException: TimeoutException }
					or TaskCanceledException { InnerException: TimeoutException };

				return ValueTask.FromResult(isRetryException);
			}

			var statusCode = args.Outcome.Result?.StatusCode;
			var isRetryStatusCode = statusCode is HttpStatusCode.TooManyRequests
				or HttpStatusCode.BadGateway
				or HttpStatusCode.ServiceUnavailable
				or HttpStatusCode.GatewayTimeout
				or HttpStatusCode.InternalServerError
				or HttpStatusCode.RequestTimeout;

			return ValueTask.FromResult(isRetryStatusCode);
		};
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void ValidateHttpMethod(
		HttpMethod httpMethod,
		RetryOptions<HttpResponseMessage>? retryOptions,
		ApiContext context) {
		if (!(retryOptions?.AllowUnsafeHttpMethod ?? false)
			&& (ReferenceEquals(httpMethod, HttpMethod.Post)
				|| ReferenceEquals(httpMethod, HttpMethod.Patch)
				|| ReferenceEquals(httpMethod, HttpMethod.Connect))) {
			ThrowHelper.ThrowUnsafeRetryHttpMethod(nameof(ValidateHttpMethod), httpMethod.Method, context.Id);
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void ValidateRequestBody<TRequestBody>(
		TRequestBody? body,
		RetryOptions<HttpResponseMessage>? retryOptions,
		ApiContext context) {
		if (body is Stream
			|| (!(retryOptions?.AllowUnsafeRequestBody ?? false)
				&& body is HttpContent or HttpRequestMessage)) {
			ThrowHelper.ThrowUnsafeRetryHttpRequestBody(nameof(ValidateRequestBody), typeof(TRequestBody).Name, context.Id);
		}
	}
}
