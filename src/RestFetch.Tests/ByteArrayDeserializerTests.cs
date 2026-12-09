using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Serialization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using RestFetch.SourceGenerator;

using Xunit;

namespace RestFetch.Tests;

public sealed class ByteArrayOnSuccessRecorder: IOnSuccess {
	public sealed class Box {
		public object? Body;
		public ReturnTypeInfo? ReturnTypeInfo;
	}

	public static readonly AsyncLocal<Box?> Last = new();

	public static Task OnSuccess<TResponseBody>(TResponseBody? body, ApiContext context, CancellationToken token) {
		if (Last.Value is { } box) {
			box.Body = body;
			box.ReturnTypeInfo = context.ReturnTypeInfo;
		}
		return Task.CompletedTask;
	}
}

public sealed class NullByteArrayDeserializer: IResponseBodyDeserializer<HttpResponseMessage, byte[]> {
	public static Task<byte[]?> Parse(
		HttpResponseMessage resp,
		ApiContext context,
		JsonSerializerContext? jsonContext,
		CancellationToken cancellationToken)
		=> Task.FromResult<byte[]?>(null);
}

[BaseAddress("http://bytes.local")]
public sealed partial class ByteArrayTestApi: IRestFetchApi<ByteArrayTestApi> {
	[Get("/bin")]
	[OnSuccess<ByteArrayOnSuccessRecorder>]
	public partial Task<byte[]> GetBytesTask(CancellationToken cancellationToken = default);

	[Get("/bin")]
	[OnSuccess<ByteArrayOnSuccessRecorder>]
	public partial ValueTask<byte[]> GetBytesValueTask(CancellationToken cancellationToken = default);

	[Get("/bin")]
	public partial Task<byte[]?> GetNullableBytesTask(CancellationToken cancellationToken = default);

	[Get("/bin")]
	public partial ValueTask<byte[]?> GetNullableBytesValueTask(CancellationToken cancellationToken = default);

	[Get("/bin")]
	public partial Task<ApiResponse<byte[]>> GetApiResponseBytesTask(CancellationToken cancellationToken = default);

	[Get("/bin")]
	public partial ValueTask<ApiResponse<byte[]>> GetApiResponseBytesValueTask(CancellationToken cancellationToken = default);

	[Get("/bin")]
	[Response<ResponseBodyDeserializer.ByteArray>]
	public partial Task<byte[]> GetBytesExplicitDeserializer(CancellationToken cancellationToken = default);

	[Get("/bin")]
	[AllowAnyStatusCode]
	public partial Task<byte[]> GetBytesAllowAnyStatus(CancellationToken cancellationToken = default);

	[Get("/null-bytes")]
	[Response<NullByteArrayDeserializer>]
	public partial Task<byte[]> GetNullBytesStrict(CancellationToken cancellationToken = default);

	[Get("/null-bytes")]
	[Response<NullByteArrayDeserializer>(SkipNullableCheck = true)]
	public partial Task<byte[]> GetNullBytesSkipped(CancellationToken cancellationToken = default);

	[Get("/null-bytes")]
	[Response<NullByteArrayDeserializer>]
	public partial Task<byte[]?> GetNullBytesNullable(CancellationToken cancellationToken = default);
}

public sealed class ByteArrayDeserializerTests {
	private static readonly byte[] s_binaryPayload = [0x00, 0x01, 0x7F, 0x80, 0xFE, 0xFF, 0x42, 0x10];

	private sealed class TrackableHttpResponseMessage(HttpStatusCode statusCode): HttpResponseMessage(statusCode) {
		public bool IsDisposed { get; private set; }

		protected override void Dispose(bool disposing) {
			IsDisposed = true;
			base.Dispose(disposing);
		}
	}

	private static ApiContext CreateContext(string url = "http://bytes.local/bin")
		=> new(
			id: 1L,
			client: new object(),
			methodName: "GetBytesTask",
			className: nameof(ByteArrayTestApi),
			returnsAsyncEnumerable: false,
			httpMethod: HttpMethod.Get,
			options: null,
			metadata: null,
			returnTypeInfo: new(typeof(byte[]), false, false, false, ReturnTypeKind.ByteArray, ReturnTypeWrapperKind.TaskT)) {
			Url = url
		};

	[Fact]
	public async Task DirectByteArrayDeserializerReadsArbitraryBinaryAndContentTypes() {
		var ct = TestContext.Current.CancellationToken;
		var ctx = CreateContext();

		using var octetResp = new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new ByteArrayContent(s_binaryPayload)
		};
		octetResp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
		var octetBytes = await ResponseBodyDeserializer.ByteArray.Parse(octetResp, ctx, null, ct);
		Assert.Equal(s_binaryPayload, octetBytes);

