# 原生 Rust 传输层（Hyper / Impersonate）架构决策、指纹实测与踩坑记录

本文档系统记录从**评估 Rust `hyper` FFI 集成可行性**到完整交付 **`RestFetch.Transport.Hyper`** 与 **`RestFetch.Transport.Impersonate`**（含 `[TransportDefaults]`、现代 Keyed DI 覆盖语义重构、4-RID NuGet 打包矩阵、线上指纹实测与离线 TLS `ClientHello` 字节级回归测试）全过程的关键架构决策、数据依据、边缘情况与实战踩坑。

每条踩坑均给出**现象 → 根因 → 解决方案 → 回归测试/保障**，为后续维护原生传输层与 C-ABI 边界提供防回归基线。

---

## 一、关键架构决策与权衡

### 1.1 PoC 实测结论：为什么仍然做原生传输，但必须定位清楚
前期基准测试（详见 [Hyper-Transport-PoC-Report.md](./Hyper-Transport-PoC-Report.md)）在 Windows `.NET 11` 本地 loopback 上给出冷静数据：
- **优势明显**：托管堆分配相比 `SocketsHttpHandler` 降低 **66%–77%**（H1/H2 全路径）；32 并发 HTTP/2 下 Gen0 GC 次数降低 **75%**；带 Body 的 POST 场景快 **~10%**，32 并发 H1 快 **~2%**。
- **代价明确**：跨托管/非托管线程唤醒（Tokio worker → `UnmanagedCallersOnly` → `TaskCompletionSource` → .NET ThreadPool）存在约 **35–52 µs** 的固定 FFI 调度税；在亚毫秒级本机 loopback 小包 GET 上延迟劣于全内联在 CLR 内的 `SocketsHttpHandler`。
- **架构定位**：
  - 本地微延迟通信、常规服务端首选默认 `HttpClientProxy`（`SocketsHttpHandler`）；
  - **长 RTT / 高并发 HTTP/2 / 严格控 GC 尾延迟**，以及 **.NET BCL 无法提供的浏览器 TLS/HTTP2 指纹模拟（BoringSSL + GREASE + ALPS + Post-Quantum `X25519MLKEM768` + Akamai H2 帧序）**，正是原生 Rust 传输层的核心护城河。

### 1.2 方案 B 双包解耦：`RestFetch.Transport.Hyper` vs `RestFetch.Transport.Impersonate`
在评估浏览器指纹模拟时，对比了“单包通过 Cargo feature 切换 rustls/BoringSSL”（方案 A）与“双独立包”（方案 B），最终选定**方案 B**：

| 维度 | `RestFetch.Transport.Hyper` | `RestFetch.Transport.Impersonate` |
|---|---|---|
| 底层引擎 | 纯 Rust `hyper 1.x` + `rustls 0.23` (`ring`) | Rust `wreq 6` + `wreq-util 3` + **BoringSSL** |
| 构建依赖 | 仅 `cargo`（零 C++/CMake/Perl/NASM） | 需 `cmake`、`perl`、`clang/libclang`、`nasm` |
| 单 RID 体积（win-x64） | ~4.0 MB | ~7.7 MB |
| C-ABI 符号前缀 | `rf_hyper_*`（`restfetch_hyper`） | `rf_imp_*`（`restfetch_impersonate`） |
| 定位场景 | 轻量、零 C 工具链、低托管分配通用传输 | 反爬/风控指纹仿真（JA3/JA4/Akamai H2/Header 顺序）、SOCKS5/SOCKS5h、zstd、Cookie Store |

- **进程内共存**：两套原生库采用完全隔离的导出前缀（`rf_hyper_*` 与 `rf_imp_*`）与动态库文件名，同一 .NET 进程可同时注册 `HyperProxy`（打内部微服务）与 `ImpersonateProxy`（采集外部站点），零符号冲突。

