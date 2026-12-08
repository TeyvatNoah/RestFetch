using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;

using Polly;
using Polly.Retry;

using RestFetch.Extensions;
using RestFetch.SourceGenerator;
using RestFetch.Transport.Hyper;
using RestFetch.Transport.Impersonate;
using RestFetch.WebUtilities;

using Xunit;

namespace RestFetch.Tests;

// ============================================================================
// Audit Reproduction Support Types
// ============================================================================

public sealed record SnakeCasePayload(string FirstName, string? OptionalTag);

[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
	DefaultIgnoreCondition = JsonIgnoreCondition.Never,
	WriteIndented = false)]
[JsonSerializable(typeof(SnakeCasePayload))]
[JsonSerializable(typeof(Dictionary<string, string?>))]
[JsonSerializable(typeof(TestUser))]
public sealed partial class AuditSnakeCaseJsonContext: JsonSerializerContext;

public sealed class AuditRegisteringOnSuccessHook: IOnSuccess {
	public static Action? OnEnter;
	public static bool ObservedCancelled;

	public static Task OnSuccess<TResponseBody>(TResponseBody? body, ApiContext context, CancellationToken token) {
		OnEnter?.Invoke();
		ObservedCancelled = token.IsCancellationRequested;
		return Task.CompletedTask;
	}
}

public sealed class AuditAlwaysRetryPredicate: IRetryPredicate {
	public static int CreateCount;
	public static int HandleCount;

	public static Func<RetryPredicateArguments<HttpResponseMessage>, ValueTask<bool>> CreateShouldHandle(
		RetryOptions<HttpResponseMessage>? retryOptions,
		HttpMethod httpMethod) {
		Interlocked.Increment(ref CreateCount);
		return static args => {
			Interlocked.Increment(ref HandleCount);
			return ValueTask.FromResult(args.Outcome.Result is { IsSuccessStatusCode: false });
		};
	}

	public static void ValidateRequestBody<TRequestBody>(
		TRequestBody? body,
		RetryOptions<HttpResponseMessage>? retryOptions,
		ApiContext context) { }
}

public sealed class AuditRecordingOnRetry: IOnRetry {
	public static int CallCount;
	public static Action? OnRetryCallback;

	public static ValueTask OnRetry(OnRetryArguments<HttpResponseMessage> pollyOnRetryArgs) {
		Interlocked.Increment(ref CallCount);
		OnRetryCallback?.Invoke();
		return ValueTask.CompletedTask;
	}
}

public sealed class AuditSlowBeforeSendHook: IBeforeSendHookAny {
	public static Task BeforeSend<TRequestBodyContent>(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token)
		=> Task.Delay(TimeSpan.FromMilliseconds(500), token);
}

public sealed class AuditOnErrorTracker: IOnError {
	public static readonly List<Exception?> Captured = [];

	public static Task OnError(Exception? e, ApiContext context, CancellationToken token) {
		lock (Captured) {
			Captured.Add(e);
		}

		return Task.CompletedTask;
	}
}

public sealed class AuditTrackingStream: MemoryStream {
	public bool IsDisposed { get; private set; }

	public AuditTrackingStream(byte[] bytes): base(bytes) { }

	protected override void Dispose(bool disposing) {
		IsDisposed = true;
		base.Dispose(disposing);
	}
}

public sealed class AuditTrackingStreamFactory: IStreamFactory {
	public List<AuditTrackingStream> CreatedStreams { get; } = [];

	public string ContentType => "application/octet-stream";

	public ValueTask<Stream> CreateAsync(CancellationToken cancellationToken = default) {
		var s = new AuditTrackingStream("hello-stream"u8.ToArray());
		CreatedStreams.Add(s);
		return ValueTask.FromResult<Stream>(s);
	}
}

[BaseAddress("http://127.0.0.1")]
[OnError<AuditOnErrorTracker>]
public sealed partial class AuditCoreApi: IRestFetchApi<AuditCoreApi> {
	[Get("/user")]
	public partial Task<string> GetUserStatic();

	[Get("/stream-timeout")]
	[Timeout(TotalTimeout = 5)]
	[OnSuccess<AuditRegisteringOnSuccessHook>]
	public partial Task<Stream> DownloadStreamWithTotalTimeout(CancellationToken cancellationToken = default);

	[Post("/snake")]
	[Response(JsonContext = typeof(AuditSnakeCaseJsonContext))]
	public partial Task<SnakeCasePayload?> PostSnakeCase(
		[Body(JsonContext = typeof(AuditSnakeCaseJsonContext))] SnakeCasePayload payload);

	[Post("/dict-json")]
	public partial Task<string> PostNullableDictionaryAsJson(
		[Body(JsonContext = typeof(AuditSnakeCaseJsonContext))] Dictionary<string, string?> payload);

	[Post("/stream-backoff")]
	[Retry(1, Delay = 0.2, AllowUnsafeHttpMethod = true, OnRetry = typeof(AuditRecordingOnRetry))]
	public partial Task<string> PostStreamWithBackoff([Body] IStreamFactory factory);

	[Get("/slow-before-send")]
	[BeforeSend<AuditSlowBeforeSendHook>]
	[Timeout(AttemptTimeout = 0.05)]
	public partial Task<string> GetWithSlowBeforeSend(CancellationToken cancellationToken = default);

	[Get("/sse-wrong-ct")]
	[Response(JsonContext = typeof(AuditSnakeCaseJsonContext))]
	public partial IAsyncEnumerable<SseEvent<TestUser?>> StreamSseEvents();

	[Get("/obs-ct")]
	public partial IObservable<string> ObserveWithCancellationToken(CancellationToken cancellationToken);

	[Post("/raw-with-body")]
	public partial Task<HttpResponseMessage> PostRawResponse([Body] string payload);

	[Get("/param-bool/{flag}")]
	public partial Task<string> GetParamBoolDefault([Param] bool flag);

	[Get("/param-bool/{flag}")]
	public partial Task<string> GetParamBoolExplicit([Param<ParamSerializer>] bool flag);

	[Get("/multi-hdr")]
	public partial Task<string> GetWithDynamicHeaders([Header] IEnumerable<KeyValuePair<string, string>> headers);

	[Get("/generic-nonnull")]
	[Response(JsonContext = typeof(AuditSnakeCaseJsonContext))]
	public partial Task<T> GetGenericNonNull<T>();