		using var pngResp = new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new ByteArrayContent(s_binaryPayload)
		};
		pngResp.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
		var pngBytes = await ResponseBodyDeserializer.ByteArray.Parse(pngResp, ctx, null, ct);
		Assert.Equal(s_binaryPayload, pngBytes);

		using var headerlessResp = new HttpResponseMessage(HttpStatusCode.OK) {
			Content = new ByteArrayContent(s_binaryPayload)
		};
		headerlessResp.Content.Headers.ContentType = null;
		var headerlessBytes = await ResponseBodyDeserializer.ByteArray.Parse(headerlessResp, ctx, null, ct);
		Assert.Equal(s_binaryPayload, headerlessBytes);
	}

	[Theory]
	[InlineData(HttpStatusCode.NoContent)]
	[InlineData(HttpStatusCode.NotModified)]
	[InlineData(HttpStatusCode.OK)]
	public async Task DirectByteArrayDeserializerReturnsEmptyArrayForEmptyResponses(HttpStatusCode statusCode) {
		var ct = TestContext.Current.CancellationToken;
		var ctx = CreateContext();
		using var resp = new HttpResponseMessage(statusCode) {
			Content = new ByteArrayContent([])
		};

		var result = await ResponseBodyDeserializer.ByteArray.Parse(resp, ctx, null, ct);
		Assert.NotNull(result);
		Assert.Empty(result);
	}

	[Fact]
	public async Task DirectApiResponseParseByteArrayCapturesHeadersAndContent() {
		var ct = TestContext.Current.CancellationToken;
		var ctx = CreateContext();
		using var resp = new HttpResponseMessage(HttpStatusCode.Accepted) {
			ReasonPhrase = "Accepted",
			Content = new ByteArrayContent(s_binaryPayload)
		};
		resp.Headers.Add("X-Custom", "bin-v1");
		resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

		var apiResp = await ResponseBodyDeserializer.ApiResponse.ParseByteArray(resp, ctx, null, ct);

		Assert.Equal(HttpStatusCode.Accepted, apiResp.StatusCode);
		Assert.Equal("Accepted", apiResp.ReasonPhrase);
		Assert.Equal("http://bytes.local/bin", apiResp.Url);
		Assert.Equal(s_binaryPayload, apiResp.Content);
		Assert.NotNull(apiResp.Headers);
		Assert.Contains(apiResp.Headers!, static h => h.Key.Equals("X-Custom", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(apiResp.Headers!, static h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task GeneratedTaskAndValueTaskByteArrayEndpointsDispatchAndDisposeResponse() {
		var ct = TestContext.Current.CancellationToken;
		TrackableHttpResponseMessage? lastResp = null;
		var proxy = new TrackingProxy((_, _, _) => {
			var r = new TrackableHttpResponseMessage(HttpStatusCode.OK) {
				Content = new ByteArrayContent(s_binaryPayload)
			};
			r.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
			lastResp = r;
			return Task.FromResult<HttpResponseMessage>(r);
		});

		using var api = ByteArrayTestApi.Create(proxy).Build();

		var recorder = new ByteArrayOnSuccessRecorder.Box();
		ByteArrayOnSuccessRecorder.Last.Value = recorder;
		var taskBytes = await api.GetBytesTask(ct);
		Assert.Equal(s_binaryPayload, taskBytes);
		Assert.NotNull(lastResp);
		Assert.True(lastResp!.IsDisposed);
		Assert.Same(taskBytes, recorder.Body);
		var taskRetInfo = recorder.ReturnTypeInfo!;
		Assert.Equal(typeof(byte[]), taskRetInfo.ReturnType);
		Assert.Equal(ReturnTypeKind.ByteArray, taskRetInfo.ReturnTypeKind);
		Assert.Equal(ReturnTypeWrapperKind.TaskT, taskRetInfo.WrapperKind);

		recorder.Body = null;
		recorder.ReturnTypeInfo = null;
		var valueTaskBytes = await api.GetBytesValueTask(ct);
		Assert.Equal(s_binaryPayload, valueTaskBytes);
		Assert.True(lastResp!.IsDisposed);
		Assert.Same(valueTaskBytes, recorder.Body);
		var vtRetInfo = recorder.ReturnTypeInfo!;
		Assert.Equal(typeof(byte[]), vtRetInfo.ReturnType);
		Assert.Equal(ReturnTypeKind.ByteArray, vtRetInfo.ReturnTypeKind);
		Assert.Equal(ReturnTypeWrapperKind.ValueTaskT, vtRetInfo.WrapperKind);

		Assert.Equal(s_binaryPayload, await api.GetNullableBytesTask(ct));
		Assert.True(lastResp!.IsDisposed);
		Assert.Equal(s_binaryPayload, await api.GetNullableBytesValueTask(ct));
		Assert.True(lastResp!.IsDisposed);
		Assert.Equal(s_binaryPayload, await api.GetBytesExplicitDeserializer(ct));
		Assert.True(lastResp!.IsDisposed);
	}

	[Fact]
	public async Task GeneratedApiResponseByteArrayEndpointsWorkAndDisposeResponse() {
		var ct = TestContext.Current.CancellationToken;
		TrackableHttpResponseMessage? lastResp = null;
		var proxy = new TrackingProxy((_, _, _) => {
			var r = new TrackableHttpResponseMessage(HttpStatusCode.OK) {
				ReasonPhrase = "OK",
				Content = new ByteArrayContent(s_binaryPayload)
			};
			r.Headers.Add("X-Binary-Tag", "etag-1");
			r.Content.Headers.ContentType = new MediaTypeHeaderValue("image/webp");
			lastResp = r;
			return Task.FromResult<HttpResponseMessage>(r);
		});

		using var api = ByteArrayTestApi.Create(proxy).Build();

		var r1 = await api.GetApiResponseBytesTask(ct);
		Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
		Assert.Equal(s_binaryPayload, r1.Content);
		Assert.True(lastResp!.IsDisposed);
		Assert.Contains(r1.Headers!, static h => h.Key.Equals("X-Binary-Tag", StringComparison.OrdinalIgnoreCase));

		var r2 = await api.GetApiResponseBytesValueTask(ct);
		Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
		Assert.Equal(s_binaryPayload, r2.Content);
		Assert.True(lastResp!.IsDisposed);
	}

	[Fact]
	public async Task GeneratedByteArrayEndpointsHandleEmptyBodyErrorsAndNullCheck() {
		var ct = TestContext.Current.CancellationToken;

		// 204 No Content returns empty byte[] (non-null) without throwing ReturnTypeException
		var emptyProxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
		using (var emptyApi = ByteArrayTestApi.Create(emptyProxy).Build()) {
			var emptyBytes = await emptyApi.GetBytesTask(ct);
			Assert.NotNull(emptyBytes);
			Assert.Empty(emptyBytes);
		}

		// Non-2xx triggers DefaultExceptionFactory unless [AllowAnyStatusCode] is applied
		var errorBytes = Encoding.UTF8.GetBytes("error-body-bytes");
		var errorProxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway) {
			Content = new ByteArrayContent(errorBytes)
		}));
		using (var errorApi = ByteArrayTestApi.Create(errorProxy).Build()) {
			await Assert.ThrowsAsync<RestFetchApiException>(() => errorApi.GetBytesTask(ct));
			var allowed = await errorApi.GetBytesAllowAnyStatus(ct);
			Assert.Equal(errorBytes, allowed);
		}

		// Null return from custom deserializer respects non-null enforcement and SkipNullableCheck
		var okProxy = new TrackingProxy((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
		using (var nullApi = ByteArrayTestApi.Create(okProxy).Build()) {
			await Assert.ThrowsAsync<ReturnTypeException>(() => nullApi.GetNullBytesStrict(ct));
			Assert.Null(await nullApi.GetNullBytesSkipped(ct));
			Assert.Null(await nullApi.GetNullBytesNullable(ct));
		}
	}

	[Fact]
	public void SourceGeneratorEmitsByteArrayDispatchWithoutJsonContextDiagnostic() {
		const string Source = """
			using System.Threading;
			using System.Threading.Tasks;
			using RestFetch;

			namespace ByteArrayGenTest;

			[BaseAddress("http://bytes.local")]
			public sealed partial class GeneratedByteApi: IRestFetchApi<GeneratedByteApi> {
				[Get("/a")]
				public partial Task<byte[]> GetTaskBytes(CancellationToken ct = default);

				[Get("/b")]
				public partial ValueTask<byte[]> GetValueTaskBytes(CancellationToken ct = default);

				[Get("/c")]
				public partial Task<ApiResponse<byte[]>> GetApiRespBytes(CancellationToken ct = default);

				[Get("/d")]
				public partial ValueTask<ApiResponse<byte[]?>> GetApiRespNullableBytes(CancellationToken ct = default);
			}
			""";

		var ct = TestContext.Current.CancellationToken;
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var syntaxTree = CSharpSyntaxTree.ParseText(Source, parseOptions, cancellationToken: ct);
		var refs = new List<MetadataReference>();
		var trusted = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
		if (!string.IsNullOrEmpty(trusted)) {
			foreach (var path in trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
				refs.Add(MetadataReference.CreateFromFile(path));
			}
		}

		var compilation = CSharpCompilation.Create(
			"ByteArrayGenTestAssembly",
			[syntaxTree],
			refs,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

		var generator = new RestFetchSourceGenerator();
		GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);
		driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var genDiags, ct);

		Assert.DoesNotContain(genDiags, static d => d.Id == "RestFetch0100");
		Assert.DoesNotContain(genDiags, static d => d.Severity == DiagnosticSeverity.Error);
		Assert.DoesNotContain(outputCompilation.GetDiagnostics(ct), static d => d.Severity == DiagnosticSeverity.Error);

		var generatedText = string.Join("\n", driver.GetRunResult().GeneratedTrees.Select(static t => t.GetText().ToString()));
		Assert.Contains("global::RestFetch.ResponseBodyDeserializer.ByteArray.Parse(__resp, __context, null,", generatedText, StringComparison.Ordinal);
		Assert.Contains("global::RestFetch.ResponseBodyDeserializer.ApiResponse.ParseByteArray(__resp, __context, null,", generatedText, StringComparison.Ordinal);
		Assert.Contains("global::RestFetch.ReturnTypeKind.ByteArray", generatedText, StringComparison.Ordinal);
	}
}