### 1.3 Route B + `[TransportDefaults]`：零侵入 `RestFetch.Core` 的零样板接入
早期自定义 `IHttpClientProxy<TSelf, TResponse>`（当 `TResponse != HttpResponseMessage` 时）必须在每个 API 方法上手写 `[ExceptionFactory<...>]`、`[Body<...>]`、`[Response<...>]`、`[Retry(Predicate = ...)]`，否则触发 `RF0026`。
- **决策**：在 `RestFetch.Common` 新增 `[TransportDefaults]` 特性（[TransportDefaultsAttribute.cs](../../src/RestFetch.Common/TransportDefaultsAttribute.cs)），由传输代理类自身声明默认处理器套件。
- **双模式反序列化支持**：`RestFetch.SourceGenerator` 的 `ModelExtractor` 会检查 `ResponseDeserializer` 是否暴露与 `RestFetch.ResponseBodyDeserializer` 同构的嵌套类套件（`Stream` / `PlainText` / `ByteArray` / `JsonNode` / `JsonDocument` / `Json` / `ApiResponse` / `AsyncEnumerable`）。
  - 命中完整套件模式时，`Task<string>`、`Task<byte[]>`、`Task<T>`、`Task<ApiResponse<T>>`、`Task<Stream>`、`IAsyncEnumerable<SseEvent<T>>` 全部零样板自动路由，并保持 `Stream` 返回时的 `ResourceManager.Absolve` 所有权移交语义；
  - 否则回退为单类型 `IResponseBodyDeserializer<TResponse>`。
- **结果**：用户切换至 Hyper 或 Impersonate 只需在 API 类上加一行 `[HttpClientProxy<HyperProxy>]` 或 `[HttpClientProxy<ImpersonateProxy>]`，两包仅依赖 `RestFetch.Common`，完全不修改 `RestFetch.Core`。

### 1.4 缓冲零拷贝 vs 拉模式流式双轨执行
- 代理层直接检查源生成器在编译期缓存的 `context.ReturnTypeInfo.ReturnTypeKind`：
  - `Stream` / `SseEvent` / `SseItem` / `SseData` → 传递 `RF_FLAG_STREAMING`，Rust 侧收到响应头即回调返回句柄，后续由 `Stream.ReadAsync` 按需调用 `rf_*_body_read` 拉取数据块（天然带背压）；
  - 其余类型（JSON / 文本 / `byte[]` / `ApiResponse<T>` / `Void`）→ Rust 侧在 Tokio 线程内完成收集与解压缩，通过 `BodySpan` 直接暴露指向 Rust `Bytes` 的只读 `ReadOnlySpan<byte>`，STJ `Utf8JsonReader` **零托管拷贝直接反序列化**。

### 1.5 代际句柄表（Generation-Tagged Handle Table）与 `oneshot` 精确一次回调
跨语言异步 FFI 最隐蔽的风险是**取消竞态引发的 UAF（Use-After-Free）与悬空固定缓冲写入**：若 .NET 在 `CancellationToken` 触发时立即 `MemoryHandle.Dispose()` 或回收槽位，而 Rust Tokio 线程恰好同时向该指针写入读取到的字节，将直接破坏托管堆。
- **不变量**：
  1. 托管侧采用固定槽位 + `uint Generation` 组合的 64 位 `user_data` 句柄（无 `GCHandle` 堆分配），支持 O(1) 回收复用且可检测 ABA 问题；
  2. Rust 侧每个在途操作绑定 `tokio::sync::oneshot::Sender<()>`，存入 `Mutex<HashMap<u64, oneshot::Sender<()>>>`，在 `tokio::select!` 中竞争取消信号与异步 I/O；
  3. **唯一释放点法则**：.NET 侧 `CancellationToken` 回调**只调用 `rf_*_cancel(client, op_id)`，绝不释放 `MemoryHandle` 或提前回收槽位**；只有当 Rust 侧 `tokio::select!` 退出、异步 Future 已被确定性 `drop` 后，Rust 保证**精确调用一次** `on_complete` 回调，由回调统一释放 `MemoryHandle`、完成 `TaskCompletionSource` 并归还槽位。

