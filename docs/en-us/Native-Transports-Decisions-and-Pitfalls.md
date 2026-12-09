# Native Rust Transports (Hyper / Impersonate): Architectural Decisions, Fingerprint Measurements, and Pitfalls

This document systematically records the key architectural decisions, empirical evidence, edge cases, and practical pitfalls encountered across the full journey—from **evaluating Rust `hyper` FFI feasibility** to shipping **`RestFetch.Transport.Hyper`** and **`RestFetch.Transport.Impersonate`** (including `[TransportDefaults]`, modern Keyed DI override-semantics refactoring, the 4-RID NuGet packaging matrix, live fingerprint measurements, and offline byte-level TLS `ClientHello` regression tests).

Each pitfall follows a **Symptom → Root Cause → Solution → Regression Test / Safeguard** structure to provide an anti-regression baseline for future maintenance of the native transports and C-ABI boundary.

---

## 1. Key Architectural Decisions and Trade-Offs

### 1.1 PoC Empirical Conclusions: Why Build Native Transports Anyway—With Clear Positioning
Earlier benchmarks (see [Hyper-Transport-PoC-Report.md](./Hyper-Transport-PoC-Report.md)) on Windows `.NET 11` local loopback delivered sober, concrete numbers:
- **Clear advantages**: Managed heap allocations drop by **66%–77%** compared to `SocketsHttpHandler` across all H1/H2 paths; Gen0 GC count under 32-concurrent HTTP/2 drops by **75%**; body-bearing POSTs are **~10%** faster, and 32-concurrent H1 is **~2%** faster.
- **Explicit cost**: Cross-managed/unmanaged thread wakeups (Tokio worker → `UnmanagedCallersOnly` → `TaskCompletionSource` → .NET ThreadPool) impose a fixed FFI scheduling tax of roughly **35–52 µs**, making sub-millisecond local loopback small-payload GETs slower than `SocketsHttpHandler` running fully in-process inside the CLR.
- **Architectural positioning**:
  - For local micro-latency traffic and standard backend services, default `HttpClientProxy` (`SocketsHttpHandler`) remains the first choice;
  - **Long RTTs / high-concurrency HTTP/2 / strict GC tail-latency budgets**, as well as **browser TLS/HTTP2 fingerprint impersonation that the .NET BCL cannot provide (BoringSSL + GREASE + ALPS + Post-Quantum `X25519MLKEM768` + Akamai H2 frame ordering)**, form the core moat of the native Rust transports.

### 1.2 Plan B Dual-Package Decoupling: `RestFetch.Transport.Hyper` vs `RestFetch.Transport.Impersonate`
When evaluating browser fingerprint impersonation, we compared "single package switching rustls/BoringSSL via Cargo features" (Plan A) against "two independent packages" (Plan B), and chose **Plan B**:

| Dimension | `RestFetch.Transport.Hyper` | `RestFetch.Transport.Impersonate` |
|---|---|---|
| Underlying Engine | Pure Rust `hyper 1.x` + `rustls 0.23` (`ring`) | Rust `wreq 6` + `wreq-util 3` + **BoringSSL** |
| Build Dependencies | `cargo` only (zero C++/CMake/Perl/NASM) | Requires `cmake`, `perl`, `clang/libclang`, `nasm` |
| Single-RID Size (win-x64) | ~4.0 MB | ~7.7 MB |
| C-ABI Symbol Prefix | `rf_hyper_*` (`restfetch_hyper`) | `rf_imp_*` (`restfetch_impersonate`) |
| Target Use Case | Lightweight, zero-C-toolchain, low-managed-allocation general transport | Anti-bot/risk-control fingerprint impersonation (JA3/JA4/Akamai H2/Header ordering), SOCKS5/SOCKS5h, zstd, Cookie Store |

- **In-process coexistence**: Both native libraries use completely isolated export prefixes (`rf_hyper_*` vs `rf_imp_*`) and distinct shared-library filenames, so a single .NET process can register `HyperProxy` (for internal microservices) and `ImpersonateProxy` (for scraping external sites) simultaneously with zero symbol collisions.

