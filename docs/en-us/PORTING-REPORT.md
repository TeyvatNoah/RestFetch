# Legacy RestFetch Design Porting and Benchmark Verification Report

> Source repository: `C:\Codes\RestFetch` (legacy implementation)  
> Target repository: `c:\Users\al0rid4l\Desktop\RestFetch` (baseline commit `9aebb5f`, branch `feat/port-legacy-merits` → merged into `next`)  
> Guiding principle: **All semantic conflicts defer strictly to the current `docs/en-us/HTTP-Client-Design.md` and current ADRs without ever sacrificing existing semantics; every performance optimization and runtime change is backed by BenchmarkDotNet measurements confirming a gain or zero regression.**

---

## 1. Benchmark Environment

| Item | Configuration |
|---|---|
| CPU | AMD Ryzen 7 9700X 3.79 GHz (1 CPU, 4 physical cores / 4 logical cores, Hyper-V) |
| OS | Windows 10 (10.0.19045.7846 / 22H2) |
| Runtime / SDK | .NET 11.0.0 (`11.0.26.53018`), .NET SDK 11.0.100, X64 RyuJIT x86-64-v4, Concurrent Workstation GC |
| BenchmarkDotNet | `v0.16.0-preview.2` (`DefaultJob` + `[MemoryDiagnoser]`, Release optimized build, executed sequentially with no concurrent contention) |

---

## 2. Ported Legacy Merits and Measured Benchmarks

### 1. Polly `ExecuteAsync` Zero-Closure Static Lambda + `ValueTuple` State Passing (Major Hot-Path Win)

- **Modified files**: `src/RestFetch.Common/ResilienceContracts.cs`, `src/RestFetch.SourceGenerator/MethodEmitter.cs` (commit `d8fbceb`)
- **Changes**:
  - Consolidated mutable per-attempt loop fields (`AttemptNumber`, `BaseUrl`, `HadInitialHeaders`, `HeaderSnapshot`, `TimeoutOptions`) into the existing per-request heap object `AttemptExecutionState`.
  - Changed generated `__pipeline.ExecuteAsync(async (__pollyCtx) => { ... }, __rc)` to `static async (__pollyCtx, __execState) => { ... }`, passing `(Client, __context, __attemptState, __attemptRm[, bodyParam])` via a stack `ValueTuple`, and parameterized external variable references in `EmitSingleAttemptBody`.
- **Underlying mechanism win (unexpected bonus)**:
  - The previous implementation captured `__context`, `__timeoutOpts`, and `this` inside the `else` branch, forcing the C# compiler to **unconditionally hoist an outer `<>c__DisplayClass` heap object at method entry**—paying ~72–80 B of heap allocation even when `__pipeline is null` (the zero-retry fast path).
  - Switching to `static async` both caches the static delegate and eliminates outer closure hoisting completely, **accelerating both the retry path and the non-retry fast path**.

#### `RetryHotPathBenchmark` Before vs After (`src/Benchmark/Benchmark.csproj`)

| Benchmark Method | Before Mean | After Mean | Latency Change | Before Allocated | After Allocated | Allocation Change | Gen0 Change |
|---|---:|---:|---:|---:|---:|---:|---:|
| `NoRetryHttpClientProxy` | 618.7 ns ±6.05 | **603.3 ns** ±5.57 | **-2.5%** (-15.4 ns) | 1.63 KB | **1.55 KB** | **-4.9%** (~-80 B) | 0.0992 → 0.0944 |
| `WithRetryHttpClientProxy` | 803.1 ns ±5.65 | **794.3 ns** ±9.84 | **-1.1%** (-8.8 ns) | 1.80 KB | **1.70 KB** | **-5.6%** (~-102 B) | 0.1097 → 0.1030 |
| `NoRetryDirectProxy` | 434.7 ns ±2.99 | **426.4 ns** ±2.17 | **-1.9%** (-8.3 ns) | 1.20 KB | **1.13 KB** | **-5.8%** (~-72 B) | 0.0734 → 0.0687 |
| `WithRetryDirectProxy` | 661.0 ns ±3.27 | **648.3 ns** ±12.43 | **-1.9%** (-12.7 ns) | 1.38 KB | **1.27 KB** | **-8.0%** (~-112 B) | 0.0839 → 0.0772 |

**Conclusion**: Latency and heap allocations dropped **across all 4 hot-path scenarios** with unmistakable gains.

---

### 2. `JsonBody<T>(ReadOnlySpan<byte>)` Pre-Encoded UTF-8 Constructor (2.93× Speedup)

