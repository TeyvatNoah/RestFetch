using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;

using BenchmarkDotNet.Attributes;

using Benchmarks.RefitComparison;

using Refit;

using RestFetch.WebUtilities;

namespace RestFetch.Benchmarks;

[MemoryDiagnoser]
[BenchmarkCategory("HttpPipeline", "GetJson")]
public class GetJsonBenchmark: IDisposable {
	private HttpClient _rawClient = null!;
	private HttpClient _refitClient = null!;
	private IRefitBenchmarkApi _refitApi = null!;
	private RestFetchBenchmarkApi _restFetchHttpApi = null!;
	private RestFetchBenchmarkApi _restFetchDirectApi = null!;
	private readonly int _userId = 114514;

	[GlobalSetup]
	public void Setup() {
		var baseUri = new Uri("http://127.0.0.1:5099");
		_rawClient = new HttpClient(new StubHttpMessageHandler(StubResponseKind.JsonUser)) { BaseAddress = baseUri };
		_refitClient = new HttpClient(new StubHttpMessageHandler(StubResponseKind.JsonUser)) { BaseAddress = baseUri };

		var refitSettings = RefitSettings.ForJsonContext(BenchmarkJsonContext.Default);
		_refitApi = RestService.ForGenerated<IRefitBenchmarkApi>(_refitClient, refitSettings);

		_restFetchHttpApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new HttpClientProxy(new StubHttpMessageHandler(StubResponseKind.JsonUser)))
			.Build();
		_restFetchDirectApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new DirectStubProxy(StubResponseKind.JsonUser))
			.Build();
	}

	[GlobalCleanup]
	public void Cleanup() => Dispose();

	public void Dispose() {
		_restFetchHttpApi?.Dispose();
		_restFetchDirectApi?.Dispose();
		_refitClient?.Dispose();
		_rawClient?.Dispose();
		GC.SuppressFinalize(this);
	}

	[Benchmark(Baseline = true)]
	public Task<BenchmarkUser> RefitSourceGen()
		=> _refitApi.GetUserAsync(_userId);

	[Benchmark]
	public Task<BenchmarkUser> RestFetchHttpClientProxy()
		=> _restFetchHttpApi.GetUserAsync(_userId);

	[Benchmark]
	public Task<BenchmarkUser> RestFetchDirectProxy()
		=> _restFetchDirectApi.GetUserAsync(_userId);

	[Benchmark]
	public async Task<BenchmarkUser> RawHttpClientSourceGen() {
		using var req = new HttpRequestMessage(HttpMethod.Get, $"/users/{_userId}");
		req.Headers.TryAddWithoutValidation("X-Static", "static-val");
		using var resp = await _rawClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
		resp.EnsureSuccessStatusCode();
		var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
		try {
			return (await JsonSerializer.DeserializeAsync(stream, BenchmarkJsonContext.Default.BenchmarkUser).ConfigureAwait(false))!;
		} finally {
			await stream.DisposeAsync().ConfigureAwait(false);
		}
	}
}

[MemoryDiagnoser]
[BenchmarkCategory("HttpPipeline", "GetQueryHeaders")]
public class GetQueryHeadersBenchmark: IDisposable {
	private HttpClient _rawClient = null!;
	private HttpClient _refitClient = null!;
	private IRefitBenchmarkApi _refitApi = null!;
	private RestFetchBenchmarkApi _restFetchHttpApi = null!;
	private RestFetchBenchmarkApi _restFetchDirectApi = null!;
	private readonly int _userId = 114514;
	private readonly int _page = 3;
	private readonly string _tag = "hello world&x=1";
	private readonly bool _active = true;
	private readonly string _token = "Bearer bench-token-0123456789";

