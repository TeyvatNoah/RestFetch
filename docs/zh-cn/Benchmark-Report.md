# RestFetch 性能与内存分配基准测试报告

> **测试日期**：2026-11-28  
> **基准代码**：[HttpPipelineBenchmarks.cs](../../src/Benchmark/HttpPipelineBenchmarks.cs)、[RefitBenchmarkApi.cs](../../src/Benchmark/RefitBenchmarkApi.cs)、[RestFetchBenchmarkApi.cs](../../src/Benchmark/RestFetchBenchmarkApi.cs)

---

## 1. 测试环境与方法学

### 1.1 软硬件环境

| 项目 | 配置 |
|---|---|
| CPU | AMD Ryzen 7 9700X @ 3.79 GHz（4 逻辑核 / 4 物理核，Hyper-V VM） |
| 内存 | 15.81 GB |
| 操作系统 | Windows 10 22H2 (10.0.19045.7846) |
| 运行时 | .NET 11.0.0 (SDK 11.0.100, X64 RyuJIT x86-64-v4, Concurrent Workstation GC) |
| Benchmark 工具 | BenchmarkDotNet v0.16.0-preview.2（`ShortRun`：`WarmupCount=3`，`IterationCount=3`，`LaunchCount=1`，启用 `[MemoryDiagnoser]`） |
| 对照框架 | **Refit 17.0.0** 纯源生成器模式（`RestService.ForGenerated<T>` + `-p:RefitRequireGeneratedRequests=true`，无任何反射回退） |

### 1.2 公平性与对照组设计

为消除网络 I/O 抖动、精准量化框架管线与序列化/反序列化本身的 CPU 与托管堆分配开销，所有 HTTP 对照组均共享同一零网络 I/O 内存 `StubHttpMessageHandler`（返回预编码 `ReadOnlyMemory<byte>` 包装的 `ReadOnlyMemoryContent`），并统一开启 `System.Text.Json` 源生成上下文 `BenchmarkJsonContext`：

1. **`RefitSourceGen`（Baseline）**：Refit 17.0.0 纯源生成器客户端（`RestService.ForGenerated<IRefitBenchmarkApi>(client, RefitSettings.ForJsonContext(BenchmarkJsonContext.Default))`）。
2. **`RestFetchHttpClientProxy`**：RestFetch 源生成客户端 + 默认 `HttpClientProxy`（走标准 BCL `HttpClient` / `HttpRequestMessage` 传输）。
3. **`RestFetchDirectProxy`**：RestFetch 源生成客户端 + 直连 `IHttpClientProxy`（绕过 `HttpRequestMessage`/`HttpClient`，用于拆分**框架自身开销**与 **BCL `HttpClient` 传输开销**）。
4. **`RawHttpClientSourceGen`**：手写最简 `HttpClient` + `HttpRequestMessage` + `JsonSerializer.DeserializeAsync(..., JsonTypeInfo<T>)`，代表 BCL `HttpClient` 路径的理论下限。

---

## 2. 核心路径性能与分配对比（优化后最终结果）

### 2.1 `GET /users/{id}` — 路径参数 + JSON 源生成反序列化

| Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|
| **RefitSourceGen** *(Baseline)* | 944.9 ns | 2.04 ns | 1.00 | 0.1297 | 2.13 KB | 1.00 |
| **RestFetchHttpClientProxy** | **658.6 ns** | 7.59 ns | **0.70** | 0.1087 | **1.78 KB** | **0.84** |
| **RestFetchDirectProxy** | **467.4 ns** | 0.79 ns | **0.49** | 0.0830 | **1.36 KB** | **0.64** |
| RawHttpClientSourceGen | 540.5 ns | 6.84 ns | 0.57 | 0.0849 | 1.40 KB | 0.66 |

- 相比 Refit 17.0.0 源生成器模式：**延迟降低 30%，堆分配减少 16%（-358 B）**。
- `RestFetchDirectProxy`（467 ns / 1.36 KB）在绕过 `HttpRequestMessage` 后，延迟与分配均低于裸 `HttpClient`（541 ns / 1.40 KB）。

