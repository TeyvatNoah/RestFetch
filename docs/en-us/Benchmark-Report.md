# RestFetch Performance and Memory Allocation Benchmark Report

> **Test Date**: 2026-11-28  
> **Benchmark Code**: [HttpPipelineBenchmarks.cs](../../src/Benchmark/HttpPipelineBenchmarks.cs), [RefitBenchmarkApi.cs](../../src/Benchmark/RefitBenchmarkApi.cs), [RestFetchBenchmarkApi.cs](../../src/Benchmark/RestFetchBenchmarkApi.cs)

---

## 1. Test Environment and Methodology

### 1.1 Hardware and Software Environment

| Item | Configuration |
|---|---|
| CPU | AMD Ryzen 7 9700X @ 3.79 GHz (4 logical cores / 4 physical cores, Hyper-V VM) |
| Memory | 15.81 GB |
| Operating System | Windows 10 22H2 (10.0.19045.7846) |
| Runtime | .NET 11.0.0 (SDK 11.0.100, X64 RyuJIT x86-64-v4, Concurrent Workstation GC) |
| Benchmark Tool | BenchmarkDotNet v0.16.0-preview.2 (`ShortRun`: `WarmupCount=3`, `IterationCount=3`, `LaunchCount=1`, `[MemoryDiagnoser]` enabled) |
| Reference Framework | **Refit 17.0.0** pure source-generator mode (`RestService.ForGenerated<T>` + `-p:RefitRequireGeneratedRequests=true`, zero reflection fallback) |

### 1.2 Fairness and Control Group Design

To eliminate network I/O jitter and precisely isolate the CPU and managed heap allocation overhead of the framework pipeline and serialization/deserialization itself, all HTTP comparison groups share the same zero-network-I/O in-memory `StubHttpMessageHandler` (returning a `ReadOnlyMemoryContent` wrapping pre-encoded `ReadOnlyMemory<byte>`), and uniformly enable the `System.Text.Json` source-generation context `BenchmarkJsonContext`:

1. **`RefitSourceGen` (Baseline)**: Refit 17.0.0 pure source-generator client (`RestService.ForGenerated<IRefitBenchmarkApi>(client, RefitSettings.ForJsonContext(BenchmarkJsonContext.Default))`).
2. **`RestFetchHttpClientProxy`**: RestFetch source-generated client + default `HttpClientProxy` (going through standard BCL `HttpClient` / `HttpRequestMessage` transport).
3. **`RestFetchDirectProxy`**: RestFetch source-generated client + direct `IHttpClientProxy` (bypassing `HttpRequestMessage`/`HttpClient`, used to separate **framework overhead** from **BCL `HttpClient` transport overhead**).
4. **`RawHttpClientSourceGen`**: Minimal hand-written `HttpClient` + `HttpRequestMessage` + `JsonSerializer.DeserializeAsync(..., JsonTypeInfo<T>)`, representing the theoretical lower bound of the BCL `HttpClient` path.

---

## 2. Core Path Performance and Allocation Comparison (Final Post-Optimization Results)

### 2.1 `GET /users/{id}` — Path Parameter + JSON Source-Generated Deserialization

| Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|
| **RefitSourceGen** *(Baseline)* | 944.9 ns | 2.04 ns | 1.00 | 0.1297 | 2.13 KB | 1.00 |
| **RestFetchHttpClientProxy** | **658.6 ns** | 7.59 ns | **0.70** | 0.1087 | **1.78 KB** | **0.84** |
| **RestFetchDirectProxy** | **467.4 ns** | 0.79 ns | **0.49** | 0.0830 | **1.36 KB** | **0.64** |
| RawHttpClientSourceGen | 540.5 ns | 6.84 ns | 0.57 | 0.0849 | 1.40 KB | 0.66 |