### 1.3 Route B + `[TransportDefaults]`: Zero-Boilerplate Integration Without Touching `RestFetch.Core`
Earlier custom `IHttpClientProxy<TSelf, TResponse>` implementations (when `TResponse != HttpResponseMessage`) required manually writing `[ExceptionFactory<...>]`, `[Body<...>]`, `[Response<...>]`, and `[Retry(Predicate = ...)]` on every API method, or else `RF0026` was raised.
- **Decision**: Added the `[TransportDefaults]` attribute in `RestFetch.Common` ([TransportDefaultsAttribute.cs](../../src/RestFetch.Common/TransportDefaultsAttribute.cs)), letting each transport proxy class declare its own default handler suite.
- **Dual-mode deserializer support**: `RestFetch.SourceGenerator`'s `ModelExtractor` checks whether `ResponseDeserializer` exposes a nested-class suite isomorphic to `RestFetch.ResponseBodyDeserializer` (`Stream` / `PlainText` / `ByteArray` / `JsonNode` / `JsonDocument` / `Json` / `ApiResponse` / `AsyncEnumerable`).
  - When the full-suite mode matches, `Task<string>`, `Task<byte[]>`, `Task<T>`, `Task<ApiResponse<T>>`, `Task<Stream>`, and `IAsyncEnumerable<SseEvent<T>>` are all routed automatically with zero boilerplate, preserving `ResourceManager.Absolve` ownership hand-off semantics when returning `Stream`;
  - Otherwise, it falls back to a single `IResponseBodyDeserializer<TResponse>` type.
- **Result**: Switching to Hyper or Impersonate requires only a single attribute on the API class (`[HttpClientProxy<HyperProxy>]` or `[HttpClientProxy<ImpersonateProxy>]`). Both packages depend solely on `RestFetch.Common`, without modifying `RestFetch.Core`.

### 1.4 Dual-Track Execution: Zero-Copy Buffered vs Pull-Model Streaming
- The proxy layer inspects `context.ReturnTypeInfo.ReturnTypeKind`, cached by the source generator at compile time:
  - `Stream` / `SseEvent` / `SseItem` / `SseData` → passes `RF_FLAG_STREAMING`; Rust invokes the callback with a handle as soon as response headers arrive, and `Stream.ReadAsync` subsequently pulls chunks on demand via `rf_*_body_read` (naturally applying backpressure);
  - All other return types (JSON / text / `byte[]` / `ApiResponse<T>` / `Void`) → Rust collects and decompresses the body on a Tokio thread and exposes a read-only `ReadOnlySpan<byte>` pointing directly into Rust `Bytes` via `BodySpan`, letting STJ `Utf8JsonReader` **deserialize with zero managed copies**.

### 1.5 Generation-Tagged Handle Table and `oneshot` Exactly-Once Callbacks
The most insidious hazard in cross-language async FFI is **cancellation-race UAF (Use-After-Free) and dangling pinned-buffer writes**: if .NET immediately calls `MemoryHandle.Dispose()` or recycles the slot when `CancellationToken` fires while a Rust Tokio thread is concurrently writing read bytes into that pointer, the managed heap gets corrupted.
- **Invariants**:
  1. The managed side encodes a fixed slot index + `uint Generation` into a 64-bit `user_data` handle (zero `GCHandle` heap allocations), supporting O(1) reuse while detecting ABA issues;
  2. On the Rust side, every in-flight operation is paired with a `tokio::sync::oneshot::Sender<()>` stored in `Mutex<HashMap<u64, oneshot::Sender<()>>>` and raced against async I/O inside `tokio::select!`;
  3. **Single-release-point rule**: The .NET `CancellationToken` callback **only invokes `rf_*_cancel(client, op_id)` and never disposes `MemoryHandle` or recycles the slot early**. Only after Rust exits `tokio::select!` and deterministically drops the async Future does Rust guarantee invoking `on_complete` **exactly once**, at which point the callback disposes `MemoryHandle`, completes the `TaskCompletionSource`, and returns the slot.

