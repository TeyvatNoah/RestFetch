# 旧版 RestFetch 优良设计移植与基准验证报告

> 来源仓库：`C:\Codes\RestFetch`（历史实现）  
> 目标仓库：`c:\Users\al0rid4l\Desktop\RestFetch`（基线提交 `9aebb5f`，分支 `feat/port-legacy-merits` → 合并至 `next`）  
> 原则：**所有语义冲突一律以现行 `docs/zh-cn/HTTP请求库设计文档.md` 与现行 ADR 为准，绝不牺牲现有语义；所有性能优化与运行时改动均以 BenchmarkDotNet 实测数据确认收益或零回归。**

---

## 一、基准测试环境

| 项目 | 配置 |
|---|---|
| CPU | AMD Ryzen 7 9700X 3.79 GHz（1 CPU，4 物理核 / 4 逻辑核，Hyper-V） |
| OS | Windows 10 (10.0.19045.7846 / 22H2) |
| Runtime / SDK | .NET 11.0.0 (`11.0.26.53018`), .NET SDK 11.0.100, X64 RyuJIT x86-64-v4, Concurrent Workstation GC |
| BenchmarkDotNet | `v0.16.0-preview.2`（`DefaultJob` + `[MemoryDiagnoser]`，Release 优化构建，独立顺序执行无并发争抢） |

---

## 二、旧版可取之处移植清单与实测基准

### 1. Polly `ExecuteAsync` 零闭包静态 Lambda + `ValueTuple` 状态传递（重大热路径收益）

- **改动文件**：`src/RestFetch.Common/ResilienceContracts.cs`、`src/RestFetch.SourceGenerator/MethodEmitter.cs`（提交 `d8fbceb`）
- **改造内容**：
  - 将重试循环内可变字段（`AttemptNumber`、`BaseUrl`、`HadInitialHeaders`、`HeaderSnapshot`、`TimeoutOptions`）收纳至已有的单次请求堆对象 `AttemptExecutionState` 中。
  - 将生成代码中的 `__pipeline.ExecuteAsync(async (__pollyCtx) => { ... }, __rc)` 改为 `static async (__pollyCtx, __execState) => { ... }`，通过栈上 `ValueTuple` 传入 `(Client, __context, __attemptState, __attemptRm[, bodyParam])`，并对 `EmitSingleAttemptBody` 参数化外部引用变量。
- **底层机制收益（意外收获）**：
  - 原实现在 `else` 分支内捕获了 `__context`、`__timeoutOpts` 与 `this`，导致 C# 编译器在**方法入口处无条件提升（hoist）外层 `<>c__DisplayClass` 堆对象**——即使 `__pipeline is null`（零重试快速路径）也白白支付 ~72–80 B 堆分配。
  - 改为 `static async` 后，编译器不仅缓存了静态委托，还彻底消除了外层闭包提升，**同时优化了重试路径与非重试快速路径**。

#### `RetryHotPathBenchmark` 前后对比（`src/Benchmark/Benchmark.csproj`）

| Benchmark 方法 | 移植前 Mean | 移植后 Mean | 耗时变化 | 移植前 Allocated | 移植后 Allocated | 分配变化 | Gen0 变化 |
|---|---:|---:|---:|---:|---:|---:|---:|
| `NoRetryHttpClientProxy` | 618.7 ns ±6.05 | **603.3 ns** ±5.57 | **-2.5%** (-15.4 ns) | 1.63 KB | **1.55 KB** | **-4.9%** (~-80 B) | 0.0992 → 0.0944 |
| `WithRetryHttpClientProxy` | 803.1 ns ±5.65 | **794.3 ns** ±9.84 | **-1.1%** (-8.8 ns) | 1.80 KB | **1.70 KB** | **-5.6%** (~-102 B) | 0.1097 → 0.1030 |
| `NoRetryDirectProxy` | 434.7 ns ±2.99 | **426.4 ns** ±2.17 | **-1.9%** (-8.3 ns) | 1.20 KB | **1.13 KB** | **-5.8%** (~-72 B) | 0.0734 → 0.0687 |
| `WithRetryDirectProxy` | 661.0 ns ±3.27 | **648.3 ns** ±12.43 | **-1.9%** (-12.7 ns) | 1.38 KB | **1.27 KB** | **-8.0%** (~-112 B) | 0.0839 → 0.0772 |

**结论**：全部 4 个热路径场景耗时与堆分配**全面下降**，收益明确。

---

### 2. `JsonBody<T>(ReadOnlySpan<byte>)` 预编码 UTF-8 构造器（2.93× 提速）