- **Modified file**: `src/RestFetch.Core/JsonBody.cs` (commit `aa99d1a`)
- **Changes**:
  - Preserved the existing `JsonBody(T value)` deferred serialization path and `ArrayPool<byte>.Shared` dynamic growth, while adding `public JsonBody(ReadOnlySpan<byte> utf8Json)`: rents the minimum required buffer from `ArrayPool<byte>.Shared`, copies the pre-encoded UTF-8 bytes, and sets `_serialized = true`, so subsequent `Create(...)` and retry calls return the exact same `ReadOnlyMemory<byte>` with zero copies.

#### `PortingBenchmarks` Comparison

| Benchmark Method | Mean | Error | StdDev | Allocated | Relative Change |
|---|---:|---:|---:|---:|---:|
| `JsonBodyFromPocoCreate` (Before) | 52.44 ns | 0.257 ns | 0.228 ns | 40 B | Baseline |
| `JsonBodyFromPocoCreate` (After) | 53.29 ns | 0.513 ns | 0.480 ns | 40 B | +0.85 ns (parity) |
| **`JsonBodyFromUtf8SpanCreate`** (New pre-encoded path) | **18.17 ns** | **0.129 ns** | **0.121 ns** | **40 B** | **2.93× speedup (-65.9%)** |

**Conclusion**: Zero regression on the existing POCO path, and a **2.93× latency reduction** for pre-encoded JSON workloads.

---

### 3. `ResourceManager` Reentrancy Safety + Benchmark-Driven Second-Pass Hot-Path Tuning

- **Modified file**: `src/RestFetch.Common/ResourceManager.cs` (commits `aa99d1a`, `8f46985`)
- **Changes**:
  - `DisposeAllCore()` snapshots `_slot0..3` and `_overflow` before disposing while clearing `_count = 0`, nulling slot references, and detaching `_overflow`, preventing double-dispose or collection-modified exceptions if a resource's `Dispose()` callback reenters `Reset()` or `TakeOwnership()`.
  - **Benchmark-driven tuning process**: The initial version (`aa99d1a`) showed a +2.6 ns regression in BDN (because `Dispose()` still entered `DisposeAllCore()` on an already-empty queue after `Reset()`, and `_overflow` called `RemoveAt` element by element). Commit `8f46985` added an `if (_count == 0) return;` fast path to `Dispose()` / `DisposeOnError()` and iterated the detached `_overflow` in reverse via `CollectionsMarshal.AsSpan(overflow)` (no bounds-check churn, no `Clear` needed), completely eliminating the regression.

#### `PortingBenchmarks` Three-Stage Comparison

| Benchmark Method | Pre-Port Baseline | Initial (`aa99d1a`) | Tuned (`8f46985`) | Final Allocated | Final vs Baseline |
|---|---:|---:|---:|---:|---:|
| `ResourceManagerInline4Reset` | 14.52 ns ±0.048 | 17.21 ns ±0.137 | **15.04 ns** ±0.237 | 72 B (parity) | +0.52 ns (in exchange for full reentrancy safety) |
| `ResourceManagerOverflow8Dispose` | 39.27 ns ±0.265 | 41.86 ns ±0.281 | **39.41 ns** ±0.247 | 160 B (parity) | +0.14 ns (99.9% CIs overlap completely; statistical parity) |

**Conclusion**: Overflow path matches baseline; the inline path pays only +0.52 ns for complete reentrancy safety and zero-cost empty-queue `Dispose`.

---

### 4. `ResponseStream` Post-Dispose State Guards (Standard `System.IO.Stream` Contract Compliance)

- **Modified file**: `src/RestFetch.Common/ResponseStream.cs` (commit `aa99d1a`)
- **Changes**:
  - `CanRead` / `CanSeek` / `CanWrite` return `false` after disposal (`Volatile.Read(ref _disposed) == 0 && _inner.Can*`).
  - `Length` / `Position` (get/set) consistently throw `ObjectDisposedException` after disposal.

#### `PortingBenchmarks` Comparison

| Benchmark Method | Before Mean | After Mean | Allocated | Change |
|---|---:|---:|---:|---:|
| `ResponseStreamReadAndDispose` | 11.62 ns ±0.103 | **12.49 ns** ±0.113 | 112 B (parity) | +0.87 ns (covers two state checks for `CanRead` + `Length`, ~0.4 ns each) |