- Compared with Refit 17.0.0 source-generator mode: **30% lower latency and 16% fewer heap allocations (-358 B)**.
- After bypassing `HttpRequestMessage`, `RestFetchDirectProxy` (467 ns / 1.36 KB) achieves both lower latency and lower allocations than raw `HttpClient` (541 ns / 1.40 KB).

---

### 2.2 `GET /users/{id}?page=&tag=&active=` + Static/Dynamic Headers

| Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|
| **RefitSourceGen** *(Baseline)* | 1,119.7 ns | 5.84 ns | 1.00 | 0.1431 | 2.36 KB | 1.00 |
| **RestFetchHttpClientProxy** | **811.4 ns** | 22.50 ns | **0.72** | 0.1135 | **1.86 KB** | **0.79** |
| **RestFetchDirectProxy** | **569.0 ns** | 3.49 ns | **0.51** | 0.0877 | **1.44 KB** | **0.61** |
| RawHttpClientSourceGen | 671.0 ns | 2.81 ns | 0.60 | 0.0992 | 1.63 KB | 0.69 |

- Compared with Refit 17.0.0 source-generator mode: **28% lower latency and 21% fewer heap allocations (-512 B)**.
- Thanks to stack-based `UrlEncoder` encoding in `QueryStringBuilderWriter` and the zero-intermediate-string fast path in `IQueryStringAppender<T>`, the entire URL + Query + 2 Headers pipeline allocates only **~236 B** more than hand-written raw `HttpClient`.

---

### 2.3 `POST /users` — JSON Source-Generated Request Body + JSON Response Deserialization

| Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|
| **RefitSourceGen** *(Baseline)* | 1,096.1 ns | 5.18 ns | 1.00 | 0.1736 | 2.84 KB | 1.00 |
| **RestFetchHttpClientProxy** | **682.5 ns** | 17.43 ns | **0.62** | 0.1163 | **1.91 KB** | **0.67** |
| **RestFetchJsonBodyHttpClientProxy** | **797.7 ns** | 2.49 ns | **0.73** | 0.1297 | **2.13 KB** | **0.75** |
| **RestFetchDirectProxy** | **449.8 ns** | 3.59 ns | **0.41** | 0.0906 | **1.48 KB** | **0.52** |
| RawHttpClientSourceGen | 594.2 ns | 4.03 ns | 0.54 | 0.0944 | 1.55 KB | 0.54 |

- Compared with Refit 17.0.0 source-generator mode:
  - Plain JSON object path: **38% lower latency and 33% fewer heap allocations (-952 B)**.
  - Deferred pooled `JsonBody<T>` path (supports retries without re-serialization): **27% lower latency and 25% fewer heap allocations (-727 B)**.
- Purely static paths such as `/users` hit the compile-time constant URL fast path, incurring **zero heap allocations for URL construction**.

---

### 2.4 Plain Text (`GET /text/{id}`) and Void Response (`DELETE /users/{id}`) — Isolating JSON Overhead

| Method | Mean | StdDev | Ratio | Gen0 | Gen1 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|---:|
| **TextRefit** *(Baseline)* | 621.87 ns | 4.484 ns | 1.00 | 0.3233 | 0.0010 | 5,408 B | 1.00 |
| **TextRestFetchHttpClientProxy** | **367.78 ns** | 3.976 ns | **0.59** | 0.1016 | - | **1,704 B** | **0.32** |
| **TextRestFetchDirectProxy** | **191.51 ns** | 1.506 ns | **0.31** | 0.0758 | - | **1,272 B** | **0.24** |
| TextRawHttpClient | 306.35 ns | 0.246 ns | 0.49 | 0.0858 | - | 1,440 B | 0.27 |
| **VoidRefit** | 332.31 ns | 2.330 ns | 0.53 | 0.0834 | - | 1,400 B | 0.26 |
| **VoidRestFetchHttpClientProxy** | **169.02 ns** | 1.034 ns | **0.27** | 0.0620 | - | **1,040 B** | **0.19** |
| **VoidRestFetchDirectProxy** | **61.25 ns** | 0.920 ns | **0.10** | 0.0362 | - | **608 B** | **0.11** |
| VoidRawHttpClient | 163.01 ns | 2.905 ns | 0.26 | 0.0463 | - | 776 B | 0.14 |