- **改动文件**：`src/RestFetch.Core/JsonBody.cs`（提交 `aa99d1a`）
- **改造内容**：
  - 保留既有 `JsonBody(T value)` 延迟序列化路径与 `ArrayPool<byte>.Shared` 动态扩容机制，新增 `public JsonBody(ReadOnlySpan<byte> utf8Json)` 构造器：直接从 `ArrayPool<byte>.Shared` 租借最小所需缓冲区拷贝预编码 UTF-8 字节并置 `_serialized = true`，后续 `Create(...)` 与重试调用均直接零拷贝返回同一段 `ReadOnlyMemory<byte>`。

#### `PortingBenchmarks` 对比

| Benchmark 方法 | Mean | Error | StdDev | Allocated | 相对变化 |
|---|---:|---:|---:|---:|---:|
| `JsonBodyFromPocoCreate`（移植前） | 52.44 ns | 0.257 ns | 0.228 ns | 40 B | 基线 |
| `JsonBodyFromPocoCreate`（移植后） | 53.29 ns | 0.513 ns | 0.480 ns | 40 B | +0.85 ns（持平） |
| **`JsonBodyFromUtf8SpanCreate`**（新增预编码路径） | **18.17 ns** | **0.129 ns** | **0.121 ns** | **40 B** | **2.93× 提速 (-65.9%)** |

**结论**：既有 POCO 路径无退化，预编码 JSON 场景获得 **2.93× 延迟下降**。

---

### 3. `ResourceManager` 重入安全 + 基准驱动二次热路径调优

- **改动文件**：`src/RestFetch.Common/ResourceManager.cs`（提交 `aa99d1a`、`8f46985`）
- **改造内容**：
  - `DisposeAllCore()` 在释放前先快照 `_slot0..3` 与 `_overflow` 并清空 `_count = 0` / 槽位引用 / 分离 `_overflow`，防止某个资源的 `Dispose()` 回调重入 `Reset()` 或 `TakeOwnership()` 时引发重复释放或遍历修改异常。
  - **基准驱动调优过程**：初版（`aa99d1a`）在 BDN 实测中暴露出 +2.6 ns 回退（原因是 `Dispose()` 在 `Reset()` 之后空队列仍进入 `DisposeAllCore()`，且 `_overflow` 逐项调用 `RemoveAt`）。随后在 `8f46985` 中为 `Dispose()` / `DisposeOnError()` 增加 `if (_count == 0) return;` 快速路径，并将 `_overflow` 改为分离后 `CollectionsMarshal.AsSpan(overflow)` 逆序遍历（零边界重载、免 `Clear`），彻底消除了回退。

#### `PortingBenchmarks` 三阶段对比

| Benchmark 方法 | 移植前基线 | 初版（`aa99d1a`） | 调优后（`8f46985`） | 最终 Allocated | 最终对比基线 |
|---|---:|---:|---:|---:|---:|
| `ResourceManagerInline4Reset` | 14.52 ns ±0.048 | 17.21 ns ±0.137 | **15.04 ns** ±0.237 | 72 B（持平） | +0.52 ns（换取完全重入安全） |
| `ResourceManagerOverflow8Dispose` | 39.27 ns ±0.265 | 41.86 ns ±0.281 | **39.41 ns** ±0.247 | 160 B（持平） | +0.14 ns（99.9% CI 完全重叠，统计持平） |

**结论**：溢出路径与基线完全持平，内联路径仅 +0.52 ns 即可获得完整可重入安全与空队列零成本 `Dispose`。

---

### 4. `ResponseStream` 释放后状态守卫（标准 `System.IO.Stream` 契约合规）

- **改动文件**：`src/RestFetch.Common/ResponseStream.cs`（提交 `aa99d1a`）
- **改造内容**：
  - `CanRead` / `CanSeek` / `CanWrite` 在释放后返回 `false`（`Volatile.Read(ref _disposed) == 0 && _inner.Can*`）。
  - `Length` / `Position`（get/set）在释放后统一抛出 `ObjectDisposedException`。

#### `PortingBenchmarks` 对比

| Benchmark 方法 | 移植前 Mean | 移植后 Mean | Allocated | 变化 |
|---|---:|---:|---:|---:|
| `ResponseStreamReadAndDispose` | 11.62 ns ±0.103 | **12.49 ns** ±0.113 | 112 B（持平） | +0.87 ns（覆盖 `CanRead` + `Length` 两次状态校验，~0.4 ns/次） |

**结论**：以 < 1 ns、0 B 额外分配的极低代价，修复释放后访问 `CanRead`/`Length`/`Position` 的 `Stream` 契约合规性。

