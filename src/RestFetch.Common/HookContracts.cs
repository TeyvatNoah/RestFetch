using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

using RestFetch.WebUtilities;

namespace RestFetch;

public interface IParamSerializer<in TValue, out TReturn> {
	static abstract TReturn Serialize(string aliasKey, TValue value);
}

public interface IParamEncodeSerializer<in TValue, out TReturn> {
	static abstract TReturn Encode(string aliasKey, TValue value);
}

public interface IStreamFactory {
	string ContentType { get; }

	ValueTask<Stream> CreateAsync(CancellationToken cancellationToken = default);
}

public interface IRequestBodySerializer<TRequestBodyContent> {
	static abstract ValueTask<TRequestBodyContent> Serialize<TRequestBody>(
		TRequestBody? value,
		JsonSerializerContext? jsonContext,
		ApiContext context,
		CancellationToken cancellationToken);
}

public interface IRequestBodySerializer<in TRequestBody, TRequestBodyContent> {
	static abstract ValueTask<TRequestBodyContent> Serialize(
		TRequestBody? value,
		JsonSerializerContext? jsonContext,
		ApiContext context,
		CancellationToken cancellationToken);
}

public interface IRequestBodySerializer: IRequestBodySerializer<HttpContent>;

public interface IBeforeSendHook<in TRequestBodyContent> {
	static abstract Task BeforeSend(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token);
}

public interface IBeforeSendHookAny {
	static abstract Task BeforeSend<TRequestBodyContent>(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token);
}

public interface IBeforeSendHook: IBeforeSendHook<HttpContent>;

public interface IAfterResponseHook<in TResponse> where TResponse: IDisposable {
	static abstract Task AfterResponse(
		TResponse resp,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token);
}

public interface IAfterResponseHook: IAfterResponseHook<HttpResponseMessage>;

public interface IExceptionFactory<in TResponse> where TResponse: IDisposable {
	static abstract ValueTask<Exception?> CreateException(
		TResponse resp,
		ApiContext context,
		CancellationToken token);
}

public interface IExceptionFactory: IExceptionFactory<HttpResponseMessage>;

public interface IResponseBodyDeserializer<in TResponse> where TResponse: IDisposable {
	static abstract Task<TReturn?> Parse<TReturn>(
		TResponse resp,
		ApiContext context,
		JsonSerializerContext? jsonContext,
		CancellationToken cancellationToken);
}

public interface IResponseBodyDeserializer<in TResponse, TReturn> where TResponse: IDisposable {
	static abstract Task<TReturn?> Parse(
		TResponse resp,
		ApiContext context,
		JsonSerializerContext? jsonContext,
		CancellationToken cancellationToken);
}

public interface IResponseBodyDeserializer: IResponseBodyDeserializer<HttpResponseMessage>;

public interface IResponseAsyncEnumerableDeserializer<in TResponse> where TResponse: IDisposable {
	static abstract IAsyncEnumerable<SseEventResult<TReturn?>> Parse<TReturn>(
		TResponse resp,
		ApiContext context,
		JsonSerializerContext? jsonContext,
		CancellationToken cancellationToken);
}

public interface IResponseAsyncEnumerableDeserializer<in TResponse, TReturn> where TResponse: IDisposable {
	static abstract IAsyncEnumerable<SseEventResult<TReturn?>> Parse(
		TResponse resp,
		ApiContext context,
		JsonSerializerContext? jsonContext,
		CancellationToken cancellationToken);
}

public interface IResponseAsyncEnumerableDeserializer: IResponseAsyncEnumerableDeserializer<HttpResponseMessage>;

public interface IOnSuccess {
	static abstract Task OnSuccess<TResponseBody>(
		TResponseBody? body,
		ApiContext context,
		CancellationToken token);
}

public interface IOnError {
	static abstract Task OnError(
		Exception? e,
		ApiContext context,
		CancellationToken token);
}

public interface IOnSseEventError {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	static virtual Task<bool> OnSseEventError(
		Exception exp,
		ApiContext context,
		CancellationToken cancellationToken) => Task.FromResult(true);
}

public sealed class DefaultOnSseEventError: IOnSseEventError {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static Task<bool> OnSseEventError(
		Exception exp,
		ApiContext context,
		CancellationToken cancellationToken) => Task.FromResult(true);
}