- **Text path**: Compared with Refit 17.0.0, **latency drops by 41% and heap allocations plunge by 68% (5,408 B → 1,704 B)**, completely eliminating the Gen1 promotions triggered by Refit.
- **Void path**: `VoidRestFetchHttpClientProxy` (169.0 ns / 1,040 B) cuts **latency by 49% and allocations by 26%**, nearly matching raw `HttpClient` latency (163.0 ns, only +6 ns).
- **Byte-for-byte framework tax breakdown** (`VoidRestFetchHttpClientProxy` 1,040 B vs `VoidRawHttpClient` 776 B = **+264 B**):
  - `ApiContext`: ~112 B
  - `HeaderCollection` (COW sharing static template): ~80 B
  - `ResourceManager` (4 inline slots): ~72 B
  - These three items sum to exactly **~264 B**—the structural floor of RestFetch's full lifecycle/hook/ownership contract, with **zero redundant intermediate collections, delegates, or reflection allocations**.

---

### 2.5 `[Retry(2)]` Zero-Retry Success Hot Path (Polly v8 Resilience Pipeline Incremental Overhead)

| Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|
| **NoRetryHttpClientProxy** *(Baseline)* | 648.8 ns | 5.52 ns | 1.00 | 0.1087 | 1.78 KB | 1.00 |
| **WithRetryHttpClientProxy** | 862.5 ns | 28.80 ns | 1.33 | 0.1192 | 1.95 KB | 1.10 |
| NoRetryDirectProxy | 463.3 ns | 2.74 ns | 0.71 | 0.0830 | 1.36 KB | 0.76 |
| WithRetryDirectProxy | 669.7 ns | 1.70 ns | 1.03 | 0.0935 | 1.53 KB | 0.86 |

- Methods without retry/timeout configuration take a zero-configuration fast path that completely bypasses Polly and `ResilienceContextPool`.
- With `[Retry(2)]` enabled, the first-attempt success hot path adds **~206–214 ns and +176 B** (from: attempt-scoped `ResourceManager` ~72 B, `AttemptExecutionState` ~40 B, and Polly `ExecuteAsync` async closure ~64 B).

---

### 2.6 SSE Streaming Parser (20 JSON Events) vs BCL `System.Net.ServerSentEvents.SseParser`

| Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|
| **BclSseParser20Events** *(Baseline)* | 4.396 μs | 0.0452 μs | 1.00 | 0.3052 | 5.05 KB | 1.00 |
| **RestFetchSseEventParserDirect20Events** | **6.052 μs** | 0.0537 μs | **1.38** | 0.2975 | **4.92 KB** | **0.98** |
| **RestFetchEndpointDirectProxy20Events** | 6.798 μs | 0.0407 μs | 1.55 | 0.3738 | 6.23 KB | 1.23 |
| **RestFetchEndpointHttpClientProxy20Events** | 7.093 μs | 0.0303 μs | 1.61 | 0.4044 | 6.65 KB | 1.32 |

- While supporting **per-event exception isolation (`SseEventResult<T>`), cross-message `retry` persistence, UTF-8 BOM stripping, and zero-copy `ReadOnlySequence<byte>` multi-line joining**, `RestFetch.WebUtilities.SseEventParser` allocates only **4.92 KB for 20 events—less than BCL `SseParser`'s 5.05 KB (Alloc Ratio = 0.98)**.
- The slightly higher latency compared to BCL `SseParser` (6.05 μs vs 4.40 μs, ~82 ns per event) mainly stems from `PipeReader.Create(Stream)` segment scheduling and the `SseEventResult<T>` exception-isolation boundary; the full end-to-end `HttpClientProxy` endpoint adds only ~1.04 μs.

