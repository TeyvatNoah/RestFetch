using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

using Polly;
using Polly.Retry;
using Polly.Timeout;

namespace RestFetch;

public static class ResilienceHelper {
	public static readonly ResiliencePropertyKey<AttemptExecutionState> AttemptStateKey = AttemptExecutionState.PropertyKey;

	public static TimeSpan? ExtractHttpRetryAfter(HttpResponseMessage response) {
		var retryAfter = response.Headers.RetryAfter;
		if (retryAfter is null) {
			return null;
		}

		if (retryAfter.Delta is { } delta) {
			return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
		}

		if (retryAfter.Date is { } date) {
			var diff = date - DateTimeOffset.UtcNow;
			return diff < TimeSpan.Zero ? TimeSpan.Zero : diff;
		}

		return null;
	}

	public static ResiliencePipeline<TResponse>? BuildMethodPipeline<
		[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TResponse,
		TRetryPredicate,
		TOnRetry>(
		object? retryConfig,
		object? timeoutConfig,
		ResiliencePipeline<TResponse>? manualPipeline,
		HttpMethod httpMethod,
		string className,
		string methodName)
		where TResponse: IDisposable
		where TRetryPredicate: IRetryPredicate<TResponse>
		where TOnRetry: IOnRetry<TResponse> {
		var hasRetry = retryConfig is not null && retryConfig is not RetryOptions<TResponse> { Ignore: true };
		var hasPollyTimeout = timeoutConfig is TimeoutStrategyOptions;
		var hasRestFetchTimeout = timeoutConfig is TimeoutOptions { Ignore: false } to
			&& (to.AttemptTimeout is > 0 || to.TotalTimeout is > 0);

		if (manualPipeline is not null) {
			if (hasRetry || hasPollyTimeout || hasRestFetchTimeout) {
				ThrowHelper.ThrowPipelineConflict(className, methodName);
			}

			return manualPipeline;
		}

		if (!hasRetry && !hasPollyTimeout) {
			return null;
		}

		var builder = new ResiliencePipelineBuilder<TResponse>();

		if (timeoutConfig is TimeoutStrategyOptions pollyTimeout) {
			builder.AddTimeout(pollyTimeout);
		}

		if (retryConfig is RetryOptions<TResponse> rOptions && !rOptions.Ignore) {
			builder.AddRetry(CreatePollyRetryOptions<TResponse, TRetryPredicate, TOnRetry>(rOptions, httpMethod));
		} else if (retryConfig is RetryStrategyOptions<TResponse> pollyRetry) {
			builder.AddRetry(pollyRetry);
		}

		return builder.Build();
	}

	private static RetryStrategyOptions<TResponse> CreatePollyRetryOptions<TResponse, TRetryPredicate, TOnRetry>(
		RetryOptions<TResponse> rOptions,
		HttpMethod httpMethod)
		where TResponse: IDisposable
		where TRetryPredicate: IRetryPredicate<TResponse>
		where TOnRetry: IOnRetry<TResponse> {
		var maxAttempts = rOptions.MaxRetryAttempts ?? 3;
		if (maxAttempts < 1) {
			ThrowHelper.ThrowArgumentOutOfRange(nameof(rOptions.MaxRetryAttempts), maxAttempts, "MaxRetryAttempts must be at least 1.");
		}

		var delaySeconds = rOptions.Delay ?? 2.0;
		if (delaySeconds < 0 || double.IsNaN(delaySeconds) || double.IsInfinity(delaySeconds)) {
			ThrowHelper.ThrowArgumentOutOfRange(nameof(rOptions.Delay), delaySeconds, "Delay must be a non-negative finite number of seconds.");
		}

		if (rOptions.MaxDelay is { } maxDelaySeconds) {
			if (maxDelaySeconds < 0 || double.IsNaN(maxDelaySeconds) || double.IsInfinity(maxDelaySeconds)) {
				ThrowHelper.ThrowArgumentOutOfRange(nameof(rOptions.MaxDelay), maxDelaySeconds, "MaxDelay must be a non-negative finite number of seconds.");
			}

			if (maxDelaySeconds > 0 && maxDelaySeconds < delaySeconds) {
				ThrowHelper.ThrowArgumentOutOfRange(nameof(rOptions.MaxDelay), maxDelaySeconds, "MaxDelay must be greater than or equal to Delay.");
			}
		}

		var baseDelay = TimeSpan.FromSeconds(delaySeconds);
		TimeSpan? maxDelay = rOptions.MaxDelay is > 0 ? TimeSpan.FromSeconds(rOptions.MaxDelay.Value) : null;
		var useJitter = rOptions.UseJitter ?? false;
		var backoffType = rOptions.BackoffType;

		var innerShouldHandle = rOptions.CreateShouldHandle?.Invoke(rOptions, httpMethod)
			?? TRetryPredicate.CreateShouldHandle(rOptions, httpMethod);
		var onRetry = rOptions.OnRetry ?? TOnRetry.OnRetry;
		var retryAfterExtractor = rOptions.RetryAfterExtractor
			?? (typeof(TResponse) == typeof(HttpResponseMessage)
				? (Func<TResponse, TimeSpan?>)(object)(Func<HttpResponseMessage, TimeSpan?>)ExtractHttpRetryAfter
				: TRetryPredicate.ExtractRetryAfter);

		return new RetryStrategyOptions<TResponse> {
			MaxRetryAttempts = maxAttempts,
			Delay = baseDelay,
			MaxDelay = maxDelay,
			UseJitter = useJitter,
			BackoffType = backoffType,
			ShouldHandle = args => EvaluateShouldHandleAsync(
				args,
				innerShouldHandle,
				retryAfterExtractor,
				baseDelay,
				maxDelay,
				backoffType,
				useJitter),
			DelayGenerator = static args => {
				if (args.Context.Properties.TryGetValue(AttemptStateKey, out var state)) {
					return ValueTask.FromResult<TimeSpan?>(state.PendingDelay);
				}

				return ValueTask.FromResult<TimeSpan?>(null);
			},
			OnRetry = async args => {
				try {
					if (onRetry is not null) {
						await onRetry(args).ConfigureAwait(false);
					}
				} finally {
					// 释放失败尝试返回的响应对象(如 HttpResponseMessage / HyperResponse / ImpersonateResponse), 防止重试期间泄漏连接或原生堆内存
					if (args.Outcome.Exception is null) {
						try {
							args.Outcome.Result?.Dispose();
						} catch {
							// Swallow disposal errors from failed attempt responses.
						}
					}

					// ADR-0002: 失败尝试的中间资源必须在 IOnRetry 之后、退避延迟之前释放并 Reset()
					if (args.Context.Properties.TryGetValue(AttemptStateKey, out var state)) {
						state.AttemptResourceManager?.Reset(swallowExceptions: true);
					}
				}
			}
		};
	}

	private static ValueTask<bool> EvaluateShouldHandleAsync<TResponse>(
		RetryPredicateArguments<TResponse> args,
		Func<RetryPredicateArguments<TResponse>, ValueTask<bool>> innerShouldHandle,
		Func<TResponse, TimeSpan?>? retryAfterExtractor,
		TimeSpan baseDelay,
		TimeSpan? maxDelay,
		DelayBackoffType backoffType,
		bool useJitter)
		where TResponse: IDisposable {
		var decisionTask = innerShouldHandle(args);
		if (decisionTask.IsCompletedSuccessfully) {
			return ValueTask.FromResult(ApplySchedulingBudget(
				decisionTask.Result,
				args,
				retryAfterExtractor,
				baseDelay,
				maxDelay,
				backoffType,
				useJitter));
		}

		return AwaitDecisionAsync(decisionTask, args, retryAfterExtractor, baseDelay, maxDelay, backoffType, useJitter);

		static async ValueTask<bool> AwaitDecisionAsync(
			ValueTask<bool> pending,
			RetryPredicateArguments<TResponse> a,
			Func<TResponse, TimeSpan?>? extractor,
			TimeSpan delay,
			TimeSpan? max,
			DelayBackoffType type,
			bool jitter) {
			var shouldRetry = await pending.ConfigureAwait(false);
			return ApplySchedulingBudget(shouldRetry, a, extractor, delay, max, type, jitter);
		}
	}

	private static bool ApplySchedulingBudget<TResponse>(
		bool shouldRetry,
		RetryPredicateArguments<TResponse> args,
		Func<TResponse, TimeSpan?>? retryAfterExtractor,
		TimeSpan baseDelay,
		TimeSpan? maxDelay,
		DelayBackoffType backoffType,
		bool useJitter)
		where TResponse: IDisposable {
		if (!shouldRetry) {
			return false;
		}

		var computedDelay = ComputeBackoffDelay(baseDelay, maxDelay, backoffType, useJitter, args.AttemptNumber);
		TimeSpan? retryAfter = null;
		if (retryAfterExtractor is not null && args.Outcome.Exception is null && args.Outcome.Result is { } result) {
			retryAfter = retryAfterExtractor(result);
		}

		// ADR-0005: Retry-After 超过 MaxDelay 时放弃本次重试, 返回最后结果给 IExceptionFactory
		if (retryAfter is { } ra && maxDelay is { } md && ra > md) {
			return false;
		}

		var effectiveDelay = retryAfter is { } serverDelay && serverDelay > computedDelay
			? serverDelay
			: computedDelay;

		if (args.Context.Properties.TryGetValue(AttemptStateKey, out var state)) {
			// ADR-0005: 退避前检查 TotalTimeout 剩余预算, 预算不足则直接放弃重试
			if (state.HasTotalTimeout && state.GetRemainingTotalBudget() <= effectiveDelay) {
				return false;
			}

			state.PendingDelay = effectiveDelay;
		}

		return true;
	}

	private static TimeSpan ComputeBackoffDelay(
		TimeSpan baseDelay,
		TimeSpan? maxDelay,
		DelayBackoffType backoffType,
		bool useJitter,
		int attemptNumber) {
		if (baseDelay <= TimeSpan.Zero) {
			return TimeSpan.Zero;
		}

		var factor = backoffType switch {
			DelayBackoffType.Linear => attemptNumber + 1.0,
			DelayBackoffType.Exponential => Math.Pow(2.0, Math.Min(attemptNumber, 30)),
			_ => 1.0
		};

		var ms = baseDelay.TotalMilliseconds * factor;
		if (useJitter) {
			// +/- 25% 抖动
			var jitterFactor = 0.75 + (Random.Shared.NextDouble() * 0.5);
			ms *= jitterFactor;
		}

		if (maxDelay is { } cap && ms > cap.TotalMilliseconds) {
			ms = cap.TotalMilliseconds;
		}

		return TimeSpan.FromMilliseconds(Math.Max(0.0, ms));
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static long ComputeDeadlineTimestamp(TimeSpan totalTimeout)
		=> Stopwatch.GetTimestamp() + (long)(totalTimeout.TotalSeconds * Stopwatch.Frequency);
}
