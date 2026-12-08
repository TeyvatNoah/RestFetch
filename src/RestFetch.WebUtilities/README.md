# RestFetch.WebUtilities

English | [简体中文](./README-zh.md)

Standalone, AOT-friendly, low/zero-allocation HTTP utilities extracted from [RestFetch](https://github.com/TeyvatNoah/RestFetch). Can be used independently without installing `RestFetch.Core`.

## Installation

```shell
dotnet add package RestFetch.WebUtilities
```

## Components

- **High-Throughput URL Encoding (`UrlHelper` & `FormEncoder`)**:
  - SIMD-friendly UTF-8 / UTF-16 percent-encoding (`UrlHelper.EncodeURIComponent` / `UrlHelper.DecodeURIComponent`) and `application/x-www-form-urlencoded` encoding (`FormEncoder`).
  - Span-based and `IBufferWriter<char>` / `ZString` fast paths with full CJK and surrogate-pair safety.
- **Zero-Allocation Query String Serialization (`QueryString`, `FastQueryString`, `IQueryStringAppender<T>`)**:
  - `QueryString` / `QueryString.Parse` / `QueryString.TryParse` for strongly typed query string manipulation and serialization.
  - `IQueryStringAppender<T>` + `IQueryStringWriter` for compile-time static-dispatch, per-parameter zero-allocation query construction.
- **SIMD-Accelerated SSE Parser (`SseEventParser`, `SseEvent<T>`, `ISseDataMapper<T>`)**:
  - Full WHATWG Server-Sent Events streaming parser over `Stream` / `ReadOnlySequence<byte>` with `SearchValues<byte>` / SIMD newline scanning.
  - Supports custom `event`, `id`, `retry`, multi-line `data`, UTF-8 BOM stripping, and per-event error isolation via `SseEventResult<T>`.

## Quick Start

```csharp
using RestFetch.WebUtilities;

// URL encoding & query string serialization
var encoded = UrlHelper.EncodeURIComponent("hello world & CJK");
var query = new QueryString()
	.Set("page", "1")
	.Set("q", "restfetch")
	.Set("tag", "aot")
	.ToString();

// Streaming Server-Sent Events (SSE)
await foreach (var result in SseEventParser.ParseEventsAsync(responseStream, ct)) {
	if (result.IsSuccess) {
		var evt = result.Value;
		Console.WriteLine($"[{evt.Event}] id={evt.Id}: {evt.Data}");
	}
}
```

## Documentation

- [API Reference (WebUtilities section)](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/en-us/API.md)
- [URL Codec Benchmark Report](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/en-us/UrlCodec-Benchmark-Report.md)