---

## 3. Before-and-After Comparison of Measurement-Driven Hotspot Optimizations

Based on the allocation and CPU hotspots surfaced in the initial benchmark round, 6 targeted optimizations were implemented (all verified against 58 unit tests and full-trimming Native AOT smoke tests):

1. **`SseEventParser` SIMD Scanning and Single-Layer State Machine** ([SseEventParser.cs](../../src/RestFetch.WebUtilities/SseEventParser.cs), [ResponseBodyDeserializer.cs](../../src/RestFetch.Core/ResponseBodyDeserializer.cs)):
   - Replaced byte-by-byte scanning with hardware-vectorized `ReadOnlySpan<byte>.IndexOfAny` / `IndexOf` and `SequenceReader.TryAdvanceToAny`;
   - Eliminated `List` allocation for single-line `data:`, replaced `Func<>` delegates with a generic value-type `ISseProjector`, and cached/reused repeated ASCII `event:` strings;
   - Merged `Stream` and `PipeReader` into a single-layer state machine, and made `ResponseBodyDeserializer.AsyncEnumerable` pass the underlying stream straight through (`leaveOpen: false`) when `ReadAsStreamAsync` completes synchronously, removing 2 redundant async iterator layers.
2. **`HeaderCollection` Static Read-Only Prefix Copy-on-Write + 2-Slot Inlining** ([HeaderCollection.cs](../../src/RestFetch.Common/HeaderCollection.cs), [ApiGroupScaffoldingEmitter.cs](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs)):
   - Emits `static readonly HeaderEntry[]` at compile time, achieving zero `List` allocations and zero array copies when there are no conflicts.
3. **Pure Static URL Compile-Time Constant Fast Path + `ISpanFormattable` Path Parameter Formatting** ([ApiGroupScaffoldingEmitter.cs](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs), [IQueryStringAppender.cs](../../src/RestFetch.WebUtilities/IQueryStringAppender.cs)):
   - Routes without placeholders or query parameters directly return a constant string; numeric/Guid and other path parameters write via stack-buffered `TryFormat`, eliminating temporary `Convert.ToString` string allocations.
4. **Thread-Local Reuse of `PooledBufferWriter` + `Utf8JsonWriter` in `JsonBody<T>`** ([JsonBody.cs](../../src/RestFetch.Core/JsonBody.cs), [RequestBodySerializer.cs](../../src/RestFetch.Core/RequestBodySerializer.cs)):
   - Reuses the writer and buffer writer via `[ThreadStatic]` (resetting to `NullBufferWriter` in `finally` to prevent memory retention) and switches to the 2-argument `MediaTypeHeaderValue("application/json", "utf-8")`.
5. **Removing Redundant Wrappers in `ResponseBodyDeserializer` + Default-Options Fast Path in `JsonOptionsCache`** ([ResponseBodyDeserializer.cs](../../src/RestFetch.Core/ResponseBodyDeserializer.cs), [JsonOptionsCache.cs](../../src/RestFetch.Core/JsonOptionsCache.cs)):
   - `PlainText.Parse` returns `ReadAsStringAsync` directly to eliminate an extra `async` state machine; `Json.Parse` adds a direct UTF-8 read fast path bypassing `ReadFromJsonAsync`'s extra wrapper; `JsonOptionsCache` adds a single-level cache table for default options.
6. **Eliminating Redundant `Headers.Remove` on Fresh Requests in `HttpClientProxy`** ([HttpClientProxy.cs](../../src/RestFetch.Common/HttpClientProxy.cs)):
   - Calls `Remove` only when writing to `Content.Headers` with `IsOverride == true`.

### Summary of Measured Gains Before and After Optimization

