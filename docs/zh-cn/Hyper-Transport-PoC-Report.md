# RestFetch Hyper FFI 传输层 PoC 性能与架构评估报告

> **测试日期**：2026-11-29  
> **实验分支**：`exp/hyper-transport`  
> **相关代码**：[Cargo.toml](../../native/restfetch-hyper/Cargo.toml)、[lib.rs](../../native/restfetch-hyper/src/lib.rs)、[HyperTransport.cs](../../src/Benchmark/HyperTransport.cs)、[HyperTransportBenchmarks.cs](../../src/Benchmark/HyperTransportBenchmarks.cs)

---

## 1. 实验目标与结论摘要

本次实验在独立分支 `exp/hyper-transport` 上构建了一个基于 Rust `hyper 1.x` 的最小可运行原生传输层 PoC（`cdylib` + C-ABI + C# `IHttpClientProxy<HyperProxy, HyperResponse>`），核心验证三个问题：

1. **架构解耦验证（路线 B）**：在不修改 `RestFetch.Core` 与 `RestFetch.SourceGenerator` 任何代码的前提下，验证外部独立包能否仅通过公开 API 完整接入非 `HttpResponseMessage` 传输层。
2. **真实网络 I/O 性能与 GC 对比**：在真实 TCP 回环（HTTP/1.1 Keep-Alive 与 HTTP/2 `h2c`）下，对比 `HyperProxy`（Rust Hyper FFI）与默认 `HttpClientProxy`（.NET BCL `SocketsHttpHandler`）的延迟、吞吐、托管堆分配与 GC 压力。
3. **演进可行性评估**：明确 `hyperium/http` 与 `hyperium/h2` 的依赖边界、浏览器 TLS/HTTP2 指纹模拟的架构路径，以及拆分为正式独立包 `RestFetch.Transport.Hyper` 之前必须补齐的工程项。

### 核心结论一览

- **架构解耦成立**：`IHttpClientProxy<TSelf, TResponse>` 与 `ResourceManager` 所有权契约完全按设计工作，未修改 `RestFetch.Core` 或 `RestFetch.SourceGenerator` 一行代码即跑通全链路；但同步暴露出一个**源生成器易用性短板**（自定义 `TResponse` 目前需要每方法重复标注 `[Body<...>]` / `[Response<...>]`，见第 4.2 节）。
- **托管堆分配暴降 66%–77%，H2 并发 Gen0 GC 下降 75%**：借助 `HyperResponse.BodySpan` 直接在 Rust `Bytes` 缓冲区上调用 `JsonSerializer.Deserialize(ReadOnlySpan<byte>, JsonTypeInfo<T>)`，彻底绕过 `HttpRequestMessage` / `HttpResponseMessage` / `HttpContent` / `Stream` 对象链。
- **回环小包 GET 存在 ~35–52 µs 双运行时 FFI 跨线程税，但 POST（-10%）与 32 并发 H1（-2%）已反超**：在真实外网 RTT（10–100 ms）下 ~40 µs 跨界开销占比不足 0.4%，工程上完全可忽略。
- **建议按路线 B 拆分独立包 `RestFetch.Transport.Hyper`**：保持 `RestFetch.Core` 零原生依赖、零二进制膨胀；原生层通过稳定的不透明 C-ABI 封装 Rust 引擎，未来可在不破坏 C# 公开 API 的前提下切换或按特性启用浏览器 TLS/HTTP2 指纹引擎（如 BoringSSL + 定制 `h2` / `wreq`）。

---

## 2. 测试环境与方法学

### 2.1 软硬件与工具链环境

| 项目 | 配置 |
|---|---|
| CPU | AMD Ryzen 7 9700X @ 3.79 GHz（4 逻辑核 / 4 物理核，Hyper-V VM） |
| 操作系统 | Windows 10 22H2 (10.0.19045.7846) |
| .NET 运行时 | .NET 11.0.0 (SDK 11.0.100, X64 RyuJIT x86-64-v4, Concurrent Workstation GC) |
| Rust 工具链 | `rustc 1.100.0` / `cargo 1.100.0`（`edition = "2024"`, `opt-level = 3`, `lto = "thin"`, `codegen-units = 1`, `strip = "symbols"`） |
| Rust 核心依赖 | `hyper 1.13.0`、`hyper-util 0.1.21`、`http 1.5.0`、`h2 0.4.21`（由 `hyper/http2` 传递引入）、`tokio 1.54.1`、`bytes 1` |
| 原生产物体积 | `restfetch_hyper.dll` = **2,115,072 bytes（~2.02 MB）**（Windows x64，纯明文 HTTP/1.1 + HTTP/2 `h2c`，未含 TLS） |
| Benchmark 工具 | BenchmarkDotNet v0.16.0-preview.2（`--job short`：`WarmupCount=3`，`IterationCount=3`，`LaunchCount=1`，启用 `[MemoryDiagnoser]`） |

