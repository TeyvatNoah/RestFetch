# RestFetch Hyper FFI Transport PoC Performance and Architecture Evaluation Report

> **Test Date**: 2026-11-29  
> **Experimental Branch**: `exp/hyper-transport`  
> **Related Code**: [Cargo.toml](../../native/restfetch-hyper/Cargo.toml), [lib.rs](../../native/restfetch-hyper/src/lib.rs), [HyperTransport.cs](../../src/Benchmark/HyperTransport.cs), [HyperTransportBenchmarks.cs](../../src/Benchmark/HyperTransportBenchmarks.cs)

---

## 1. Experiment Goals and Executive Summary

This experiment built a minimal runnable native transport PoC based on Rust `hyper 1.x` (`cdylib` + C-ABI + C# `IHttpClientProxy<HyperProxy, HyperResponse>`) on a separate branch `exp/hyper-transport` to verify three core questions:

1. **Architectural Decoupling Validation (Route B)**: Verify whether an external standalone package can integrate a non-`HttpResponseMessage` transport layer purely through public APIs without modifying a single line of `RestFetch.Core` or `RestFetch.SourceGenerator`.
2. **Real Network I/O Performance and GC Comparison**: Under real TCP loopback (HTTP/1.1 Keep-Alive and HTTP/2 `h2c`), compare latency, throughput, managed heap allocations, and GC pressure between `HyperProxy` (Rust Hyper FFI) and the default `HttpClientProxy` (.NET BCL `SocketsHttpHandler`).
3. **Evolution Feasibility Assessment**: Clarify the dependency boundaries of `hyperium/http` and `hyperium/h2`, the architectural path for browser TLS/HTTP2 fingerprint impersonation, and the engineering items required before splitting out the official standalone `RestFetch.Transport.Hyper` package.

### Key Findings at a Glance

- **Architectural decoupling holds**: `IHttpClientProxy<TSelf, TResponse>` and the `ResourceManager` ownership contract worked exactly as designed—the full pipeline ran end-to-end without modifying a single line of `RestFetch.Core` or `RestFetch.SourceGenerator`. However, it also exposed a **source-generator usability gap** (custom `TResponse` currently requires repeating `[Body<...>]` / `[Response<...>]` on every method; see Section 4.2).
- **Managed heap allocations dropped by 66%–77%, and H2 concurrent Gen0 GC dropped by 75%**: Leveraging `HyperResponse.BodySpan` to invoke `JsonSerializer.Deserialize(ReadOnlySpan<byte>, JsonTypeInfo<T>)` directly over the Rust `Bytes` buffer completely bypasses the `HttpRequestMessage` / `HttpResponseMessage` / `HttpContent` / `Stream` object chain.
- **Small loopback GETs incur a ~35–52 µs dual-runtime FFI cross-thread tax, while POST (-10%) and 32-concurrent H1 (-2%) already outperform BCL**: Under real-world WAN RTTs (10–100 ms), a ~40 µs boundary-crossing cost accounts for less than 0.4% and is negligible in practice.
- **Recommended to ship as a standalone package `RestFetch.Transport.Hyper` via Route B**: Keeps `RestFetch.Core` free of native dependencies and binary bloat. The native layer wraps the Rust engine behind a stable opaque C-ABI, allowing future browser TLS/HTTP2 fingerprint engines (such as BoringSSL + customized `h2` / `wreq`) to be swapped in or feature-gated without breaking C# public APIs.

---

## 2. Test Environment and Methodology

### 2.1 Hardware, Software, and Toolchain Environment

| Item | Configuration |
|---|---|
| CPU | AMD Ryzen 7 9700X @ 3.79 GHz (4 logical cores / 4 physical cores, Hyper-V VM) |
| Operating System | Windows 10 22H2 (10.0.19045.7846) |
| .NET Runtime | .NET 11.0.0 (SDK 11.0.100, X64 RyuJIT x86-64-v4, Concurrent Workstation GC) |
| Rust Toolchain | `rustc 1.100.0` / `cargo 1.100.0` (`edition = "2024"`, `opt-level = 3`, `lto = "thin"`, `codegen-units = 1`, `strip = "symbols"`) |
| Core Rust Dependencies | `hyper 1.13.0`, `hyper-util 0.1.21`, `http 1.5.0`, `h2 0.4.21` (transitively pulled in via `hyper/http2`), `tokio 1.54.1`, `bytes 1` |
| Native Binary Size | `restfetch_hyper.dll` = **2,115,072 bytes (~2.02 MB)** (Windows x64, plaintext HTTP/1.1 + HTTP/2 `h2c`, excluding TLS) |
| Benchmark Tool | BenchmarkDotNet v0.16.0-preview.2 (`--job short`: `WarmupCount=3`, `IterationCount=3`, `LaunchCount=1`, `[MemoryDiagnoser]` enabled) |

### 2.2 Fairness and Neutral Server Design

To prevent an in-process ASP.NET Core / Kestrel server's managed heap allocations from polluting client-side `[MemoryDiagnoser]` measurements, this benchmark embeds a neutral Tokio + `hyper_util::server::conn::auto::Builder` loopback server on the native Rust side (bound to `127.0.0.1:0`, natively supporting both HTTP/1.1 Keep-Alive and HTTP/2 `h2c` Prior Knowledge):

- **Control Group (`Sockets*`)**: `SocketsLoopbackApi` + RestFetch default `HttpClientProxy` + `SocketsHttpHandler` (in HTTP/2 scenarios, `ForceHttp2Handler` enforces `HttpVersion.Version20` + `HttpVersionPolicy.RequestVersionExact` for `h2c`).
- **Experimental Group (`Hyper*`)**: `HyperLoopbackApi : IRestFetchApi<HyperLoopbackApi, HyperResponse>` + `[HttpClientProxy<HyperProxy>]` (driven by C# `[LibraryImport]` + `[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]` callbacks).
- **Shared Payloads and Serialization**: Both groups share the same `System.Text.Json` source-generation context `BenchmarkJsonContext` (no reflection) and hit the same three loopback endpoints:
  - `GET /users/114514`: ~60 B single-object JSON
  - `POST /users`: ~60 B JSON request body and response body
  - `GET /large`: ~58 KB JSON array (500 `BenchmarkUser` records)

---

## 3. BenchmarkDotNet Measured Results

### 3.1 Single-Request Path Comparison (`HyperVsSocketsSingleRequestBenchmark`)

| Method | Mean | Error | StdDev | Ratio | Gen0 | Gen1 | Allocated (Managed) | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `SocketsH1GetSmall` *(Baseline)* | 191.3 µs | 62.52 µs | 3.43 µs | 1.00 | - | - | 3.27 KB | 1.00 |
| **`HyperH1GetSmall`** | 243.4 µs | 152.20 µs | 8.34 µs | 1.27 | - | - | **1.00 KB** | **0.31 (-69%)** |
| `SocketsH2GetSmall` | 221.8 µs | 52.94 µs | 2.90 µs | 1.16 | 0.2441 | - | 4.39 KB | 1.34 |
| **`HyperH2GetSmall`** | 256.5 µs | 56.40 µs | 3.09 µs | 1.34 | - | - | **1.00 KB** | **0.31 (-77% vs H2)** |
| `SocketsH1PostSmall` | 273.5 µs | 446.50 µs | 24.47 µs | 1.43 | 0.2441 | - | 4.21 KB | 1.29 |
| **`HyperH1PostSmall`** | **245.8 µs** | 196.66 µs | 10.78 µs | **1.29 (-10% vs POST)** | - | - | **1.04 KB** | **0.32 (-75% vs POST)** |
| `SocketsH1GetLarge58KB` | 360.1 µs | 73.34 µs | 4.02 µs | 1.88 | 15.1367 | 4.3945 | 250.92 KB | 76.65 |
| **`HyperH1GetLarge58KB`** | 381.2 µs | 154.62 µs | 8.48 µs | 1.99 | **11.7188** | **2.9297** | **198.70 KB** | **60.70 (-21% vs Large)** |

### 3.2 32-Concurrent-Request Comparison (`HyperVsSocketsConcurrencyBenchmark`, `Task.WhenAll`)

| Method | Mean | Error | StdDev | Ratio | Gen0 | Allocated (Managed) | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|---:|
| `SocketsH1Concurrent32` *(Baseline)* | 4.474 ms | 2.327 ms | 0.1275 ms | 1.00 | - | 109.89 KB | 1.00 |
| **`HyperH1Concurrent32`** | **4.381 ms** | 1.647 ms | 0.0903 ms | **0.98 (-2%)** | - | **37.44 KB** | **0.34 (-66%)** |
| `SocketsH2Concurrent32` | 1.000 ms | 1.018 ms | 0.0558 ms | 0.22 | 7.8125 | 139.52 KB | 1.27 |
| **`HyperH2Concurrent32`** | 1.194 ms | 1.287 ms | 0.0706 ms | 0.27 | **1.9531 (-75%)** | **37.19 KB** | **0.27 (-73% vs H2)** |

### 3.3 First-Principles Attribution and Honest Trade-Offs

1. **Why is a single loopback GET ~35–52 µs slower? (Dual-runtime cross-thread tax)**
   - `SocketsHttpHandler` runs end-to-end inside a single .NET runtime (`ThreadPool` + .NET IOCP completion port) with minimal thread hops per round-trip.
   - Each `HyperProxy` request traverses `C# ThreadPool` → P/Invoke → `Tokio rt.spawn` (cross-thread enqueue and waking a Tokio worker) → Rust IOCP → `[UnmanagedCallersOnly]` callback → `TaskCompletionSource(RunContinuationsAsynchronously)` → another enqueue waking `C# ThreadPool`.
   - This fixed cross-runtime wakeup cost is **~35–52 µs**. It stands out in a 190 µs local loopback benchmark (+27%), but accounts for less than **0.4%** of a real-world 10–100 ms public network / TLS RTT.
2. **Why do POST (-10%) and 32-concurrent H1 (-2%) already outperform BCL?**
   - On `POST`, `HyperJsonBodySerializer` uses `ArrayPool<byte>` + `Utf8JsonWriter` to hand a contiguous byte slice directly to Rust, eliminating BCL `HttpContent` abstractions, encoders, and stream-copy overhead—more than offsetting the FFI cross-thread tax.
   - At 32-way H1 concurrency, batching amortizes Tokio wakeup overhead while CPU cache benefits from reduced GC allocations start paying off.
3. **Why do managed heap allocations plunge by 66%–77%? (And the memory-shift trade-off that must be stated honestly)**
   - `HyperH1GetSmall` and `HyperH2GetSmall` allocate only **1.00 KB** of managed memory per request (mostly `ApiContext`, `TaskCompletionSource`, the `HyperResponse` wrapper shell, and the deserialized `BenchmarkUser` DTO itself). In `HyperH1GetLarge58KB`, the 198.70 KB allocated while parsing the 58 KB payload is almost entirely `List<BenchmarkUser>` + 500 DTOs and strings, with near-zero managed transport overhead (saving ~52 KB of managed buffers and reducing Gen1 promotions by 33% compared to `SocketsH1GetLarge58KB`).
   - **Honest trade-off**: Total memory does not vanish out of thin air—HTTP buffers, connection-pool state machines, and H2 frame buffers are **shifted from the .NET GC heap to the Rust native heap (deterministically freed via RAII)**. The benefit is a dramatic reduction in .NET GC frequency and STW pauses (**-75%** Gen0 under 32-concurrent H2); the cost is an unmanaged memory budget, ~2.02 MB (projected 3–5 MB with TLS) per-RID native binary size, and cross-FFI lifetime management complexity.

---

## 4. Architectural Decoupling Audit and Source Generator Improvement Recommendations

### 4.1 Route B Decoupling Verification Results

This PoC thoroughly validated the transport-layer abstraction in `RestFetch.Common` / `RestFetch.Core`:

- **Zero core intrusion**: `HyperProxy` implements `IHttpClientProxy<HyperProxy, HyperResponse>`, and the API interface declares `IRestFetchApi<HyperLoopbackApi, HyperResponse>`—without modifying `RestFetch.Core` or `RestFetch.SourceGenerator` and without accessing any `internal` types (built entirely on public APIs such as `JsonSerializerContext.GetTypeInfo`).
- **Deterministic native release contract**: `HyperResponse : IDisposable` is automatically registered by RestFetch-generated code with the method-scoped `ResourceManager`. Whether the method returns normally, throws during deserialization, or exits early, `rf_hyper_response_free` is deterministically invoked, ensuring Rust `Bytes` never leak.

### 4.2 Exposed Source Generator Usability Gap (Must Be Addressed Before Shipping the Official Package)

Currently, `RestFetch.SourceGenerator`'s `ModelExtractor` binds the built-in `JsonRequestBodySerializer`, `JsonResponseBodyDeserializer`, and `DefaultExceptionFactory` by default only for `HttpResponseMessage`. When a user switches to a custom `TResponse` (such as `HyperResponse`):

- `RF0026` forces the interface/class to explicitly declare `[ExceptionFactory<HyperExceptionFactory>]`;
- **Every method** must repetitively annotate `[Response<HyperJsonResponseDeserializer>]` and `[Body<HyperJsonBodySerializer>]` (see `HyperLoopbackApi` in [HyperTransportBenchmarks.cs](../../src/Benchmark/HyperTransportBenchmarks.cs)), and it cannot be seamlessly applied to OpenAPI clients generated by `rfapi`.

**Recommended Improvement**: Introduce a **transport-default handler declaration convention** in `RestFetch.SourceGenerator` (and `RestFetch.Common`), for example by annotating custom proxy types:

```csharp
[TransportDefaults(
    ExceptionFactory = typeof(HyperExceptionFactory),
    BodySerializer = typeof(HyperJsonBodySerializer),
    ResponseDeserializer = typeof(HyperJsonResponseDeserializer))]
public sealed partial class HyperProxy : IHttpClientProxy<HyperProxy, HyperResponse>
```

When `ModelExtractor` resolves `[HttpClientProxy<HyperProxy>]`, it automatically reads the default handlers from `HyperProxy` as fallbacks for that API group (while explicit method-level and class-level attributes continue to take higher precedence). Switching the underlying transport then requires only **a single class-level attribute `[HttpClientProxy<HyperProxy>]`**, allowing even `rfapi`-generated OpenAPI clients to switch with zero modifications.

---

## 5. `hyperium/http`, `hyperium/h2`, and the Browser Fingerprint Impersonation Path

| Crate / Component | Role in Official Package | Notes |
|---|---|---|
| `hyperium/http` | **Direct dependency (required)** | Core foundational types of the `hyper 1.x` public API (`Request`, `Response`, `Method`, `Uri`, `HeaderMap`, `StatusCode`, `Version`), the de facto standard in the Rust HTTP ecosystem. |
| `hyperium/h2` | **Indirect dependency (default scenarios)** | Transitively pulled in via `hyper`'s `http2` feature; handles standard HTTP/2 multiplexing and flow control. Standard request and benchmark scenarios do not need to call its low-level APIs directly. |
| Browser fingerprint engine (`wreq` / BoringSSL + custom `h2`) | **Optional backend / advanced feature** | When the goal is faithfully impersonating Chrome/Safari/Firefox TLS fingerprints (JA3/JA4, GREASE, extension ordering, ALPS, ECH) and HTTP/2 fingerprints (Akamai H2: `SETTINGS` order and values, pseudo-header order, `WINDOW_UPDATE`, priority frames), upstream `hyperium/h2` and `rustls` do not expose enough tuning knobs. |

**Architectural decoupling dividend**: Because `RestFetch.Transport.Hyper` exposes a stable opaque C-ABI (`RfHyperClient*` / `RfHyperResponse*`) and managed configuration objects (such as `HyperClientOptions` / `BrowserFingerprintProfile`) to C#, the Rust internal implementation can cleanly evolve in phases:

1. **Phase 1 (Standard high-performance backend)**: Use upstream `hyper 1.x + hyper-util + rustls` (pure Rust, straightforward cross-platform builds, small binaries, zero OpenSSL/C++ toolchain dependencies) to deliver complete functionality and cross-platform packaging first.
2. **Phase 2 (Fingerprint impersonation backend)**: Integrate `wreq` / BoringSSL + customized `h2` (e.g., fingerprint-enabled `http2`/`h2` forks) on the Rust side via a Cargo feature or a separate native backend variant, exposing browser fingerprint profiles over the same C-ABI with **zero breaking changes on the C# side**.

---

## 6. Engineering Roadmap for the Official `RestFetch.Transport.Hyper` Package

When scaffolding the new subproject template and implementing the official package, roll out the following production essentials (deliberately omitted in the PoC) in priority order:

1. **P0 — Cross-FFI Cancellation and Concurrent Memory Safety (High Risk)**
   - To keep the prototype minimal, the PoC used raw `GCHandle` pointers with no cancellation path. Production code must introduce a **Generation-Tagged Handle Table** or `Arc<AtomicU8>` state machine paired with `rf_hyper_cancel(op_id)` to mathematically rule out UAF (Use-After-Free) and Double-Free when `CancellationToken` firing races with Tokio response completion.
2. **P0 — `RestFetch.SourceGenerator` Transport-Default Handler Support**
   - Implement the `[TransportDefaults]` convention from Section 4.2 to eliminate boilerplate annotations on non-`HttpResponseMessage` transports and enable seamless switching for `RestFetch.OpenApi`-generated clients.
3. **P1 — TLS and Full HTTP Semantics Alignment**
   - Integrate `rustls` (along with root certificate loading via `rustls-native-certs` / `webpki-roots`).
   - Expose the response header collection to C# (supporting `ApiResponse<T>` and Polly `Retry-After` policies).
   - Support redirects, proxies (`HTTP_PROXY` / `HTTPS_PROXY` / `NO_PROXY`), automatic decompression (`gzip` / `br` / `zstd`), fine-grained timeouts (connect / first-byte / total request), and custom connection-pool settings.
4. **P1 — Streaming Responses and SSE Backpressure (Pull Model)**
   - The PoC aggregates the full response body in one shot via `collect().await`. Production must provide a pull-based C-ABI over `hyper::body::Incoming` (`rf_hyper_body_read` → C# `PipeReader` / `Stream`) for `Stream` / `IAsyncEnumerable<SseEvent<T>>` to avoid memory spikes on large downloads and long-lived SSE streams.
5. **P2 — Multi-RID Packaging, Native AOT Static Linking, and Fingerprint Backend**
   - Configure CI to build native artifacts for `win-x64`, `linux-x64`, `linux-arm64`, and `osx-arm64` and pack them under `runtimes/{rid}/native/`.
   - Additionally provide `staticlib` (`.lib` / `.a`) + `<DirectPInvoke>` support for single-file static linking in .NET Native AOT with zero external DLL deployment.
   - Layer browser TLS + HTTP/2 fingerprint impersonation profiles on top of the stable C-ABI.
