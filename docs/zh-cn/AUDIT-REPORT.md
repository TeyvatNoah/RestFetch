# RestFetch 文档语义与代码实现审查报告

> **审查日期**：2026-11-29  
> **审查范围**：`/docs` 全部设计文档、ADR `0001`–`0012`、`GLOSSARY.md`、`API.md` 与 `src/`、`native/` 全量实现代码。  
> **复现测试**：所有可单元测试复现的问题均已固化至 [`src/RestFetch.Tests/AuditReproTests.cs`](../../src/RestFetch.Tests/AuditReproTests.cs)（共 **38** 条独立回归用例）。  
> **当前处置状态（两轮均已闭环）**：
> - **第一轮处置（2026-11-29 已闭环）**：
>   - **第一类（旧文档未同步）**：`DOC-01`–`DOC-04`、`DOC-06`–`DOC-14` 已全部标注为**文档未同步**并完成文档对齐（提交 `6b4e278`）；
>   - **第二类（设计权衡拍板）**：`ISSUE-04` 确立为**形态 1**（`JsonContext` 仅作纯 AOT 元数据 `IJsonTypeInfoResolver`，并移除 `#if DEBUG WriteIndented = true` 分歧，提交 `d147a6b` / `c05f48b`）；`DOC-05` + `ISSUE-11` 取消 `Form` 自动路由并保留 `FileInfo`/`RestFetchFileInfo` 自动路由 `MultipartFormData`（提交 `6b4e278` / `1844f72`）；`ISSUE-20` 返回原始 `HttpResponseMessage` 时豁免请求对象与内容释放（提交 `1844f72`）；
>   - **第三类（全部 P0/P1/P2 代码缺陷）**：已分批修复完成（提交 `c7ac76b`、`564f03f`、`d147a6b`、`1844f72`、`47158fe`），第一轮回归测试 **150 / 150 通过**（提交 `ace5abf`），Release/Debug 构建 **0 Warning / 0 Error**。
> - **第二轮复查与处置（2026-11-30 已闭环）**：针对第一轮修复提交的逐行复核提出 `ISSUE-27`–`ISSUE-32`；经双方核验，其中 **2 处确认为审计误判并撤回**（`ISSUE-28` 与 `ISSUE-32.3` 后半句），其余全部实质问题（`ISSUE-27`、`29`、`30`、`31`、`32.1`、`32.2`、`32.3` 前半句）已修复闭环（提交 `272986d`、`1c50998`、`1bbe9dc`、`9d87546`），全量回归测试 **156 / 156 通过**（仅留 1 处 `[Retry(..., MaxDelay = 0)]` 编译期/运行时边界注记）。

---

## 总览

| 类别 | 数量 | 说明 |
|---|---:|---|
| 文档与规格内部矛盾 | **14** | 不同文档之间或同一文档前后对契约/语义/命名描述冲突，需作者/实现者统一单一真相源 |
| **P0** 严重缺陷（正确性 / 并发安全 / 崩溃 / 编译失败） | **9** | 取消传播失效、覆写 STJ 源生成选项、`[Retry(0)]` 崩溃、退避期未释放资源、无隐式 using 编译失败、FFI UAF/竞态等 |
| **P1** 核心功能缺陷与规格偏离 | **15** | `JsonBody` 忽略编码器/缩进、覆盖头未移除、尝试超时未覆盖 Hook、DI 漏传配置、Hyper/Impersonate 缺失重试隔离与 `Retry-After` 等 |
| **P2** 源生成器诊断缺口与边界问题 | **10** | 重复特性未拦截、超时范围诊断缺失、接口默认参数语法错误、空性/泛型边界遗漏、次要资源泄漏与裁剪开销 |

### 复现命令

```bash
# 确认原有 118 个测试全部绿色（未受影响）
dotnet test src/RestFetch.Tests/RestFetch.Tests.csproj -c Release --filter "FullyQualifiedName!~AuditReproTests"

# 运行全部 38 条审查回归测试（均已转绿）
dotnet test src/RestFetch.Tests/RestFetch.Tests.csproj -c Release --filter "FullyQualifiedName~AuditReproTests"
```

---

## 第一部分：文档与规格之间的内部矛盾点

以下矛盾点存在于仓库现有文档之间，实现者在修复代码或同步文档前需先明确最终语义标准。

### DOC-01：依赖注入扩展 `RestFetch.Extensions` 的注册语义与 API 形状彻底分叉
- **处置结论**：**文档未同步**（已同步旧文档，提交 `6b4e278`；另在 `d147a6b` 修复了 `TryAddDefaultHttpClientProxyService` 残留的 `KeyedService.AnyKey` 误用）。早期设计文档与 `IMPLEMENTATION-CHECKLIST.md` 停留在旧版 `TryAdd*` / 3 方法草案，未同步后续重构落地的 Last-Write-Wins 与 Keyed DI API（以 `API.md` 与当前实现为准）。
- **矛盾位置**：
  - `docs/zh-cn/HTTP请求库设计文档.md:2040-2078`、`docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:427-440`：
    - 规定全部使用 `TryAdd*`（先注册者赢）；
    - 仅有 3 个方法：`AddRestFetchApi<TApiImpl>`、`AddRestFetchApi<TApi, TApiImpl>`、`AddRestFetchApiService<TApiImpl>`；
    - Key 固定为 `typeof(TApiImpl)`；命名客户端名默认取 `typeof(TApiImpl).FullName`；明确去掉 `KeyedService.AnyKey` 兜底。
  - `docs/zh-cn/Native-Transports-Decisions-and-Pitfalls.md:52-58`、`API.md:521-602`：
    - 规定所有 `Add*` 一律采用 **Last-Write-Wins（覆盖语义）**，禁用隐蔽的 `TryAdd*`；
    - 移除了 `AddRestFetchApiService`，新增 `AddKeyedRestFetchApi`、`AddRestFetchApiWithProxy`、`AddKeyedHttpClientProxyService`、`TryAddDefaultHttpClientProxyService`，并在 `AddRestFetchApi` 增加 `options` 参数。
- **当前代码现状**：[`src/RestFetch.Extensions/RestFetchServiceCollectionExtensions.cs`](../../src/RestFetch.Extensions/RestFetchServiceCollectionExtensions.cs) 采用的是后者（Last-Write-Wins），但 `TryAddDefaultHttpClientProxyService`（`:197-203`）重新引入了 `KeyedService.AnyKey` 兜底，且默认命名客户端名为自增 `"RestFetch.HttpClient.N"` 而非 `typeof(TApiImpl).FullName`。

### DOC-02：`[Body]` 两个所有权开关的类型（三态枚举 vs `bool`）
- **处置结论**：**文档未同步**（已同步旧文档，提交 `6b4e278`）。早期设计文档与 `IMPLEMENTATION-CHECKLIST.md` 仍保留最初构想的三态枚举 `TakeOwnershipOfBody`，未同步实际采用的 `bool` + Roslyn `NamedArguments` 存在性判别方案（以 `API.md` 与 `BodyAttribute.cs` 为准）。
- **矛盾位置**：
  - `docs/zh-cn/HTTP请求库设计文档.md:1834`、`docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:32, 196`：明确声明因 Attribute 参数不支持 `bool?`，`TakeOwnershipOfArgument` / `TakeOwnershipOfSerializeResult` 必须使用三态枚举 `TakeOwnershipOfBody { Default, Take, Leave }`。
  - `API.md:152-153`：文档写成 `bool`（默认 `false`）。
