using System.Runtime.CompilerServices;

namespace RestFetch;

public sealed class DefaultExceptionFactory: IExceptionFactory {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static ValueTask<Exception?> CreateException(
		HttpResponseMessage resp,
		ApiContext context,
		CancellationToken token) {
		if (resp.IsSuccessStatusCode) {
			return ValueTask.FromResult<Exception?>(null);
		}

		return CreateExceptionAsync(resp, context, token);

		static async ValueTask<Exception?> CreateExceptionAsync(
			HttpResponseMessage response,
			ApiContext ctx,
			CancellationToken ct) {
			string? body = null;
			try {
				body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				throw;
			} catch {
				// 读取错误响应体失败时保留状态码异常本身
			}

			return new RestFetchApiException(
				ctx.MethodName,
				ctx.Id,
				response.Version,
				response.ReasonPhrase,
				response.StatusCode) {
				ResponseBody = body
			};
		}
	}
}