---

### 5. `RestFetchFileInfo.ContentType` 全传输层支持

- **改动文件**：
  - `src/RestFetch.Common/RestFetchFileInfo.cs`
  - `src/RestFetch.Core/RequestBodySerializer.cs`
  - `src/RestFetch.Transport.Hyper/HyperHandlers.cs`
  - `src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs`（提交 `aa99d1a`）
- **改造内容**：
  - `RestFetchFileInfo` 增加可选 `ContentType` 字段并保留既有 3 参构造器完全向后兼容，同步更新 `Equals`/`GetHashCode`。
  - 默认 `HttpClient` 传输（`RequestBodySerializer.MultipartFormData.AddFile`，含异常防泄漏 `try/catch`）以及 `Hyper` / `Impersonate` 自定义传输统一透传 `fileInfo.ContentType`（未指定时保留默认行为 / `application/octet-stream`）。
- **性能评估**：文件上传路径受磁盘/网络 I/O 主导；当 `ContentType` 为 `null` 时仅多一次 `string.IsNullOrEmpty` 判定（零分配）。

---

### 6. 源生成器嵌入式 `*Attribute.cs` 自动发现与 `RF9999` 未注册诊断兜底

- **改动文件**：`src/RestFetch.SourceGenerator/RestFetchSourceGenerator.cs`、`src/RestFetch.SourceGenerator/DiagnosticDescriptors.cs`（提交 `d8fbceb`）
- **改造内容**：
  - 以 `DiscoverEmbeddedAttributeResources()`（按 `RestFetch.*Attribute.cs` 前后缀过滤并 `StringComparer.Ordinal` 排序）替代手工维护的 19 项硬编码列表，防止未来新增 Attribute 遗漏注入。
  - 新增 `RF9999` (`UnregisteredDiagnostic`)，防止 `ModelExtractor` 发出未注册至 `s_descriptors` 的诊断 ID 时被静默吞掉。

#### `PortingBenchmarks` 对比（含 Slice 2 静态 Lambda 代码生成）

| Benchmark 方法 | 移植前 Mean | 移植后 Mean | 移植前 Allocated | 移植后 Allocated | 结论 |
|---|---:|---:|---:|---:|---:|
| `SourceGeneratorColdRun` | 1.693 ms ±16.35 µs | **1.712 ms** ±19.37 µs | 890,646 B | 891,926 B | 99.9% CI 重叠（`[1.677, 1.710]` vs `[1.693, 1.732]`），编译期无性能回归 |

---

### 7. 评估后决定**不移植**的项目

- **单方法错误时继续发射类骨架与 `ThrowNotSupported` Stub 方法**：
  - **原因**：现行架构将类型级与方法级诊断统一收敛在 `ApiGroupModel.Diagnostics` 中，遇到 Error 即停止发射，避免方法签名/返回类型本身非法时产生次生编译错误噪音；强行拆分需要大范围侵入 `ModelExtractor.cs`（~2500 行）并新增方法错误态模型，带来显著维护与增量缓存复杂度，且**没有任何运行时收益**。

---

## 三、补齐的未覆盖测试场景（+14 组测试，总计 156 → 170 全部通过）

全部测试严格遵循**现行版本文档语义**，拆分于两个独立测试文件并按 Release 构建（0 警告、0 错误）通过：

### 1. 运行时与 WebUtilities 覆盖（[`LegacyRuntimeCoverageTests.cs`](../../src/RestFetch.Tests/LegacyRuntimeCoverageTests.cs)，提交 `a9f6e29`）

