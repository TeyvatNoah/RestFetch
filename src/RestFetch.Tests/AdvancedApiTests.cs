using System.Net;
using System.Text;

using RestFetch.WebUtilities;

using Xunit;

namespace RestFetch.Tests;

public sealed class CountingBeforeSendHook: IBeforeSendHookAny {
	public static int CallCount;
	public static bool ThrowNetworkError;

	public static Task BeforeSend<TRequestBodyContent>(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token) {
		var n = Interlocked.Increment(ref CallCount);
		if (ThrowNetworkError) {
			throw new HttpRequestException("oauth refresh failed inside BeforeSend");
		}

		context.Url += $"&sig=attempt{n}";
		context.EnsureHeaders().Set("X-Sig", $"sig-{n}");
		return Task.CompletedTask;
	}
}

public sealed class TrackingOnErrorHook: IOnError {
	public static readonly List<Exception?> Seen = [];
	public static bool ThrowInsideOnError;

	public static Task OnError(Exception? e, ApiContext context, CancellationToken token) {
		lock (Seen) {
			Seen.Add(e);
		}
		if (ThrowInsideOnError) {
			throw new InvalidOperationException("onError secondary failure");
		}
		return Task.CompletedTask;
	}
}

public sealed class ThrowingOnSuccessHook: IOnSuccess {
	public static bool ShouldThrow;

	public static Task OnSuccess<TResponseBody>(TResponseBody? body, ApiContext context, CancellationToken token) {
		if (ShouldThrow) {
			throw new InvalidOperationException("onSuccess boom");
		}
		return Task.CompletedTask;
	}
}

public sealed class ConfigurableSseErrorHook: IOnSseEventError {
	public static bool ShouldSkip = true;
	public static int ErrorCount;

	public static Task<bool> OnSseEventError(Exception exp, ApiContext context, CancellationToken cancellationToken) {
		Interlocked.Increment(ref ErrorCount);
		return Task.FromResult(ShouldSkip);
	}
}

[BaseAddress("http://base.local")]
[Header("X-Base", "base-v")]
[Header("X-RemoveMe", "gone")]
public partial interface IBaseInheritedApi {
	[Get("/ping")]
	Task<string> Ping();
}

[Header("X-RemoveMe", null)]
[Header("X-Child", "child-v")]
public partial interface ISubInheritedApi: IBaseInheritedApi, IRestFetchApi<ISubInheritedApi.Impl> {
	[Get("/sub")]
	Task<string> GetSub();
}

[BaseAddress("http://adv.local")]
[OnError<TrackingOnErrorHook>]
public sealed partial class AdvancedApi: IRestFetchApi<AdvancedApi> {
	[Get("/signed?fixed=1")]
	[BeforeSend<CountingBeforeSendHook>]
	[Retry(2, Delay = 0)]
	[Response(JsonContext = typeof(TestJsonContext))]
	public partial Task<TestUser?> SignedWithRetry([Query] int page, CancellationToken cancellationToken = default);

	[Get("https://override.example/items/{id}")]
	[Metadata("staticKey", "sval")]
	public partial Task<string> AbsoluteUrlAndRoleStacking(
		[Param][Metadata("uid")] int id,
		[Metadata("nullableKey")] int? nullableVal,
		[Metadata] IEnumerable<KeyValuePair<string, object?>>? extraMeta);

	[Get("/overload/{id}")]
	public partial Task<string> Overloaded([Param] int id);

	[Post("/overload")]
	public partial Task<string> Overloaded([Body] string payload);

	[Get("/nullable-check")]
	[Response(JsonContext = typeof(TestJsonContext))]
	public partial Task<TestUser> NonNullStrict();

	[Get("/nullable-check")]
	[Response(JsonContext = typeof(TestJsonContext), SkipNullableCheck = true)]
	public partial Task<TestUser> NonNullSkipped();

	[Get("/stream")]
	[OnSuccess<ThrowingOnSuccessHook>]
	public partial Task<Stream> DownloadStream();

	[Get("/raw")]
	public partial Task<HttpResponseMessage> GetRawResponse();

	[Get("/api-resp")]
	[Response(JsonContext = typeof(TestJsonContext))]
	public partial Task<ApiResponse<TestUser>> GetApiResponse();