	[Get("/retry-dispose")]
	[Retry(1, Delay = 0)]
	public partial Task<string> GetWithRetryDisposal();

	[Get("/after-resp-throw")]
	[AfterResponse<AuditThrowingAfterResponseHook>]
	public partial Task<string> GetWithThrowingAfterResponse();

	[Get("/intransport-reset")]
	[Retry(2, Delay = 0)]
	[BeforeSend<AuditThrowOnSecondAttemptBeforeSendHook>]
	public partial Task<string> GetWithBeforeSendThrowOnSecondAttempt();

	[Post("/override-ct")]
	public partial Task<string> PostWithDynamicHeaders(
		[Header] IEnumerable<KeyValuePair<string, string>> headers,
		[Body] string payload);
}

public sealed class AuditThrowingAfterResponseHook: IAfterResponseHook {
	public static Task AfterResponse(HttpResponseMessage resp, ApiContext context, ResourceManager resourceManager, CancellationToken token)
		=> throw new InvalidOperationException("after-response boom");
}

public sealed class AuditThrowOnSecondAttemptBeforeSendHook: IBeforeSendHook {
	public static int CallCount;

	public static Task BeforeSend(HttpContent? body, ApiContext context, ResourceManager resourceManager, CancellationToken token) {
		if (Interlocked.Increment(ref CallCount) == 2) {
			throw new HttpRequestException("hook boom on attempt 2");
		}
		return Task.CompletedTask;
	}
}

public sealed class TrackingDisposableHttpResponseMessage(HttpStatusCode statusCode): HttpResponseMessage(statusCode) {
	public bool IsDisposed { get; private set; }

	protected override void Dispose(bool disposing) {
		IsDisposed = true;
		base.Dispose(disposing);
	}
}

[BaseAddress("")]
public sealed partial class AuditEmptyBaseAddressApi: IRestFetchApi<AuditEmptyBaseAddressApi> {
	[Get("/ping")]
	public partial Task<string> PingStatic();
}

[BaseAddress("http://retry.local")]
[Retry(2, Delay = 0, Predicate = typeof(AuditAlwaysRetryPredicate), OnRetry = typeof(AuditRecordingOnRetry))]
public sealed partial class AuditRetryOverrideApi: IRestFetchApi<AuditRetryOverrideApi> {
	[Get("/retry-zero")]
	[Retry(0)]
	public partial Task<string> GetWithRetryZero();
}

[BaseAddress("http://retry.local")]
[Retry(2, Delay = 0, Predicate = typeof(AuditAlwaysRetryPredicate), OnRetry = typeof(AuditRecordingOnRetry))]
public sealed partial class AuditRetryOverrideNoZeroApi: IRestFetchApi<AuditRetryOverrideNoZeroApi> {
	[Get("/method-override")]
	[Retry(1, Delay = 0)]
	public partial Task<string> GetWithMethodRetryOverride();

	[Get("/runtime-override")]
	public partial Task<string> GetWithRuntimeRetryOverride();
}

public sealed class AuditInterceptHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send): HttpMessageHandler {
	private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send = send;

	protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		=> _send(request, cancellationToken);
}

public sealed class AuditObserver<T>: IObserver<T> {
	public List<T> Items { get; } = [];
	public Exception? Error { get; private set; }
	public bool Completed { get; private set; }

	public void OnNext(T value) => Items.Add(value);
	public void OnError(Exception error) => Error = error;
	public void OnCompleted() => Completed = true;
}

// ============================================================================
// Audit Reproduction Tests (Each test corresponds to an issue in docs/AUDIT-REPORT.md)
// ============================================================================

public sealed class AuditReproTests {
	private static readonly string[] s_expectedSingleHeader = ["second"];