### 1.6 现代 Keyed DI：`Add*` 覆盖语义、防脑裂与 `ScopedBaseAddress*Proxy`
针对 `RestFetch.Extensions` 与两套原生传输包的 DI 扩展，确立三条设计规范：
1. **`Add*` 一律采用 .NET 标准 Last-Write-Wins（覆盖语义），禁用隐蔽的 `TryAdd*`**：
   - 旧版在 `AddRestFetchApi` 内部用 `TryAddSingleton` 注册 API，同时调用无 `Try` 版本的 `services.AddHttpClient(name)`。若重复注册（或测试中使用 `ConfigureTestServices` 覆盖），会导致“旧 API 实例 + 新 `HttpClient` 配置叠加”的**配置脑裂（split-brain）**。
   - 重构后，每次 `AddRestFetchApi` / `AddKeyedRestFetchApi` 分配独立 `proxyKey` + `token`，彻底实现原子覆盖；仅对语义显式声明为幂等兜底的方法保留 `TryAddDefault*` 命名（`TryAddDefaultHttpClientProxyService`、`TryAddDefaultHyperTransport`、`TryAddDefaultImpersonateTransport`）。
2. **使用 BCL 惯用的 `object` 作为 Key**：避免泛型参数位置 `AddKeyed*<TApi, TApiImpl>(...)` 与 `AddKeyed*<TApiImpl, TTransportKey>(...)` 之间的重载二义性。
3. **`ScopedBaseAddressHyperProxy` / `ScopedBaseAddressImpersonateProxy`**：一个 Tokio runtime 维护线程池与连接池，应尽可能进程级共享。当多个 API 共享同一个默认或 Keyed 传输实例但各自指定了不同 `baseAddress`（或 `configure` 回调）时，DI 自动包一层零开销的 `ScopedBaseAddress*Proxy` 视图，隔离各自的 `BaseAddress` 而不额外启动 Tokio runtime。

### 1.7 字符串化 `BrowserProfile` 契约与多 RID 单包打包
- **前向兼容的 Profile ABI**：`wreq-util` 内置 100+ 浏览器 Profile 且随新版本快速演进。若 C-ABI 使用整型枚举 ID，任意增删都会破坏二进制兼容。改为直接透传 `wreq-util` 的 `emulation-serde` 字符串名（如 `"chrome_149"`、`"firefox_151"`、`"safari_26.4"`、`"random"`、`"weighted_random"`），C# 侧以 `readonly record struct BrowserProfile(string Name)` 提供强类型常用静态属性 + `BrowserProfile.FromName(...)` 逃生舱。
- **4-RID 单 `.nupkg` 打包**：遵循 `SQLitePCLRaw` / `SkiaSharp` 生态惯例，将 `win-x64`、`linux-x64`、`linux-arm64`、`osx-arm64` 四个原生动态库统一打包到 `runtimes/{rid}/native/`；CI 打包前开启 `-p:HyperRequireAllNativeRids=true` / `-p:ImpersonateRequireAllNativeRids=true`，并通过脚本校验 `.nupkg` Zip 条目完整包含全部 4 个原生产物。

---

## 二、真实指纹对比实测与离线回归套件

### 2.1 `https://tls.peet.ws/api/all` 线上实测对比（2026-11-29）

在 Windows x64 `.NET 11` 环境下，对 6 种客户端实测同一真实 TLS/HTTP2 指纹探测端点：