	[GlobalSetup]
	public void Setup() {
		var baseUri = new Uri("http://127.0.0.1:5099");
		_rawClient = new HttpClient(new StubHttpMessageHandler(StubResponseKind.JsonUser)) { BaseAddress = baseUri };
		_refitClient = new HttpClient(new StubHttpMessageHandler(StubResponseKind.JsonUser)) { BaseAddress = baseUri };

		var refitSettings = RefitSettings.ForJsonContext(BenchmarkJsonContext.Default);
		_refitApi = RestService.ForGenerated<IRefitBenchmarkApi>(_refitClient, refitSettings);

		_restFetchHttpApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new HttpClientProxy(new StubHttpMessageHandler(StubResponseKind.JsonUser)))
			.Build();
		_restFetchDirectApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new DirectStubProxy(StubResponseKind.JsonUser))
			.Build();
	}

	[GlobalCleanup]
	public void Cleanup() => Dispose();

	public void Dispose() {
		_restFetchHttpApi?.Dispose();
		_restFetchDirectApi?.Dispose();
		_refitClient?.Dispose();
		_rawClient?.Dispose();
		GC.SuppressFinalize(this);
	}

	[Benchmark(Baseline = true)]
	public Task<BenchmarkUser> RefitSourceGen()
		=> _refitApi.GetUserWithQueryAndHeadersAsync(_userId, _page, _tag, _active, _token);

	[Benchmark]
	public Task<BenchmarkUser> RestFetchHttpClientProxy()
		=> _restFetchHttpApi.GetUserWithQueryAndHeadersAsync(_userId, _page, _tag, _active, _token);

	[Benchmark]
	public Task<BenchmarkUser> RestFetchDirectProxy()
		=> _restFetchDirectApi.GetUserWithQueryAndHeadersAsync(_userId, _page, _tag, _active, _token);

	[Benchmark]
	public async Task<BenchmarkUser> RawHttpClientSourceGen() {
		var url = $"/users/{_userId}?page={_page}&tag={Uri.EscapeDataString(_tag)}&active={(_active ? "1" : "0")}";
		using var req = new HttpRequestMessage(HttpMethod.Get, url);
		req.Headers.TryAddWithoutValidation("X-Static", "static-val");
		req.Headers.TryAddWithoutValidation("X-Token", _token);
		using var resp = await _rawClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
		resp.EnsureSuccessStatusCode();
		var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
		try {
			return (await JsonSerializer.DeserializeAsync(stream, BenchmarkJsonContext.Default.BenchmarkUser).ConfigureAwait(false))!;
		} finally {
			await stream.DisposeAsync().ConfigureAwait(false);
		}
	}
}

[MemoryDiagnoser]
[BenchmarkCategory("HttpPipeline", "PostJson")]
public class PostJsonBenchmark: IDisposable {
	private HttpClient _rawClient = null!;
	private HttpClient _refitClient = null!;
	private IRefitBenchmarkApi _refitApi = null!;
	private RestFetchBenchmarkApi _restFetchHttpApi = null!;
	private RestFetchBenchmarkApi _restFetchDirectApi = null!;
	private readonly BenchmarkUser _payload = new(114514, 25, "restfetch-benchmark-user");

	[GlobalSetup]
	public void Setup() {
		var baseUri = new Uri("http://127.0.0.1:5099");
		_rawClient = new HttpClient(new StubHttpMessageHandler(StubResponseKind.JsonUser)) { BaseAddress = baseUri };
		_refitClient = new HttpClient(new StubHttpMessageHandler(StubResponseKind.JsonUser)) { BaseAddress = baseUri };

		var refitSettings = RefitSettings.ForJsonContext(BenchmarkJsonContext.Default);
		_refitApi = RestService.ForGenerated<IRefitBenchmarkApi>(_refitClient, refitSettings);

		_restFetchHttpApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new HttpClientProxy(new StubHttpMessageHandler(StubResponseKind.JsonUser)))
			.Build();
		_restFetchDirectApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new DirectStubProxy(StubResponseKind.JsonUser))
			.Build();
	}

	[GlobalCleanup]
	public void Cleanup() => Dispose();

	public void Dispose() {
		_restFetchHttpApi?.Dispose();
		_restFetchDirectApi?.Dispose();
		_refitClient?.Dispose();
		_rawClient?.Dispose();
		GC.SuppressFinalize(this);
	}

	[Benchmark(Baseline = true)]
	public Task<BenchmarkUser> RefitSourceGen()
		=> _refitApi.CreateUserAsync(_payload);

	[Benchmark]
	public Task<BenchmarkUser> RestFetchHttpClientProxy()
		=> _restFetchHttpApi.CreateUserAsync(_payload);

	[Benchmark]
	public Task<BenchmarkUser> RestFetchJsonBodyHttpClientProxy()
		=> _restFetchHttpApi.CreateUserWithJsonBodyAsync(_payload);

	[Benchmark]
	public Task<BenchmarkUser> RestFetchDirectProxy()
		=> _restFetchDirectApi.CreateUserAsync(_payload);

	[Benchmark]
	public async Task<BenchmarkUser> RawHttpClientSourceGen() {
		using var req = new HttpRequestMessage(HttpMethod.Post, "/users") {
			Content = JsonContent.Create(_payload, BenchmarkJsonContext.Default.BenchmarkUser)
		};
		req.Headers.TryAddWithoutValidation("X-Static", "static-val");
		using var resp = await _rawClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
		resp.EnsureSuccessStatusCode();
		var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
		try {
			return (await JsonSerializer.DeserializeAsync(stream, BenchmarkJsonContext.Default.BenchmarkUser).ConfigureAwait(false))!;
		} finally {
			await stream.DisposeAsync().ConfigureAwait(false);
		}
	}
}