| Path (RestFetch) | Before | After | Latency Change | Allocation Change |
|---|---:|---:|---:|---:|
| `GetJson` (`HttpClientProxy`) | 682.9 ns / 1.87 KB | **658.6 ns / 1.78 KB** | **-3.6%** | **-96 B (-4.8%)** |
| `GetJson` (`DirectProxy`) | 500.4 ns / 1.45 KB | **467.4 ns / 1.36 KB** | **-6.6%** | **-96 B (-6.2%)** |
| `GetQueryHeaders` (`HttpClientProxy`) | 864.0 ns / 1.97 KB | **811.4 ns / 1.86 KB** | **-6.1%** | **-112 B (-5.6%)** |
| `GetQueryHeaders` (`DirectProxy`) | 635.0 ns / 1.55 KB | **569.0 ns / 1.44 KB** | **-10.4%** | **-112 B (-7.1%)** |
| `PostJson` (`HttpClientProxy`) | 744.9 ns / 2.05 KB | **682.5 ns / 1.91 KB** | **-8.4%** | **-144 B (-6.8%)** |
| `PostJson` (`JsonBody<T>`) | 886.2 ns / 2.44 KB | **797.7 ns / 2.13 KB** | **-10.0%** | **-312 B (-12.7%)** |
| `Text` (`HttpClientProxy`) | 389.2 ns / 1,840 B | **367.8 ns / 1,704 B** | **-5.5%** | **-136 B (-7.4%)** |
| `Void` (`HttpClientProxy`) | 202.8 ns / 1,104 B | **169.0 ns / 1,040 B** | **-16.7%** | **-64 B (-5.8%)** |
| `SseEventParser` Direct (20 Events) | 9.729 μs / 5.86 KB | **6.052 μs / 4.92 KB** | **-37.8%** | **-960 B (-16.0%)** |
| `SSE Endpoint` (`HttpClientProxy`, 20 Events) | 11.298 μs / 8.00 KB | **7.093 μs / 6.65 KB** | **-37.2%** | **-1,382 B (-16.9%)** |

---

## 4. Assessment of Remaining Optimization Opportunities (ROI Trade-Offs)

| Direction | Estimated Gain | Complexity / Trade-Off | Recommendation |
|---|---|---|---|
| **Polly `ExecuteAsync` static lambda + value-type state tuple** | Saves ~64 B closure allocation on retry path | Medium (requires packing method-body locals into a `ValueTuple` and passing mutable fields via `ref`/`class`) | Good candidate for a dedicated retry-path optimization phase |
| **Lazy creation or object pooling of `ApiContext` for hookless/optionless methods** | Saves ~112 B on normal paths | High (`ApiContext` can escape into `IExceptionFactory` / `IOnSuccess` / `IOnError` / custom `IHttpClientProxy`; pooling risks Use-After-Return bugs) | **Not recommended**; ~112 B is a worthwhile trade for absolute memory safety and API consistency |
| **Direct stream buffering in `SseEventParser` (bypassing `PipeReader`)** | Saves another ~1.5 μs per 20 events (matching or beating BCL's 4.4 μs) | Medium (requires maintaining a custom `ArrayPool<byte>` ring/sliding-buffer state machine, increasing cross-segment joining complexity) | Prioritize if SSE throughput becomes a primary bottleneck (e.g., high-concurrency local AI Gateway) |
| **Custom zero-`HttpRequestMessage` transport layer (e.g., Rust Hyper / FFI Proxy)** | Directly saves ~430–480 B & ~150–250 ns per request | Natively supported by RestFetch's `IHttpClientProxy<TSelf, TResponse>` architecture | Already verified in `DirectProxy` benchmarks that the framework floor is only ~61 ns / 608 B |

---

## 5. Reproduction Commands

```bash
# Build the benchmark project (enforcing Refit pure source-generator mode with no reflection fallback)
dotnet build -c Release -p:RefitRequireGeneratedRequests=true src/Benchmark/Benchmark.csproj

# Run all 6 core-path benchmarks
dotnet run -c Release --no-build --project src/Benchmark/Benchmark.csproj -- --anyCategories HttpPipeline --job Short --noOverwrite
```