	[Fact]
	public async Task Issue01TaskStreamWithTotalTimeoutPreservesCallerCancellationAfterHeaders() {
		using var callerCts = new CancellationTokenSource();
		AuditRegisteringOnSuccessHook.ObservedCancelled = false;
		AuditRegisteringOnSuccessHook.OnEnter = () => callerCts.Cancel();

		var proxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new ByteArrayContent("payload"u8.ToArray())
		}));

		try {
			using var api = AuditCoreApi.Create(proxy).Build();
			// MethodEmitter 在收到响应头后释放 __totalCts, 但未将 __effectiveCt 重置回 callerCt,
			// 导致已释放的 linked CTS 与 callerCts 解除链接, 后续阶段完全失去调用方取消传播能力
			using var stream = await api.DownloadStreamWithTotalTimeout(callerCts.Token);
			Assert.True(AuditRegisteringOnSuccessHook.ObservedCancelled, "Caller cancellation must propagate to OnSuccess/Deserializer after TotalTimeout CTS is disposed.");
		} finally {
			AuditRegisteringOnSuccessHook.OnEnter = null;
		}
	}

	[Fact]
	public async Task Issue02DynamicHeaderCollectionPreservesMultiValueHeaders() {
		string[]? capturedTags = null;
		using var handler = new AuditInterceptHandler((req, _) => {
			capturedTags = req.Headers.TryGetValues("X-Tag", out var vals) ? [.. vals] : null;
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
				Content = new StringContent("ok")
			});
		});

		using var proxy = new HttpClientProxy(handler) {
			BaseAddress = "http://127.0.0.1"
		};
		using var api = AuditCoreApi.Create(proxy).Build();
		_ = await api.GetWithDynamicHeaders([
			new KeyValuePair<string, string>("X-Tag", "a"),
			new KeyValuePair<string, string>("X-Tag", "b")
		]);

		// ApiGroupScaffoldingEmitter 对参数集合逐项调用 __headers.Set(__hk, __hv), 导致同一集合内第二个同名头把第一个覆盖掉
		Assert.NotNull(capturedTags);
		Assert.Equal(2, capturedTags!.Length);
	}

	[Fact]
	public void Issue03aEmptyBaseAddressAttributeCreateDoesNotThrowUriFormatException() {
		// 设计文档 L206 明确 [BaseAddress("")] 合法, 可在运行时通过 Client.BaseAddress 覆盖
		using var api = AuditEmptyBaseAddressApi.Create();
		api.Client.BaseAddress = "http://127.0.0.1";
		Assert.Equal("http://127.0.0.1", api.Client.BaseAddress);
	}

	[Fact]
	public async Task Issue03bEmptyBaseAddressWithStaticRouteEnforcesEnsureBaseAddress() {
		var proxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new StringContent("ok")
		}));
		using var api = AuditEmptyBaseAddressApi.Create(proxy).Build();

		// 未设置运行时 BaseAddress 且类级为 [BaseAddress("")], 静态路由不应跳过 EnsureBaseAddress 校验
		await Assert.ThrowsAsync<InvalidOperationException>(() => api.PingStatic());
	}

	[Fact]
	public async Task Issue04JsonContextActsAsPureMetadataResolverAndRuntimeOptionsOverrideDefault() {
		// 形态 1 契约: JsonContext 仅作纯 AOT 元数据提供者(IJsonTypeInfoResolver);
		// 1) 未配置运行时选项时, 使用 RestFetch 统一的 DefaultAotOptions (CamelCase, 无缩进 — Debug/Release 一致)
		string? defaultCapturedBody = null;
		var defaultProxy = new TrackingProxy(async (_, body, ct) => {
			defaultCapturedBody = body is not null ? await body.ReadAsStringAsync(ct).ConfigureAwait(false) : null;
			return new HttpResponseMessage(HttpStatusCode.OK) {
				Content = new StringContent("{\"firstName\":\"Alice\",\"optionalTag\":\"ok\"}", Encoding.UTF8, "application/json")
			};
		});

		using (var defaultApi = AuditCoreApi.Create(defaultProxy).Build()) {
			var resp = await defaultApi.PostSnakeCase(new SnakeCasePayload("Bob", null));
			Assert.NotNull(defaultCapturedBody);
			Assert.Contains("\"firstName\":\"Bob\"", defaultCapturedBody, StringComparison.Ordinal);
			Assert.DoesNotContain("\n", defaultCapturedBody, StringComparison.Ordinal);
			Assert.NotNull(resp);
			Assert.Equal("Alice", resp!.FirstName);
		}

		// 2) 配置运行时 SerializerOptions / DeserializerOptions 时, 由运行时选项控制命名策略与格式, 并与 JsonContext 缓存组合
		var snakeOptions = new JsonSerializerOptions {
			PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
			DefaultIgnoreCondition = JsonIgnoreCondition.Never
		};
		string? customCapturedBody = null;
		var customProxy = new TrackingProxy(async (_, body, ct) => {
			customCapturedBody = body is not null ? await body.ReadAsStringAsync(ct).ConfigureAwait(false) : null;
			return new HttpResponseMessage(HttpStatusCode.OK) {
				Content = new StringContent("{\"first_name\":\"Carol\",\"optional_tag\":null}", Encoding.UTF8, "application/json")
			};
		}) {
			Options = new HttpClientProxyOptions.HttpClientProxyCommonOptions {
				SerializerOptions = snakeOptions,
				DeserializerOptions = snakeOptions
			}
		};

		using (var customApi = AuditCoreApi.Create(customProxy).Build()) {
			var resp = await customApi.PostSnakeCase(new SnakeCasePayload("Bob", null));
			Assert.NotNull(customCapturedBody);
			Assert.Contains("\"first_name\":\"Bob\"", customCapturedBody, StringComparison.Ordinal);
			Assert.Contains("\"optional_tag\":null", customCapturedBody, StringComparison.Ordinal);
			Assert.NotNull(resp);
			Assert.Equal("Carol", resp!.FirstName);
		}
	}

	[Fact]
	public void Issue05JsonBodyRespectsEncoderAndWriteIndentedOptions() {
		var options = new JsonSerializerOptions {
			WriteIndented = true,
			Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.CjkUnifiedIdeographs)
		};

		using var jsonBody = new JsonBody<TestUser>(new TestUser(1, 20, "中文名称"));
		var mem = jsonBody.Create(options);
		var json = Encoding.UTF8.GetString(mem.Span);

		Assert.Contains("中文名称", json, StringComparison.Ordinal);
		Assert.Contains("\n", json, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Issue06HttpClientProxyOverrideHeaderReplacesExistingRequestHeader() {
		string[]? capturedValues = null;
		using var handler = new AuditInterceptHandler((req, _) => {
			capturedValues = req.Headers.TryGetValues("X-Demo", out var vals) ? [.. vals] : null;
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
		});

		using var proxy = new HttpClientProxy(handler);
		var ctx = new ApiContext(
			id: new(1L),
			client: proxy,
			methodName: "Test",
			className: "TestClass",
			returnsAsyncEnumerable: false,
			httpMethod: HttpMethod.Get,
			options: proxy.Options,
			metadata: null,
			returnTypeInfo: new(typeof(void), false, true, false, ReturnTypeKind.Void, ReturnTypeWrapperKind.Task)) {
			Url = "http://127.0.0.1/test",
			Headers = new HeaderCollection()
		};
		ctx.Headers.Add("X-Demo", "first");
		ctx.Headers.Add(new HeaderEntry("X-Demo", "second", isOverride: true));

		using var rm = new ResourceManager();
		using var resp = await proxy.SendAsync<HttpContent>(null, ctx, rm, CancellationToken.None);

		Assert.Equal(s_expectedSingleHeader, capturedValues);
	}

	[Fact]
	public void Issue07RetryZeroAttributeDisablesRetryWithoutValidationException() {
		var proxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
		// Checklist L238 / L318: [Retry(0)] 应翻译为 Ignore=true, 不应在 Build() 时触发 Polly ValidationException
		using var api = AuditRetryOverrideApi.Create(proxy).Build();
		Assert.NotNull(api);
	}

	[Fact]
	public async Task Issue08MethodAndRuntimeRetryOverridesClassPredicateInsteadOfMerging() {
		Interlocked.Exchange(ref AuditAlwaysRetryPredicate.HandleCount, 0);
		Interlocked.Exchange(ref AuditRecordingOnRetry.CallCount, 0);
		AuditRecordingOnRetry.OnRetryCallback = null;

		var callsMethod = 0;
		var proxy1 = new TrackingProxy((_, _, _) => {
			++callsMethod;
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
		});

		// 方法级 [Retry(1, Delay = 0)] 未指定 Predicate/OnRetry, 按"覆盖而非合并"不应继承类级 AlwaysRetryPredicate (400 不应重试)
		using var api1 = AuditRetryOverrideNoZeroApi.Create(proxy1).Build();
		await Assert.ThrowsAsync<RestFetchApiException>(() => api1.GetWithMethodRetryOverride());
		Assert.Equal(1, callsMethod);

		var callsRuntime = 0;
		var proxy2 = new TrackingProxy((_, _, _) => {
			++callsRuntime;
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
		});

		using var api2 = AuditRetryOverrideNoZeroApi.Create(proxy2)
			.AddRetryFor(nameof(AuditRetryOverrideNoZeroApi.GetWithRuntimeRetryOverride), new RetryOptions<HttpResponseMessage>(MaxRetryAttempts: 1, Delay: 0))
			.Build();
		await Assert.ThrowsAsync<RestFetchApiException>(() => api2.GetWithRuntimeRetryOverride());
		Assert.Equal(1, callsRuntime);
	}

	[Fact]
	public async Task Issue09AttemptScopeResourcesDisposedBeforeBackoffDelay() {
		var factory = new AuditTrackingStreamFactory();
		var disposedDuringBackoff = false;
		var attempt = 0;

		var onRetryEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		AuditRecordingOnRetry.OnRetryCallback = () => onRetryEntered.TrySetResult();

		var proxy = new TrackingProxy(async (ctx, body, ct) => {
			var n = Interlocked.Increment(ref attempt);
			if (body is not null) {
				_ = await body.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
			}

			return new HttpResponseMessage(n == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK) {
				Content = new StringContent("ok")
			};
		});

		using var api = AuditCoreApi.Create(proxy).Build();
		var callTask = api.PostStreamWithBackoff(factory);

		// 等到 OnRetry 被调用后短暂等待进入 200ms 退避窗口, 此时第 1 次尝试的 Stream 应当已经释放(ADR-0002)
		await onRetryEntered.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
		await Task.Delay(50, TestContext.Current.CancellationToken);
		disposedDuringBackoff = factory.CreatedStreams.Count > 0 && factory.CreatedStreams[0].IsDisposed;

		_ = await callTask;
		AuditRecordingOnRetry.OnRetryCallback = null;

		Assert.True(disposedDuringBackoff, "ADR-0002 requires failed attempt resources to be disposed and reset BEFORE backoff delay.");
	}

	[Fact]
	public async Task Issue10AttemptTimeoutDuringBeforeSendThrowsRestFetchTimeoutException() {
		var proxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
		using var api = AuditCoreApi.Create(proxy).Build();

		// 设计文档 L1843: AttemptTimeout 覆盖 请求体转换 -> BeforeSend -> SendAsync -> AfterResponse
		var ex = await Assert.ThrowsAsync<RestFetchTimeoutException>(() => api.GetWithSlowBeforeSend(TestContext.Current.CancellationToken));
		Assert.True(ex.IsAttemptTimeout);
	}

	[Fact]
	public async Task Issue11aBodyNullableDictionaryWithJsonContextSerializesAsJsonNotForm() {
		string? capturedMediaType = null;
		string? capturedBody = null;
		var proxy = new TrackingProxy(async (_, body, ct) => {
			capturedMediaType = body?.Headers.ContentType?.MediaType;
			capturedBody = body is not null ? await body.ReadAsStringAsync(ct).ConfigureAwait(false) : null;
			return new HttpResponseMessage(HttpStatusCode.OK) {
				Content = new StringContent("ok")
			};
		});

		using var api = AuditCoreApi.Create(proxy).Build();
		_ = await api.PostNullableDictionaryAsJson(new Dictionary<string, string?> { ["hello"] = "world" });

		// API.md L405 标注 Form 需显式指定, 且指定了 JsonContext 期望按 JSON 发送
		Assert.Equal("application/json", capturedMediaType);
		Assert.Contains("\"hello\"", capturedBody, StringComparison.Ordinal);
	}

	[Fact]
	public void Issue11bBodyNonNullableDictionaryStringStringCompilesWithoutCS8620() {
		const string code = """
			using System.Collections.Generic;
			using System.Threading.Tasks;
			using RestFetch;

			namespace GenAudit;

			[BaseAddress("http://example.test")]
			public sealed partial class DictBodyApi: IRestFetchApi<DictBodyApi> {
				[Post("/kv")]
				public partial Task<string> PostDict([Body] Dictionary<string, string> payload);
			}
			""";

		var (_, compDiags) = RunGenerator(code);
		// ModelExtractor 误把 Dictionary<string, string> 路由到 Form.Serialize(IEnumerable<KeyValuePair<string, string?>>),
		// 触发 CS8620 空性警告(在 TreatWarningsAsErrors 下导致编译失败)
		Assert.DoesNotContain(compDiags, d => d.Id == "CS8620");
	}

	[Fact]
	public void Issue12EmptyStringToIntConverterThrowsOnInvalidNonEmptyStringAndObject() {
		var opts = new JsonSerializerOptions();
		opts.Converters.Add(new EmptyStringToIntConverter());

		// 非空非法字符串不应被静默吞为 null
		Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<int?>("\"not-a-number\"", opts));
		// 对象 token 更不应在不推进 reader 的情况下返回 null
		Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<int?>("{\"a\":1}", opts));
	}

	[Fact]
	public async Task Issue13SseEventParserOversizedRetryFieldDoesNotThrowOverflowException() {
		// 9999999999999999 是合法 long, 但超出 TimeSpan.FromMilliseconds 上限 (约 9.22e14 ms)
		var sseBytes = Encoding.UTF8.GetBytes("retry: 9999999999999999\ndata: hello\n\n");
		var pipe = new Pipe();
		await pipe.Writer.WriteAsync(sseBytes, TestContext.Current.CancellationToken);
		await pipe.Writer.CompleteAsync();

		var events = new List<SseEvent>();
		await foreach (var item in SseEventParser.ParseEventsAsync<string, StringSseDataMapper>(pipe.Reader, default, TestContext.Current.CancellationToken)) {
			Assert.True(item.IsSuccess);
			events.Add(new SseEvent(item.Value.Id, item.Value.Event, item.Value.Retry, item.Value.Data));
		}

		var ev = Assert.Single(events);
		Assert.Equal("hello", ev.Data);
	}

	[Fact]
	public void Issue14SseEventEqualityIncludesRetryAndDefaultToStringDoesNotThrow() {
		var e1 = new SseEvent("1", "msg", TimeSpan.FromSeconds(1), "hi");
		var e2 = new SseEvent("1", "msg", TimeSpan.FromSeconds(5), "hi");
		Assert.NotEqual(e1, e2);
		Assert.True(e1 != e2);

		SseEvent def = default;
		Assert.Equal(string.Empty, def.ToString());
	}

	[Fact]
	public async Task Issue15SseEventJsonWrongContentTypeInvokesOnErrorHook() {
		lock (AuditOnErrorTracker.Captured) {
			AuditOnErrorTracker.Captured.Clear();
		}

		var proxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new StringContent("plain text", Encoding.UTF8, "text/plain")
		}));

		using var api = AuditCoreApi.Create(proxy).Build();
		await Assert.ThrowsAsync<NotSupportedException>(async () => {
			await foreach (var _ in api.StreamSseEvents()) { }
		});

		lock (AuditOnErrorTracker.Captured) {
			Assert.Contains(AuditOnErrorTracker.Captured, e => e is NotSupportedException);
		}
	}

	[Fact]
	public async Task Issue16ObservableMethodRespectsMethodCancellationToken() {
		var requestCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var proxy = new TrackingProxy(async (_, _, ct) => {
			using var _ = ct.Register(() => requestCancelled.TrySetResult());
			await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
			return new HttpResponseMessage(HttpStatusCode.OK);
		});

		using var api = AuditCoreApi.Create(proxy).Build();
		using var cts = new CancellationTokenSource();
		var observer = new AuditObserver<string>();
		using var sub = api.ObserveWithCancellationToken(cts.Token).Subscribe(observer);

		await Task.Delay(30, TestContext.Current.CancellationToken);
		cts.Cancel();

		await requestCancelled.Task.WaitAsync(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
	}

	[Fact]
	public void Issue17DiCompletionOptionIsForwardedToHttpClientProxy() {
		var services = new ServiceCollection();
		// 注: HttpClientProxyCommonOptions 为 closed class 无法直接 new, 只能借 FactoryOptions 传入(另一 API 缺陷)
		services.AddRestFetchApi<AuditCoreApi>(
			baseAddress: "http://127.0.0.1",
			options: new HttpClientProxyOptions.HttpClientProxyFactoryOptions(static () => null!) {
				CompletionOption = HttpCompletionOption.ResponseContentRead
			});

		using var provider = services.BuildServiceProvider();
		var api = provider.GetRequiredService<AuditCoreApi>();
		var proxy = Assert.IsType<HttpClientProxy>(api.Client);
		var unionOpts = Assert.IsType<HttpClientProxyOptions>(proxy.Options);
		var factoryOpts = Assert.IsType<HttpClientProxyOptions.HttpClientProxyFactoryOptions>(unionOpts.Value);

		Assert.Equal(HttpCompletionOption.ResponseContentRead, factoryOpts.CompletionOption);
	}

	[Fact]
	public async Task Issue18eParamBoolDefaultMatchesParamSerializerCase() {
		var urls = new List<string>();
		var proxy = new TrackingProxy((ctx, _, _) => {
			urls.Add(ctx.Url);
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
				Content = new StringContent("ok")
			});
		});

		using var api = AuditCoreApi.Create(proxy).Build();
		_ = await api.GetParamBoolDefault(true);
		_ = await api.GetParamBoolExplicit(true);

		Assert.Equal(urls[1], urls[0]);
	}

	[Fact]
	public async Task Issue19aHyperRetryPredicateIsolatesNonTransportHookException() {
		var shouldHandle = HyperRetryPredicate.CreateShouldHandle(null, HttpMethod.Get);
		var rc = ResilienceContextPool.Shared.Get(TestContext.Current.CancellationToken);
		try {
			rc.Properties.Set(ResilienceHelper.AttemptStateKey, new AttemptExecutionState { InTransport = false });
			var outcome = Outcome.FromException<HyperResponse>(new HttpRequestException("thrown in BeforeSend"));
			var args = new RetryPredicateArguments<HyperResponse>(rc, outcome, 0);

			// 设计文档 L1951: Hook / 请求体转换器自身异常(InTransport == false)不应触发默认重试
			var result = await shouldHandle(args);
			Assert.False(result);
		} finally {
			ResilienceContextPool.Shared.Return(rc);
		}
	}

	[Fact]
	[Trait("Category", "Native")]
	public async Task Issue19bHyperTransportRetryAfterExceedingMaxDelayAbortsRetry() {
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		var requestCount = 0;

		using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		var serverTask = Task.Run(async () => {
			try {
				while (!serverCts.IsCancellationRequested) {
					using var tcp = await listener.AcceptTcpClientAsync(serverCts.Token).ConfigureAwait(false);
					Interlocked.Increment(ref requestCount);
					using var ns = tcp.GetStream();
					var buf = new byte[1024];
					_ = await ns.ReadAsync(buf, serverCts.Token).ConfigureAwait(false);
					var rawResp = "HTTP/1.1 503 Service Unavailable\r\nRetry-After: 10\r\nContent-Length: 4\r\nConnection: close\r\n\r\nbusy"u8.ToArray();
					await ns.WriteAsync(rawResp, serverCts.Token).ConfigureAwait(false);
				}
			} catch (OperationCanceledException) {
			}
		}, TestContext.Current.CancellationToken);

		using var proxy = new HyperProxy(new HyperClientOptions {
			HttpVersionMode = HyperHttpVersionMode.Http1Only,
			AutomaticDecompression = false,
			AllowAutoRedirect = false
		}) {
			BaseAddress = $"http://127.0.0.1:{port}"
		};

		var pipeline = ResilienceHelper.BuildMethodPipeline<HyperResponse, HyperRetryPredicate, NoOpRetryHandler<HyperResponse>>(
			retryConfig: new RetryOptions<HyperResponse>(MaxRetryAttempts: 2, Delay: 0, MaxDelay: 1),
			timeoutConfig: null,
			manualPipeline: null,
			httpMethod: HttpMethod.Get,
			className: "HyperAudit",
			methodName: "Get");

		Assert.NotNull(pipeline);

		var rc = ResilienceContextPool.Shared.Get(TestContext.Current.CancellationToken);
		try {
			rc.Properties.Set(ResilienceHelper.AttemptStateKey, new AttemptExecutionState { InTransport = true });
			var ctx = new ApiContext(
				id: new(1L),
				client: proxy,
				methodName: "Get",
				className: "HyperAudit",
				returnsAsyncEnumerable: false,
				httpMethod: HttpMethod.Get,
				options: proxy.Options,
				metadata: null,
				returnTypeInfo: new(typeof(string), false, false, false, ReturnTypeKind.Text, ReturnTypeWrapperKind.TaskT)) {
				Url = $"http://127.0.0.1:{port}/test"
			};

			using var rm = new ResourceManager();
			using var resp = await pipeline!.ExecuteAsync(async _ => await proxy.SendAsync<HyperRequestBody>(null, ctx, rm, CancellationToken.None).ConfigureAwait(false), rc);
			Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
		} finally {
			ResilienceContextPool.Shared.Return(rc);
			serverCts.Cancel();
			listener.Stop();
			await serverTask;
		}

		// ADR-0005 & API.md L674: Retry-After (10s) > MaxDelay (1s) 应直接放弃重试, 仅请求 1 次
		Assert.Equal(1, requestCount);
	}

	[Fact]
	public async Task Issue20RawResponseRequestMessageContentRemainsAccessibleAfterReturn() {
		using var handler = new AuditInterceptHandler((req, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
			RequestMessage = req,
			Content = new StringContent("ok")
		}));

		using var proxy = new HttpClientProxy(handler) {
			BaseAddress = "http://127.0.0.1"
		};
		using var api = AuditCoreApi.Create(proxy).Build();
		using var resp = await api.PostRawResponse("hello-body");

		Assert.NotNull(resp.RequestMessage);
		Assert.NotNull(resp.RequestMessage!.Content);
		// 设计文档 L1629: 返回 HttpResponseMessage 时, 请求的 HttpRequestMessage 和 HttpContent 不应在方法结束前释放
		var reqBody = await resp.RequestMessage.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken);
		Assert.Equal("hello-body", reqBody);
	}

	[Fact]
	public void Issue18aDuplicateHeaderAttributeOnSameParameterReportsGeneratorErrorInsteadOfCS0100() {
		const string code = """
			using System.Threading.Tasks;
			using RestFetch;

			namespace GenAudit;

			[BaseAddress("http://example.test")]
			public sealed partial class DupHeaderApi: IRestFetchApi<DupHeaderApi> {
				[Get("/test")]
				public partial Task<string> Get([Header("A")][Header("B")] string value);
			}
			""";

		var (genDiags, compDiags) = RunGenerator(code);
		Assert.Contains(genDiags, d => d.Severity == DiagnosticSeverity.Error);
		Assert.DoesNotContain(compDiags, d => d.Id == "CS0100");
	}

	[Fact]
	public void Issue18bMultipleHttpMethodAttributesOnSameMethodReportsGeneratorError() {
		const string code = """
			using System.Threading.Tasks;
			using RestFetch;

			namespace GenAudit;

			[BaseAddress("http://example.test")]
			public sealed partial class MultiVerbApi: IRestFetchApi<MultiVerbApi> {
				[Get("/a")]
				[Post("/b")]
				public partial Task<string> Both();
			}
			""";

		var (genDiags, _) = RunGenerator(code);
		Assert.Contains(genDiags, d => d.Severity == DiagnosticSeverity.Error);
	}

	[Fact]
	public void Issue18cAttemptTimeoutGreaterThanTotalTimeoutReportsCompileError() {
		const string code = """
			using System.Threading.Tasks;
			using RestFetch;

			namespace GenAudit;

			[BaseAddress("http://example.test")]
			public sealed partial class BadTimeoutApi: IRestFetchApi<BadTimeoutApi> {
				[Get("/a")]
				[Timeout(AttemptTimeout = 5, TotalTimeout = 2)]
				public partial Task<string> BadTimeout();
			}
			""";

		var (genDiags, _) = RunGenerator(code);
		Assert.Contains(genDiags, d => d.Severity == DiagnosticSeverity.Error);
	}

	[Fact]
	public void Issue18dPartialInterfaceDefaultEnumAndFloatParameterCompilesCleanly() {
		const string code = """
			using System.Threading.Tasks;
			using RestFetch;

			namespace GenAudit;

			[BaseAddress("http://example.test")]
			public partial interface IDefaultParamsApi: IRestFetchApi<IDefaultParamsApi.Impl> {
				[Get("/items")]
				Task<string> List([Query] float ratio = 1.5f, [Query] decimal amount = 2.5m);
			}
			""";

		var (_, compDiags) = RunGenerator(code);
		var errors = compDiags.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		Assert.Empty(errors);
	}

	[Fact]
	public void Issue18fQuerySerializerImplementingOnlyNullableValueTypeCompilesCleanly() {
		const string code = """
			using System.Threading.Tasks;
			using RestFetch;
			using RestFetch.WebUtilities;

			namespace GenAudit;

			public sealed class NullableIntQuerySerializer: IAliasQueryStringSerializer<int?> {
				public static string Serialize(string aliasKey, int? value) => value.HasValue ? $"{aliasKey}={value.Value}" : "";
			}

			[BaseAddress("http://example.test")]
			public sealed partial class NullableQueryApi: IRestFetchApi<NullableQueryApi> {
				[Get("/items")]
				public partial Task<string> Get([Query<NullableIntQuerySerializer>] int? id);
			}
			""";

		var (genDiags, compDiags) = RunGenerator(code);
		Assert.DoesNotContain(genDiags, d => d.Severity == DiagnosticSeverity.Error);
		var errors = compDiags.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		Assert.Empty(errors);
	}

	[Fact]
	public void Issue18gQueryAppenderWithoutImplicitUsingsCompilesWithoutCS1061() {
		// 模拟 <ImplicitUsings>disable</ImplicitUsings> 项目(不写 using System;)
		const string code = """
			namespace GenAudit;

			[global::RestFetch.BaseAddress("http://example.test")]
			public sealed partial class NoUsingsApi: global::RestFetch.IRestFetchApi<NoUsingsApi> {
				[global::RestFetch.Get("/items")]
				public partial global::System.Threading.Tasks.Task<string> Get([global::RestFetch.Query] int id);
			}
			""";

		var (_, compDiags) = RunGenerator(code);
		var errors = compDiags.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
		Assert.Empty(errors);
	}

	[Fact]
	public void Issue21DisposedApiGroupRejectsAddRetryAndBuild() {
		var proxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
		var api = AuditCoreApi.Create(proxy).Build();
		api.Dispose();

		// Dispose() 将 _config 置 null 后, EnsureMutable() / Build() 未检查 _disposed, 导致已释放实例被重新配置/Build
		Assert.Throws<ObjectDisposedException>(() => api.AddRetry(new RetryOptions<HttpResponseMessage>(MaxRetryAttempts: 1)));
		Assert.Throws<ObjectDisposedException>(() => api.Build());
	}

	[Fact]
	public void Issue22BeforeSendTypedHookOnBodylessMethodReportsRF0023InsteadOfCS1503() {
		const string code = """
			using System.Threading;
			using System.Threading.Tasks;
			using RestFetch;

			namespace GenAudit;

			public sealed class CustomTransportBody;

			public sealed class TypedBeforeSendHook: IBeforeSendHook<CustomTransportBody> {
				public static Task BeforeSend(CustomTransportBody? body, ApiContext context, ResourceManager resourceManager, CancellationToken token)
					=> Task.CompletedTask;
			}

			[BaseAddress("http://example.test")]
			[BeforeSend<TypedBeforeSendHook>]
			public sealed partial class BodylessHookApi: IRestFetchApi<BodylessHookApi> {
				[Get("/items")]
				public partial Task<string> Get();
			}
			""";

		var (genDiags, compDiags) = RunGenerator(code);
		Assert.Contains(genDiags, d => d.Id == "RF0023");
		Assert.DoesNotContain(compDiags, d => d.Id == "CS1503");
	}

	[Fact]
	public async Task Issue23UnconstrainedGenericNonNullReturnThrowsReturnTypeExceptionOn204() {
		var proxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
		using var api = AuditCoreApi.Create(proxy).Build();

		// MethodEmitter/ModelExtractor 对未约束泛型参数 T 判定 IsReferenceType == false, 导致 204 跳过 ReturnTypeException 校验并返回 null!
		await Assert.ThrowsAsync<ReturnTypeException>(() => api.GetGenericNonNull<TestUser>());
	}

	[Fact]
	public async Task Issue27RetryDisposesFailedAttemptResponseAndAfterResponseThrowDisposesResponse() {
		// 1) 重试失败尝试返回的 TResponse 必须在 OnRetry 后立即 Dispose
		var attempt = 0;
		TrackingDisposableHttpResponseMessage? firstResp = null;
		TrackingDisposableHttpResponseMessage? secondResp = null;
		var retryProxy = new TrackingProxy((_, _, _) => {
			if (Interlocked.Increment(ref attempt) == 1) {
				firstResp = new TrackingDisposableHttpResponseMessage(HttpStatusCode.ServiceUnavailable) {
					Content = new StringContent("busy")
				};
				return Task.FromResult<HttpResponseMessage>(firstResp);
			}

			secondResp = new TrackingDisposableHttpResponseMessage(HttpStatusCode.OK) {
				Content = new StringContent("ok")
			};
			return Task.FromResult<HttpResponseMessage>(secondResp);
		});

		using (var api = AuditCoreApi.Create(retryProxy).Build()) {
			var res = await api.GetWithRetryDisposal();
			Assert.Equal("ok", res);
		}
		Assert.NotNull(firstResp);
		Assert.True(firstResp!.IsDisposed);
		Assert.NotNull(secondResp);
		Assert.True(secondResp!.IsDisposed);

		// 2) AfterResponse 抛异常时, 尚未移交给 ResourceManager 的 __attemptResp 也必须立即 Dispose
		TrackingDisposableHttpResponseMessage? afterResp = null;
		var afterProxy = new TrackingProxy((_, _, _) => {
			afterResp = new TrackingDisposableHttpResponseMessage(HttpStatusCode.OK) {
				Content = new StringContent("ok")
			};
			return Task.FromResult<HttpResponseMessage>(afterResp);
		});

		using (var api = AuditCoreApi.Create(afterProxy).Build()) {
			await Assert.ThrowsAsync<InvalidOperationException>(() => api.GetWithThrowingAfterResponse());
		}
		Assert.NotNull(afterResp);
		Assert.True(afterResp!.IsDisposed);
	}

	[Fact]
	public async Task Issue28InTransportResetOnRetryPreventsBeforeSendExceptionRetry() {
		AuditThrowOnSecondAttemptBeforeSendHook.CallCount = 0;
		var sendCalls = 0;
		var proxy = new TrackingProxy((_, _, _) => {
			Interlocked.Increment(ref sendCalls);
			throw new HttpRequestException("transport boom on attempt 1");
		});

		using var api = AuditCoreApi.Create(proxy).Build();
		var ex = await Assert.ThrowsAsync<HttpRequestException>(() => api.GetWithBeforeSendThrowOnSecondAttempt());
		Assert.Equal("hook boom on attempt 2", ex.Message);
		// Attempt 1 在 SendAsync 抛异常后触发重试; Attempt 2 在 BeforeSend 抛 HttpRequestException 时 InTransport 必须已重置为 false, 不得再次重试
		Assert.Equal(1, sendCalls);
		Assert.Equal(2, AuditThrowOnSecondAttemptBeforeSendHook.CallCount);
	}

	[Fact]
	public async Task Issue30HyperAndImpersonateSerializeDictionaryAsJsonAndSupportExplicitForm() {
		var dict = new Dictionary<string, string> { ["k1"] = "v 1" };
		var dummyCtx = new ApiContext(
			id: new(1L),
			client: new object(),
			methodName: "Post",
			className: "Audit",
			returnsAsyncEnumerable: false,
			httpMethod: HttpMethod.Post,
			options: null,
			metadata: null,
			returnTypeInfo: new(typeof(string), false, false, false, ReturnTypeKind.Text, ReturnTypeWrapperKind.TaskT));

		using var hyperJson = await HyperRequestBodySerializer.Serialize(dict, AuditSnakeCaseJsonContext.Default, dummyCtx, CancellationToken.None);
		Assert.StartsWith("application/json", hyperJson.ContentType, StringComparison.OrdinalIgnoreCase);
		Assert.Equal("{\"k1\":\"v 1\"}", Encoding.UTF8.GetString(hyperJson.AsSpan()));

		using var hyperForm = await HyperRequestBodySerializer.Form.Serialize(dict, null, dummyCtx, CancellationToken.None);
		Assert.Equal("application/x-www-form-urlencoded", hyperForm.ContentType);
		Assert.Equal("k1=v%201", Encoding.UTF8.GetString(hyperForm.AsSpan()));

		using var impJson = await ImpersonateRequestBodySerializer.Serialize(dict, AuditSnakeCaseJsonContext.Default, dummyCtx, CancellationToken.None);
		Assert.StartsWith("application/json", impJson.ContentType, StringComparison.OrdinalIgnoreCase);
		Assert.Equal("{\"k1\":\"v 1\"}", Encoding.UTF8.GetString(impJson.AsSpan()));

		using var impForm = await ImpersonateRequestBodySerializer.Form.Serialize(dict, null, dummyCtx, CancellationToken.None);
		Assert.Equal("application/x-www-form-urlencoded", impForm.ContentType);
		Assert.Equal("k1=v%201", Encoding.UTF8.GetString(impForm.AsSpan()));
	}

	[Fact]
	public async Task Issue31DynamicHeaderCollectionOverridesContentType() {
		string? observedContentType = null;
		int contentTypeCount = 0;
		using var handler = new AuditInterceptHandler((req, _) => {
			if (req.Content is not null && req.Content.Headers.TryGetValues("Content-Type", out var vals)) {
				var arr = vals.ToArray();
				contentTypeCount = arr.Length;
				observedContentType = arr.FirstOrDefault();
			}
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
				Content = new StringContent("ok")
			});
		});

		using var proxy = new HttpClientProxy(handler) { BaseAddress = "http://127.0.0.1" };
		using var api = AuditCoreApi.Create(proxy).Build();
		var dynHeaders = new[] { new KeyValuePair<string, string>("Content-Type", "application/custom+text") };
		_ = await api.PostWithDynamicHeaders(dynHeaders, "hello");

		Assert.Equal(1, contentTypeCount);
		Assert.Equal("application/custom+text", observedContentType);
	}

	[Fact]
	public async Task Issue32bObservableDisposeDoesNotDeadlockWhenCancellationCallbackWaitsForPump() {
		using var pumpStarted = new ManualResetEventSlim(false);
		using var pumpExited = new ManualResetEventSlim(false);

		var observable = new AsyncEnumerableObservable<int>(ct => Iterate(ct, pumpStarted, pumpExited));
		var sub = observable.Subscribe(new AuditNoOpObserver<int>());
		Assert.True(pumpStarted.Wait(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));

		var disposeTask = Task.Run(sub.Dispose, TestContext.Current.CancellationToken);
		await disposeTask.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

		static async IAsyncEnumerable<int> Iterate(
			[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
			ManualResetEventSlim started,
			ManualResetEventSlim exited) {
			await Task.Yield();
			using var reg = ct.Register(() => {
				// 取消回调主动等待 Pump 退出完成 CompleteAndDisposeCts; 若 Dispose 持锁调用 _cts.Cancel() 则必然死锁
				exited.Wait(TimeSpan.FromSeconds(3));
			});
			started.Set();
			try {
				await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
			} finally {
				exited.Set();
			}
			yield break;
		}
	}

	[Fact]
	public void Issue32cNegativeRetryAttributeReportsRF0031() {
		const string code = """
			using System.Threading.Tasks;
			using RestFetch;

			namespace GenAudit;

			[BaseAddress("http://example.test")]
			public sealed partial class BadRetryApi: IRestFetchApi<BadRetryApi> {
				[Get("/a")]
				[Retry(-1)]
				public partial Task<string> NegAttempts();

				[Get("/b")]
				[Retry(2, Delay = -0.5)]
				public partial Task<string> NegDelay();

				[Get("/c")]
				[Retry(2, Delay = 5, MaxDelay = 1)]
				public partial Task<string> MaxLessThanDelay();
			}
			""";

		var (genDiags, _) = RunGenerator(code);
		Assert.Equal(3, genDiags.Count(d => d.Id == "RF0031" && d.Severity == DiagnosticSeverity.Error));
	}

	private sealed class AuditNoOpObserver<T>: IObserver<T> {
		public void OnCompleted() { }
		public void OnError(Exception error) { }
		public void OnNext(T value) { }
	}

	[Fact]
	public void StructApiGroupReportsRF0001AndNonPartialClassReportsRF0002() {
		const string StructSource = """
			using System.Threading.Tasks;
			using RestFetch;

			namespace AuditGenTest;

			public partial struct StructApi: IRestFetchApi<StructApi> {
				[Get("/ping")]
				public partial Task<string> Ping();
			}
			""";

		var (structGenDiags, _) = RunGenerator(StructSource);
		Assert.Contains(structGenDiags, static d => d.Id == "RF0001");

		const string NonPartialSource = """
			using System.Threading.Tasks;
			using RestFetch;

			namespace AuditGenTest;

			public sealed class NonPartialApi: IRestFetchApi<NonPartialApi> {
				[Get("/ping")]
				public Task<string> Ping() => Task.FromResult(string.Empty);
			}
			""";

		var (nonPartialGenDiags, _) = RunGenerator(NonPartialSource);
		Assert.Contains(nonPartialGenDiags, static d => d.Id == "RF0002");
	}

	private static (IReadOnlyList<Diagnostic> GeneratorDiagnostics, IReadOnlyList<Diagnostic> CompilationDiagnostics) RunGenerator(string source) {
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions);
		var refs = CollectMetadataReferences();

		var compilation = CSharpCompilation.Create(
			"AuditGenTestAssembly",
			[syntaxTree],
			refs,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

		var generator = new RestFetchSourceGenerator();
		GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);
		driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var genDiags);
		var compDiags = outputCompilation.GetDiagnostics();
		return (genDiags, compDiags);
	}

	private static List<MetadataReference> CollectMetadataReferences() {
		var refs = new List<MetadataReference>();
		var trusted = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
		if (!string.IsNullOrEmpty(trusted)) {
			foreach (var path in trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
				refs.Add(MetadataReference.CreateFromFile(path));
			}
		}

		return refs;
	}
}