| 客户端 / 配置 | 协议 & TLS | JA4 | Akamai HTTP/2 指纹 | GREASE | Cert Comp | ALPS | X25519MLKEM768 | 默认浏览器头数量 |
|---|---|---|---|---|---|---|---|---|
| `.NET 11 SocketsHttpHandler` (SChannel) | `h2` / TLS 1.2 | `t12d218h2_76e208dd3e22_2dae41c691ec` | `2:0;4:65535\|67043329\|0\|m,s,a,p` | ❌ | ❌ | ❌ | ❌ | 0 |
| `RestFetch.Transport.Hyper` (`rustls 0.23`) | `h2` / TLS 1.3 | `t13d1011h2_61a7ad8aa9b6_3fcd1a44f3e3` | `2:0;4:2097152;5:16384;6:16384\|5177345\|0\|m,s,a,p` | ❌ | ❌ | ❌ | ❌ | 0 |
| `Impersonate: Chrome 149` (Windows) | `h2` / TLS 1.3 | `t13d1516h2_8daaf6152771_d8a2da3f94cd` | `1:65536;2:0;4:6291456;6:262144\|15663105\|0\|m,a,s,p` (`52d84b11...`) | ✅ | ✅ | ✅ | ✅ | 11（严格线序） |
| `Impersonate: Edge 148` (Windows) | `h2` / TLS 1.3 | `t13d1516h2_8daaf6152771_d8a2da3f94cd` | `1:65536;2:0;4:6291456;6:262144\|15663105\|0\|m,a,s,p` (`52d84b11...`) | ✅ | ✅ | ✅ | ✅ | 11（严格线序） |
| `Impersonate: Firefox 151` (Linux) | `h2` / TLS 1.3 | `t13d1717h2_5b57614c22b0_3cbfd9057e0d` | `1:65536;2:0;4:131072;5:16384\|12517377\|0\|m,p,a,s` (`6ea73faa...`) | ❌ | ✅ | ❌ | ✅ | 9（含 `te`/`priority`，无 `sec-ch-ua`） |
| `Impersonate: Safari 26.4` (macOS) | `h2` / TLS 1.3 | `t13d2014h2_a09f3c656075_e42f34c56612` | `2:0;3:100;4:2097152;9:1\|10420225\|0\|m,s,a,p` (`c52879e4...`) | ✅ | ✅ | ❌ | ❌ | 8（Safari 伪头与头顺序） |

> 关键观察：`Chrome 149` 与 `Edge 148` 每次握手的 JA3 哈希都会因 **BoringSSL TLS 扩展随机排列（Extension Permutation）** 而变化，同时排序后的 JA4 稳定锁定在真实 Chromium 的 `t13d1516h2_8daaf6152771_d8a2da3f94cd`、Akamai H2 哈希稳定锁定在 `52d84b11737d980aef856699f885ca86`，完全对齐现代 Chromium 行为。

### 2.2 离线 TLS `ClientHello` 字节级回归测试套件
为避免 CI 依赖外部公网探测站点导致偶发失败，在 [ImpersonateTransportTests.cs](../../src/RestFetch.Tests/ImpersonateTransportTests.cs) 中内置了 **0 外部依赖的本地 TCP TLS 记录抓包与 RFC 5246/8446 `ClientHello` 解析器**（`OfflineTlsClientHelloMatchesExpectedBrowserFingerprintFeatures`）：
- 在本地监听临时回环 `TcpListener`，向其发起 HTTPS 请求后读取首包原始 TLS Record (`0x16`) + Handshake (`0x01`) 字节流即刻关闭连接；
- 字节级解析 Cipher Suites、Extensions、Supported Groups（`0x000A`）、Signature Algorithms（`0x000D`）、ALPN（`0x0010`）、Compress Certificate（`0x001B`）、ALPS（`0x4469` / `0x44CD`）与 GREASE 哨兵值（`0x?a?a`）；
- 确定性断言：
  - `Chrome149`：GREASE + `X25519MLKEM768` (`0x11EC`) + CertComp + ALPS 全开启，且连续两次握手呈现不同扩展顺序（随机排列生效）；
  - `Firefox151`：无 GREASE、无 ALPS、含 `X25519MLKEM768` + CertComp，密码套件列表区别于 Chrome；
  - `Safari26Dot4`：含 GREASE + CertComp、无 ALPS、无 `X25519MLKEM768`；
  - 与 `BrowserProfile.None` 相比，指纹特征产生显著可验证差异。

---

## 三、开发与 CI 实战踩坑清单

### 3.1 `hyper-rustls 0.27` 预填 ALPN 触发运行时 Panic
- **现象**：初始化 `HyperProxy` 在 Rust 侧直接触发 panic：`ALPN protocols should not be pre-defined`（`hyper-rustls/src/connector/builder.rs:61`）。所幸我们的 C-ABI 边界用 `std::panic::catch_unwind` 兜住了 panic，安全转成错误码返回而未导致 CLR 进程崩溃。
- **根因**：`hyper-rustls 0.27` 的 `HttpsConnectorBuilder::new().with_tls_config(tls_config)` 显式断言传入的 `rustls::ClientConfig.alpn_protocols` 必须为空，由 builder 自身的 `.enable_http1()` / `.enable_http2()` 负责填充 ALPN；而我们在构造 `ClientConfig` 时提前写入了 `["h2", "http/1.1"]`。
- **方案**：在 [tls.rs](../../native/restfetch-hyper/src/tls.rs) 中保持传给 `HttpsConnectorBuilder` 的 `ClientConfig.alpn_protocols` 为空；仅在 [proxy.rs](../../native/restfetch-hyper/src/proxy.rs) 构造 `CONNECT` 隧道专用 `TlsConnector` 时单独 clone 并按 `HttpVersionMode` 填充 ALPN。
- **回归保障**：`HyperTransportTests` 全部 HTTPS / HTTP/2 场景（含自定义 TLS 配置与自签证书测试）。