---

### 2.2 `GET /users/{id}?page=&tag=&active=` + 静态/动态 Header

| Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|
| **RefitSourceGen** *(Baseline)* | 1,119.7 ns | 5.84 ns | 1.00 | 0.1431 | 2.36 KB | 1.00 |
| **RestFetchHttpClientProxy** | **811.4 ns** | 22.50 ns | **0.72** | 0.1135 | **1.86 KB** | **0.79** |
| **RestFetchDirectProxy** | **569.0 ns** | 3.49 ns | **0.51** | 0.0877 | **1.44 KB** | **0.61** |
| RawHttpClientSourceGen | 671.0 ns | 2.81 ns | 0.60 | 0.0992 | 1.63 KB | 0.69 |

- 相比 Refit 17.0.0 源生成器模式：**延迟降低 28%，堆分配减少 21%（-512 B）**。
- 得益于 `QueryStringBuilderWriter` 的栈上 `UrlEncoder` 编码与 `IQueryStringAppender<T>` 零中间字符串快速路径，URL + Query + 2 Headers 整条链路只比裸手写 `HttpClient` 多 **~236 B**。

---

### 2.3 `POST /users` — JSON 源生成请求体 + JSON 响应反序列化

| Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|
| **RefitSourceGen** *(Baseline)* | 1,096.1 ns | 5.18 ns | 1.00 | 0.1736 | 2.84 KB | 1.00 |
| **RestFetchHttpClientProxy** | **682.5 ns** | 17.43 ns | **0.62** | 0.1163 | **1.91 KB** | **0.67** |
| **RestFetchJsonBodyHttpClientProxy** | **797.7 ns** | 2.49 ns | **0.73** | 0.1297 | **2.13 KB** | **0.75** |
| **RestFetchDirectProxy** | **449.8 ns** | 3.59 ns | **0.41** | 0.0906 | **1.48 KB** | **0.52** |
| RawHttpClientSourceGen | 594.2 ns | 4.03 ns | 0.54 | 0.0944 | 1.55 KB | 0.54 |

- 相比 Refit 17.0.0 源生成器模式：
  - 普通 JSON 对象路径：**延迟降低 38%，堆分配减少 33%（-952 B）**。
  - `JsonBody<T>` 延迟池化体（支持重试无重复序列化）：**延迟降低 27%，堆分配减少 25%（-727 B）**。
- 纯静态路径 `/users` 命中编译期常量 URL 快速路径，**URL 拼接零堆分配**。

---

### 2.4 纯文本 (`GET /text/{id}`) 与无响应体 (`DELETE /users/{id}`) — 隔离 JSON 开销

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

- **Text 路径**：相比 Refit 17.0.0，**延迟降低 41%，堆分配暴降 68%（5,408 B → 1,704 B）**，且完全消除了 Refit 触发的 Gen1 晋升。
- **Void 路径**：`VoidRestFetchHttpClientProxy`（169.0 ns / 1,040 B）**延迟降低 49%，分配减少 26%**，延迟几乎与裸 `HttpClient`（163.0 ns）持平（仅 +6 ns）。
- **逐字节框架税核算**（`VoidRestFetchHttpClientProxy` 1,040 B vs `VoidRawHttpClient` 776 B = **+264 B**）：
  - `ApiContext`：~112 B
  - `HeaderCollection`（COW 共享静态模板）：~80 B
  - `ResourceManager`（4 内联槽位）：~72 B
  - 三项合计恰为 **~264 B**，即 RestFetch 完整生命周期/Hook/所有权契约的结构性下限，**无任何冗余中间集合、委托或反射分配**。

---

### 2.5 `[Retry(2)]` 零重试成功热路径（Polly v8 弹性管道增量开销）

| Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|
| **NoRetryHttpClientProxy** *(Baseline)* | 648.8 ns | 5.52 ns | 1.00 | 0.1087 | 1.78 KB | 1.00 |
| **WithRetryHttpClientProxy** | 862.5 ns | 28.80 ns | 1.33 | 0.1192 | 1.95 KB | 1.10 |
| NoRetryDirectProxy | 463.3 ns | 2.74 ns | 0.71 | 0.0830 | 1.36 KB | 0.76 |
| WithRetryDirectProxy | 669.7 ns | 1.70 ns | 1.03 | 0.0935 | 1.53 KB | 0.86 |

- 未配置重试/超时的方法走零配置快速路径，完全绕过 Polly 与 `ResilienceContextPool`。
- 开启 `[Retry(2)]` 后，首次成功热路径额外增加 **~206–214 ns、+176 B**（来源：尝试作用域 `ResourceManager` ~72 B、`AttemptExecutionState` ~40 B、Polly `ExecuteAsync` 异步闭包 ~64 B）。

---

### 2.6 SSE 流式解析（20 条 JSON 事件）vs BCL `System.Net.ServerSentEvents.SseParser`

| Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---:|---:|---:|---:|---:|---:|
| **BclSseParser20Events** *(Baseline)* | 4.396 μs | 0.0452 μs | 1.00 | 0.3052 | 5.05 KB | 1.00 |
| **RestFetchSseEventParserDirect20Events** | **6.052 μs** | 0.0537 μs | **1.38** | 0.2975 | **4.92 KB** | **0.98** |
| **RestFetchEndpointDirectProxy20Events** | 6.798 μs | 0.0407 μs | 1.55 | 0.3738 | 6.23 KB | 1.23 |
| **RestFetchEndpointHttpClientProxy20Events** | 7.093 μs | 0.0303 μs | 1.61 | 0.4044 | 6.65 KB | 1.32 |

- `RestFetch.WebUtilities.SseEventParser` 在支持**逐事件异常隔离 (`SseEventResult<T>`)、`retry` 跨消息持久化、UTF-8 BOM 剥离及零拷贝 `ReadOnlySequence<byte>` 多行拼接**的前提下，20 条事件仅分配 **4.92 KB，低于 BCL `SseParser` 的 5.05 KB（Alloc Ratio = 0.98）**。
- 耗时略高于 BCL `SseParser`（6.05 μs vs 4.40 μs，单条事件差 ~82 ns）主要源于 `PipeReader.Create(Stream)` 的管道分段调度与 `SseEventResult<T>` 异常保护边界；端到端 `HttpClientProxy` 完整端点仅额外增加 ~1.04 μs。

---

## 3. 本轮实测驱动的热点优化前后对比

基于首轮 Benchmark 暴露的分配与耗时热点，实施了 6 项精准优化（全部通过 58 个单元测试与 Native AOT 全裁剪冒烟验证）：

1. **`SseEventParser` SIMD 扫描与单层状态机**（[SseEventParser.cs](../../src/RestFetch.WebUtilities/SseEventParser.cs)、[ResponseBodyDeserializer.cs](../../src/RestFetch.Core/ResponseBodyDeserializer.cs)）：
   - 将逐字节扫描改为硬件向量化 `ReadOnlySpan<byte>.IndexOfAny` / `IndexOf` 与 `SequenceReader.TryAdvanceToAny`；
   - 单行 `data:` 零 `List` 分配、泛型值类型 `ISseProjector` 替代 `Func<>` 委托、重复 ASCII `event:` 字符串缓存复用；
   - 合并 `Stream` 与 `PipeReader` 为单层状态机，且 `ResponseBodyDeserializer.AsyncEnumerable` 在 `ReadAsStreamAsync` 同步完成时直接透传底层流（`leaveOpen: false`），砍掉 2 层冗余异步迭代器。
2. **`HeaderCollection` 静态只读前缀 Copy-on-Write + 2 槽内联**（[HeaderCollection.cs](../../src/RestFetch.Common/HeaderCollection.cs)、[ApiGroupScaffoldingEmitter.cs](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs)）：
   - 编译期生成 `static readonly HeaderEntry[]`，无冲突时零 `List`、零数组拷贝。