### 1.6 Modern Keyed DI: `Add*` Override Semantics, Split-Brain Prevention, and `ScopedBaseAddress*Proxy`
Three design rules were established for DI extensions across `RestFetch.Extensions` and both native transport packages:
1. **`Add*` uniformly follows standard .NET Last-Write-Wins (override semantics); hidden `TryAdd*` is banned**:
   - The legacy implementation used `TryAddSingleton` for the API inside `AddRestFetchApi` while calling non-`Try` `services.AddHttpClient(name)`. Repeated registration (or overriding in tests via `ConfigureTestServices`) caused **configuration split-brain**: "old API instance + newly stacked `HttpClient` configuration".
   - After refactoring, each `AddRestFetchApi` / `AddKeyedRestFetchApi` call allocates a distinct `proxyKey` + `token` for atomic overrides. The `TryAddDefault*` naming is reserved strictly for explicitly idempotent fallback registrations (`TryAddDefaultHttpClientProxyService`, `TryAddDefaultHyperTransport`, `TryAddDefaultImpersonateTransport`).
2. **Use idiomatic BCL `object` keys**: Avoids overload ambiguity between `AddKeyed*<TApi, TApiImpl>(...)` and `AddKeyed*<TApiImpl, TTransportKey>(...)` in generic parameter positions.
3. **`ScopedBaseAddressHyperProxy` / `ScopedBaseAddressImpersonateProxy`**: Each Tokio runtime owns thread and connection pools and should be shared process-wide whenever possible. When multiple APIs share the same default or keyed transport instance while specifying different `baseAddress` values (or `configure` callbacks), DI automatically wraps a zero-overhead `ScopedBaseAddress*Proxy` view that isolates each API's `BaseAddress` without spawning extra Tokio runtimes.

### 1.7 String-Based `BrowserProfile` Contract and Multi-RID Single-Package Layout
- **Forward-compatible Profile ABI**: `wreq-util` ships 100+ browser profiles that evolve rapidly across releases. Using integer enum IDs in the C-ABI would break binary compatibility on any addition or removal. Instead, we pass `wreq-util`'s `emulation-serde` string names directly (e.g., `"chrome_149"`, `"firefox_151"`, `"safari_26.4"`, `"random"`, `"weighted_random"`), while the C# side exposes `readonly record struct BrowserProfile(string Name)` with strongly typed static properties for common profiles plus a `BrowserProfile.FromName(...)` escape hatch.
- **4-RID single `.nupkg` packaging**: Following the `SQLitePCLRaw` / `SkiaSharp` ecosystem convention, all four native shared libraries (`win-x64`, `linux-x64`, `linux-arm64`, `osx-arm64`) are packed together under `runtimes/{rid}/native/`. Before packing in CI, `-p:HyperRequireAllNativeRids=true` / `-p:ImpersonateRequireAllNativeRids=true` are enabled, and a verification script asserts that the `.nupkg` ZIP archive contains all 4 native artifacts.

---

## 2. Live Fingerprint Comparison Measurements and Offline Regression Suite

### 2.1 Live `https://tls.peet.ws/api/all` Comparison (2026-11-29)

On Windows x64 `.NET 11`, 6 client configurations were tested against the same live TLS/HTTP2 fingerprint probe endpoint:

