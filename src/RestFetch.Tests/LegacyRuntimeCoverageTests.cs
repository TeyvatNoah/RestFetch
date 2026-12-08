using System.Net;
using System.Text;

using RestFetch.WebUtilities;

using Xunit;

namespace RestFetch.Tests;

public sealed class LegacyRuntimeCoverageTests {
	private static ApiContext CreateContext(string methodName = "TestMethod", object? options = null)
		=> new(
			new RequestId(42L),
			new object(),
			methodName,
			nameof(LegacyRuntimeCoverageTests),
			returnsAsyncEnumerable: false,
			HttpMethod.Post,
			options,
			metadata: null,
			new ReturnTypeInfo(typeof(string), isNullable: false, skipNullableCheck: false, isGenericParameter: false, ReturnTypeKind.Text, ReturnTypeWrapperKind.TaskT));

	private sealed class CountingDisposable(Action? onDispose = null, bool throwOnDispose = false): IDisposable {
		public int DisposeCount { get; private set; }

		public void Dispose() {
			++DisposeCount;
			onDispose?.Invoke();
			if (throwOnDispose) {
				throw new InvalidOperationException("boom");
			}
		}
	}

	private sealed class ThrowingDisposeStream(byte[] data): MemoryStream(data, writable: false) {
		protected override void Dispose(bool disposing) {
			base.Dispose(disposing);
			if (disposing) {
				throw new IOException("inner dispose failed");
			}
		}
	}

