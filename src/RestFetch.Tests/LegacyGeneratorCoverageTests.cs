using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Xunit;

namespace RestFetch.Tests;

public interface ILegacyAuthor {
	string Uid { get; }
}

public interface ILegacyBook {
	int Bid { get; }
	ILegacyAuthor Author { get; }
}

public sealed record LegacyAuthorImpl(string Uid): ILegacyAuthor;

public sealed record LegacyBookImpl(int Bid, ILegacyAuthor Author): ILegacyBook;

public sealed class RawSlugSerializer: IParamSerializer<string, string> {
	public static string Serialize(string aliasKey, string value) => $"raw/{aliasKey}/{value}";
}

public sealed class SingleEncodeParamSerializer: IParamEncodeSerializer<string, string> {
	public static string Encode(string aliasKey, string value) => Uri.EscapeDataString($"{aliasKey}:{value}");
}

public sealed class IntReturnParamSerializer: IParamSerializer<int, int> {
	public static int Serialize(string aliasKey, int value) => value * 10;
}

public sealed class ClassRequestIdGen: IRequestIdGenerator {
	public static RequestId NextId() => new("cls-id");
}

public sealed class MethodRequestIdGen: IRequestIdGenerator {
	public static RequestId NextId() => new("mth-id");
}

public sealed class HookOrderRecorder {
	public static readonly AsyncLocal<List<string>?> Trace = new();

	public static void Record(string step) => Trace.Value?.Add(step);
}

public sealed class OrderedBeforeSend: IBeforeSendHookAny {
	public static Task BeforeSend<TRequestBodyContent>(TRequestBodyContent? body, ApiContext context, ResourceManager resourceManager, CancellationToken token) {
		HookOrderRecorder.Record($"before:{context.Id}");
		return Task.CompletedTask;
	}
}

public sealed class OrderedAfterResponse: IAfterResponseHook {
	public static Task AfterResponse(HttpResponseMessage resp, ApiContext context, ResourceManager resourceManager, CancellationToken token) {
		HookOrderRecorder.Record($"after:{(int)resp.StatusCode}");
		return Task.CompletedTask;
	}
}

public sealed class OrderedOnSuccess: IOnSuccess {
	public static Task OnSuccess<TResponseBody>(TResponseBody? body, ApiContext context, CancellationToken token) {
		HookOrderRecorder.Record($"success:{body}");
		return Task.CompletedTask;
	}
}

public sealed class OrderedOnError: IOnError {
	public static Task OnError(Exception? e, ApiContext context, CancellationToken token) {
		HookOrderRecorder.Record($"error:{e?.GetType().Name}");
		return Task.CompletedTask;
	}
}

[BaseAddress("http://class-base.local")]
[IdGenerator<ClassRequestIdGen>]
public sealed partial class LegacyCoverageApi: IRestFetchApi<LegacyCoverageApi> {
	[Get("/custom/{slug}/{enc}/{num}/{raw}")]
	public partial Task<string> CustomParamsAndStacking(
		[Param<RawSlugSerializer>(UrlEncode = false)] string slug,
		[Param<SingleEncodeParamSerializer>] string enc,
		[Param<IntReturnParamSerializer>(UrlEncode = false)] int num,
		[Param(UrlEncode = false)][Header("X-Raw-Path")] string raw,
		[Query][Header("X-Filter")] string filter,
		[Query(ValueOnly = true)] string rawTag);

	[Get("/class-base")]
	public partial Task<string> UseClassBase();

	[Get("/method-base")]
	[BaseAddress("http://method-base.local")]
	[IdGenerator<MethodRequestIdGen>]
	public partial Task<string> UseMethodBaseAndId();

	[Get("/books/{book.Bid}/{book.Author.Uid}")]
	public partial Task<string> GenericNestedParam<T>([Param] T book) where T: ILegacyBook;

	[Get("/typed-headers")]
	public partial Task<string> TypedHeaders(
		[Header("Content-Type")] MediaTypeHeaderValue? contentType,
		[Header("Accept")] MediaTypeWithQualityHeaderValue? accept);

	[Get("/hooks-ok")]
	[BeforeSend<OrderedBeforeSend>]
	[AfterResponse<OrderedAfterResponse>]
	[OnSuccess<OrderedOnSuccess>]
	[OnError<OrderedOnError>]
	public partial Task<string> HooksSuccess();

	[Get("/hooks-fail")]
	[Retry(1, Delay = 0)]
	[BeforeSend<OrderedBeforeSend>]
	[AfterResponse<OrderedAfterResponse>]
	[OnSuccess<OrderedOnSuccess>]
	[OnError<OrderedOnError>]
	public partial Task<string> HooksRetryFail();

	[Get("/rx-cancel")]
	public partial IObservable<string> StreamStringsRx();
}

public sealed class LegacyGeneratorCoverageTests {
	private sealed class RxObserver(Action<string> onNext): IObserver<string> {
		public bool Completed { get; private set; }
		public Exception? Error { get; private set; }

		public void OnCompleted() => Completed = true;
		public void OnError(Exception error) => Error = error;
		public void OnNext(string value) => onNext(value);
	}

	private sealed class BlockingSseStream: Stream {
		private int _step;
		private readonly byte[] _firstEvent = Encoding.UTF8.GetBytes("data: first\n\n");
		public TaskCompletionSource CancelledTcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
		public override void Flush() { }
		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
			if (Interlocked.Increment(ref _step) == 1) {
				_firstEvent.CopyTo(buffer);
				return _firstEvent.Length;
			}