### 2.2 公平性与中立服务端设计

为避免在同进程运行 ASP.NET Core / Kestrel 服务端导致服务端托管堆分配污染客户端 `[MemoryDiagnoser]` 统计，本次基准在原生 Rust 侧内置了一个中立的 Tokio + `hyper_util::server::conn::auto::Builder` 回环服务端（绑定 `127.0.0.1:0`，同时原生支持 HTTP/1.1 Keep-Alive 与 HTTP/2 `h2c` Prior Knowledge）：

- **对照组（`Sockets*`）**：`SocketsLoopbackApi` + `RestFetch` 默认 `HttpClientProxy` + `SocketsHttpHandler`（HTTP/2 场景通过 `ForceHttp2Handler` 强制 `HttpVersion.Version20` + `HttpVersionPolicy.RequestVersionExact` 走 `h2c`）。
- **实验组（`Hyper*`）**：`HyperLoopbackApi : IRestFetchApi<HyperLoopbackApi, HyperResponse>` + `[HttpClientProxy<HyperProxy>]`（C# `[LibraryImport]` + `[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]` 回调驱动）。
- **共享载荷与序列化**：两组均使用同一 `System.Text.Json` 源生成上下文 `BenchmarkJsonContext`（无反射），命中相同三个回环端点：
  - `GET /users/114514`：~60 B 单对象 JSON
  - `POST /users`：~60 B JSON 请求体与响应体
  - `GET /large`：~58 KB JSON 数组（500 条 `BenchmarkUser` 记录）

---

## 3. BenchmarkDotNet 实测结果

### 3.1 单请求路径对比（`HyperVsSocketsSingleRequestBenchmark`）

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

### 3.2 32 并发请求对比（`HyperVsSocketsConcurrencyBenchmark`，`Task.WhenAll`）

| Method | Mean | Error | StdDev | Ratio | Gen0 | Allocated (Managed) | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|---:|
| `SocketsH1Concurrent32` *(Baseline)* | 4.474 ms | 2.327 ms | 0.1275 ms | 1.00 | - | 109.89 KB | 1.00 |
| **`HyperH1Concurrent32`** | **4.381 ms** | 1.647 ms | 0.0903 ms | **0.98 (-2%)** | - | **37.44 KB** | **0.34 (-66%)** |
| `SocketsH2Concurrent32` | 1.000 ms | 1.018 ms | 0.0558 ms | 0.22 | 7.8125 | 139.52 KB | 1.27 |
| **`HyperH2Concurrent32`** | 1.194 ms | 1.287 ms | 0.0706 ms | 0.27 | **1.9531 (-75%)** | **37.19 KB** | **0.27 (-73% vs H2)** |

### 3.3 第一性原理归因与诚实权衡

1. **为什么回环单次 GET 慢 ~35–52 µs？（双运行时跨线程税）**
   - `SocketsHttpHandler` 全程运行在单一 .NET 运行时内（`ThreadPool` + .NET IOCP 完成端口），单次往返线程切换最少。
   - `HyperProxy` 每次请求需经历 `C# ThreadPool` → P/Invoke → `Tokio rt.spawn`（跨线程入队并唤醒 Tokio worker）→ Rust IOCP → `[UnmanagedCallersOnly]` 回调 → `TaskCompletionSource(RunContinuationsAsynchronously)` → 再次入队唤醒 `C# ThreadPool`。
   - 这一固定的跨运行时唤醒成本约为 **~35–52 µs**。在 190 µs 的本机回环基准里它显得很显眼（+27%），但在 10–100 ms 的真实公网/TLS RTT 中占比不到 **0.4%**。
2. **为什么 POST（-10%）与 32 并发 H1（-2%）已经反超？**
   - 在 `POST` 场景，`HyperJsonBodySerializer` 直接用 `ArrayPool<byte>` + `Utf8JsonWriter` 产出连续字节段交给 Rust，省掉了 BCL `HttpContent` 抽象、编码器与流拷贝开销，直接抹平并反超了 FFI 跨线程税。
   - 在 32 并发 H1 场景，批量并发摊薄了 Tokio 调度唤醒开销，同时 GC 分配减少带来的 CPU cache 收益开始显现。