[MemoryDiagnoser]
[BenchmarkCategory("HttpPipeline", "TextAndVoid")]
public class GetTextAndVoidBenchmark: IDisposable {
	private HttpClient _rawTextClient = null!;
	private HttpClient _refitTextClient = null!;
	private IRefitBenchmarkApi _refitTextApi = null!;
	private RestFetchBenchmarkApi _restFetchTextHttpApi = null!;
	private RestFetchBenchmarkApi _restFetchTextDirectApi = null!;

	private HttpClient _rawVoidClient = null!;
	private HttpClient _refitVoidClient = null!;
	private IRefitBenchmarkApi _refitVoidApi = null!;
	private RestFetchBenchmarkApi _restFetchVoidHttpApi = null!;
	private RestFetchBenchmarkApi _restFetchVoidDirectApi = null!;

	private readonly int _userId = 114514;

	[GlobalSetup]
	public void Setup() {
		var baseUri = new Uri("http://127.0.0.1:5099");
		var refitSettings = RefitSettings.ForJsonContext(BenchmarkJsonContext.Default);

		_rawTextClient = new HttpClient(new StubHttpMessageHandler(StubResponseKind.PlainText)) { BaseAddress = baseUri };
		_refitTextClient = new HttpClient(new StubHttpMessageHandler(StubResponseKind.PlainText)) { BaseAddress = baseUri };
		_refitTextApi = RestService.ForGenerated<IRefitBenchmarkApi>(_refitTextClient, refitSettings);
		_restFetchTextHttpApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new HttpClientProxy(new StubHttpMessageHandler(StubResponseKind.PlainText)))
			.Build();
		_restFetchTextDirectApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new DirectStubProxy(StubResponseKind.PlainText))
			.Build();

		_rawVoidClient = new HttpClient(new StubHttpMessageHandler(StubResponseKind.NoContent)) { BaseAddress = baseUri };
		_refitVoidClient = new HttpClient(new StubHttpMessageHandler(StubResponseKind.NoContent)) { BaseAddress = baseUri };
		_refitVoidApi = RestService.ForGenerated<IRefitBenchmarkApi>(_refitVoidClient, refitSettings);
		_restFetchVoidHttpApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new HttpClientProxy(new StubHttpMessageHandler(StubResponseKind.NoContent)))
			.Build();
		_restFetchVoidDirectApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new DirectStubProxy(StubResponseKind.NoContent))
			.Build();
	}

	[GlobalCleanup]
	public void Cleanup() => Dispose();

	public void Dispose() {
		_restFetchTextHttpApi?.Dispose();
		_restFetchTextDirectApi?.Dispose();
		_refitTextClient?.Dispose();
		_rawTextClient?.Dispose();
		_restFetchVoidHttpApi?.Dispose();
		_restFetchVoidDirectApi?.Dispose();
		_refitVoidClient?.Dispose();
		_rawVoidClient?.Dispose();
		GC.SuppressFinalize(this);
	}

	[Benchmark(Baseline = true)]
	public Task<string> TextRefit()
		=> _refitTextApi.GetTextAsync(_userId);

	[Benchmark]
	public Task<string> TextRestFetchHttpClientProxy()
		=> _restFetchTextHttpApi.GetTextAsync(_userId);

	[Benchmark]
	public Task<string> TextRestFetchDirectProxy()
		=> _restFetchTextDirectApi.GetTextAsync(_userId);

	[Benchmark]
	public async Task<string> TextRawHttpClient() {
		using var req = new HttpRequestMessage(HttpMethod.Get, $"/text/{_userId}");
		req.Headers.TryAddWithoutValidation("X-Static", "static-val");
		using var resp = await _rawTextClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
		resp.EnsureSuccessStatusCode();
		return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
	}

	[Benchmark]
	public Task VoidRefit()
		=> _refitVoidApi.DeleteUserAsync(_userId);

	[Benchmark]
	public Task VoidRestFetchHttpClientProxy()
		=> _restFetchVoidHttpApi.DeleteUserAsync(_userId);

	[Benchmark]
	public Task VoidRestFetchDirectProxy()
		=> _restFetchVoidDirectApi.DeleteUserAsync(_userId);

	[Benchmark]
	public async Task VoidRawHttpClient() {
		using var req = new HttpRequestMessage(HttpMethod.Delete, $"/users/{_userId}");
		req.Headers.TryAddWithoutValidation("X-Static", "static-val");
		using var resp = await _rawVoidClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
		resp.EnsureSuccessStatusCode();
	}
}