3. **纯静态 URL 编译期常量快路径 + `ISpanFormattable` 路径参数格式化**（[ApiGroupScaffoldingEmitter.cs](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs)、[IQueryStringAppender.cs](../../src/RestFetch.WebUtilities/IQueryStringAppender.cs)）：
   - 无占位符与 Query 的路由直接返回常量字符串；数值/Guid 等路径参数通过栈缓冲 `TryFormat` 写入，消灭 `Convert.ToString` 临时字符串分配。
4. **`JsonBody<T>` 线程本地复用 `PooledBufferWriter` + `Utf8JsonWriter`**（[JsonBody.cs](../../src/RestFetch.Core/JsonBody.cs)、[RequestBodySerializer.cs](../../src/RestFetch.Core/RequestBodySerializer.cs)）：
   - `[ThreadStatic]` 复用序列化器与缓冲区写入器（`finally` 重置为 `NullBufferWriter` 防内存滞留），改用 2 参 `MediaTypeHeaderValue("application/json", "utf-8")`。
5. **`ResponseBodyDeserializer` 去冗余包装 + `JsonOptionsCache` 默认选项快路径**（[ResponseBodyDeserializer.cs](../../src/RestFetch.Core/ResponseBodyDeserializer.cs)、[JsonOptionsCache.cs](../../src/RestFetch.Core/JsonOptionsCache.cs)）：
   - `PlainText.Parse` 直接返回 `ReadAsStringAsync` 消除多余 `async` 状态机；`Json.Parse` 增加 UTF-8 直读快路径绕过 `ReadFromJsonAsync` 额外包装；`JsonOptionsCache` 增加单层默认选项缓存表。
6. **`HttpClientProxy` 消除新建请求上的冗余 `Headers.Remove`**（[HttpClientProxy.cs](../../src/RestFetch.Common/HttpClientProxy.cs)）：
   - 仅在写入 `Content.Headers` 且 `IsOverride == true` 时才执行 `Remove`。

### 优化前后实测收益总览

| 路径（RestFetch） | 优化前 | 优化后 | 耗时变化 | 分配变化 |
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

## 4. 剩余优化空间评估（投入产出权衡）

| 方向 | 预估收益 | 复杂度 / 权衡 | 建议 |
|---|---|---|---|
| **Polly `ExecuteAsync` 静态 lambda + 值类型状态元组** | 重试路径省 ~64 B 闭包分配 | 中（需将方法体局部变量打包进 `ValueTuple` 并通过 `ref`/`class` 传递可变字段） | 可作为下一阶段重试专项优化 |
| **无 Hook/无自定义选项方法的 `ApiContext` 懒创建或对象池** | 常规路径省 ~112 B | 高（`ApiContext` 可逃逸至 `IExceptionFactory` / `IOnSuccess` / `IOnError` / 自定义 `IHttpClientProxy`，池化易引发 Use-After-Return） | **不建议**；以 ~112 B 换取绝对内存安全与 API 一致性 |
| **`SseEventParser` Stream 直读缓冲（绕过 `PipeReader`）** | 20 条事件再降 ~1.5 μs（追平或超越 BCL 4.4 μs） | 中（需单独维护 `ArrayPool<byte>` 环形/滑动缓冲状态机，增加跨段拼接复杂度） | 如 SSE 吞吐成为核心瓶颈（如本地高并发 AI Gateway），可优先实施 |
| **自定义零 `HttpRequestMessage` 传输层（如 Rust Hyper / FFI Proxy）** | 每请求直省 ~430–480 B & ~150–250 ns | RestFetch 架构已通过 `IHttpClientProxy<TSelf, TResponse>` 原生支持 | 已在 `DirectProxy` 基准中验证框架自身最低仅 ~61 ns / 608 B |

---

## 5. 复现命令

```bash
# 构建基准测试项目（强制验证 Refit 纯源生成模式，无反射回退）
dotnet build -c Release -p:RefitRequireGeneratedRequests=true src/Benchmark/Benchmark.csproj

# 运行全部 6 条核心路径基准测试
dotnet run -c Release --no-build --project src/Benchmark/Benchmark.csproj -- --anyCategories HttpPipeline --job Short --noOverwrite
```