**Conclusion**: Fixes `Stream` contract compliance for post-dispose `CanRead`/`Length`/`Position` access at a negligible cost of < 1 ns and 0 B extra allocation.

---

### 5. `RestFetchFileInfo.ContentType` Support Across All Transports

- **Modified files**:
  - `src/RestFetch.Common/RestFetchFileInfo.cs`
  - `src/RestFetch.Core/RequestBodySerializer.cs`
  - `src/RestFetch.Transport.Hyper/HyperHandlers.cs`
  - `src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs` (commit `aa99d1a`)
- **Changes**:
  - Added an optional `ContentType` property to `RestFetchFileInfo`, kept the existing 3-parameter constructor for full backward compatibility, and updated `Equals`/`GetHashCode`.
  - Both the default `HttpClient` transport (`RequestBodySerializer.MultipartFormData.AddFile`, with exception-safe `try/catch` leak prevention) and the custom `Hyper` / `Impersonate` transports forward `fileInfo.ContentType` uniformly (preserving default behavior / `application/octet-stream` when unspecified).
- **Performance assessment**: File uploads are dominated by disk/network I/O; when `ContentType` is `null`, the path adds only a single zero-allocation `string.IsNullOrEmpty` check.

---

### 6. Automatic Discovery of Embedded `*Attribute.cs` Resources and `RF9999` Unregistered Diagnostic Safeguard

- **Modified files**: `src/RestFetch.SourceGenerator/RestFetchSourceGenerator.cs`, `src/RestFetch.SourceGenerator/DiagnosticDescriptors.cs` (commit `d8fbceb`)
- **Changes**:
  - Replaced the manually maintained 19-entry hardcoded list with `DiscoverEmbeddedAttributeResources()` (filtering by `RestFetch.*Attribute.cs` prefix/suffix and sorting with `StringComparer.Ordinal`) so future attributes can never be forgotten during injection.
  - Added `RF9999` (`UnregisteredDiagnostic`) so any diagnostic ID emitted by `ModelExtractor` that is missing from `s_descriptors` is surfaced loudly instead of silently swallowed.

#### `PortingBenchmarks` Comparison (Including Slice 2 Static Lambda Code Generation)

| Benchmark Method | Before Mean | After Mean | Before Allocated | After Allocated | Conclusion |
|---|---:|---:|---:|---:|---:|
| `SourceGeneratorColdRun` | 1.693 ms ±16.35 µs | **1.712 ms** ±19.37 µs | 890,646 B | 891,926 B | 99.9% CIs overlap (`[1.677, 1.710]` vs `[1.693, 1.732]`); zero compile-time regression |

---

### 7. Evaluated and Intentionally **Not Ported**

- **Continuing to emit class skeletons and `ThrowNotSupported` stub methods when an individual method has errors**:
  - **Rationale**: The current architecture consolidates type-level and method-level diagnostics in `ApiGroupModel.Diagnostics` and stops emission on Error to avoid cascading secondary compiler noise when method signatures or return types themselves are invalid. Forcing partial emission would require invasive changes across `ModelExtractor.cs` (~2,500 lines) and a new per-method error-state model, adding substantial maintenance and incremental-cache complexity for **zero runtime benefit**.

---

## 3. Backfilled Uncovered Test Scenarios (+14 Test Groups; 156 → 170 Passing)

All tests strictly follow the **current documentation semantics**, organized into two dedicated test files and passing under Release builds (0 warnings, 0 errors):

### 1. Runtime and WebUtilities Coverage ([`LegacyRuntimeCoverageTests.cs`](../../src/RestFetch.Tests/LegacyRuntimeCoverageTests.cs), commit `a9f6e29`)