- **当前代码现状**：[`src/RestFetch.SourceGenerator/BodyAttribute.cs:22, 25`](../../src/RestFetch.SourceGenerator/BodyAttribute.cs#L22-L25) 实际为 `bool`（通过 Roslyn `AttributeData.NamedArguments` 是否包含该键来模拟三态，可行但与设计文档/Checklist 冲突）。

### DOC-03：`IOnError.OnError` 的 `Exception` 参数可空性
- **处置结论**：**文档未同步**（已同步 `IMPLEMENTATION-CHECKLIST.md`，提交 `6b4e278`）。Checklist 条款未同步 `HookContracts.cs` 与设计文档/API 文档中的 `Exception? e` 签名。
- **矛盾位置**：
  - `docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:76`：验收条款明确要求 `IOnError.OnError(Exception e, ...)` **非可空**，“`IOnError` 实现里不需要写 null 判断”。
  - `docs/zh-cn/HTTP请求库设计文档.md:1265, 1285`、`API.md:448`：签名为 `Exception? e`。
- **当前代码现状**：[`src/RestFetch.Common/HookContracts.cs:122`](../../src/RestFetch.Common/HookContracts.cs#L122) 为 `Exception? e`。

### DOC-04：`[Query]` 是否允许类级标注
- **处置结论**：**文档未同步**（已同步 `IMPLEMENTATION-CHECKLIST.md`，提交 `6b4e278`）。Checklist 残留了早期废弃的“类型级 `[Query]`”描述，未同步设计文档与实现中“仅限参数级”的最终决策。
- **矛盾位置**：
  - `docs/zh-cn/HTTP请求库设计文档.md:412, 502`、`API.md:112`：明确规定 `[Query]` **只能修饰方法参数**（`AttributeTargets.Parameter`），禁止修饰类型以消除隐式绑定魔法。
  - `docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:342-347`：声称“类型级 `[Query]` 已完成”并记入测试。
- **当前代码现状**：[`src/RestFetch.SourceGenerator/QueryAttribute.cs:10`](../../src/RestFetch.SourceGenerator/QueryAttribute.cs#L10) 仅允许 `AttributeTargets.Parameter`（不支持类级）。

### DOC-05：`RequestBodySerializer.Form` 与 `MultipartFormData` 是否参与默认 `[Body]` 自动路由
- **处置结论**：**文档未同步 + 规则统一**（已同步文档与实现，提交 `6b4e278` / `1844f72`）。确认最终契约：**取消 `Form` 自动路由**（必须显式标注 `[Body<RequestBodySerializer.Form>]`），**保留 `FileInfo` / `RestFetchFileInfo` 及其集合自动路由至 `MultipartFormData`**；已同步更新 `API.md`、`HTTP请求库设计文档.md` 及 `ModelExtractor.cs`。
- **矛盾位置**：
  - `docs/zh-cn/HTTP请求库设计文档.md:654, 681`：`FileInfo`/`RestFetchFileInfo` 及其 `IEnumerable` 自动路由至 `MultipartFormData`；`Form` 节（`:535`）暗示显式指定，但 `:681` 又将其列为内置支持类型。
  - `API.md:405, 412`：表格明确写 `Form` 与 `MultipartFormData` 均“需显式指定”。
- **当前代码现状**：[`src/RestFetch.SourceGenerator/ModelExtractor.cs:1486-1490`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1486-L1490) 对两者**均做了自动路由**（并引发了 `Dictionary<string, string>` 被错误路由至 `Form` 导致 `CS8620` 的严重缺陷，见 `ISSUE-11`）。

### DOC-06：重试安全校验异常类型名称不一致
- **处置结论**：**文档未同步**（已同步设计文档与 `IMPLEMENTATION-CHECKLIST.md`，提交 `6b4e278`）。旧文档仍沿用早期拆分的两个异常名，未同步实际统一收敛后的 `RestFetchRetryException`（以 `API.md` 与 `Exceptions.cs` 为准）。
- **矛盾位置**：
  - `docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:24`、`docs/zh-cn/HTTP请求库设计文档.md:1996, 2005`：拆分为 `UnsafeRetryHTTPMethodException` 与 `UnsafeRetryHTTPRequestBodyException` 两个具体类型。
  - `API.md:516`：合并为单一类型 `RestFetchRetryException`。
- **当前代码现状**：[`src/RestFetch.Common/Exceptions.cs:70, 124-129`](../../src/RestFetch.Common/Exceptions.cs#L70) 只有 `RestFetchRetryException`。

### DOC-07：`DefaultExceptionFactory` 是否读取响应体
- **处置结论**：**文档未同步**（已同步 `IMPLEMENTATION-CHECKLIST.md`，提交 `6b4e278`）。Checklist 停留在早期“不读响应体”草案，未同步后续为诊断可读性改为异步读取错误响应体写入 `RestFetchApiException.ResponseBody` 的实现（以 `API.md` 与实现为准）。
- **矛盾位置**：
  - `docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:148`：明确要求“`DefaultExceptionFactory`：同步、不读响应体”。
  - `API.md:446`：“非 2xx 读取错误体并生成 `RestFetchApiException`”。
- **当前代码现状**：[`src/RestFetch.Core/DefaultExceptionFactory.cs:14-35`](../../src/RestFetch.Core/DefaultExceptionFactory.cs#L14-L35) 会异步读取完整响应体写入 `ResponseBody`。

### DOC-08：`ConfigureAwait` 开关的代码生成规范冲突
- **处置结论**：**文档未同步**（已同步 `Style-Conventions.md` 与 `IMPLEMENTATION-CHECKLIST.md`，提交 `6b4e278`）。确认为 `ConfigureAwait = true` 时直接生成裸 `await x`（不附加冗余 `.ConfigureAwait(true)` 后缀），与设计文档及 `MethodEmitter.cs` 保持一致。
- **矛盾位置**：
  - `docs/zh-cn/Style-Conventions.md:23`、`docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:458`：约定原样透传，即 `true` 生成 `.ConfigureAwait(true)`，“不再有‘`true` 表示不写后缀’的反向语义”。
  - `docs/zh-cn/HTTP请求库设计文档.md:607-620`：写明 `true` 时**不生成** `.ConfigureAwait(false)` 后缀。
- **当前代码现状**：[`src/RestFetch.SourceGenerator/MethodEmitter.cs:270, 582, 625, 692, 747, 768, 788, 1015, 1033`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L582) 为 `flag ? "" : ".ConfigureAwait(false)"`（未输出 `.ConfigureAwait(true)`）。

### DOC-09：`[Retry]` 退避属性名（`DelayBackoffType` vs `BackoffType`）
- **处置结论**：**文档未同步**（已修正设计文档，提交 `6b4e278`）。设计文档残留旧属性名 `DelayBackoffType`，未同步实际命名 `BackoffType`。
- **矛盾位置**：
  - `docs/zh-cn/HTTP请求库设计文档.md:1818`：写为 `DelayBackoffType`。
  - `API.md:200` 与 [`src/RestFetch.SourceGenerator/RetryAttribute.cs:18`](../../src/RestFetch.SourceGenerator/RetryAttribute.cs#L18)：实际成员名为 `BackoffType`。

### DOC-10：`[Body]` 抽象类参数限制（`ADR-0008` vs OpenAPI 实践）
- **处置结论**：**文档未同步**（已修订 `ADR-0008`，提交 `6b4e278`）。`ADR-0008` 未同步后来为支持多态 JSON 与 `JsonNode` 而放行 `[JsonPolymorphic]`/`[JsonDerivedType]`/`[JsonConverter]` 抽象基类的实现变更。
- **矛盾位置**：
  - `docs/zh-cn/adr/0008-body-serializer-contract.md:13`：一律禁止抽象基类作为 `[Body]`。
  - `docs/zh-cn/OpenApi-Edge-Cases-and-Pitfalls.md:120-122`：已放行 `JsonNode` 以及标注 `[JsonPolymorphic]`/`[JsonDerivedType]`/`[JsonConverter]` 的抽象基类，但 ADR-0008 未同步修订。

### DOC-11：`IStreamFactory` 与 `RestFetchFileInfo` 契约在文档与 Checklist 间不一致
- **处置结论**：**文档未同步**（已同步 `IMPLEMENTATION-CHECKLIST.md`，提交 `6b4e278`）。Checklist 停留在早期同步 `CreateStream()` 及多构造重载的草稿，未同步设计文档与实际代码中的异步 `CreateAsync(CancellationToken)` 契约。
- **矛盾位置**：
  - `docs/zh-cn/HTTP请求库设计文档.md:559-565, 632-652`、`docs/zh-cn/adr/0008-body-serializer-contract.md:12`：`IStreamFactory` 为异步方法 `ValueTask<Stream> CreateAsync(CancellationToken)`；`RestFetchFileInfo` 仅封装 `FileInfo`。
  - `docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:80, 105, 294, 418`：多处仍记录为同步 `CreateStream()`，且 `RestFetchFileInfo` 有 `Func<Stream>`/`byte[]`/`Stream` 重载。
- **当前代码现状**：与设计文档一致（`CreateAsync` + 仅封装 `FileInfo`）。

### DOC-12：编译期诊断码编号跨文档严重错位
- **处置结论**：**文档未同步**（已同步 `IMPLEMENTATION-CHECKLIST.md` 与 `OpenApi-Edge-Cases-and-Pitfalls.md`，提交 `6b4e278`）。两份过程文档沿用了早期重排前的诊断码编号，未同步 `DiagnosticDescriptors.cs` 与 `API.md` 的正式编号表。
- **矛盾位置**：
  - `docs/zh-cn/OpenApi-Edge-Cases-and-Pitfalls.md:55` 将重载弹性管道警告记为 `RF0024`；
  - `docs/zh-cn/IMPLEMENTATION-CHECKLIST.md` 中 `RF0006`/`RF0008`/`RF0009`/`RF0010`/`RF0017`/`RF0023`/`RF0024` 的含义与 [`src/RestFetch.SourceGenerator/DiagnosticDescriptors.cs`](../../src/RestFetch.SourceGenerator/DiagnosticDescriptors.cs) 及 `API.md:631-662` 大量错位（如 `RF0024` 实际是多父接口冲突，`RF0027` 才是重载警告）。

### DOC-13：多处设计文档残留已过时的旧描述与 TODO
- **处置结论**：**文档未同步**（已清理过时描述与 TODO，提交 `6b4e278`）。上述 5 处均系功能落地或底层实现演进（`DashMap` → `Mutex<HashMap>`、线程池钳制 `2..=4`、OpenAPI/SSE 完工等）后未及时回写对应文档。
- `docs/zh-cn/HTTP请求库设计文档.md:18, 488, 2081` 仍把已落地的 OpenAPI 与 SSE 流式解析器标为 `TODO`；
- `docs/zh-cn/HTTP请求库设计文档.md:1460` 仍残留“源生成器会将 `SkipNullableCheck` 传递到反序列化器”的旧措辞（与同文档 `:1369` 冲突）；
- `docs/zh-cn/HTTP请求库设计文档.md:1686` 仍写“`Url` 唯一可变字段”（与同文档 `:1638, 1674` 允许修改 `Headers` 冲突）；
- `docs/zh-cn/Native-Transports-Decisions-and-Pitfalls.md:49` 写 Rust 侧在途取消表为 `DashMap<u64, oneshot::Sender<()>>`，实际为 `Mutex<HashMap<u64, oneshot::Sender<()>>>`（`native/restfetch-hyper/src/client.rs:40`）；
- `API.md:695` 写 `WorkerThreads = 0` 表示“跟随逻辑核心数”，实际 Rust 实现将其钳制在 `2..=4`（`available_parallelism().clamp(2, 4)`，`native/restfetch-hyper/src/client.rs:201`）。

### DOC-14：所有内置响应反序列化器检查 `Content-Type` 的要求与 `PlainText` 204 语义
- **处置结论**：**文档未同步**（已同步设计文档，提交 `6b4e278`）。`PlainText` 面向任意文本/无头响应，设计意图本就不强校验 `Content-Type` 且在 204/304/空响应体时返回 `string.Empty`，此前设计文档缺少该例外说明，现已补齐。
- `docs/zh-cn/HTTP请求库设计文档.md:1511` 要求“所有内置反序列化器都应当检查 `Content-Type` Header”，但 `ResponseBodyDeserializer.PlainText` 不校验 `Content-Type`，且在 `204/304/ContentLength==0` 时返回 `string.Empty` 而非 `null`（与 `Json`/`JsonNode`/`JsonDocument` 返回 `null` 不同）。

---

## 第二部分：代码实现缺陷与语义偏离

---

### P0 — 严重缺陷（正确性 / 并发内存安全 / 崩溃 / 编译失败）

#### ISSUE-01：`Task<Stream>` / `Task<TResponse>` 释放 `__totalCts` 后未重置 `__effectiveCt`，导致调用方取消传播彻底失效
- **涉及位置**：[`src/RestFetch.SourceGenerator/MethodEmitter.cs:90-112`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L90-L112)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:1844`、`docs/zh-cn/adr/0006-total-timeout-at-entry.md:23`（建连成功后释放总超时计时器，后续阶段仅受调用方传入的 `CancellationToken` 控制）。
- **根因分析**：
  入口阶段（`:363`）将 `__effectiveCt = __totalCts.Token`。对于 `Task<Stream>` 和 `Task<TResponse>`，收到响应头后第 92 行执行 `__totalCts.Dispose(); __totalCts = null; __hasTotalTimeout = false;`，**但没有将 `__effectiveCt` 重置回 `callerCt`**。  
  `__totalCts.Dispose()` 会解除与 `callerCt` 的链接注册，导致后续的 `ExceptionFactory`（`:97`）、`ResponseBodyDeserializer.Stream.Parse`（`:109`）和 `OnSuccess`（`:105, :110`）拿到的 `__effectiveCt` **永久无法感知调用方取消**（且访问 `token.WaitHandle` 会抛 `ObjectDisposedException`）。
- **复现测试**：`AuditReproTests.Issue01TaskStreamWithTotalTimeoutPreservesCallerCancellationAfterHeaders`（实测 `ObservedCancelled == false`）。
- **建议修复**：在第 92 行释放 `__totalCts` 时同步写 `__effectiveCt = <callerCt>;`。

#### ISSUE-04：`RequestBodySerializer` 与 `ResponseBodyDeserializer` 在无全局选项时用 `DefaultAotOptions` 覆写了用户的 `[JsonSourceGenerationOptions]`
- **处置结论**：**文档未同步（按形态 1 拍板）+ 移除 `#if DEBUG` 缩进分歧 + 补齐原生传输 `MakeReadOnly()`**（提交 `c7ac76b` / `564f03f` / `d147a6b` / `c05f48b` / `ace5abf`）。经评审确认采用“裸 `JsonSerializerContext` 纯元数据提供者（`IJsonTypeInfoResolver`）”模式，所有命名/编码/转换器选项统一由运行时 `SerializerOptions`/`DeserializerOptions` 或内置 `DefaultAotOptions` 控制；已同步更新设计文档、`API.md` 及 `[Body]`/`[Response]` XML 注释，移除 `RequestBodySerializer.DefaultAotOptions` 中的 `#if DEBUG WriteIndented = true`，并在 `HyperHandlers`/`ImpersonateHandlers` 补齐只读冻结与缓存复用。
- **涉及位置**：
  - [`src/RestFetch.Core/RequestBodySerializer.cs:60-66`](../../src/RestFetch.Core/RequestBodySerializer.cs#L60-L66)
  - [`src/RestFetch.Core/ResponseBodyDeserializer.cs:77-83`](../../src/RestFetch.Core/ResponseBodyDeserializer.cs#L77-L83)
  - [`src/RestFetch.Core/JsonOptionsCache.cs:13-28, 49-58`](../../src/RestFetch.Core/JsonOptionsCache.cs#L13-L58)
  - [`src/RestFetch.Transport.Hyper/HyperHandlers.cs:68-114`](../../src/RestFetch.Transport.Hyper/HyperHandlers.cs#L68-L114)（反序列化侧同样中招，且 `Combine` 未 `MakeReadOnly()`）
  - [`src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs:66-112`](../../src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs#L66-L112)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:600, 1439-1444` 明确要求：“**未配置全局 `SerializerOptions`/`DeserializerOptions` 时直接复用 `jsonContext.Options`（零分配、遵循 `[JsonSourceGenerationOptions]`）**”。
- **根因分析**：
  当 `jsonContext is not null` 且 `userOptions is null` 时，代码并未返回 `jsonContext.Options`，而是通过 `JsonOptionsCache.GetForDefaultSerializer/Deserializer(jsonContext)` 克隆了 `DefaultAotOptions`（硬编码 `CamelCase`、`WhenWritingNull`、`IncludeFields = true`、12 个 `EmptyString*Converter` 以及 `#if DEBUG WriteIndented = true`），彻底覆盖掉用户 `JsonSerializerContext` 上的 `[JsonSourceGenerationOptions]`（例如 `SnakeCaseLower`、`DefaultIgnoreCondition.Never`）。  
  同时，Debug 与 Release 下因 `#if DEBUG WriteIndented = true`（`RequestBodySerializer.cs:26-28`）会导致请求体 JSON 字节流不同，对依赖 Body 字节签名的业务存在隐患。
- **复现测试**：`AuditReproTests.Issue04JsonContextSourceGenerationOptionsPreservedWhenNoGlobalOptions`（实测抛出 `JsonException: missing required properties including: 'firstName', 'optionalTag'`，未能按 `SnakeCaseLower` 反序列化）。
- **建议修复**：当 `userOptions is null` 且 `jsonContext is not null` 时直接返回 `jsonContext.Options`（如需在默认选项与 `jsonContext` 间协调，需明确约定是否保留用户 `JsonSourceGenerationOptions` 并对齐文档）。

#### ISSUE-07：`[Retry(0)]` 未翻译为 `Ignore = true`，在 `Build()` 阶段触发 Polly `ValidationException` 崩溃
- **涉及位置**：
  - [`src/RestFetch.SourceGenerator/ModelExtractor.cs:1814-1816, 1830-1832`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1814-L1832)
  - [`src/RestFetch.Core/ResilienceHelper.cs:103-146`](../../src/RestFetch.Core/ResilienceHelper.cs#L103-L146)
- **规范依据**：`docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:238, 318`（Polly 8.x 拒绝 `MaxRetryAttempts = 0`，因此 `[Retry(0)]` 应翻译为 `Ignore = true`；运行时 `MaxRetryAttempts < 1`、`Delay < 0`、`MaxDelay < Delay` 应在 `Build()` 校验抛 `ArgumentOutOfRangeException`）。
- **根因分析**：`ParseRetryAttribute` 将 `ctorMax == 0` 保留为 `MaxRetryAttempts = 0, Ignore = false`，直接传给 Polly `AddRetry`，导致 `Build()` 抛 `ValidationException: The field MaxRetryAttempts must be between 1 and 2147483647`。此外 `ResilienceHelper` 未校验负数 `Delay`/`MaxDelay`（负数 `MaxDelay` 被静默当作不限）。
- **复现测试**：`AuditReproTests.Issue07RetryZeroAttributeDisablesRetryWithoutValidationException`（实测抛 `ValidationException`）。

#### ISSUE-08：方法级 `[Retry]` 与运行时 `AddRetry`/`AddRetryFor` 错误合并继承了类级 `Predicate` 与 `OnRetry`
- **涉及位置**：
  - [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:300-305`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L300-L305)
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:444-446`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L444-L446)
  - [`src/RestFetch.Core/ResilienceHelper.cs:115-117`](../../src/RestFetch.Core/ResilienceHelper.cs#L115-L117)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:1874-1875`、“覆盖而非合并”；`docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:248-249`（方法级 `[Retry]` 存在时不再继承类级 `Predicate`/`OnRetry`；运行时配置胜出时不应回落到编译期 `Predicate`/`OnRetry`）。
- **根因分析**：
  `effPred = m.MethodRetry?.PredicateTypeName ?? group.ClassRetry?.PredicateTypeName ?? ...` 无条件回退到类级 `Predicate`/`OnRetry`；即使方法上写了 `[Retry(1, Delay = 0)]` 或运行时调用 `AddRetryFor("X", new RetryOptions<...>(MaxRetryAttempts: 1))`，编译期生成的泛型实参仍把类级 `Predicate`/`OnRetry` 传入了 `BuildMethodPipeline` 和前置 `ValidateHttpMethod`/`ValidateRequestBody`。
- **复现测试**：`AuditReproTests.Issue08MethodAndRuntimeRetryOverridesClassPredicateInsteadOfMerging`（实测 400 BadRequest 仍被类级 `AuditAlwaysRetryPredicate` 触发重试，`Actual: 2, Expected: 1`）。

#### ISSUE-09：失败尝试的中间资源未在退避延迟之前释放（违背 ADR-0002）
- **涉及位置**：
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:531-558`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L531-L558)
  - [`src/RestFetch.Core/ResilienceHelper.cs:144`](../../src/RestFetch.Core/ResilienceHelper.cs#L144)
- **规范依据**：`docs/zh-cn/adr/0002-resource-ownership-split-by-lifetime.md`、`docs/zh-cn/HTTP请求库设计文档.md:566, 2029-2030`（失败尝试的中间资源如 `IStreamFactory` / `FileInfo` 产出的 `Stream` / `HttpContent` 必须在 **`IOnRetry` 之后、退避延迟之前**释放并 `Reset()`，防止退避期间锁定文件句柄）。
- **根因分析**：
  当尝试返回可重试 HTTP 响应（如 `503` / `429` + `Retry-After: 30`）时，lambda 正常 `return __attemptResp;` 离开，未进入 `catch`，也未在 `OnRetry` 包装器内调用 `__attemptRm.Reset()`。结果 `__attemptRm.Reset()` 直到退避结束、下一次尝试进入 `if (__attemptNum++ > 0)` 时才执行；整个退避窗口内所有尝试级句柄全部未释放。
- **复现测试**：`AuditReproTests.Issue09AttemptScopeResourcesDisposedBeforeBackoffDelay`（实测进入 200ms 退避窗口 50ms 后，第 1 次尝试的 `Stream` 仍未 `Dispose`）。

#### ISSUE-11：`IsFormCollectionType` 误将 `Dictionary<string, string>` / `Dictionary<string, string?>` 路由至 `Form`，导致 JSON 请求错发表单且触发 `CS8620` 编译失败
- **涉及位置**：[`src/RestFetch.SourceGenerator/ModelExtractor.cs:1488-1490, 2250-2261`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1488-L1490)
- **规范依据**：`API.md:405`（`RequestBodySerializer.Form` 需显式指定）；且 OpenAPI `additionalProperties: { type: string }` 生成的 JSON 请求体签名正是 `[Body(JsonContext = ...)] Dictionary<string, string>`。
- **根因分析**：
  1. `IsFormCollectionType` 匹配所有实现了 `IEnumerable<KeyValuePair<string, string>>` 的类型（包含 `Dictionary<string, string>`、`Dictionary<string, string?>`、`IReadOnlyDictionary<string, string>` 等），导致即使显式指定了 `JsonContext`，运行时也被强行路由为 `application/x-www-form-urlencoded`；
  2. 更严重的是 `RequestBodySerializer.Form.Serialize` 形参为 `IEnumerable<KeyValuePair<string, string?>>?`，而 `KeyValuePair<string, string>` 与 `KeyValuePair<string, string?>` 不协变，当参数为 `Dictionary<string, string>` 时生成代码直接触发 `CS8620`（在 `TreatWarningsAsErrors` 下直接编译失败）。
- **复现测试**：
  - `AuditReproTests.Issue11aBodyNullableDictionaryWithJsonContextSerializesAsJsonNotForm`（实测 `Actual: "application/x-www-form-urlencoded"`）；
  - `AuditReproTests.Issue11bBodyNonNullableDictionaryStringStringCompilesWithoutCS8620`（实测生成代码报两条 `CS8620`）。

#### ISSUE-18g：未启用 `<ImplicitUsings>` 的项目使用 `[Query]` Appender 路径时，生成代码报 `CS1061` 编译失败
- **涉及位置**：[`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:624`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L624)
- **规范依据**：`AGENTS.md` & `docs/zh-cn/HTTP请求库设计文档.md:2087`（生成文件无 `using`，所有非基础类型与扩展调用必须完全限定或免 `using`）。
- **根因分析**：生成代码输出了 `"id".AsSpan()`，而 `MemoryExtensions.AsSpan` 是 `System` 命名空间的扩展方法。当用户项目禁用 `ImplicitUsings` 时，因生成的 `.g.cs` 无 `using System;`，编译器直接报 `CS1061: 'string' does not contain a definition for 'AsSpan'`。
- **复现测试**：`AuditReproTests.Issue18gQueryAppenderWithoutImplicitUsingsCompilesWithoutCS1061`（实测报 `CS1061`）。
- **建议修复**：改为 `global::System.MemoryExtensions.AsSpan(...)` 或直接传字符串字面量（C# 11+ 字符串可隐式转换为 `ReadOnlySpan<char>`）。

#### ISSUE-24（代码审查 — 高危并发/内存安全）：原生传输层 `Hyper` 与 `Impersonate` 存在 4 处 FFI 生命周期与异常边界隐患
- **涉及位置**：
  - [`src/RestFetch.Transport.Hyper/InflightOperationTable.cs:40-77, 97-138, 200-263`](../../src/RestFetch.Transport.Hyper/InflightOperationTable.cs#L40-L77)
  - [`src/RestFetch.Transport.Hyper/HyperProxy.cs:71-75, 206-220, 270-275`](../../src/RestFetch.Transport.Hyper/HyperProxy.cs#L206-L220)
  - [`src/RestFetch.Transport.Hyper/HyperResponse.cs:182-216`](../../src/RestFetch.Transport.Hyper/HyperResponse.cs#L182-L216)
  - [`native/restfetch-hyper/src/lib.rs:68-77`](../../native/restfetch-hyper/src/lib.rs#L68-L77)
  - （`src/RestFetch.Transport.Impersonate/` 与 `native/restfetch-impersonate/` 中对应的同构代码完全相同）
- **根因分析**（4 个具体缺陷）：
  1. **`AttachOpId` 与 `OnSendComplete` / `OnBodyReadComplete` 存在代际竞态**：在 `NativeMethods.Send` 返回 C# 并调用 `slot.AttachOpId(opId)` 之前，Tokio 线程可能已执行 `OnSendComplete` → `slot.ResetAndRecycle()`（`Generation++` 并入空闲栈）→ 被另一并发请求 `RentSendSlot` 复用。由于 `AttachOpId(opId)` **未验证 `Generation`**，会将旧请求的 `opId` 写入新请求槽位，导致后续取消错杀或丢失取消。
  2. **裸 `nint _client` 无引用计数保护，存在 Native Use-After-Free**：`HyperProxy.Dispose()` 直接调用 `NativeMethods.ClientDestroy(h)` 执行 `Box::from_raw` 释放 Rust 堆内存；此时若有并发线程已通过 `GetNativeHandleOrThrow()` 准备调用 `NativeMethods.Send` / `BodyRead`，或 `CancellationToken` 回调正在 `SendSlot.RequestCancel()` 中读取 `slot.ClientHandle` 调用 `NativeMethods.Cancel(client, opId)`，会解引用已释放的 Rust 指针导致 UB/进程崩溃。应使用 `SafeHandle`（`DangerousAddRef`/`DangerousRelease`）保护每次原生调用。
  3. **`[UnmanagedCallersOnly]` 回调内未包 `try/catch`**：`OnSendComplete` 第 252 行调用 `new HyperResponse(ownerProxy, respPtr)`，其构造函数（`HyperResponse.cs:28`）在 `ResponseView != RfOk` 时会 `throw new HyperTransportException(...)`。托管异常逃逸出 `[UnmanagedCallersOnly]` 跨原生帧边界将直接触发 CLR 致命崩溃（进程中止）。
  4. **`HyperResponse.ReadStreamChunkAsync` 异常路径泄漏 `MemoryHandle`**：第 194 行 `_owner.GetNativeHandleOrThrow()` 或第 195 行 `RentReadSlot` 若抛异常，调用方已 `buffer.Pin()` 传入的 `MemoryHandle pinned` 未在 `catch` 中释放，造成托管内存永久固定泄漏。

---

### P1 — 核心功能缺陷与规格偏离

#### ISSUE-02：动态头集合 `[Header] IEnumerable<KeyValuePair<string, string>>` 吞掉同名多值头
- **涉及位置**：[`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:746-755`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L746-L755)
- **根因分析**：生成代码对集合中的每一项调用 `__headers.Set(__hk, __hv)`。当集合自身携带多个同名头（如 `[("X-Tag","a"), ("X-Tag","b")]`）时，后者会把前者覆盖掉，而不是保留集合内多值或仅覆盖静态头。
- **复现测试**：`AuditReproTests.Issue02DynamicHeaderCollectionPreservesMultiValueHeaders`（实测仅收到 1 个值而非 2 个）。

#### ISSUE-03：`[BaseAddress("")]` 构造崩溃且静态路由跳过 `EnsureBaseAddress` 校验
- **涉及位置**：
  - [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:419-421, 445-451, 516-535`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L516-L535)
  - [`src/RestFetch.Common/HttpClientProxy.cs:17-28`](../../src/RestFetch.Common/HttpClientProxy.cs#L17-L28)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:202-207` 明确 `[BaseAddress("")]` 合法（用于运行时覆盖）。
- **根因分析**：
  1. 无参构造生成的 `HttpClientProxy.Create(CompileTimeBaseAddress)` 将 `""` 传入 `new Uri("", ...)`，立即抛出 `UriFormatException`；
  2. 纯静态路径快速路径（`ApiGroupScaffoldingEmitter.cs:516-535`）在 `m.MethodBaseAddress == ""`、`group.ClassBaseAddress == ""` 或 `Client.BaseAddress == ""` 时，直接拼接返回相对路径 `"/ping"`，完全跳过 `ThrowHelper.EnsureBaseAddress` 校验（而带占位符/Query 的路径第 546 行则会校验）。
- **复现测试**：`AuditReproTests.Issue03aEmptyBaseAddressAttributeCreateDoesNotThrowUriFormatException`（抛 `UriFormatException`）与 `AuditReproTests.Issue03bEmptyBaseAddressWithStaticRouteEnforcesEnsureBaseAddress`（未抛 `InvalidOperationException`）。

#### ISSUE-05：`JsonBody<T>` 与原生传输 JSON 序列化忽略 `Encoder`/`WriteIndented` 等 `JsonWriterOptions`
- **涉及位置**：
  - [`src/RestFetch.Core/JsonBody.cs:92, 108`](../../src/RestFetch.Core/JsonBody.cs#L92)
  - [`src/RestFetch.Transport.Hyper/HyperHandlers.cs:289, 302`](../../src/RestFetch.Transport.Hyper/HyperHandlers.cs#L289)
  - [`src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs:286, 299`](../../src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs#L286)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:596-600`、`docs/zh-cn/OpenApi-Edge-Cases-and-Pitfalls.md:107`。
- **根因分析**：`new Utf8JsonWriter(BufferWriter)` 始终采用默认 `JsonWriterOptions`，未透传 `options.Encoder`、`options.WriteIndented`、`options.MaxDepth`、`options.IndentCharacter`、`options.IndentSize`、`options.NewLine`。导致 CJK 中文被转义为 `\uXXXX` 且 `WriteIndented = true` 失效。  
  此外 `JsonBody<T>.Dispose()` 后 `_buffer` 置 `null` 但 `_serialized` 仍为 `true`、`_written > 0`，若误二次调用 `Create()` 会抛 `ArgumentOutOfRangeException` 而非 `ObjectDisposedException`。
- **复现测试**：`AuditReproTests.Issue05JsonBodyRespectsEncoderAndWriteIndentedOptions`（实测输出 `"\u4E2D\u6587\u54..."` 且无换行缩进）。

#### ISSUE-06：`HttpClientProxy.SendAsync` 写入请求头前遗漏 `msg.Headers.Remove(header.Key)`
- **涉及位置**：[`src/RestFetch.Common/HttpClientProxy.cs:75-93`](../../src/RestFetch.Common/HttpClientProxy.cs#L75-L93)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:867-875`。
- **根因分析**：代码仅在回退到 `msg.Content.Headers`（`:82-84`）时检查 `header.IsOverride` 并 `Remove`，对第 77 行的 `msg.Headers` 漏掉了 `if (header.IsOverride) msg.Headers.Remove(header.Key);`。因此若 `HeaderCollection` 中先前已存在同名条目（如通过 `Add` 添加），后续 `IsOverride = true` 的条目会追加成多值头而非覆盖。
- **复现测试**：`AuditReproTests.Issue06HttpClientProxyOverrideHeaderReplacesExistingRequestHeader`（实测 `Actual: ["first", "second"]`, `Expected: ["second"]`）。

#### ISSUE-10：`AttemptTimeout` 异常包装未覆盖请求体转换、`BeforeSend`、`AfterResponse`
- **涉及位置**：[`src/RestFetch.SourceGenerator/MethodEmitter.cs:624-756`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L624-L756)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:1843`（`AttemptTimeout` 覆盖单次重试尝试单元：请求体转换 → `BeforeSend` → `SendAsync` → `AfterResponse`）。
- **根因分析**：`__attemptCt` 虽传入了四者，但 `catch (OperationCanceledException) when (__attemptCts.IsCancellationRequested && !ctVar.IsCancellationRequested)` 仅包住了第 718–736 行的 `Client.SendAsync`。若 `AttemptTimeout` 在 `BeforeSend`、`IStreamFactory.CreateAsync`、`Serialize` 或 `AfterResponse` 期间超时，调用方拿到的是误导性的 `TaskCanceledException` 而非 `RestFetchTimeoutException { IsAttemptTimeout: true }`。
- **复现测试**：`AuditReproTests.Issue10AttemptTimeoutDuringBeforeSendThrowsRestFetchTimeoutException`（实测抛出 `TaskCanceledException`）。

#### ISSUE-12：`EmptyStringTo*Converter` 静默吞掉任意非法 token 且遇到对象/数组时不推进 `Utf8JsonReader`
- **涉及位置**：[`src/RestFetch.Core/EmptyStringConverters.cs:6-152`](../../src/RestFetch.Core/EmptyStringConverters.cs#L6-L152)
- **规范依据**：`API.md:432-433`（仅将空字符串 `""` 宽容反序列化为 `null`）。
- **根因分析**：`Read` 实现为 `reader.TokenType is JsonTokenType.Number ? reader.GetInt32() : null`（布尔版为 `True/False => ...; _ => null`）。对于非空非法字符串如 `"not-a-number"` 直接返回 `null` 而不抛 `JsonException`；遇到 `{...}` 或 `[...]` 时更未调用 `reader.Skip()`，导致后续 JSON 读取器状态错乱。
- **复现测试**：`AuditReproTests.Issue12EmptyStringToIntConverterThrowsOnInvalidNonEmptyStringAndObject`（实测 `"not-a-number"` 未抛异常返回 `null`）。

#### ISSUE-13：`SseEventParser` 解析超大 `retry:` 毫秒数抛出 `ArgumentOutOfRangeException` 炸断 SSE 流
- **涉及位置**：[`src/RestFetch.WebUtilities/SseEventParser.cs:421-423, 484-486, 598-650`](../../src/RestFetch.WebUtilities/SseEventParser.cs#L421-L423)
- **根因分析**：`TryParseAsciiMilliseconds*` 允许上界为 `long.MaxValue`（$\approx 9.22 \times 10^{18}$），但 `TimeSpan.FromMilliseconds(long)` 允许上界约为 `long.MaxValue / 10_000`（$\approx 9.22 \times 10^{14}$）。服务端下发 16–19 位数字的 `retry:` 字段会直接触发 `ArgumentOutOfRangeException` 并绕过 `OnSseEventError` 中断流。
- **复现测试**：`AuditReproTests.Issue13SseEventParserOversizedRetryFieldDoesNotThrowOverflowException`（实测抛出 `ArgumentOutOfRangeException: TimeSpan overflowed`）。

#### ISSUE-14：`SseEvent` / `SseEvent<T>` 相等性遗漏 `Retry`、`default(SseEvent).ToString()` 抛空引用且缺失隐式转换
- **涉及位置**：[`src/RestFetch.WebUtilities/SseEvent.cs:37, 40, 71, 78, 81`](../../src/RestFetch.WebUtilities/SseEvent.cs#L37-L81)
- **根因分析**：
  1. `GetHashCode()` 与 `operator ==` 只比较了 `(Data, Id, Event)`，漏掉公开字段 `Retry`；
  2. 非泛型 `SseEvent.ToString()` 写为 `Data.ToString()`，当 `default(SseEvent)`（`Data == null`）调用时抛 `NullReferenceException`；
  3. `docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:302, 473` 记载的 `SseEvent<string>` → `SseEvent` 隐式转换在当前源码中不存在。
- **复现测试**：`AuditReproTests.Issue14SseEventEqualityIncludesRetryAndDefaultToStringDoesNotThrow`。

#### ISSUE-15：`ParseSseEventJson<T>` 同步抛错位于生成代码 `try/catch` 之外，绕过 `IOnError` Hook
- **涉及位置**：
  - [`src/RestFetch.Core/ResponseBodyDeserializer.cs:403-433`](../../src/RestFetch.Core/ResponseBodyDeserializer.cs#L403-L433)（以及 `HyperResponseDeserializer.cs:356-382`、`ImpersonateResponseDeserializer.cs`）
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:244-247`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L244-L247)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:1255, 1576`（请求期间所有异常均应路由到 `IOnError`）。
- **根因分析**：`ParseSseEventJson<T>` 为非 `async` 方法，调用瞬间同步执行 `EnsureEventStream(resp)` 与 `ReadAsStreamAsync`；而生成代码第 244–246 行调用 `EmitStreamingDeserializerCall(...).GetAsyncEnumerator(__streamCt)` 位于 `try/catch` 块之外！遇到非 `text/event-stream` 响应（或自定义流式反序列化器同步抛错）时，异常完全绕过 `IOnError` 且 `__failed` 保持 `false`（此外 `streamTask.IsCompletedSuccessfully` 分支若外层不迭代将泄漏已打开的 `Stream`）。
- **复现测试**：`AuditReproTests.Issue15SseEventJsonWrongContentTypeInvokesOnErrorHook`（实测 `OnError` 未被调用）。

#### ISSUE-16：`IObservable<T>` 丢弃方法级 `CancellationToken`，且 `AsyncEnumerableObservable<T>` 存在 CTS 泄漏与并发 `Dispose` 竞态
- **涉及位置**：
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:138-146`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L138-L146)
  - [`src/RestFetch.Common/ResponseStream.cs:133-182`](../../src/RestFetch.Common/ResponseStream.cs#L133-L182)
- **根因分析**：
  1. `MethodEmitter` 生成 `AsyncEnumerableObservable<T>` 时未把方法签名上的 `callerCt` 传入并链接（与 `SingleUseAsyncEnumerable<T>` 不一致），导致调用方取消 `ct` 完全无法中断请求；
  2. `AsyncEnumerableObservable<T>.PumpAsync` 缺少 `finally` 释放 `cts`（正常完成或异常终止且订阅者未 `Dispose` 时永久泄漏 `cts`）；而 `Subscription.Dispose()` 在 `_cts.Cancel()` 后立刻 `_cts.Dispose()`，与正在运行的 `PumpAsync` 并发使用 `token` 存在 `ObjectDisposedException` 竞态。
- **复现测试**：`AuditReproTests.Issue16ObservableMethodRespectsMethodCancellationToken`（实测取消 `ct` 后底层请求 300ms 内未被取消而超时）。

#### ISSUE-17：`RestFetch.Extensions` 漏传 `CompletionOption`、`HttpClientProxyCommonOptions` 无法外部实例化、且重新引入 `AnyKey`
- **涉及位置**：
  - [`src/RestFetch.Extensions/RestFetchServiceCollectionExtensions.cs:24-37, 197-203`](../../src/RestFetch.Extensions/RestFetchServiceCollectionExtensions.cs#L24-L37)
  - [`src/RestFetch.Common/HttpClientProxyOptions.cs:8-12`](../../src/RestFetch.Common/HttpClientProxyOptions.cs#L8-L12)
- **根因分析**：
  1. `CreateHttpClientProxy` 只转发了 `SerializerOptions` 和 `DeserializerOptions`，遗漏了 `CompletionOption`；
  2. `HttpClientProxyOptions.HttpClientProxyCommonOptions` 为 `closed class`（不可在外部直接 `new`），导致 `AddRestFetchApi(..., HttpClientProxyCommonOptions? options)` 的调用方无法正常构造实参，只能强行构造无意义的 `HttpClientProxyFactoryOptions(() => null!)`；
  3. `TryAddDefaultHttpClientProxyService` 使用 `KeyedService.AnyKey`，使拼错 `proxyKey` 的 `AddRestFetchApiWithProxy` 静默回落而不报错。
- **复现测试**：`AuditReproTests.Issue17DiCompletionOptionIsForwardedToHttpClientProxy`（实测 `Expected: ResponseContentRead, Actual: ResponseHeadersRead`）。

#### ISSUE-19：`Hyper` 与 `Impersonate` 传输层默认处理器缺失 Hook 异常隔离、`Retry-After` 接线与 `JsonBody<T>`/`FileInfo` 支持
- **涉及位置**：
  - [`src/RestFetch.Transport.Hyper/HyperHandlers.cs:164-284`](../../src/RestFetch.Transport.Hyper/HyperHandlers.cs#L164-L284)
  - [`src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs:162-282`](../../src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs#L162-L282)
  - [`src/RestFetch.Core/ResilienceHelper.cs:118-121`](../../src/RestFetch.Core/ResilienceHelper.cs#L118-L121)
- **根因分析**：
  1. `HyperRetryPredicate` 与 `ImpersonateRetryPredicate` 的 `CreateShouldHandle` 未检查 `ResilienceHelper.AttemptStateKey` 的 `state.InTransport`，导致 `BeforeSend`/`AfterResponse`/序列化器抛出的 `HttpRequestException`/`TimeoutException` 被错误重试；
  2. `ResilienceHelper.cs:118-121` 仅硬编码为 `HttpResponseMessage` 接线 `ExtractHttpRetryAfter`，从未为 `HyperResponse`/`ImpersonateResponse` 接线 `ExtractRetryAfter`（二者均为死代码），违背 ADR-0005 与 `API.md:674`；
  3. `HyperRequestBodySerializer` / `ImpersonateRequestBodySerializer` 未处理 `JsonBody<T>` 与 `FileInfo`/`RestFetchFileInfo`（会被当作普通 POCO 走 JSON 序列化发送 `{}` 等无效负载）。
- **复现测试**：
  - `AuditReproTests.Issue19aHyperRetryPredicateIsolatesNonTransportHookException`（实测 `InTransport == false` 仍返回 `true`）；
  - `AuditReproTests.Issue19bHyperTransportRetryAfterExceedingMaxDelayAbortsRetry`（实测 `503 + Retry-After: 10` 在 `MaxDelay = 1` 下仍发起了 3 次请求而非 1 次）。

#### ISSUE-20：返回原始 `HttpResponseMessage` 时，`HttpRequestMessage` 与 `HttpContent` 在方法返回前被提前释放
- **涉及位置**：
  - [`src/RestFetch.Common/HttpClientProxy.cs:67`](../../src/RestFetch.Common/HttpClientProxy.cs#L67)
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:104-107, 517, 672-677`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L104-L107)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:1629`（“返回类型为 `HttpResponseMessage`，此时请求的 `HttpContent` 和 `HttpRequestMessage` 不应当在请求生命周期内释放，因为用户可能通过 `HttpResponseMessage` 取得关联的 `HttpRequestMessage` 和 `HttpContent`”）。
- **根因分析**：`HttpClientProxy` 无条件将 `HttpRequestMessage` 注册进 `resourceManager`，生成代码也将 `HttpContent` 注册进 `resourceManager`，而 `RawResponse` 返回前仅执行了 `__resourceManager.Absolve(__resp);`，未豁免关联请求与请求体，导致 `finally` 将其释放。
- **复现测试**：`AuditReproTests.Issue20RawResponseRequestMessageContentRemainsAccessibleAfterReturn`（实测抛出 `ObjectDisposedException: 'System.Net.Http.StringContent'`）。

#### ISSUE-21：`Dispose()` 之后仍允许调用 `Add*` 与 `Build()` 复活 `_config`
- **涉及位置**：[`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:173-179, 242-247, 423-428`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L173-L179)
- **根因分析**：`Dispose()` 将 `_disposed = 1` 并将 `_config` 写为 `null`。而 `EnsureMutable()` 与 `Build()` 均只检查 `_config is not null`、**未检查 `_disposed != 0`**，导致已释放实例可继续调用 `AddRetry(...)` 甚至重新 `Build()` 填回 `_config`。
- **复现测试**：`AuditReproTests.Issue21DisposedApiGroupRejectsAddRetryAndBuild`（实测未抛 `ObjectDisposedException`）。

#### ISSUE-23：未约束泛型返回类型 `Task<T>` 在收到 `204/null` 时跳过非空检查
- **涉及位置**：[`src/RestFetch.SourceGenerator/ModelExtractor.cs:1654, 1688, 1710`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1710)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:1366-1369`。
- **根因分析**：在 Roslyn 符号模型中，未约束泛型形参 `T` 的 `IsReferenceType` 为 `false`（且 `IsValueType` 也为 `false`）。`NeedsNullCheck` 仅判断 `nonNullInner.IsReferenceType`，导致 `Task<T> Get<T>()` 不会生成非空检查；当以引用类型实例化（如 `Get<TestUser>()`）且服务端返回 `204` 时，直接返回 `null` 破坏非空类型安全。
- **复现测试**：`AuditReproTests.Issue23UnconstrainedGenericNonNullReturnThrowsReturnTypeExceptionOn204`（实测未抛 `ReturnTypeException`）。

#### ISSUE-25（代码审查）：自定义 `TResponse` 无编译期 `Predicate` 时，运行时策略配置与校验被静默丢弃
- **涉及位置**：
  - [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:342-347`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L342-L347)
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:456-481`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L456-L481)
- **根因分析**：当使用自定义 `TResponse`（未提供 `[TransportDefaults(RetryPredicate = ...)]` 且未标注编译期 `[Retry(Predicate = ...)]`）时，`effPred` 为 `null`：
  1. `EmitBuildMethod` 的 `else` 分支直接写 `__pipelines[idx] = __mPipe;`，静默丢弃运行时传入的 `AddRetry(RetryStrategyOptions<TResponse>)`、`AddTimeout(TimeoutStrategyOptions)`、`AddRetry(new RetryOptions<TResponse>(CreateShouldHandle: ...))`，且完全跳过手写 pipeline 与 Timeout 的互斥冲突检测；
  2. `MethodEmitter` 将运行时 `ValidateHttpMethod`/`ValidateRequestBody` 委托调用包裹在 `if (effPred is not null)` 内，导致运行时自定义校验委托也无法执行。

---

### P2 — 源生成器诊断缺口、边界代码生成与细节问题

#### ISSUE-18a：同一参数重复标注同类特性未报源生成器诊断，直接生成非法 C# 代码
- **涉及位置**：[`src/RestFetch.SourceGenerator/ModelExtractor.cs:894-929`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L894-L929)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:248, 290, 318, 398, 493, 689`。
- **根因分析**：未检测同一参数上出现多个 `[Header]`、多个 `[Metadata]`，或同时标注 `[Query]`+`[Query<T>]`、`[Param]`+`[Param<T>]`。双 `[Header]` / 双 `[Metadata]` 会向辅助方法生成重复形参触发 `CS0100`，双 `[Query]` 会生成重复局部变量 `__qv_i`/`__qs_i` 触发 `CS0128`。
- **复现测试**：`AuditReproTests.Issue18aDuplicateHeaderAttributeOnSameParameterReportsGeneratorErrorInsteadOfCS0100`（实测生成器 0 诊断，编译期炸 `CS0100`）。

#### ISSUE-18b：同一方法多个 `HttpMethodAttribute` 或同时标注 `[Response]`+`[Response<T>]` 未报错
- **涉及位置**：[`src/RestFetch.SourceGenerator/ModelExtractor.cs:862-865, 1930-1939`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1930-L1939)
- **规范依据**：`docs/zh-cn/HTTP请求库设计文档.md:235, 1528`。
- **根因分析**：`FindHttpMethodAttribute` 返回找到的第一个，静默忽略第二个（如 `[Get("/a")][Post("/b")]`）；`[Response]` 与 `[Response<T>]` 为父子类（`AllowMultiple = false` 不互斥），第 864 行 `responseAttr = attr;` 静默覆盖前一个。
- **复现测试**：`AuditReproTests.Issue18bMultipleHttpMethodAttributesOnSameMethodReportsGeneratorError`（实测生成器 0 诊断）。

#### ISSUE-18c：编译期超时范围校验诊断缺失，且类级 `[Retry]`/`[Timeout]` 下重载漏报 `RF0027`
- **涉及位置**：[`src/RestFetch.SourceGenerator/ModelExtractor.cs:980-983, 1904-1928`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L980-L983)
- **规范依据**：`docs/zh-cn/IMPLEMENTATION-CHECKLIST.md:48-49`（`AttemptTimeout > TotalTimeout` 报编译 Error；`AttemptTimeout * (MaxRetryAttempts + 1) > TotalTimeout` 报 Warning）。
- **根因分析**：两项超时诊断完全未实现；此外 `RF0027` 仅检查 `methodRetry`/`methodTimeout`，忽略了继承自类级的 `classConfig.Retry`/`classConfig.Timeout`。
- **复现测试**：`AuditReproTests.Issue18cAttemptTimeoutGreaterThanTotalTimeoutReportsCompileError`（实测生成器 0 诊断）。

#### ISSUE-18d：`partial interface` 参数默认值与静态 `[Metadata]` 常量格式化缺陷
- **涉及位置**：[`src/RestFetch.SourceGenerator/ModelExtractor.cs:2329-2364`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L2329-L2364)
- **根因分析**：
  1. `FormatParameterDefault` 对 `float`/`decimal` 缺失 `f`/`m` 字面量后缀（生成 `float ratio = 1.5` → `CS1750`），对 `enum` 缺失枚举类型强转（生成 `MyEnum e = 1` → `CS0266`）；
  2. `FormatTypedConstant` 对枚举、`byte`/`sbyte`/`short`/`ushort`/`uint`/`ulong` 及数组类型的静态 `[Metadata("k", val)]` 全部落入 `_ => "null"`，静默丢失元数据值。
- **复现测试**：`AuditReproTests.Issue18dPartialInterfaceDefaultEnumAndFloatParameterCompilesCleanly`（实测生成代码报 `CS1750`）。

#### ISSUE-18e：`[Param] bool` 默认路径与 `[Param<ParamSerializer>] bool` 大小写不一致，且 URL 编码器不统一
- **涉及位置**：
  - [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:563-590`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L563-L590)
  - [`src/RestFetch.WebUtilities/IQueryStringAppender.cs:38-61`](../../src/RestFetch.WebUtilities/IQueryStringAppender.cs#L38-L61)
  - [`src/RestFetch.Core/ParamSerializer.cs:109-112`](../../src/RestFetch.Core/ParamSerializer.cs#L109-L112)
- **根因分析**：
  1. `[Param] bool` 走 `QueryStringBuilderWriter.AppendFormatted` → `Convert.ToString(true)` 输出 `"True"`，而 `[Param<ParamSerializer>] bool` 输出 `"true"`；
  2. `[Param] string` 使用 `Uri.EscapeDataString`，而非字符串 `[Param]` 走 `AppendFormatted` → `UrlEncoder.Default.Encode`，两者编码表存在细微差异；
  3. 当自定义 `[Param<T>]` 搭配成员路径 `{user.Id}` 时，`ExtractParamRole` 校验的是 `p.Type`（`User`），而生成代码传入的是 `user.Id`（`int`），类型失配导致 `CS1503`。
- **复现测试**：`AuditReproTests.Issue18eParamBoolDefaultMatchesParamSerializerCase`（实测 `Actual: ".../True"`, `Expected: ".../true"`）。

#### ISSUE-18f：`[Query<T>]` 仅实现可空值类型（如 `IAliasQueryStringSerializer<int?>`）时生成代码报 `CS0311`
- **涉及位置**：[`src/RestFetch.SourceGenerator/ModelExtractor.cs:1245-1282`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1245-L1282)
- **根因分析**：`ExtractQueryRole` 校验时同时接受了 `p.Type`（`int?`）和 `nonNullParamType`（`int`），但构造 `QueryParamSpec` 时固定将 `ParamTypeName` 设为 `nonNullParamType`（`int`）。当自定义序列化器只实现 `IAliasQueryStringSerializer<int?>` 时，校验通过却生成 `Alias<MySer, int>(...)` 触发 `CS0311`。
- **复现测试**：`AuditReproTests.Issue18fQuerySerializerImplementingOnlyNullableValueTypeCompilesCleanly`（实测报 `CS0311`）。

#### ISSUE-22：无 `[Body]` 方法搭配强类型 `IBeforeSendHook<TCustom>` 未报 `RF0023`（且类继承链上的基类 Hook 漏检）
- **涉及位置**：[`src/RestFetch.SourceGenerator/ModelExtractor.cs:945-957, 2201-2209`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L945-L957)
- **根因分析**：第 945 行 `&& bodySpec is not null` 跳过了无 `[Body]` 方法的兼容性检查，但生成代码会传 `HttpContent? __body = default;` 给 `BeforeSend`，导致下游炸 `CS1503`；同时 `FindEffectiveBeforeSendAttribute` 调用的 `FindAttributeInHierarchy` 只遍历 `sym.Interfaces`、不遍历 `sym.BaseType`，类继承场景也会漏检。
- **复现测试**：`AuditReproTests.Issue22BeforeSendTypedHookOnBodylessMethodReportsRF0023InsteadOfCS1503`（实测生成器未报 `RF0023`，编译期炸 `CS1503`）。

#### ISSUE-26（代码审查汇总）：其他边界缺陷、资源泄漏与裁剪/性能细节
1. **`RequestBodySerializer.StreamFactory` 异常泄漏流**（[`src/RestFetch.Core/RequestBodySerializer.cs:259-265`](../../src/RestFetch.Core/RequestBodySerializer.cs#L259-L265)）：若 `factory.ContentType` 格式非法导致 `MediaTypeHeaderValue.Parse` 抛 `FormatException`，刚创建的 `stream` 与 `StreamContent` 未在 `catch` 中释放。
2. **`SingleUseAsyncEnumerable<T>` 同步异常泄漏 `linkedCts`**（[`src/RestFetch.Common/ResponseStream.cs:110-111`](../../src/RestFetch.Common/ResponseStream.cs#L110-L111)）：若 `_factory(linkedCts.Token)` 或 `.GetAsyncEnumerator(...)` 同步抛异常，`linkedCts` 未释放。
3. **`QueryString.Appender` 科学计数法浮点 `+` 未编码**（[`src/RestFetch.WebUtilities/QueryString.Appender.cs:48-58`](../../src/RestFetch.WebUtilities/QueryString.Appender.cs#L48-L58)）：`double`/`float`（如 `1e+20`）经 `TryFormat` 输出 `"1E+20"` 后直接 `AppendRaw`，其中的 `+` 未编码为 `%2B`，在多数服务端查询解析中会被解码为空格。
4. **`ResilienceHelper.BuildMethodPipeline` 过度保留裁剪元数据**（[`src/RestFetch.Core/ResilienceHelper.cs:59`](../../src/RestFetch.Core/ResilienceHelper.cs#L59)）：泛型参数 `TResponse` 标注了 `[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]`，会在 Native AOT/Trimming 中强制保留 `HttpResponseMessage`/`HyperResponse` 的全部反射成员。
5. **`ModelExtractor` 若干边缘校验遗漏**：
   - 非可空值类型 `[Body(TakeOwnershipOfArgument = true)]` 生成 `__resourceManager.TakeOwnership(val)` 触发下游 `CS0452` 而非 `RF0010`（`MethodEmitter.cs:80`）；
   - `[Body(JsonContext = typeof(int[]))]` 或 `[Response(JsonContext = typeof(int[]))]` 等非 `INamedTypeSymbol` 静默跳过不报 `RF0019`（`ModelExtractor.cs:1373, 1545`）；
   - `CheckMultiInterfaceConflicts` 遗漏 `AllowAnyStatusCodeAttribute`（`ModelExtractor.cs:332-344`）；
   - `Task<Stream>` 在 `OnSuccess` 抛异常时，仅 `__resp` 被 `ResourceManager` 释放，若 `Stream.Parse` 包装了独立流资源则未自动释放（`MethodEmitter.cs:108-112`）；
   - `HeaderSnapshot.SavedEntries` 为未使用的死字段，且 `_savedBaseline` 存在实例上不支持嵌套快照（`HeaderCollection.cs:16, 171-198`）；
   - `TryAddDefaultHyperTransport` / `TryAddDefaultImpersonateTransport` 仅注册 `IHttpClientProxyService<T>` 而未同步注册具名 `HyperProxy`/`ImpersonateProxy`（与 `AddHyperTransport` 不一致）。

---

## 修订与验证闭环记录（2026-11-29）

| 批次 | 提交 | 覆盖范围 |
|---|---|---|
| 文档同步 | `6b4e278` | 对齐全部旧文档未同步项（`DOC-01`–`DOC-14`） |
| 原生传输层 FFI 与处理器 | `c7ac76b`、`564f03f` | `ISSUE-19a/b`、`ISSUE-24`、`ISSUE-26.5`（Hyper/Impersonate `SafeHandle`、槽位锁与 generation 校验、FFI 异常边界、`InTransport` 隔离、`Retry-After`、DI 注册对齐） |
| 核心运行时与 WebUtilities | `d147a6b` | `ISSUE-03a`、`04`（去 `#if DEBUG` 缩进）、`05`、`06`、`12`–`17`、`26.1`–`26.3`、`26.5`（`HeaderSnapshot`） |
| 源生成器 P0/P1 | `1844f72` | `ISSUE-01`、`02`、`03b`、`07`–`11`、`18g`、`20`、`21`、`23`、`25`、`26.5`（流式 `OnSuccess` 异常释放） |
| 源生成器 P2 诊断与边界 | `47158fe` | `ISSUE-18a`–`18f`、`22`、`26.5`（新增 `RF0028`–`RF0030`，修正 `RetryExample.cs`） |
| 形态 1 文档与回归测试 | `c05f48b`、`ace5abf` | 形态 1 `JsonContext` 契约文档/XML 注释、`RF0028`–`RF0030` 诊断文档、32 条 `AuditReproTests` 回归用例（Release/Debug **0 Warning / 0 Error**，全量 **150/150 Passed**） |

> 注：`ISSUE-26.4`（`ResilienceHelper.BuildMethodPipeline<TResponse>` 上的 `[DynamicallyAccessedMembers(All)]`）经构建实测系 Polly v8 `AddRetry<TResult>` 的 `IL2091` 强约束要求，属上游依赖限制故予以保留。

---

## 第三部分：第二轮复查发现与闭环记录（2026-11-30）

针对 `6b4e278`–`7653fa1` 修复提交的逐行复核确认第一轮 150/150 回归测试均已通过，同时提出以下 6 项发现。经复核确认其中 **2 处属审计误判（已撤回）**，其余 **5 项实质缺陷与边界项均已修复闭环**（提交 `272986d`、`1c50998`、`1bbe9dc`、`9d87546`）。

### P0 — 严重缺陷（内存泄漏 / FFI 并发安全）

#### ISSUE-27：重试失败尝试返回的 `TResponse` 从未释放，且 `AfterResponse` 抛异常时 `__attemptResp` 泄漏
- **处置结论**：**已修复并验证通过**（提交 `1bbe9dc`、`9d87546`；回归测试 `AuditReproTests.Issue27RetryDisposesFailedAttemptResponseAndAfterResponseThrowDisposesResponse`）。
- **涉及位置**：
  - [`src/RestFetch.Core/ResilienceHelper.cs:137-148`](../../src/RestFetch.Core/ResilienceHelper.cs#L137-L148)
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:611-642, 798-824`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L611-L642)
- **根因分析**：
  1. `HttpClientProxy` / `HyperProxy` / `ImpersonateProxy` 的 `SendAsync` 均不把返回的 `TResponse` 注册进 `__attemptRm`；`MethodEmitter` 直到 `__pipeline.ExecuteAsync(...)` 返回最终获胜响应后才调用 `__resourceManager.TakeOwnership(__resp)`（`:641`）。
  2. `ResilienceHelper.cs:137-148` 的 `OnRetry` 包装器在 `finally` 中仅执行 `state.AttemptResourceManager?.Reset(swallowExceptions: true)`，**未调用 `args.Outcome.Result?.Dispose()`**。
  3. 每次 HTTP 状态码触发重试（如 `503` / `429` / `502`）时，失败尝试的响应对象均未释放：对 `HttpResponseMessage` 会泄漏响应流与底层连接槽位直至 GC；对**没有终结器**的 `HyperResponse` / `ImpersonateResponse`，`Dispose()` 是调用 `rf_*_response_free` 的唯一途径，每次重试都会导致**永久性 Rust 原生堆内存泄漏**。
  4. 同理，在 `MethodEmitter.cs:798-824`（含无重试快速路径），若 `AfterResponse` Hook 抛出异常，`__attemptResp` 尚未移交给 `__resourceManager`，也会泄漏未释放。

#### ISSUE-28（已核实为审计误判，撤回）：`AttemptExecutionState.InTransport` 在 `SendAsync` 抛异常后未重置
- **核实结论**：**审计误判，已撤回（保留编号与回归用例以便追溯）**。  
  核对 [`src/RestFetch.SourceGenerator/MethodEmitter.cs:696-701`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L696-L701)，`EmitSingleAttemptBody` 入口在请求体序列化与 `BeforeSend` 之前早已存在 `attemptStateVar.InTransport = false;` 重置逻辑；第二轮审查仅检查了第 790–811 行而漏看了同一方法入口处的第 696–701 行。提交 `9d87546` 补充的 `AuditReproTests.Issue28InTransportResetOnRetryPreventsBeforeSendExceptionRetry` 在不改动生产代码的前提下直接通过。

#### ISSUE-29：`HyperResponse._handle` / `ImpersonateResponse._handle` 仍为裸 `nint`，并发流式读取与 `Dispose()` 存在 Native UAF（附 FFI 回调加固项）
- **处置结论**：**已修复并验证通过**（提交 `272986d`、`1c50998`）。已引入 `HyperResponseHandle` / `ImpersonateResponseHandle`（`SafeHandle`）保护 `TryGetHeaderValue`、`SnapshotHeaders`、`ReadStreamChunkAsync`；两侧 `InflightOperationTable.cs` 的回调均改为非阻塞 `ctReg.Unregister()` 并置于 `try/finally` 中确保 `MemoryHandle` 与槽位释放。
- **涉及位置**：
  - [`src/RestFetch.Transport.Hyper/HyperResponse.cs:16, 189-215, 250-255`](../../src/RestFetch.Transport.Hyper/HyperResponse.cs#L189-L215)
  - [`src/RestFetch.Transport.Impersonate/ImpersonateResponse.cs:185-251`](../../src/RestFetch.Transport.Impersonate/ImpersonateResponse.cs#L185-L251)
  - [`src/RestFetch.Transport.Hyper/InflightOperationTable.cs:420-485`](../../src/RestFetch.Transport.Hyper/InflightOperationTable.cs#L420-L485)（及 `RestFetch.Transport.Impersonate/InflightOperationTable.cs` 对应位置）
- **根因分析**：
  1. `HyperProxy._client` 与 `ImpersonateProxy._client` 已用 `SafeHandle` 保护，但 `HyperResponse._handle` 与 `ImpersonateResponse._handle` 仍是裸 `nint`。`ReadStreamChunkAsync` 读取 `handle` 后传入 `NativeMethods.BodyRead(rawClient, handle, ...)`（Rust 侧 `lib.rs:218` 解引用 `&*(resp_ptr as *const RfHyperResponse)`），若另一线程并发调用 `Dispose()` 执行 `rf_*_response_free`（`Box::from_raw`），会触发原生 Use-After-Free。
  2. `InflightOperationTable` 的 `OnSendComplete` / `OnBodyReadComplete` 在 `[UnmanagedCallersOnly]` 的 Tokio 工作线程上调用 `ctReg.Dispose()`，会同步阻塞等待正在执行的 `RequestCancel` 回调完成；既然 `RequestCancel` 已有 generation 校验，改用非阻塞的 `ctReg.Unregister()` 更安全。
  3. `OnBodyReadComplete` 将 `pinned.Dispose()`、`ctReg.Unregister()`、`s_freeReadSlots.Push(slot)` 放在 `Encoding.UTF8.GetString(...)` 之后且未置于 `finally` 中，若 `GetString` 抛异常会泄漏 pinned `MemoryHandle` 与槽位（`OnSendComplete` 回收槽位同理）。

---

### P1 — 跨传输层契约分叉与修复回归

#### ISSUE-30：`HyperRequestBodySerializer` 与 `ImpersonateRequestBodySerializer` 仍将 `Dictionary<string, string>` 自动路由为 Form
- **处置结论**：**已修复并验证通过**（提交 `272986d`、`1c50998`、`1bbe9dc`、`9d87546`；回归测试 `AuditReproTests.Issue30HyperAndImpersonateSerializeDictionaryAsJsonAndSupportExplicitForm`）。已移除两侧默认 Form 自动拦截、新增显式 `HyperRequestBodySerializer.Form` / `ImpersonateRequestBodySerializer.Form` 并同步 `API.md`，同时清除了 `ModelExtractor.cs:1534` 残留的 `IsFormCollectionType` 分支。
- **涉及位置**：
  - [`src/RestFetch.Transport.Hyper/HyperHandlers.cs:239-241`](../../src/RestFetch.Transport.Hyper/HyperHandlers.cs#L239-L241)
  - [`src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs:297-299`](../../src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs#L297-L299)
- **根因分析**：
  - 第一轮 `DOC-05` + `ISSUE-11` 已拍板取消 `Form` 自动路由，`[Body(JsonContext = ...)] Dictionary<string, string>`（含 OpenAPI `additionalProperties: string`）必须按 JSON 发送。
  - `ModelExtractor.cs` 已针对 `HttpClientProxy` 移除自动 Form 路由，但 Hyper 与 Impersonate 的默认 Body 序列化器在 JSON 分支之前仍保留了 `if (value is IEnumerable<KeyValuePair<string, string>> formPairs) return SerializeFormUrlEncoded(formPairs);`。
  - 导致同一个 `[Body(JsonContext = ...)] Dictionary<string, string>` 接口，在 `HttpClientProxy` 下发送 `application/json`，切到 `HyperProxy` / `ImpersonateProxy` 后被劫持发送 `application/x-www-form-urlencoded`（而 `Dictionary<string, string?>` 又走 JSON，造成传输层与可空性双重分裂）。

#### ISSUE-31：动态头集合修复（`ISSUE-02`）丢失 `IsOverride = true` 语义，无法覆盖 `Content-Type` 等已有请求头
- **处置结论**：**已修复并验证通过**（提交 `1bbe9dc`、`9d87546`；回归测试 `AuditReproTests.Issue31DynamicHeaderCollectionOverridesContentType`）。生成代码已改为首键 `__headers.Set(__hk, __hv)`、后续同名键 `__headers.Add(__hk, __hv)`。
- **涉及位置**：[`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:825-832`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L825-L832)
- **根因分析**：
  - 原修复代码为 `if (__clearedKeys.Add(__hk)) __headers.Remove(__hk); __headers.Add(__hk, __hv);`。
  - `__headers.Add` 写入的是 `HeaderEntry(..., isOverride: false)`。当动态头集合传入 `Content-Type` 试图覆盖序列化器写入 `HttpContent.Headers` 的默认 `Content-Type`（如 `application/json; charset=utf-8`）时，`HttpClientProxy.SendAsync`（`:86`）的 `if (header.IsOverride) msg.Content.Headers.Remove(header.Key);` 不会触发，导致追加重复/冲突的 `Content-Type` 头。

---

### P2 — 边界细节与诊断完善

#### ISSUE-32（第二轮代码审查汇总）：生命周期边界、并发锁序与编译期诊断小项
1. **`Task<HttpResponseMessage>` + `[Body] JsonBody<T>` 的 `ArrayPool` 生命周期边界**（[`src/RestFetch.SourceGenerator/MethodEmitter.cs:109-116`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L109-L116)）：**已通过文档明确边界**（提交 `9d87546` 更新 `docs/zh-cn/HTTP请求库设计文档.md:1627`，说明 `HttpResponseMessage.Dispose()` 不会释放 `JsonBody<T>`，故 `JsonBody<T>` 仍在方法退出时按 ADR-0008 归还池数组，返回后不可再回读其底层字节）。
2. **`AsyncEnumerableObservable<T>.SubscriptionState.Dispose()` 持锁调用 `_cts.Cancel()`**（[`src/RestFetch.Common/ResponseStream.cs:161-169`](../../src/RestFetch.Common/ResponseStream.cs#L161-L169)）：**已修复并验证通过**（提交 `1bbe9dc`、`9d87546`；通过 `_cancelling`/`_pumpFinished`/`_disposed` 状态机将 `_cts.Cancel()` 与 `_cts.Dispose()` 均移出锁外，回归测试 `Issue32bObservableDisposeDoesNotDeadlockWhenCancellationCallbackWaitsForPump` 通过）。
3. **`[Retry]` 编译期负数值未报诊断**（[`src/RestFetch.SourceGenerator/ModelExtractor.cs:1910-1945`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1910-L1945)）：
   - **前半句已修复并验证通过**（提交 `1bbe9dc`、`9d87546`；新增 `RF0031` 并在 `API.md` 同步登记，回归测试 `Issue32cNegativeRetryAttributeReportsRF0031` 通过）；
   - **后半句（称 `ModelExtractor.cs:2060` 的 `FindHttpMethodAttribute` 为死代码）已核实为审计误判并撤回**——该方法在 `CollectCandidateMethods` 中仍有 2 处活跃调用（`ModelExtractor.cs:698` 与 `:725`）。

---

## 第二轮修订与验证闭环记录（2026-11-30）

| 批次 | 提交 | 覆盖范围 |
|---|---|---|
| 原生传输层响应句柄与表单对齐 | `272986d`、`1c50998` | `ISSUE-29`、`ISSUE-30`（`HyperResponseHandle`/`ImpersonateResponseHandle` `SafeHandle`、FFI `Unregister()` + `finally` 释放、移除自动 Form 拦截并新增显式 `.Form` 序列化器） |
| 核心运行时与源生成器 | `1bbe9dc` | `ISSUE-27`、`ISSUE-30`（清残留 `IsFormCollectionType`）、`ISSUE-31`、`ISSUE-32.2`、`ISSUE-32.3`（新增 `RF0031`） |
| 第二轮回归测试与文档同步 | `9d87546` | `ISSUE-32.1` 设计文档边界说明、`API.md` 同步 `RF0031` 与 `.Form`、新增 6 条 `AuditReproTests` 回归用例（全量 **156/156 Passed**，Release **0 Warning / 0 Error**） |

> 遗留微小注记：`[Retry(..., MaxDelay = 0)]` 在编译期（`ModelExtractor.cs:2002`：`mdVal < (delay ?? 2.0)`）会触发 `RF0031`，而运行时（`ResilienceHelper.cs:98`：`maxDelaySeconds > 0 && maxDelaySeconds < delaySeconds`）将 `MaxDelay = 0` 视为“不设上限”，二者边界略有差异，后续可按预期语义统一。