| Client / Profile | Protocol & TLS | JA4 | Akamai HTTP/2 Fingerprint | GREASE | Cert Comp | ALPS | X25519MLKEM768 | Default Browser Header Count |
|---|---|---|---|---|---|---|---|---|
| `.NET 11 SocketsHttpHandler` (SChannel) | `h2` / TLS 1.2 | `t12d218h2_76e208dd3e22_2dae41c691ec` | `2:0;4:65535\|67043329\|0\|m,s,a,p` | ❌ | ❌ | ❌ | ❌ | 0 |
| `RestFetch.Transport.Hyper` (`rustls 0.23`) | `h2` / TLS 1.3 | `t13d1011h2_61a7ad8aa9b6_3fcd1a44f3e3` | `2:0;4:2097152;5:16384;6:16384\|5177345\|0\|m,s,a,p` | ❌ | ❌ | ❌ | ❌ | 0 |
| `Impersonate: Chrome 149` (Windows) | `h2` / TLS 1.3 | `t13d1516h2_8daaf6152771_d8a2da3f94cd` | `1:65536;2:0;4:6291456;6:262144\|15663105\|0\|m,a,s,p` (`52d84b11...`) | ✅ | ✅ | ✅ | ✅ | 11 (strict wire order) |
| `Impersonate: Edge 148` (Windows) | `h2` / TLS 1.3 | `t13d1516h2_8daaf6152771_d8a2da3f94cd` | `1:65536;2:0;4:6291456;6:262144\|15663105\|0\|m,a,s,p` (`52d84b11...`) | ✅ | ✅ | ✅ | ✅ | 11 (strict wire order) |
| `Impersonate: Firefox 151` (Linux) | `h2` / TLS 1.3 | `t13d1717h2_5b57614c22b0_3cbfd9057e0d` | `1:65536;2:0;4:131072;5:16384\|12517377\|0\|m,p,a,s` (`6ea73faa...`) | ❌ | ✅ | ❌ | ✅ | 9 (includes `te`/`priority`, no `sec-ch-ua`) |
| `Impersonate: Safari 26.4` (macOS) | `h2` / TLS 1.3 | `t13d2014h2_a09f3c656075_e42f34c56612` | `2:0;3:100;4:2097152;9:1\|10420225\|0\|m,s,a,p` (`c52879e4...`) | ✅ | ✅ | ❌ | ❌ | 8 (Safari pseudo-headers & header order) |

> Key observation: For `Chrome 149` and `Edge 148`, the JA3 hash changes on every handshake due to **BoringSSL TLS Extension Permutation**, while the sorted JA4 locks steadily onto real Chromium's `t13d1516h2_8daaf6152771_d8a2da3f94cd` and the Akamai H2 hash locks steadily onto `52d84b11737d980aef856699f885ca86`, matching modern Chromium behavior verbatim.

### 2.2 Offline Byte-Level TLS `ClientHello` Regression Test Suite
To avoid flaky CI runs caused by external probe services, [ImpersonateTransportTests.cs](../../src/RestFetch.Tests/ImpersonateTransportTests.cs) includes a **zero-external-dependency local TCP TLS record capture and RFC 5246/8446 `ClientHello` parser** (`OfflineTlsClientHelloMatchesExpectedBrowserFingerprintFeatures`):
- Starts an ephemeral loopback `TcpListener`, fires an HTTPS request at it, reads the initial raw TLS Record (`0x16`) + Handshake (`0x01`) bytes, and closes the connection immediately;
- Performs byte-level parsing of Cipher Suites, Extensions, Supported Groups (`0x000A`), Signature Algorithms (`0x000D`), ALPN (`0x0010`), Compress Certificate (`0x001B`), ALPS (`0x4469` / `0x44CD`), and GREASE sentinels (`0x?a?a`);
- Deterministically asserts:
  - `Chrome149`: GREASE + `X25519MLKEM768` (`0x11EC`) + CertComp + ALPS are all present, and two consecutive handshakes exhibit different extension orders (confirming extension permutation);
  - `Firefox151`: No GREASE, no ALPS, includes `X25519MLKEM768` + CertComp, with a cipher-suite list distinct from Chrome;
  - `Safari26Dot4`: Includes GREASE + CertComp, no ALPS, no `X25519MLKEM768`;
  - Produces clear, verifiable fingerprint differences compared against `BrowserProfile.None`.

---

## 3. Practical Development and CI Pitfalls