[MemoryDiagnoser]
[BenchmarkCategory("HttpPipeline", "RetryHotPath")]
public class RetryHotPathBenchmark: IDisposable {
	private RestFetchBenchmarkApi _restFetchHttpApi = null!;
	private RestFetchBenchmarkApi _restFetchDirectApi = null!;
	private readonly int _userId = 114514;

	[GlobalSetup]
	public void Setup() {
		_restFetchHttpApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new HttpClientProxy(new StubHttpMessageHandler(StubResponseKind.JsonUser)))
			.Build();
		_restFetchDirectApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new DirectStubProxy(StubResponseKind.JsonUser))
			.Build();
	}

	[GlobalCleanup]
	public void Cleanup() => Dispose();

	public void Dispose() {
		_restFetchHttpApi?.Dispose();
		_restFetchDirectApi?.Dispose();
		GC.SuppressFinalize(this);
	}

	[Benchmark(Baseline = true)]
	public Task<BenchmarkUser> NoRetryHttpClientProxy()
		=> _restFetchHttpApi.GetUserAsync(_userId);

	[Benchmark]
	public Task<BenchmarkUser> WithRetryHttpClientProxy()
		=> _restFetchHttpApi.GetUserWithRetryAsync(_userId);

	[Benchmark]
	public Task<BenchmarkUser> NoRetryDirectProxy()
		=> _restFetchDirectApi.GetUserAsync(_userId);

	[Benchmark]
	public Task<BenchmarkUser> WithRetryDirectProxy()
		=> _restFetchDirectApi.GetUserWithRetryAsync(_userId);
}

[MemoryDiagnoser]
[BenchmarkCategory("HttpPipeline", "SseStreaming")]
public class SseStreamingBenchmark: IDisposable {
	private RestFetchBenchmarkApi _restFetchSseHttpApi = null!;
	private RestFetchBenchmarkApi _restFetchSseDirectApi = null!;
	private byte[] _sseBytes = null!;

	[GlobalSetup]
	public void Setup() {
		_sseBytes = BenchmarkPayloads.SseStreamBytes.ToArray();
		_restFetchSseHttpApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new HttpClientProxy(new StubHttpMessageHandler(StubResponseKind.SseStream)))
			.Build();
		_restFetchSseDirectApi = RestFetchService
			.For<RestFetchBenchmarkApi>(new DirectStubProxy(StubResponseKind.SseStream))
			.Build();
	}

	[GlobalCleanup]
	public void Cleanup() => Dispose();

	public void Dispose() {
		_restFetchSseHttpApi?.Dispose();
		_restFetchSseDirectApi?.Dispose();
		GC.SuppressFinalize(this);
	}

	[Benchmark(Baseline = true)]
	public async Task<int> BclSseParser20Events() {
		using var ms = new MemoryStream(_sseBytes, writable: false);
		var parser = SseParser.Create(ms, (_, data) => JsonSerializer.Deserialize(data, BenchmarkJsonContext.Default.BenchmarkUser));
		var sum = 0;
		await foreach (var item in parser.EnumerateAsync().ConfigureAwait(false)) {
			sum += item.Data!.Id;
		}
		return sum;
	}

	[Benchmark]
	public async Task<int> RestFetchSseEventParserDirect20Events() {
		using var ms = new MemoryStream(_sseBytes, writable: false);
		var sum = 0;
		await foreach (var evt in SseEventParser.ParseEventsAsync<BenchmarkUser?, JsonTypeInfoSseDataMapper<BenchmarkUser>>(
			ms, new(BenchmarkJsonContext.Default.BenchmarkUser)).ConfigureAwait(false)) {
			sum += evt.Value.Data!.Id;
		}
		return sum;
	}

	[Benchmark]
	public async Task<int> RestFetchEndpointDirectProxy20Events() {
		var sum = 0;
		await foreach (var evt in _restFetchSseDirectApi.StreamUsersAsync().ConfigureAwait(false)) {
			sum += evt.Data!.Id;
		}
		return sum;
	}

	[Benchmark]
	public async Task<int> RestFetchEndpointHttpClientProxy20Events() {
		var sum = 0;
		await foreach (var evt in _restFetchSseHttpApi.StreamUsersAsync().ConfigureAwait(false)) {
			sum += evt.Data!.Id;
		}
		return sum;
	}
}