	[Post("/json-body")]
	[Retry(1, Delay = 0, AllowUnsafeHttpMethod = true)]
	[Response(JsonContext = typeof(TestJsonContext))]
	public partial Task<TestUser?> PostJsonBody([Body(JsonContext = typeof(TestJsonContext))] JsonBody<TestUser> body);

	[Post("/stream-factory")]
	[Retry(1, Delay = 0, AllowUnsafeHttpMethod = true)]
	public partial Task<string> PostStreamFactory([Body] IStreamFactory factory);

	[Get("/sse")]
	[OnSseEventError<ConfigurableSseErrorHook>]
	[Timeout(TotalTimeout = 0.2)]
	[Response(JsonContext = typeof(TestJsonContext))]
	public partial IAsyncEnumerable<SseEvent<TestUser?>> StreamSse(CancellationToken cancellationToken = default);

	[Get("/sse-obs")]
	[Response(JsonContext = typeof(TestJsonContext))]
	public partial IObservable<TestUser?> ObserveSse();

	[Get("/slow")]
	[Retry(1, Delay = 0)]
	[Timeout(AttemptTimeout = 0.08, TotalTimeout = 2)]
	public partial Task<string> SlowWithAttemptTimeout(CancellationToken cancellationToken = default);

	[Get("/slow-total")]
	[Timeout(TotalTimeout = 0.08)]
	public partial Task<string> SlowWithTotalTimeout(CancellationToken cancellationToken = default);

	[Get("/retry-after")]
	[Retry(2, Delay = 0, MaxDelay = 1)]
	public partial Task<string> RetryAfterEndpoint();

	[Post("/upload")]
	public partial Task<string> UploadMultipart([Body<RequestBodySerializer.MultipartFormData>] RestFetchFileInfo file);
}

public sealed class TrackingProxy(Func<ApiContext, HttpContent?, CancellationToken, Task<HttpResponseMessage>> handler):
	IHttpClientProxy<TrackingProxy, HttpResponseMessage> {
	public string? BaseAddress { get; set; }
	public object? Options { get; init; }
	public int Calls;
	public List<string> Urls { get; } = [];
	public List<Dictionary<string, string>> SeenHeaders { get; } = [];
	public List<Dictionary<string, object?>?> SeenMetadata { get; } = [];

	public static TrackingProxy Create(string? baseAddress) => throw new NotSupportedException();

	public Task<HttpResponseMessage> SendAsync<TRequestBodyContent>(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token) {
		Interlocked.Increment(ref Calls);
		Urls.Add(context.Url);
		var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		if (context.Headers is not null) {
			foreach (var e in context.Headers) {
				h[e.Key] = e.Value;
			}
		}
		SeenHeaders.Add(h);
		SeenMetadata.Add(context.Metadata is null ? null : new Dictionary<string, object?>(context.Metadata, StringComparer.OrdinalIgnoreCase));
		return handler(context, body as HttpContent, token);
	}

	public void Dispose() { }
}