### 3.1 Pre-Populating ALPN in `hyper-rustls 0.27` Triggers a Runtime Panic
- **Symptom**: Initializing `HyperProxy` panicked immediately on the Rust side with `ALPN protocols should not be pre-defined` (`hyper-rustls/src/connector/builder.rs:61`). Fortunately, `std::panic::catch_unwind` at our C-ABI boundary caught the panic and converted it cleanly into an error code without crashing the CLR process.
- **Root Cause**: `hyper-rustls 0.27`'s `HttpsConnectorBuilder::new().with_tls_config(tls_config)` explicitly asserts that `rustls::ClientConfig.alpn_protocols` is empty so the builder's own `.enable_http1()` / `.enable_http2()` methods can populate ALPN, whereas we had pre-filled `["h2", "http/1.1"]` while constructing `ClientConfig`.
- **Solution**: Keep `ClientConfig.alpn_protocols` empty when passed to `HttpsConnectorBuilder` in [tls.rs](../../native/restfetch-hyper/src/tls.rs); clone it separately and populate ALPN according to `HttpVersionMode` only when building the `CONNECT`-tunnel `TlsConnector` in [proxy.rs](../../native/restfetch-hyper/src/proxy.rs).
- **Regression Safeguard**: All HTTPS / HTTP/2 scenarios in `HyperTransportTests` (including custom TLS configs and self-signed certificate tests).

### 3.2 Enabling `prefix-symbols` in `btls-sys` / BoringSSL Causes 568 Unresolved Symbols (`LNK2019`)
- **Symptom**: On the first build of `native/restfetch-impersonate` with `wreq`'s `prefix-symbols` feature enabled, the Windows MSVC linker failed with 568 `LNK2019: unresolved external symbol build_script_main_*` errors.
- **Root Cause**: `btls-sys`'s `prefix-symbols` mechanism relies on the **`go` toolchain** to rename all C symbols during BoringSSL compilation. Without `go` installed, the C side compiled unprefixed BoringSSL object files while Rust bindgen emitted `build_script_main_`-prefixed extern declarations, causing a link mismatch.
- **Solution**: Removed `prefix-symbols` from [native/restfetch-impersonate/Cargo.toml](../../native/restfetch-impersonate/Cargo.toml). Because our output is a standalone `cdylib` built with `strip = "symbols"`, internal BoringSSL symbols are never exported anyway, eliminating both the need for symbol prefixing and a `go` build dependency across all 4 CI platforms.
- **Regression Safeguard**: Full build-and-pack matrix in GitHub Actions `impersonate-transport.yml` across all 4 platforms (`win-x64` / `linux-x64` / `linux-arm64` / `osx-arm64`).

### 3.3 Dangling Pointer Risk from `Vec<u8>` Reallocation When Passing Response Headers Across FFI
- **Symptom / Hazard**: When iterating HTTP response headers, appending bytes into a `Vec<u8>` while simultaneously storing `&buf[start]` raw pointers in a `Vec<RfHeader>` causes UB as soon as a subsequent header triggers a `Vec<u8>` reallocation, dangling all previously recorded pointers.
- **Solution**: Standardized on a two-phase construction in both [native/restfetch-hyper/src/client.rs](../../native/restfetch-hyper/src/client.rs) and [native/restfetch-impersonate/src/client.rs](../../native/restfetch-impersonate/src/client.rs):
  1. Phase 1 only appends bytes to `Vec<u8>` and records offset 4-tuples `(name_off, name_len, val_off, val_len)`;
  2. Converts `Vec<u8>` into a fixed-address immutable heap allocation `Box<[u8]>`, then materializes `Box<[RfHeader]>` raw-pointer views once from the stable base pointer `base = header_arena.as_ptr()`. Both boxes are owned together by `RfResponse`, guaranteeing strictly aligned lifetimes.

### 3.4 `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` + `LibraryImportGenerator` Causes `CS0757`
- **Symptom**: The new project template enabled `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` by default in Debug. After a Debug build, `LibraryImportGenerator` wrote `GeneratedFiles/.../LibraryImports.g.cs` inside the project directory; a subsequent Release build (without `CompilerGeneratedFilesOutputPath` set) picked up those `.g.cs` files via the default SDK `Compile` glob as hand-written source, failing with `CS0757` (duplicate `LibraryImport` partial method definitions).
- **Solution**: Removed `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` from both transport `.csproj` files; enable it ad hoc via `-p:EmitCompilerGeneratedFiles=true` only when debugging generated output.