### 3.2 `btls-sys` / BoringSSL 开启 `prefix-symbols` 引发 568 个链接缺失（`LNK2019`）
- **现象**：首次构建 `native/restfetch-impersonate` 时启用了 `wreq` 的 `prefix-symbols` feature，Windows MSVC 链接阶段爆出 568 个 `LNK2019: unresolved external symbol build_script_main_*` 错误。
- **根因**：`btls-sys` 的 `prefix-symbols` 机制依赖 **`go` 工具链** 在 BoringSSL 编译期重命名全部 C 符号；环境无 `go` 时，C 侧编译出了未加前缀的 BoringSSL 目标文件，但 Rust bindgen 却生成了带 `build_script_main_` 前缀的外部符号声明，导致链接失配。
- **方案**：在 [native/restfetch-impersonate/Cargo.toml](../../native/restfetch-impersonate/Cargo.toml) 中移除 `prefix-symbols`。因为我们的构建产物是独立的 `cdylib` 且开启了 `strip = "symbols"`，内部 BoringSSL 符号完全不对外导出，无须符号前缀，同时顺带消除了 4 平台 CI 对 `go` 的构建依赖。
- **回归保障**：GitHub Actions `impersonate-transport.yml` 4 平台（`win-x64` / `linux-x64` / `linux-arm64` / `osx-arm64`）全量编译打包测试。

### 3.3 响应头跨 FFI 传指针时的 `Vec<u8>` 扩容悬空风险
- **现象/隐患**：若在遍历 HTTP 响应头时，一边向 `Vec<u8>` 追加字节，一边立刻记录 `&buf[start]` 原始指针写入 `Vec<RfHeader>`，只要后续响应头触发 `Vec<u8>` 扩容重分配，前面所有头的指针全部悬空（UB）。
- **方案**：在 [native/restfetch-hyper/src/client.rs](../../native/restfetch-hyper/src/client.rs) 与 [native/restfetch-impersonate/src/client.rs](../../native/restfetch-impersonate/src/client.rs) 中统一采用两阶段构造：
  1. 第一阶段仅往 `Vec<u8>` 写入字节并记录 `(name_off, name_len, val_off, val_len)` 偏移四元组；
  2. 将 `Vec<u8>` 转为定长不可变堆块 `Box<[u8]>` 后，再基于固定基址 `base = header_arena.as_ptr()` 一次性物化 `Box<[RfHeader]>` 原始指针视图，且二者同属 `RfResponse` 结构体所有权管理，保证生命周期严格一致。

### 3.4 `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` 与 `LibraryImportGenerator` 导致 `CS0757`
- **现象**：新项目模板在 Debug 配置默认开启了 `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>`。首次 Debug 编译后，`LibraryImportGenerator` 在项目目录下写出 `GeneratedFiles/.../LibraryImports.g.cs`；随后执行 Release 编译（未设 `CompilerGeneratedFilesOutputPath`）时，SDK 默认 `Compile` glob 将这些生成的 `.g.cs` 当成手写源码再次编入，引发 `CS0757`（`LibraryImport` partial 方法重复定义）。
- **方案**：从两个传输层的 `.csproj` 中移除 `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>`，仅在排错时通过 CLI 临时参数 `-p:EmitCompilerGeneratedFiles=true` 启用。