			try {
				await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
				return 0;
			} catch (OperationCanceledException) {
				CancelledTcs.TrySetResult();
				throw;
			}
		}
	}

	[Fact]
	public async Task CustomParamSerializersRoleStackingAndValueOnlyQueryWorkEndToEnd() {
		string? url = null;
		var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var proxy = new TrackingProxy((ctx, _, _) => {
			url = ctx.Url;
			foreach (var h in ctx.Headers ?? []) {
				headers[h.Key] = h.Value;
			}

			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
		});

		using var api = LegacyCoverageApi.Create(proxy).Build();
		var result = await api.CustomParamsAndStacking("a/b", "hello world", 7, "v1/sub", "active", "k=1");

		Assert.Equal("ok", result);
		Assert.Equal("http://class-base.local/custom/raw/slug/a/b/enc%3Ahello%20world/70/v1/sub?filter=active&k%3D1", url);
		Assert.Equal("v1/sub", headers["X-Raw-Path"]);
		Assert.Equal("active", headers["X-Filter"]);
	}

	[Fact]
	public async Task IdGeneratorAndThreeLevelBaseAddressPrecedenceWork() {
		var observed = new List<(string Url, RequestId Id)>();
		var proxy = new TrackingProxy((ctx, _, _) => {
			observed.Add((ctx.Url, ctx.Id));
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
		});

		using var api = LegacyCoverageApi.Create(proxy).Build();
		// 1. 类级 [BaseAddress] + 类级 [IdGenerator]
		_ = await api.UseClassBase();
		// 2. 运行时 Client.BaseAddress 覆盖类级 [BaseAddress]
		proxy.BaseAddress = "http://runtime-base.local";
		_ = await api.UseClassBase();
		// 3. 方法级 [BaseAddress] 与方法级 [IdGenerator] 覆盖运行时与类级
		_ = await api.UseMethodBaseAndId();

		Assert.Equal("http://class-base.local/class-base", observed[0].Url);
		Assert.Equal(new RequestId("cls-id"), observed[0].Id);
		Assert.Equal("http://runtime-base.local/class-base", observed[1].Url);
		Assert.Equal(new RequestId("cls-id"), observed[1].Id);
		Assert.Equal("http://method-base.local/method-base", observed[2].Url);
		Assert.Equal(new RequestId("mth-id"), observed[2].Id);
	}

	[Fact]
	public async Task GenericInterfaceConstrainedNestedParamPathWorks() {
		string? url = null;
		var proxy = new TrackingProxy((ctx, _, _) => {
			url = ctx.Url;
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
		});

		using var api = LegacyCoverageApi.Create(proxy).Build();
		var book = new LegacyBookImpl(42, new LegacyAuthorImpl("u/9"));
		_ = await api.GenericNestedParam(book);

		Assert.Equal("http://class-base.local/books/42/u%2F9", url);
	}

	[Fact]
	public async Task TypedDynamicHeadersSerializeMediaTypesAndSkipNulls() {
		var captured = new List<Dictionary<string, string>>();
		var proxy = new TrackingProxy((ctx, _, _) => {
			var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var h in ctx.Headers ?? []) {
				dict[h.Key] = h.Value;
			}
			captured.Add(dict);
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
		});

		using var api = LegacyCoverageApi.Create(proxy).Build();
		_ = await api.TypedHeaders(new MediaTypeHeaderValue("application/json", "utf-8"), new MediaTypeWithQualityHeaderValue("text/plain", 0.8));
		_ = await api.TypedHeaders(null, null);

		Assert.Equal("application/json; charset=utf-8", captured[0]["Content-Type"]);
		Assert.Equal("text/plain; q=0.8", captured[0]["Accept"]);
		Assert.Empty(captured[1]);
	}

	[Fact]
	public async Task FourHookExecutionOrderMatchesSuccessAndRetryExhaustedFailure() {
		var trace = new List<string>();
		HookOrderRecorder.Trace.Value = trace;

		var okProxy = new TrackingProxy((_, _, _) =>
			Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("done") }));
		using (var api = LegacyCoverageApi.Create(okProxy).Build()) {
			Assert.Equal("done", await api.HooksSuccess());
		}

		Assert.Equal(["before:cls-id", "after:200", "success:done"], trace);

		trace.Clear();
		var failProxy = new TrackingProxy((_, _, _) =>
			Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("busy") }));
		using (var api = LegacyCoverageApi.Create(failProxy).Build()) {
			_ = await Assert.ThrowsAsync<RestFetchApiException>(() => api.HooksRetryFail());
		}

		Assert.Equal([
			"before:cls-id",
			"after:503",
			"before:cls-id",
			"after:503",
			"error:RestFetchApiException"
		], trace);
	}

	[Fact]
	public async Task ObservableActiveSubscriptionDisposeCancelsWithoutErrorOrCompleted() {
		var blockingStream = new BlockingSseStream();
		var proxy = new TrackingProxy((_, _, _) => {
			var resp = new HttpResponseMessage(HttpStatusCode.OK) {
				Content = new StreamContent(blockingStream)
			};
			resp.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
			return Task.FromResult(resp);
		});

		using var api = LegacyCoverageApi.Create(proxy).Build();
		var firstReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
		var observer = new RxObserver(v => firstReceived.TrySetResult(v));

		var subscription = api.StreamStringsRx().Subscribe(observer);
		Assert.Equal("first", await firstReceived.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

		subscription.Dispose();
		await blockingStream.CancelledTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
		await Task.Delay(50, TestContext.Current.CancellationToken);

		Assert.False(observer.Completed);
		Assert.Null(observer.Error);
	}
}