### 3.5 GitHub Actions `actions/upload-artifact` Single-File Path Flattening Trap
- **Symptom**: In the CI packaging matrix, if each OS job uploads a single native library path `path: ./native-stage/${{ matrix.rid }}/native/${{ matrix.lib }}`, `actions/upload-artifact` v4 strips the parent directory structure. When the downstream `pack-nupkg` job runs `download-artifact` (`merge-multiple: true`), all 4 shared libraries land flat in the same root directory, so NuGet packing cannot find `runtimes/{rid}/native/`.
- **Solution**: Consistently upload the root staging folder `path: ./native-stage` in [hyper-transport.yml](../../.github/workflows/hyper-transport.yml), [impersonate-transport.yml](../../.github/workflows/impersonate-transport.yml), and [release.yml](../../.github/workflows/release.yml), backed by `RequireAllNativeRids=true` and a ZIP-entry verification script.

### 3.6 Explicitly Referencing `Microsoft.Extensions.DependencyInjection.Abstractions` on .NET 11 Triggers `NU1510`
- **Symptom**: Under `.NET 11` SDK + `TreatWarningsAsErrors`, adding a direct `PackageReference` to `Microsoft.Extensions.DependencyInjection.Abstractions` triggers `NU1510` (the package is already provided transitively/by the framework and must not be declared redundantly).
- **Solution**: Removed the explicit reference. Both transport packages obtain full Keyed DI type support transitively with zero extra NuGet dependency bloat.

### 3.7 Omitting `async`/`await` in a Lambda Disposes the Proxy Early and Hangs Tests
- **Symptom**: When writing the offline TLS `ClientHello` regression test, the initial version wrote `CaptureClientHelloAsync(endpoint => { using var proxy = ...; return proxy.SendAsync(...); })`, which caused the test to hang indefinitely.
- **Root Cause**: A non-`async` lambda exits its scope before the returned `Task` completes, causing `using var proxy` to synchronously invoke `proxy.Dispose()` (tearing down the Tokio runtime and aborting the unsent connection), leaving the local `TcpListener.AcceptTcpClientAsync()` waiting forever for a TCP connection.
- **Solution**: Converted all passed callbacks to `async endpoint => { using var proxy = ...; await proxy.SendAsync(...); }` and added a defensive 10-second timeout `CancellationTokenSource` on the local capture socket so unit tests can never hang CI.

### 3.8 Cross-Native-Library Isolation Trap in CI Test Matrices
- **Symptom / Hazard**: If `ImpersonateTransportTests` directly references `HyperProxy` to compare "plain TLS vs browser TLS", local full-solution test runs pass, but `impersonate-transport.yml` (which stages only `restfetch_impersonate.*`) throws `DllNotFoundException` because `restfetch_hyper.*` is absent.
- **Solution**: Baseline comparisons in `ImpersonateTransportTests` uniformly use `BrowserProfile.None` from the same package, keeping the CI test matrices of `RestFetch.Transport.Hyper` and `RestFetch.Transport.Impersonate` completely decoupled with no cross-binary dependencies.

### 3.9 Other Minor Cleanups
- **Duplicate `webpki-roots` bundling**: `hyper-rustls` pulled in `webpki-roots 1.x` while our direct dependency pinned `0.26`, causing `Cargo.lock` to compile two copies of Mozilla's root certificate bundle → aligned directly to `webpki-roots = "1"`.
- **DI configuration delegates and `init`-only options properties**: `HyperClientOptions` initially used `init` setters, preventing assignment inside `Action<HyperClientOptions>` callbacks → changed to `{ get; set; }` (snapshotted once into the native `RfHyperClientConfig` struct during `HyperProxy` construction, immutable thereafter).
- **Zero-tolerance analyzer fixes**: `CA1517` (false positive suggesting `ReadOnlyMemory<byte>` when writing through a pinned `Memory<byte>.Pin()` pointer) was resolved by pinning on the `Stream.ReadAsync` side and passing `MemoryHandle`; `CA1707` (no underscores in identifiers) standardized `Safari17_6`, etc., to `Safari17Dot6`, `Safari26Dot4`, and `OkHttp4Dot12`.