### 3.5 GitHub Actions `actions/upload-artifact` 单文件上传路径扁平化陷阱
- **现象**：在 CI 打包矩阵中，若每个 OS job 上传单个原生库路径 `path: ./native-stage/${{ matrix.rid }}/native/${{ matrix.lib }}`，`actions/upload-artifact` v4 会剥离父级目录结构；后续 `pack-nupkg` job 执行 `download-artifact` (`merge-multiple: true`) 时，4 个动态库直接平铺到同一根目录，导致 NuGet 打包找不到 `runtimes/{rid}/native/` 目录。
- **方案**：在 [hyper-transport.yml](../../.github/workflows/hyper-transport.yml)、[impersonate-transport.yml](../../.github/workflows/impersonate-transport.yml) 与 [release.yml](../../.github/workflows/release.yml) 中统一上传根目录 `path: ./native-stage`，并配合 `RequireAllNativeRids=true` + Zip 条目校验脚本兜底。

### 3.6 .NET 11 显式引用 `Microsoft.Extensions.DependencyInjection.Abstractions` 触发 `NU1510`
- **现象**：在 `.NET 11` SDK + `TreatWarningsAsErrors` 环境下，直接添加 `Microsoft.Extensions.DependencyInjection.Abstractions` 的 `PackageReference` 会触发 `NU1510`（包已由框架/传递引用提供，不得冗余声明）。
- **方案**：移除该显式引用。两套传输包通过传递依赖直接获得完整 Keyed DI 类型支持，零额外 NuGet 依赖膨胀。

### 3.7 异步 Lambda 漏写 `async`/`await` 导致 `using` 提前释放代理并挂死测试
- **现象**：编写离线 TLS `ClientHello` 回归测试时，最初写成 `CaptureClientHelloAsync(endpoint => { using var proxy = ...; return proxy.SendAsync(...); })`，运行测试直接永久挂起。
- **根因**：非 `async` lambda 在返回未完成的 `Task` 之前就退出了作用域，`using var proxy` 立刻同步调用了 `proxy.Dispose()`（销毁底层 Tokio runtime 并中止未发出的连接），导致本地 `TcpListener.AcceptTcpClientAsync()` 永远等不到 TCP 连接。
- **方案**：将所有传入回调改为 `async endpoint => { using var proxy = ...; await proxy.SendAsync(...); }`，同时为本地抓包 socket 加上 10 秒超时 `CancellationTokenSource` 防御，杜绝单测挂死 CI。

### 3.8 CI 测试矩阵的跨原生库隔离陷阱
- **现象/隐患**：在 `ImpersonateTransportTests` 中如果为了对比“普通 TLS vs 浏览器 TLS”而直接引用 `HyperProxy`，本机全量构建测试可通过，但在 `impersonate-transport.yml`（仅暂存 `restfetch_impersonate.*`）中会因缺少 `restfetch_hyper.*` 抛出 `DllNotFoundException`。
- **方案**：`ImpersonateTransportTests` 的基线对比统一使用同包内的 `BrowserProfile.None`，保证 `RestFetch.Transport.Hyper` 与 `RestFetch.Transport.Impersonate` 的 CI 测试矩阵完全解耦、互不依赖对方原生二进制。

### 3.9 其他细节清理
- **`webpki-roots` 重复打包**：`hyper-rustls` 默认拉入 `webpki-roots 1.x` 而直接依赖写了 `0.26`，导致 `Cargo.lock` 同时编进两份 Mozilla 根证书表 → 统一对齐到 `webpki-roots = "1"`。
- **DI 委托与 `init`-only 选项属性**：`HyperClientOptions` 最初将属性设为 `init`，无法在 `Action<HyperClientOptions>` 回调内赋值 → 改为 `{ get; set; }`（在 `HyperProxy` 构造时一次性快照到原生 `RfHyperClientConfig` 结构体，运行期不可变）。
- **代码分析器零容忍**：`CA1517`（对 `Memory<byte>.Pin()` 指针写入误报建议改为 `ReadOnlyMemory<byte>`）通过在 `Stream.ReadAsync` 侧 `Pin()` 后传 `MemoryHandle` 解决；`CA1707`（标识符不允许下划线）将 `Safari17_6` 等属性统一规范为 `Safari17Dot6`、`Safari26Dot4`、`OkHttp4Dot12`。