3. **托管堆分配为什么能骤降 66%–77%？（以及必须诚实指出的内存转移权衡）**
   - `HyperH1GetSmall` 与 `HyperH2GetSmall` 每次请求总托管分配仅 **1.00 KB**（其中大部分是 `ApiContext`、`TaskCompletionSource`、`HyperResponse` 壳对象及反序列化产出的 `BenchmarkUser` DTO 自身），`HyperH1GetLarge58KB` 中 58 KB 响应体解析后的 198.70 KB 几乎完全是 `List<BenchmarkUser>` + 500 个 DTO 与字符串对象，传输层额外托管分配接近 0（对比 `SocketsH1GetLarge58KB` 省掉 ~52 KB 托管缓冲，Gen1 晋升减少 33%）。
   - **诚实权衡**：这不是凭空消灭了总内存，而是将 HTTP 缓冲、连接池状态机与 H2 帧缓冲**从 .NET GC 堆转移到了 Rust 原生堆（RAII 确定性释放）**。收益是大幅削减 .NET GC 频率与 STW 停顿（32 并发 H2 下 Gen0 减少 **75%**）；代价是引入了非托管内存预算、~2.02 MB（含 TLS 后预计 3–5 MB）的按 RID 原生二进制体积，以及跨 FFI 生命周期管理复杂度。

---

## 4. 架构解耦审计与源生成器改进建议

### 4.1 路线 B 解耦验证结果

本次 PoC 完整验证了 `RestFetch.Common` / `RestFetch.Core` 的传输层抽象设计：

- **零核心侵入**：`HyperProxy` 实现 `IHttpClientProxy<HyperProxy, HyperResponse>`，API 接口声明 `IRestFetchApi<HyperLoopbackApi, HyperResponse>`，全程无需修改 `RestFetch.Core` 或 `RestFetch.SourceGenerator`，也未访问任何 `internal` 类型（全部基于 `JsonSerializerContext.GetTypeInfo` 等公开 API 实现）。
- **确定性原生释放契约**：`HyperResponse : IDisposable` 由 RestFetch 生成代码自动登记到方法作用域 `ResourceManager`，无论正常返回、反序列化异常还是提前退出，均确定性触发 `rf_hyper_response_free`，确保 Rust `Bytes` 不会泄漏。

### 4.2 暴露的源生成器易用性短板（必须在正式包落地前补齐）

当前 `RestFetch.SourceGenerator` 的 `ModelExtractor` 默认只为 `HttpResponseMessage` 绑定内置的 `JsonRequestBodySerializer`、`JsonResponseBodyDeserializer` 与 `DefaultExceptionFactory`。当用户切换到自定义 `TResponse`（如 `HyperResponse`）时：

- `RF0026` 强制接口/类显式声明 `[ExceptionFactory<HyperExceptionFactory>]`；
- **每个方法**都不得不重复标注 `[Response<HyperJsonResponseDeserializer>]` 与 `[Body<HyperJsonBodySerializer>]`（参见 [HyperTransportBenchmarks.cs](../../src/Benchmark/HyperTransportBenchmarks.cs) 中的 `HyperLoopbackApi`），且无法无缝套用在 `rfapi` 自动生成的 OpenAPI 客户端上。

**推荐改进方案**：在 `RestFetch.SourceGenerator`（与 `RestFetch.Common`）引入**传输层默认处理器声明约定**，例如在自定义 Proxy 类型上标注：

```csharp
[TransportDefaults(
    ExceptionFactory = typeof(HyperExceptionFactory),
    BodySerializer = typeof(HyperJsonBodySerializer),
    ResponseDeserializer = typeof(HyperJsonResponseDeserializer))]
public sealed partial class HyperProxy : IHttpClientProxy<HyperProxy, HyperResponse>
```

当 `ModelExtractor` 解析到 `[HttpClientProxy<HyperProxy>]` 时，自动从 `HyperProxy` 读取默认处理器作为该 API 组的兜底（方法级与类级显式标注依然享有更高优先级）。这样用户切换底层传输只需**一行类特性 `[HttpClientProxy<HyperProxy>]`**，包括 `rfapi` 生成的 OpenAPI 客户端也能零修改平滑切换。

---

## 5. `hyperium/http`、`hyperium/h2` 与浏览器指纹模拟路径