public sealed class AdvancedApiTests {
	private static HttpResponseMessage JsonOk(string json, string mediaType = "application/json")
		=> new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, mediaType) };

	[Fact]
	public async Task BeforeSendRunsPerAttemptAndResetsUrlAndHeadersBaseline() {
		CountingBeforeSendHook.CallCount = 0;
		CountingBeforeSendHook.ThrowNetworkError = false;
		var attempt = 0;
		var proxy = new TrackingProxy((_, _, _) => {
			if (++attempt == 1) {
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
			}
			return Task.FromResult(JsonOk("{\"id\":7,\"age\":20,\"name\":\"ok\"}", "application/vnd.github+json"));
		});

		using var api = AdvancedApi.Create(proxy).Build();
		var user = await api.SignedWithRetry(3, TestContext.Current.CancellationToken);

		Assert.NotNull(user);
		Assert.Equal(7, user!.Id);
		Assert.Equal(2, proxy.Calls);
		// 静态 ?fixed=1 与动态 page=3 用 & 衔接, 且第二次重试重置了 Url, 没有重复追加 &sig=attempt1
		Assert.Equal("http://adv.local/signed?fixed=1&page=3&sig=attempt1", proxy.Urls[0]);
		Assert.Equal("http://adv.local/signed?fixed=1&page=3&sig=attempt2", proxy.Urls[1]);
		Assert.Equal("sig-1", proxy.SeenHeaders[0]["X-Sig"]);
		Assert.Equal("sig-2", proxy.SeenHeaders[1]["X-Sig"]);
	}

	[Fact]
	public async Task HookExceptionIsNotRetriedByDefaultRetryPredicate() {
		CountingBeforeSendHook.CallCount = 0;
		CountingBeforeSendHook.ThrowNetworkError = true;
		try {
			var proxy = new TrackingProxy((_, _, _) => Task.FromResult(JsonOk("{}")));
			using var api = AdvancedApi.Create(proxy).Build();

			await Assert.ThrowsAsync<HttpRequestException>(() => api.SignedWithRetry(1, TestContext.Current.CancellationToken));
			Assert.Equal(0, proxy.Calls);
			Assert.Equal(1, CountingBeforeSendHook.CallCount);
		} finally {
			CountingBeforeSendHook.ThrowNetworkError = false;
		}
	}

	[Fact]
	public async Task AbsoluteUrlRoleStackingAndMetadataNullSemanticsWork() {
		var proxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") }));
		using var api = AdvancedApi.Create(proxy).Build();

		var extra = new KeyValuePair<string, object?>[] { new("dynKey", 99) };
		var result = await api.AbsoluteUrlAndRoleStacking(42, null, extra);

		Assert.Equal("ok", result);
		Assert.Equal("https://override.example/items/42", proxy.Urls[0]);
		var meta = proxy.SeenMetadata[0]!;
		Assert.Equal("sval", meta["STATICKEY"]);
		Assert.Equal(42, meta["uid"]);
		Assert.True(meta.ContainsKey("nullableKey"));
		Assert.Null(meta["nullableKey"]);
		Assert.Equal(99, meta["dynKey"]);
	}

	[Fact]
	public async Task OverloadedMethodsBroadcastRuntimeConfigWithIsolatedHttpMethods() {
		var proxy = new TrackingProxy((ctx, _, _) => {
			if (ctx.HttpMethod == HttpMethod.Get && ctx.Url.EndsWith("/1", StringComparison.Ordinal)) {
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
			}
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("posted") });
		});

		using var api = AdvancedApi.Create(proxy)
			.AddRetryFor(nameof(AdvancedApi.Overloaded), new RetryOptions<HttpResponseMessage>(MaxRetryAttempts: 2, Delay: 0))
			.Build();

		// GET 重载广播到重试配置, 应当调用 3 次后抛 RestFetchApiException
		await Assert.ThrowsAsync<RestFetchApiException>(() => api.Overloaded(1));
		Assert.Equal(3, proxy.Calls);

		// POST 重载同样广播到重试配置, 但各重载独立校验 HttpMethod -> POST 拒绝不安全重试
		await Assert.ThrowsAsync<RestFetchRetryException>(() => api.Overloaded("hello"));
		Assert.Equal(3, proxy.Calls);
	}

	[Fact]
	public async Task NoContent204RespectsSkipNullableCheckAndReturnTypeException() {
		var proxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
		using var api = AdvancedApi.Create(proxy).Build();

		await Assert.ThrowsAsync<ReturnTypeException>(() => api.NonNullStrict());
		var skipped = await api.NonNullSkipped();
		Assert.Null(skipped);
	}

	[Fact]
	public async Task OnSuccessFailureDisposesResponseAndOnErrorFailureIsSwallowed() {
		ThrowingOnSuccessHook.ShouldThrow = true;
		TrackingOnErrorHook.ThrowInsideOnError = true;
		var trackingContent = new TrackingContent("stream-data");
		try {
			var proxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = trackingContent }));
			using var api = AdvancedApi.Create(proxy).Build();

			var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => api.DownloadStream());
			Assert.Equal("onSuccess boom", ex.Message);
			Assert.True(trackingContent.IsDisposed);
		} finally {
			ThrowingOnSuccessHook.ShouldThrow = false;
			TrackingOnErrorHook.ThrowInsideOnError = false;
		}
	}

	[Fact]
	public async Task RawResponseSkipsExceptionFactoryAndApiResponseSnapshotsHeaders() {
		var proxy = new TrackingProxy((ctx, _, _) => {
			if (ctx.Url.EndsWith("/raw", StringComparison.Ordinal)) {
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
			}

			var resp = JsonOk("{\"id\":9,\"age\":18,\"name\":\"snap\"}");
			resp.Headers.Add("X-Server", "rf");
			return Task.FromResult(resp);
		});

		using var api = AdvancedApi.Create(proxy).Build();

		using var raw = await api.GetRawResponse();
		Assert.Equal(HttpStatusCode.NotFound, raw.StatusCode);

		var wrapped = await api.GetApiResponse();
		Assert.Equal(HttpStatusCode.OK, wrapped.StatusCode);
		Assert.Equal(9, wrapped.Content!.Id);
		Assert.Contains(wrapped.Headers!, h => h.Key == "X-Server");
		Assert.Contains(wrapped.Headers!, h => h.Key == "Content-Type");
	}

	[Fact]
	public async Task InterfaceInheritanceInheritsMethodsAndHeaderCancellation() {
		var proxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("pong") }));
		using var api = ISubInheritedApi.Impl.Create(proxy).Build();

		Assert.Equal("pong", await api.Ping());
		Assert.Equal("http://base.local/ping", proxy.Urls[0]);
		Assert.Equal("base-v", proxy.SeenHeaders[0]["X-Base"]);
		Assert.Equal("child-v", proxy.SeenHeaders[0]["X-Child"]);
		Assert.False(proxy.SeenHeaders[0].ContainsKey("X-RemoveMe"));
	}

	[Fact]
	public async Task JsonBodyLazySerializationAndStreamFactoryAsyncReplayWork() {
		var attempts = 0;
		var factoryCalls = 0;
		var disposedStreams = 0;
		var proxy = new TrackingProxy(async (ctx, content, ct) => {
			var text = content is null ? "" : await content.ReadAsStringAsync(ct).ConfigureAwait(false);
			if (++attempts == 1) {
				return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
			}
			return ctx.Url.EndsWith("/json-body", StringComparison.Ordinal)
				? JsonOk(text)
				: new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) };
		});

		using var api = AdvancedApi.Create(proxy).Build();
		var jb = await api.PostJsonBody(new TestUser(11, 22, "lazy"));
		Assert.Equal(11, jb!.Id);
		Assert.Equal(2, attempts);

		attempts = 0;
		var factory = new TestAsyncStreamFactory(() => {
			Interlocked.Increment(ref factoryCalls);
			return new TrackingStream(Encoding.UTF8.GetBytes("replayed"), () => Interlocked.Increment(ref disposedStreams));
		});
		var sfRes = await api.PostStreamFactory(factory);
		Assert.Equal("replayed", sfRes);
		Assert.Equal(2, factoryCalls);
		Assert.Equal(2, disposedStreams);
	}

	[Fact]
	public async Task SseSingleUseErrorSkipAndLongStreamBeyondTotalTimeoutWork() {
		ConfigurableSseErrorHook.ShouldSkip = true;
		ConfigurableSseErrorHook.ErrorCount = 0;

		var proxy = new TrackingProxy((_, _, _) => {
			var resp = new HttpResponseMessage(HttpStatusCode.OK) {
				Content = new StreamContent(new DelayedSseStream())
			};
			resp.Content.Headers.ContentType = new("text/event-stream");
			return Task.FromResult(resp);
		});

		using var api = AdvancedApi.Create(proxy).Build();
		var stream = api.StreamSse(TestContext.Current.CancellationToken);

		var received = new List<int>();
		await foreach (var ev in stream.ConfigureAwait(false)) {
			received.Add(ev.Data!.Id);
		}

		// 第一条正常, 第二条 JSON 损坏被 OnSseEventError 跳过, 第三条在 300ms 后(> TotalTimeout 200ms)依然到达!
		Assert.Equal([1, 3], received);
		Assert.Equal(1, ConfigurableSseErrorHook.ErrorCount);

		// 单次消费保护: 二次迭代抛 InvalidOperationException (Q24)
		await Assert.ThrowsAsync<InvalidOperationException>(async () => {
			await foreach (var _ in stream.ConfigureAwait(false)) {
			}
		});
	}

	[Fact]
	public async Task AttemptTimeoutRetriesAndTotalTimeoutWrapsException() {
		var calls = 0;
		var proxy = new TrackingProxy(async (ctx, _, ct) => {
			var c = Interlocked.Increment(ref calls);
			if (ctx.Url.EndsWith("/slow", StringComparison.Ordinal) && c == 1) {
				await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
			} else if (ctx.Url.EndsWith("/slow-total", StringComparison.Ordinal)) {
				await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
			}
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("fast") };
		});

		using var api = AdvancedApi.Create(proxy).Build();

		// 第一次尝试超时 -> 重试 -> 第二次成功
		var res = await api.SlowWithAttemptTimeout(TestContext.Current.CancellationToken);
		Assert.Equal("fast", res);
		Assert.Equal(2, calls);

		// TotalTimeout 耗尽 -> 包装为 RestFetchTimeoutException(IsAttemptTimeout = false)
		var timeoutEx = await Assert.ThrowsAsync<RestFetchTimeoutException>(() => api.SlowWithTotalTimeout(TestContext.Current.CancellationToken));
		Assert.False(timeoutEx.IsAttemptTimeout);
	}

	[Fact]
	public async Task RetryAfterExceedingMaxDelayAbortsRetryImmediately() {
		var proxy = new TrackingProxy((_, _, _) => {
			var resp = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
			resp.Headers.RetryAfter = new(TimeSpan.FromSeconds(10)); // > MaxDelay(1s)
			return Task.FromResult(resp);
		});

		using var api = AdvancedApi.Create(proxy).Build();
		var ex = await Assert.ThrowsAsync<RestFetchApiException>(() => api.RetryAfterEndpoint());
		Assert.Equal(HttpStatusCode.TooManyRequests, ex.StatusCode);
		Assert.Equal(1, proxy.Calls);
	}

	[Fact]
	public async Task HttpClientProxyOverridesContentTypeAndRejectsContentHeaderWithoutBody() {
		using var proxy = new HttpClientProxy();
		var ctx = new ApiContext(1L, proxy, "Test", "C", false, HttpMethod.Get, null, null, new(typeof(string), false, false, false, ReturnTypeKind.Text, ReturnTypeWrapperKind.TaskT)) {
			Url = "http://127.0.0.1/test"
		};
		ctx.EnsureHeaders().Set("Content-Type", "application/json");
		using var rm = new ResourceManager();

		await Assert.ThrowsAsync<RestFetchHeaderException>(() => proxy.SendAsync<HttpContent>(null, ctx, rm, CancellationToken.None));
	}

	[Fact]
	public async Task SseErrorHookReturningFalseAbortsStreamAndTriggersOnError() {
		ConfigurableSseErrorHook.ShouldSkip = false;
		ConfigurableSseErrorHook.ErrorCount = 0;
		lock (TrackingOnErrorHook.Seen) {
			TrackingOnErrorHook.Seen.Clear();
		}

		try {
			var proxy = new TrackingProxy((_, _, _) => {
				var resp = new HttpResponseMessage(HttpStatusCode.OK) {
					Content = new StringContent("data: {\"id\":1,\"age\":10,\"name\":\"a\"}\n\ndata: {broken\n\n", Encoding.UTF8, "text/event-stream")
				};
				return Task.FromResult(resp);
			});

			using var api = AdvancedApi.Create(proxy).Build();
			var received = new List<int>();
			await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(async () => {
				await foreach (var ev in api.StreamSse(TestContext.Current.CancellationToken).ConfigureAwait(false)) {
					received.Add(ev.Data!.Id);
				}
			});

			Assert.Equal([1], received);
			Assert.Equal(1, ConfigurableSseErrorHook.ErrorCount);
			lock (TrackingOnErrorHook.Seen) {
				Assert.NotEmpty(TrackingOnErrorHook.Seen);
			}
		} finally {
			ConfigurableSseErrorHook.ShouldSkip = true;
		}
	}

	[Fact]
	public async Task ObservableSseEmitsItemsAndCompletes() {
		var proxy = new TrackingProxy((_, _, _) => {
			var resp = new HttpResponseMessage(HttpStatusCode.OK) {
				Content = new StringContent("data: {\"id\":10,\"age\":1,\"name\":\"x\"}\n\ndata: {\"id\":20,\"age\":2,\"name\":\"y\"}\n\n", Encoding.UTF8, "text/event-stream")
			};
			return Task.FromResult(resp);
		});

		using var api = AdvancedApi.Create(proxy).Build();
		var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var items = new List<int>();
		var observer = new CollectingObserver<TestUser?>(
			onNext: u => items.Add(u!.Id),
			onError: ex => tcs.TrySetException(ex),
			onCompleted: () => tcs.TrySetResult());

		using var sub = api.ObserveSse().Subscribe(observer);
		await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
		Assert.Equal([10, 20], items);
	}

	[Fact]
	public async Task MultipartUploadSendsFileInfoFieldNameAndContent() {
		var tempPath = Path.Combine(Path.GetTempPath(), $"rf_test_{Guid.NewGuid():N}.txt");
		await File.WriteAllTextAsync(tempPath, "multipart-body-content", TestContext.Current.CancellationToken);
		try {
			string? capturedBody = null;
			string? capturedMediaType = null;
			var proxy = new TrackingProxy(async (_, content, ct) => {
				capturedMediaType = content?.Headers.ContentType?.MediaType;
				capturedBody = content is null ? null : await content.ReadAsStringAsync(ct).ConfigureAwait(false);
				return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("uploaded") };
			});

			using var api = AdvancedApi.Create(proxy).Build();
			var fileInfo = new RestFetchFileInfo("attachment", "custom.txt", new FileInfo(tempPath));
			var res = await api.UploadMultipart(fileInfo);

			Assert.Equal("uploaded", res);
			Assert.Equal("multipart/form-data", capturedMediaType);
			Assert.Contains("name=attachment", capturedBody, StringComparison.Ordinal);
			Assert.Contains("filename=custom.txt", capturedBody, StringComparison.Ordinal);
			Assert.Contains("multipart-body-content", capturedBody, StringComparison.Ordinal);
		} finally {
			if (File.Exists(tempPath)) File.Delete(tempPath);
		}
	}

	private sealed class CollectingObserver<T>(Action<T> onNext, Action<Exception> onError, Action onCompleted): IObserver<T> {
		public void OnCompleted() => onCompleted();
		public void OnError(Exception error) => onError(error);
		public void OnNext(T value) => onNext(value);
	}

	private sealed class TrackingContent(string text): StringContent(text) {
		public bool IsDisposed { get; private set; }
		protected override void Dispose(bool disposing) {
			IsDisposed = true;
			base.Dispose(disposing);
		}
	}

	private sealed class TestAsyncStreamFactory(Func<Stream> creator): IStreamFactory {
		public string ContentType => "text/plain";
		public ValueTask<Stream> CreateAsync(CancellationToken cancellationToken = default)
			=> ValueTask.FromResult(creator());
	}

	private sealed class TrackingStream(byte[] data, Action onDispose): MemoryStream(data) {
		protected override void Dispose(bool disposing) {
			if (disposing) onDispose();
			base.Dispose(disposing);
		}
	}

	private sealed class DelayedSseStream: Stream {
		private readonly string[] _chunks = [
			"data: {\"id\":1,\"age\":10,\"name\":\"a\"}\n\n",
			"data: {bad\n\n",
			"data: {\"id\":3,\"age\":30,\"name\":\"c\"}\n\n"
		];
		private int _idx;

		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position { get => 0; set => throw new NotSupportedException(); }
		public override void Flush() { }
		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
			if (_idx >= _chunks.Length) return 0;
			if (_idx == 2) {
				await Task.Delay(300, cancellationToken).ConfigureAwait(false);
			}
			var bytes = Encoding.UTF8.GetBytes(_chunks[_idx++]);
			bytes.CopyTo(buffer.Span);
			return bytes.Length;
		}
	}
}