| 对应缺口组 | 测试方法 | 覆盖场景 |
|---|---|---|
| 组 5（内置 Body 序列化器） | `RequestBodySerializersProduceExpectedContentAndHeaders` | `SystemString`、`ByteArray`、`ByteMemory`、`Form`（含 `null` 值与 URL 编码）、`JsonBuffered`（`JsonContext` 与反射回退均返回 `ByteArrayContent`）、`OctetStream` |
| 组 5 + 移植特性 | `MultipartFormDataSupportsMultipleFilesContentTypeAndPerAttemptReopen` | `MultipartFormData` 多文件、`RestFetchFileInfo.ContentType` 透传、模拟重试连续两次重新打开文件流 |
| 组 6 + 移植特性 | `ResponseStreamEnforcesDisposedStateIdempotenceAndOwnerCleanup` | `Dispose` / `DisposeAsync` 幂等、内层 `Dispose` 抛异常时外层 Owner 仍被释放、释放后 `CanRead`/`CanSeek`/`CanWrite` 为 `false` 且 `Length`/`Position` 抛 `ObjectDisposedException` |
| 组 6 | `ApiResponseSupportsValueEqualityAndWithExpression` | `ApiResponse<T>` 值相等性与 `with` 拷贝语义 |
| 组 6 + 移植特性 | `ResourceManagerAbsolveMiddleOverflowPreservesLifoAndHandlesReentrantReset` | 6 个资源跨越内联与溢出区 `Absolve` 中间项后的 LIFO 释放顺序、`Reset()` 期间重入 `Reset()` + `TakeOwnership()` 的安全性 |
| 组 7 | `DefaultExceptionFactoryHandlesSuccessAndErrorResponses` | 2xx 返回 `null`；非 2xx 返回 `RestFetchApiException` 各字段、`ResponseBody` 及消息格式 |
| 组 7 | `HttpClientProxyCoversCreateBaseAddressOptionsRequestOwnershipAndSharedHandler` | `Create(baseAddress)` 无尾部 `/`、运行时修改 `BaseAddress`、`Options` 透传至 `ApiContext.Options`、`SendAsync` 将 `HttpRequestMessage` 托管至 `ResourceManager`、`SharedHandler = true` vs `false` 释放语义 |
| 组 9 + 移植特性 | `JsonBodyPreEncodedCtorSse256KbTrickleAndSseEventConversionWork` | `JsonBody<T>(ReadOnlySpan<byte>)` 预编码构造器复用与幂等释放、256 KB 超大 SSE 载荷按 4 KB `TrickleStream` 跨缓冲重组、`SseEvent<string>` 隐式转换为 `SseEvent` |

### 2. 源生成器、钩子与响应式流覆盖（[`LegacyGeneratorCoverageTests.cs`](../../src/RestFetch.Tests/LegacyGeneratorCoverageTests.cs)，提交 `552e50d`）

| 对应缺口组 | 测试方法 | 覆盖场景 |
|---|---|---|
| 组 1 | `CustomParamSerializersRoleStackingAndValueOnlyQueryWorkEndToEnd` | 自定义 `IParamSerializer`（`UrlEncode = false`）、`IParamEncodeSerializer`（仅编码一次不二次编码）、非 `string` 返回类型（`int`）、内置 `[Param(UrlEncode = false)]`、`[Param][Header]` 与 `[Query][Header]` 角色叠加、`[Query(ValueOnly = true)]` 端到端拼装 |
| 组 2 | `IdGeneratorAndThreeLevelBaseAddressPrecedenceWork` | 类级与方法级 `[IdGenerator<T>]`、`[BaseAddress]` 完整三级优先级（方法 `[BaseAddress]` > 运行时 `Client.BaseAddress` > 类 `[BaseAddress]`） |
| 组 3 | `GenericInterfaceConstrainedNestedParamPathWorks` | 泛型方法 `[Param] T` 配合接口约束的嵌套成员路径（`where T : ILegacyBook`，`/books/{book.Bid}/{book.Author.Uid}`） |
| 组 4 | `TypedDynamicHeadersSerializeMediaTypesAndSkipNulls` | `MediaTypeHeaderValue` / `MediaTypeWithQualityHeaderValue` 动态头序列化及 `null` 跳过 |
| 组 8 | `FourHookExecutionOrderMatchesSuccessAndRetryExhaustedFailure` | 完整四钩子执行顺序：成功路径 `BeforeSend → AfterResponse → OnSuccess`；重试耗尽路径每次尝试执行 `BeforeSend → AfterResponse`、最终触发单次 `OnError` |
| 组 9 | `ObservableActiveSubscriptionDisposeCancelsWithoutErrorOrCompleted` | `IObservable<T>` 主动 `subscription.Dispose()` 取消流式读取，验证不再触发 `OnError` 与 `OnCompleted` |

---

## 四、分支提交清单

1. `aa99d1a` — `feat(runtime): harden ResourceManager reentrancy, ResponseStream state, file ContentType, and JsonBody utf8 ctor`
2. `d8fbceb` — `perf(source-generator): eliminate Polly closure allocation and auto-discover embedded attributes`
3. `8f46985` — `perf(runtime): fast-path empty ResourceManager dispose and span-iterate overflow`
4. `a9f6e29` — `test(runtime): port uncovered legacy runtime and WebUtilities test scenarios`
5. `552e50d` — `test(generator): port uncovered legacy generator, hook, and observable test scenarios`
6. 本报告提交 — `docs: add legacy porting and benchmark verification report`