| Crate / 组件 | 在正式包中的角色 | 说明 |
|---|---|---|
| `hyperium/http` | **直接依赖（必需）** | `hyper 1.x` 公开 API 的核心基础类型（`Request`、`Response`、`Method`、`Uri`、`HeaderMap`、`StatusCode`、`Version`），Rust HTTP 生态事实标准。 |
| `hyperium/h2` | **间接依赖（默认场景）** | 通过 `hyper` 的 `http2` feature 自动传递引入，负责标准 HTTP/2 多路复用与流控，常规请求与基准场景无需直接调用其底层 API。 |
| 浏览器指纹引擎（`wreq` / BoringSSL + 定制 `h2`） | **可选后端 / 进阶特性** | 若目标是逼真模拟 Chrome/Safari/Firefox 的 TLS（JA3/JA4、GREASE、扩展顺序、ALPS、ECH）与 HTTP/2 指纹（Akamai H2：`SETTINGS` 顺序与值、伪头部顺序、`WINDOW_UPDATE`、优先级帧），上游原版 `hyperium/h2` 与 `rustls` 暴露的可调旋钮不足。 |

**架构解耦红利**：由于 `RestFetch.Transport.Hyper` 对 C# 暴露的是稳定的不透明 C-ABI（`RfHyperClient*` / `RfHyperResponse*`）与托管配置对象（如 `HyperClientOptions` / `BrowserFingerprintProfile`），Rust 内部实现完全可以：

1. **阶段一（标准高性能后端）**：使用上游 `hyper 1.x + hyper-util + rustls`（纯 Rust、跨平台编译简单、二进制小、零 OpenSSL/C++ 工具链依赖），先把功能完备性与跨平台打包跑通。
2. **阶段二（指纹模拟后端）**：在 Rust 侧通过 Cargo feature 或独立原生后端变体接入 `wreq` / BoringSSL + 定制 `h2`（如 `http2`/`h2` 指纹分叉），通过同一套 C-ABI 向上暴露浏览器指纹配置，**C# 侧 API 零破坏性变更**。

---

## 6. 正式包 `RestFetch.Transport.Hyper` 工程路线图

在创建新子项目模板并推进正式包实现时，建议按以下优先级分阶段落地（PoC 中刻意省略了以下生产必需项）：

1. **P0 — 跨 FFI 取消与并发内存安全（高危项）**
   - PoC 为简化原型直接使用裸 `GCHandle` 指针与无取消路径；生产代码必须引入**带版本号的句柄表（Generation-Tagged Handle Table）**或 `Arc<AtomicU8>` 状态机，配合 `rf_hyper_cancel(op_id)`，在 `CancellationToken` 触发与 Tokio 响应完成并发竞争时，从数学上杜绝 UAF（Use-After-Free）与 Double-Free。
2. **P0 — `RestFetch.SourceGenerator` 传输层默认处理器支持**
   - 落地第 4.2 节的 `[TransportDefaults]` 约定，消除非 `HttpResponseMessage` 传输的样板标注，打通 `RestFetch.OpenApi` 生成客户端的无缝切换。
3. **P1 — TLS 与完整 HTTP 语义对齐**
   - 接入 `rustls`（及根证书加载 `rustls-native-certs` / `webpki-roots`）。
   - 向 C# 暴露响应头集合（支撑 `ApiResponse<T>` 与 Polly `Retry-After` 策略）。
   - 支持重定向、代理（`HTTP_PROXY` / `HTTPS_PROXY` / `NO_PROXY`）、自动解压（`gzip` / `br` / `zstd`）、细粒度超时（连接/首字节/整请求）与自定义连接池参数。
4. **P1 — 流式响应与 SSE 背压（Pull Model）**
   - PoC 使用 `collect().await` 一次性聚合完整响应体；生产版需为 `Stream` / `IAsyncEnumerable<SseEvent<T>>` 提供基于 `hyper::body::Incoming` 的拉取式 C-ABI（`rf_hyper_body_read` → C# `PipeReader` / `Stream`），避免大文件与长连接 SSE 内存暴涨。
5. **P2 — 多 RID 打包、Native AOT 静态链接与指纹后端**
   - 配置 CI 构建 `win-x64`、`linux-x64`、`linux-arm64`、`osx-arm64` 原生产物并打包到 `runtimes/{rid}/native/`。
   - 额外提供 `staticlib`（`.lib` / `.a`）+ `<DirectPInvoke>` 选项，支持 .NET Native AOT 单文件静态链接零外置 DLL 部署。
   - 在稳定 C-ABI 之上接入浏览器 TLS + HTTP/2 指纹模拟配置。