	private sealed class RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send): HttpMessageHandler {
		public bool Disposed { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			=> send(request, cancellationToken);

		protected override void Dispose(bool disposing) {
			Disposed = true;
			base.Dispose(disposing);
		}
	}

	private sealed class TrickleStream(byte[] data, int maxChunkSize): Stream {
		private int _offset;

		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => data.Length;
		public override long Position { get => _offset; set => throw new NotSupportedException(); }
		public override void Flush() { }
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override int Read(byte[] buffer, int offset, int count)
			=> Read(buffer.AsSpan(offset, count));

		public override int Read(Span<byte> buffer) {
			var remaining = data.Length - _offset;
			if (remaining <= 0) {
				return 0;
			}

			var take = Math.Min(Math.Min(remaining, buffer.Length), maxChunkSize);
			data.AsSpan(_offset, take).CopyTo(buffer);
			_offset += take;
			return take;
		}

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
			=> ValueTask.FromResult(Read(buffer.Span));
	}

	[Fact]
	public async Task RequestBodySerializersProduceExpectedContentAndHeaders() {
		var ctx = CreateContext();

		using var strContent = await RequestBodySerializer.SystemString.Serialize("hello 中文", null, ctx, CancellationToken.None);
		Assert.Equal("hello 中文", await strContent.ReadAsStringAsync(TestContext.Current.CancellationToken));

		using var arrContent = await RequestBodySerializer.ByteArray.Serialize([1, 2, 3, 4], null, ctx, CancellationToken.None);
		Assert.Equal([1, 2, 3, 4], await arrContent.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

		using var memContent = await RequestBodySerializer.ByteMemory.Serialize(new ReadOnlyMemory<byte>([9, 8, 7]), null, ctx, CancellationToken.None);
		Assert.Equal([9, 8, 7], await memContent.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

		var formPairs = new KeyValuePair<string, string?>[] {
			new("a b", "1+2&3"),
			new("empty", null)
		};
		using var formContent = await RequestBodySerializer.Form.Serialize(formPairs, null, ctx, CancellationToken.None);
		Assert.Equal("application/x-www-form-urlencoded", formContent.Headers.ContentType?.MediaType);
		Assert.Equal("a%20b=1%2B2%263&empty=", await formContent.ReadAsStringAsync(TestContext.Current.CancellationToken));

		using var bufferedAot = await RequestBodySerializer.JsonBuffered.Serialize(new TestUser(7, 18, "alice"), TestJsonContext.Default, ctx, CancellationToken.None);
		Assert.IsType<ByteArrayContent>(bufferedAot);
		Assert.Equal("application/json", bufferedAot.Headers.ContentType?.MediaType);
		Assert.Contains("\"name\":\"alice\"", await bufferedAot.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

		using var bufferedReflect = await RequestBodySerializer.JsonBuffered.Serialize(new TestUser(8, 20, "bob"), null, ctx, CancellationToken.None);
		Assert.IsType<ByteArrayContent>(bufferedReflect);
		Assert.Contains("\"name\":\"bob\"", await bufferedReflect.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

		using var rawStream = new MemoryStream([0xCA, 0xFE]);
		using var octet = await RequestBodySerializer.OctetStream.Serialize(rawStream, null, ctx, CancellationToken.None);
		Assert.Equal("application/octet-stream", octet.Headers.ContentType?.MediaType);
		Assert.Equal([0xCA, 0xFE], await octet.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task MultipartFormDataSupportsMultipleFilesContentTypeAndPerAttemptReopen() {
		var ctx = CreateContext();
		var f1 = Path.Combine(Path.GetTempPath(), $"rf-multi-1-{Guid.NewGuid():N}.txt");
		var f2 = Path.Combine(Path.GetTempPath(), $"rf-multi-2-{Guid.NewGuid():N}.json");
		try {
			await File.WriteAllTextAsync(f1, "alpha", TestContext.Current.CancellationToken);
			await File.WriteAllTextAsync(f2, "{\"k\":1}", TestContext.Current.CancellationToken);

			var infos = new[] {
				new RestFetchFileInfo("doc", "a.txt", new FileInfo(f1), "text/plain"),
				new RestFetchFileInfo("meta", "b.json", new FileInfo(f2), "application/json")
			};

			// 连续两次序列化(模拟重试)均应重新打开文件流并完整写出 Content-Type
			for (var attempt = 0; attempt < 2; ++attempt) {
				using var content = await RequestBodySerializer.MultipartFormData.Serialize(infos, null, ctx, CancellationToken.None);
				var body = await content.ReadAsStringAsync(TestContext.Current.CancellationToken);
				Assert.Contains("name=doc", body, StringComparison.Ordinal);
				Assert.Contains("filename=a.txt", body, StringComparison.Ordinal);
				Assert.Contains("Content-Type: text/plain", body, StringComparison.Ordinal);
				Assert.Contains("alpha", body, StringComparison.Ordinal);
				Assert.Contains("Content-Type: application/json", body, StringComparison.Ordinal);
				Assert.Contains("{\"k\":1}", body, StringComparison.Ordinal);
			}
		} finally {
			File.Delete(f1);
			File.Delete(f2);
		}
	}

	[Fact]
	public async Task ResponseStreamEnforcesDisposedStateIdempotenceAndOwnerCleanup() {
		var owner1 = new CountingDisposable();
		var rs1 = new ResponseStream(new MemoryStream([1, 2, 3]), owner1);
		Assert.True(rs1.CanRead);
		Assert.Equal(3, rs1.Length);
		rs1.Dispose();
		rs1.Dispose();
		Assert.Equal(1, owner1.DisposeCount);
		Assert.False(rs1.CanRead);
		Assert.False(rs1.CanSeek);
		Assert.False(rs1.CanWrite);
		Assert.Throws<ObjectDisposedException>(() => _ = rs1.Length);
		Assert.Throws<ObjectDisposedException>(() => _ = rs1.Position);
		Assert.Throws<ObjectDisposedException>(() => rs1.Position = 0);

		var owner2 = new CountingDisposable();
		var rs2 = new ResponseStream(new MemoryStream([4, 5]), owner2);
		await rs2.DisposeAsync();
		await rs2.DisposeAsync();
		Assert.Equal(1, owner2.DisposeCount);
		Assert.False(rs2.CanRead);

		var owner3 = new CountingDisposable();
		var rs3 = new ResponseStream(new ThrowingDisposeStream([6]), owner3);
		Assert.Throws<IOException>(rs3.Dispose);
		Assert.Equal(1, owner3.DisposeCount);
	}

	[Fact]
	public void ApiResponseSupportsValueEqualityAndWithExpression() {
		var headers = new KeyValuePair<string, IEnumerable<string>>[] { new("X-A", ["1"]) };
		var a = new ApiResponse<int>(HttpStatusCode.OK, "OK", "https://a.test", 10, headers);
		var b = new ApiResponse<int>(HttpStatusCode.OK, "OK", "https://a.test", 10, headers);
		var c = a with { Content = 20 };

		Assert.Equal(a, b);
		Assert.NotEqual(a, c);
		Assert.Equal(20, c.Content);
	}

	[Fact]
	public void ResourceManagerAbsolveMiddleOverflowPreservesLifoAndHandlesReentrantReset() {
		var order = new List<int>();
		var items = Enumerable.Range(0, 6).Select(i => new CountingDisposable(() => order.Add(i))).ToArray();
		using (var rm = new ResourceManager()) {
			foreach (var item in items) {
				rm.TakeOwnership(item);
			}

			Assert.True(rm.Absolve(items[2]));
			Assert.True(rm.Absolve(items[4]));
		}

		Assert.Equal([5, 3, 1, 0], order);
		Assert.Equal(0, items[2].DisposeCount);
		Assert.Equal(0, items[4].DisposeCount);

		// 重入 Reset: 第一个资源在 Dispose 时重入 Reset 并注册新资源，不应死循环或重复释放
		var reentrant = new ResourceManager();
		var addedDuringReset = new CountingDisposable();
		CountingDisposable? first = null;
		first = new CountingDisposable(() => {
			reentrant.Reset();
			reentrant.TakeOwnership(addedDuringReset);
		});
		var second = new CountingDisposable();
		reentrant.TakeOwnership(second);
		reentrant.TakeOwnership(first);

		reentrant.Reset();
		Assert.Equal(1, first.DisposeCount);
		Assert.Equal(1, second.DisposeCount);
		Assert.Equal(0, addedDuringReset.DisposeCount);

		reentrant.Dispose();
		Assert.Equal(1, addedDuringReset.DisposeCount);
	}

	[Fact]
	public async Task DefaultExceptionFactoryHandlesSuccessAndErrorResponses() {
		var ctx = CreateContext("FetchItem");
		using var ok = new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("created") };
		var okEx = await DefaultExceptionFactory.CreateException(ok, ctx, CancellationToken.None);
		Assert.Null(okEx);

		using var bad = new HttpResponseMessage(HttpStatusCode.BadGateway) {
			Version = HttpVersion.Version20,
			ReasonPhrase = "Bad Gateway",
			Content = new StringContent("{\"err\":\"upstream\"}")
		};
		var ex = await DefaultExceptionFactory.CreateException(bad, ctx, CancellationToken.None);
		var apiEx = Assert.IsType<RestFetchApiException>(ex);
		Assert.Equal(HttpStatusCode.BadGateway, apiEx.StatusCode);
		Assert.Equal("Bad Gateway", apiEx.ReasonPhrase);
		Assert.Equal(HttpVersion.Version20, apiEx.HttpVersion);
		Assert.Equal("FetchItem", apiEx.MethodName);
		Assert.Equal(new RequestId(42L), apiEx.RequestId);
		Assert.Equal("{\"err\":\"upstream\"}", apiEx.ResponseBody);
		Assert.Contains("502", apiEx.Message, StringComparison.Ordinal);
		Assert.Contains("FetchItem", apiEx.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task HttpClientProxyCoversCreateBaseAddressOptionsRequestOwnershipAndSharedHandler() {
		using var created = HttpClientProxy.Create("https://api.example.com/v1");
		Assert.Equal("https://api.example.com/v1", created.BaseAddress);
		created.BaseAddress = "https://api2.example.com/v2";
		Assert.Equal("https://api2.example.com/v2", created.BaseAddress);

		HttpRequestMessage? capturedReq = null;
		using var sharedHandler = new RecordingHandler((req, _) => {
			capturedReq = req;
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
		});
		var opts = new HttpClientProxyOptions.HttpClientProxyMessageHandlerOptions(sharedHandler) { SharedHandler = true };
		var proxy = new HttpClientProxy(opts);
		var boxedOpts = Assert.IsType<HttpClientProxyOptions>(proxy.Options);
		Assert.Same(opts, boxedOpts.Value);

		using (var rm = new ResourceManager()) {
			var ctx = CreateContext("SendTest", proxy.Options);
			ctx.Url = "https://api.example.com/ping";
			using var resp = await proxy.SendAsync<HttpContent>(null, ctx, rm, CancellationToken.None);
			Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
			Assert.NotNull(capturedReq);
			Assert.Same(proxy.Options, ctx.Options);
		}

		// ResourceManager 释放时应已释放 HttpRequestMessage
		Assert.Throws<ObjectDisposedException>(() => capturedReq!.Content = new StringContent("x"));

		// SharedHandler = true: 释放 proxy 不释放底层 handler
		proxy.Dispose();
		Assert.False(sharedHandler.Disposed);

		// SharedHandler = false: 释放 proxy 同步释放底层 handler
		var ownedHandler = new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
		var ownedProxy = new HttpClientProxy(new HttpClientProxyOptions.HttpClientProxyMessageHandlerOptions(ownedHandler) { SharedHandler = false });
		ownedProxy.Dispose();
		Assert.True(ownedHandler.Disposed);
	}

	[Fact]
	public async Task JsonBodyPreEncodedCtorSse256KbTrickleAndSseEventConversionWork() {
		var rawJson = "{\"id\":99,\"age\":30,\"name\":\"pre-encoded\"}"u8;
		using var preEncoded = new JsonBody<TestUser>(rawJson);
		var first = preEncoded.Create(TestJsonContext.Default.TestUser);
		var second = preEncoded.Create(TestJsonContext.Default.TestUser);
		Assert.Equal(rawJson.ToArray(), first.ToArray());
		Assert.Equal(first.ToArray(), second.ToArray());
		preEncoded.Dispose();
		preEncoded.Dispose();

		// 256 KB SSE 事件分 4 KB 块到达，测试 SseEventParser 跨缓冲区重组与隐式转换
		var bigPayload = new string('A', 256 * 1024);
		var sseBytes = Encoding.UTF8.GetBytes($"id: big-1\nevent: bulk\ndata: {bigPayload}\n\n");
		using var trickle = new TrickleStream(sseBytes, maxChunkSize: 4096);
		var list = new List<SseEvent>();
		await foreach (var res in SseEventParser.ParseEventsAsync(trickle, TestContext.Current.CancellationToken)) {
			Assert.True(res.IsSuccess);
			list.Add(res.Value);
		}

		var ev = Assert.Single(list);
		Assert.Equal("big-1", ev.Id);
		Assert.Equal("bulk", ev.Event);
		Assert.Equal(bigPayload.Length, ev.Data.Length);
		Assert.Equal(bigPayload, ev.Data);

		SseEvent<string> genericEv = new("id-1", "ev-1", 500L, "hello");
		SseEvent converted = genericEv;
		Assert.Equal("id-1", converted.Id);
		Assert.Equal("ev-1", converted.Event);
		Assert.Equal(TimeSpan.FromMilliseconds(500), converted.Retry);
		Assert.Equal("hello", converted.Data);
	}
}