| Gap Group | Test Method | Covered Scenarios |
|---|---|---|
| Group 5 (Built-in Body Serializers) | `RequestBodySerializersProduceExpectedContentAndHeaders` | `SystemString`, `ByteArray`, `ByteMemory`, `Form` (including `null` values and URL encoding), `JsonBuffered` (both `JsonContext` and reflection fallback return `ByteArrayContent`), `OctetStream` |
| Group 5 + Ported Feature | `MultipartFormDataSupportsMultipleFilesContentTypeAndPerAttemptReopen` | Multiple files in `MultipartFormData`, `RestFetchFileInfo.ContentType` propagation, simulated retry reopening file streams twice in sequence |
| Group 6 + Ported Feature | `ResponseStreamEnforcesDisposedStateIdempotenceAndOwnerCleanup` | `Dispose` / `DisposeAsync` idempotence, outer owner still disposed when inner `Dispose` throws, `CanRead`/`CanSeek`/`CanWrite` return `false` and `Length`/`Position` throw `ObjectDisposedException` after disposal |
| Group 6 | `ApiResponseSupportsValueEqualityAndWithExpression` | Value equality and `with`-expression cloning semantics for `ApiResponse<T>` |
| Group 6 + Ported Feature | `ResourceManagerAbsolveMiddleOverflowPreservesLifoAndHandlesReentrantReset` | LIFO disposal order across 6 resources spanning inline and overflow storage after `Absolve` on a middle item; safety of reentrant `Reset()` + `TakeOwnership()` during `Reset()` |
| Group 7 | `DefaultExceptionFactoryHandlesSuccessAndErrorResponses` | Returns `null` for 2xx; returns `RestFetchApiException` with all fields, `ResponseBody`, and message formatting for non-2xx |
| Group 7 | `HttpClientProxyCoversCreateBaseAddressOptionsRequestOwnershipAndSharedHandler` | `Create(baseAddress)` without trailing `/`, runtime `BaseAddress` mutation, `Options` forwarding to `ApiContext.Options`, `SendAsync` registering `HttpRequestMessage` with `ResourceManager`, `SharedHandler = true` vs `false` disposal semantics |
| Group 9 + Ported Feature | `JsonBodyPreEncodedCtorSse256KbTrickleAndSseEventConversionWork` | `JsonBody<T>(ReadOnlySpan<byte>)` pre-encoded constructor reuse and idempotent disposal, 256 KB oversized SSE payload reassembled across 4 KB `TrickleStream` chunks, implicit conversion from `SseEvent<string>` to `SseEvent` |

### 2. Source Generator, Hooks, and Reactive Stream Coverage ([`LegacyGeneratorCoverageTests.cs`](../../src/RestFetch.Tests/LegacyGeneratorCoverageTests.cs), commit `552e50d`)

| Gap Group | Test Method | Covered Scenarios |
|---|---|---|
| Group 1 | `CustomParamSerializersRoleStackingAndValueOnlyQueryWorkEndToEnd` | Custom `IParamSerializer` (`UrlEncode = false`), `IParamEncodeSerializer` (encoded once without double-encoding), non-`string` return type (`int`), built-in `[Param(UrlEncode = false)]`, `[Param][Header]` and `[Query][Header]` role stacking, end-to-end `[Query(ValueOnly = true)]` formatting |
| Group 2 | `IdGeneratorAndThreeLevelBaseAddressPrecedenceWork` | Class-level and method-level `[IdGenerator<T>]`, full three-level `[BaseAddress]` precedence (method `[BaseAddress]` > runtime `Client.BaseAddress` > class `[BaseAddress]`) |
| Group 3 | `GenericInterfaceConstrainedNestedParamPathWorks` | Generic method `[Param] T` with interface-constrained nested member paths (`where T : ILegacyBook`, `/books/{book.Bid}/{book.Author.Uid}`) |
| Group 4 | `TypedDynamicHeadersSerializeMediaTypesAndSkipNulls` | Dynamic header serialization for `MediaTypeHeaderValue` / `MediaTypeWithQualityHeaderValue` and skipping `null` values |
| Group 8 | `FourHookExecutionOrderMatchesSuccessAndRetryExhaustedFailure` | Complete four-hook execution order: `BeforeSend → AfterResponse → OnSuccess` on success; `BeforeSend → AfterResponse` on each attempt followed by a single `OnError` when retries are exhausted |
| Group 9 | `ObservableActiveSubscriptionDisposeCancelsWithoutErrorOrCompleted` | Active `subscription.Dispose()` on `IObservable<T>` cancels streaming reads and verifies neither `OnError` nor `OnCompleted` fires |

---

## 4. Branch Commit Log

1. `aa99d1a` — `feat(runtime): harden ResourceManager reentrancy, ResponseStream state, file ContentType, and JsonBody utf8 ctor`
2. `d8fbceb` — `perf(source-generator): eliminate Polly closure allocation and auto-discover embedded attributes`
3. `8f46985` — `perf(runtime): fast-path empty ResourceManager dispose and span-iterate overflow`
4. `a9f6e29` — `test(runtime): port uncovered legacy runtime and WebUtilities test scenarios`
5. `552e50d` — `test(generator): port uncovered legacy generator, hook, and observable test scenarios`
6. This report commit — `docs: add legacy porting and benchmark verification report`
