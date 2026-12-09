# RestFetch 实现清单

> 这是一份**按时间累积的实现日志**：每一节的"下一步"是写下当时的计划，后续小节会说明它是否已完成。
> **单一真相源说明**：若早期历史日志中的诊断码编号（`RF00xx`）、早期原型 API 名称（如旧版 `TryAdd*` DI、同步 `IStreamFactory.CreateStream`、三态枚举 `TakeOwnershipOfBody`、类级 `[Query]`、拆分重试异常子类）与现行实现不同，**一律以 `API.md` 与 `src/RestFetch.SourceGenerator/DiagnosticDescriptors.cs` 为最终准绳**。
> 当前状态（以本节为准确认）：P0–P4、OpenAPI 模块（Phase 1–3 + C# 15 `union` + 多平台 Native AOT CLI）、原生 Rust 传输层（`RestFetch.Transport.Hyper` + `RestFetch.Transport.Impersonate`）与现代 Keyed DI 均已落地；设计文档里仅剩两项**用户明确暂缓**的内容——
> ① 自定义 `Task` 类型；② u8 `string`（需要改公开接口）。
> 验证基线：`dotnet build -c Release -p:Entry=./BodyExample.cs RestFetch.slnx` 0 warning 0 error；`dotnet test` **118/118**（不含审计新增的 `AuditReproTests`）；GitHub（13.62 MB / 8,003 文件）与 OpenAI（1.31 MB OpenAPI 3.1 / 1,280 文件）全量零反射编译 `0 Warning(s), 0 Error(s)`。

来源：本次 grill 会话的决策集合（`docs/zh-cn/HTTP请求库设计文档.md` 已同步，决策理由见 `docs/zh-cn/adr/0001`–`0007`；术语见 `GLOSSARY.md`）。
顺序按编译依赖排列，同一个 P 阶段内的项目彼此独立，可并行。

## P0 基础类型（`src/RestFetch.Common`）

1. **`RequestId` / `RequestIdGenerator`** — 无依赖。
   验收：单调递增、`Interlocked` 自增，`RequestId` 为 readonly struct，可格式化进 `ApiContext`。

2. **`ApiContext`** — 依赖 ADR `0003`。
   `sealed class`，字段全 `readonly`，仅 `Url` 可变；`ApiContextKey`（`ResiliencePropertyKey<ApiContext>`）是每个接口组类型的 `public static readonly` 字段。
   验收：不提供对象池；不新增任何"当前尝试/剩余预算"字段（尝试维度信息留在生成代码的局部变量里）。

3. **`ResourceManager`** — 依赖 ADR `0002` `0004` `0007`。
   `sealed class`；内联 4 个 `IDisposable?` 槽位 + `List<IDisposable>?` 溢出；`Add<T>(T resource) where T : class, IDisposable`；LIFO 释放；`Reset()` 释放全部并回到空状态（供尝试作用域复用）；`Promote<T>` 只再注册进请求作用域、不从尝试作用域移除。
   验收：注册 ≤4 个资源时除自身外零分配；某个 `Dispose()` 抛异常不中断后续释放；异常路径吞掉 dispose 异常、正常路径抛第一个；不实现任何去重/身份查找。

4. **异常类型** — `RestFetchTimeoutException`、`RestFetchRetryException`（后续合并了早期草案中的 `UnsafeRetryHTTPMethodException`/`UnsafeRetryHTTPRequestBodyException`）。
   验收：`RestFetchTimeoutException` 能区分"总超时"与"单次尝试超时"（两者语义不同，见 ADR `0006`）。

## P1 配置与属性（`src/RestFetch.SourceGenerator` 的属性 + `src/RestFetch.Common` 的运行时类型）

5. **Attribute 注入** — 依赖 AGENTS.md 的硬约束。
   `RetryAttribute` / `TimeoutAttribute` 等以 `<EmbeddedResource>` 形式注入，必须同时加 `<Compile Remove>`，且 `RegisterPostInitializationOutput()` 中注册。
   **状态：18 个属性文件已全部落地**（`AfterResponse`/`BaseAddress`/`BeforeSend`/`Body`/`Retry`/`Timeout`/`ExceptionFactory`/`Header`/`HttpClientProxy`/`HttpMethod`(含 9 个具体 HTTP Method)/`IdGenerator`/`Metadata`/`OnError`/`OnSseEventError`/`OnSuccess`/`Param`/`Query`/`Response`），且已用一个临时工程把全部合法/非法用法编译验证过。
   落地时发现硬约束（已同步到设计文档的「Attribute 参数类型的硬限制」一节）：`double?`/`bool?`/`TimeSpan` 不是合法 Attribute 参数类型 → 时间值一律 `double` 秒 + `<0` 哨兵、`MaxRetryAttempts` 用 `-1` 哨兵、`[Body]` 的两个所有权开关最终采用 `bool` 并由源生成器检查 `NamedArguments` 存在性模拟三态；`partial interface` 接口组要求所有类级 Attribute 的 `AttributeTargets` 包含 `Interface`。
   验收：属性文件不参与生成器自身编译；新增属性时 csproj 的 `EmbeddedResource` 清单同步更新。

6. **`RetryOptions<TResponse>` / `TimeoutOptions`** — 依赖文档 `:1907` 的覆盖优先级：运行时方法级 > 编译时方法级 > 运行时类型级 > 编译时类型级，覆盖而非合并。
   验收：`Ignore` 能在方法级屏蔽类型级配置。

7. **`IRestFetchApi<TSelf>` 的配置 API + `Build()`** — 依赖 ADR `0001`、文档 `:1917`。
   `AddRetryFor` / `AddTimeoutFor` / `AddResiliencePipeline(For)`；`Build()` 时把 pipeline 预构建进 `ResiliencePipeline<TResponse>?[]`（按编译期方法序号索引），此后配置不可变。
   验收：`Build()` 后调用任何 `Add*` 抛 `InvalidOperationException`；手写 pipeline 与 `Retry`/`Timeout` 同时存在时 `Build()` 抛异常；`AddRetryFor(nameof(X))` 在 `Build()` 解析为下标。

8. **不改坏增量缓存** — 所有穿管线的模型必须是不可变 `record`，`ImmutableArray` 一律包 `EquatableArray`。
   验收：改动无关文件时生成器不重新执行（可用 `-p:EmitCompilerGeneratedFiles=true` 对比产物时间戳）。

## P2 源生成器

9. **诊断** — 无依赖。
   警告：配置了 `Retry`/`Timeout` 的方法被重载或是泛型（ADR `0001`）；`AttemptTimeout * (MaxRetryAttempts + 1) > TotalTimeout`。
   错误：`AttemptTimeout > TotalTimeout`；手写 pipeline 与 `Retry`/`Timeout` 冲突；Body 为 `Stream`/`HttpContent`/`HttpRequestMessage` 且未豁免（`Stream` 不可豁免，Q30）。
   验收：每条诊断有独立 ID、可定位到具体成员、不误报零配置方法。

10. **方法体骨架 + 零成本路径** — 依赖 ADR `0006`、文档 `:1917`。
    槽位为 `null` 时直接单发 `SendAsync`：不进 Polly、不分配 `ResilienceContext`、不注入 `ApiContext`、不生成 `IOnRetry`/`IRetryPredicate` 调用代码。有配置时：入口创建链接调用方 token 的 `CancellationTokenSource.CancelAfter(TotalTimeout)`，下游统一使用；Polly 侧只有内层 `AttemptTimeout`。
    验收：零配置路径的分配数 = 2（`ApiContext` + `ResourceManager`）。

11. **尝试作用域** — 依赖 ADR `0002` `0004`。
    一个复用的尝试 `ResourceManager`，每次尝试 `Reset()`；成功时显式 `Promote` 需要活到请求生命周期的资源；失败尝试在 `IOnRetry` 之后、退避之前释放并 `Reset()`；`IOnRetry` 抛异常时由生成的包装体 `try/finally` 兜住释放再重抛。
    验收：`IOnRetry` 抛异常不会漏掉被丢弃响应的释放；`IStreamFactory` 每次产出的 `Stream` 都被释放。

12. **pipeline 构建与 `CreateShouldHandle`** — 依赖 ADR `0001`、文档 `:2046`。
    构建阶段只做与泛型无关的判定（HTTP Method，来自 Attribute，编译期固定）；Body 的类型判定一概不进 `CreateShouldHandle`，由每请求执行的 `ValidateRequestBody` 承担；运行期判定（状态码、异常类型）在 predicate 中每次执行。predicate 必须 `static` 且不得引用方法的任何类型参数（含 `typeof(TRequestBody)`）。
    泛型方法的槽位在首个单态化的首次调用时构建，`Interlocked.CompareExchange` 发布（允许重复构建，构建是纯函数），读路径 `Volatile.Read`。
    `Build()` 幂等；未 `Build()` 而调用请求方法抛 `InvalidOperationException`（不用 `Debug.Assert`）；配置阶段单线程；`AddRetryFor` 未知方法名在 `Build()` 抛 `ArgumentException`；`Dispose()` 只标记释放 + 释放自持 proxy + 清 `_config`。
    验收：predicate 内不出现闭包捕获与类型参数；`ApiContextKey` 注入只发生在有 `ResilienceContext` 的路径。

13. **退避调度** — 依赖 ADR `0005`。
    `delay = max(计算退避, Retry-After)`；`Retry-After > MaxDelay` 则放弃重试返回最后的响应；退避前检查 `TotalTimeout` 剩余预算，不足则放弃重试；取消优先于"交还响应"。
    验收：三种放弃路径都走"最后一次结果 → `IExceptionFactory` → `IOnError`"的正常失败路径，且抛出 `RestFetchTimeoutException` 的只有真正的预算耗尽。

14. **特殊返回类型的生成** — 依赖文档"响应 Body 和请求方法返回值"一节。
    `Stream` → 返回 `ResponseStream`（包装 `TResponse`，`Dispose` 连带释放）；`HttpResponseMessage` → 编译期决定不注册 body/request 资源；`IAsyncEnumerable<T>` → `TResponse` 由迭代器 `try/finally` 释放，迭代期异常走 `IOnError` 且不回滚已 yield 元素。
    验收：`await foreach` 中 `break` 后 `TResponse` 已释放。

## P3 Hook 与序列化

15. **Hook 接口** — 所有 Hook 显式接收 `ApiContext context`（普通按值传引用，`ApiContext` 是 class）；`IOnError.OnError(Exception? e, ...)`（与设计文档及 `API.md` 对齐）；`IOnError` 是唯一异常汇聚点，自身抛出的异常被吞掉。
    验收：接口签名里没有任何 `ref readonly ApiContext`。

16. **`IStreamFactory` / `JsonBody<T>`** — 依赖 ADR `0002`、ADR `0008`。
    `IStreamFactory`：异步工厂 `CreateAsync(CancellationToken)`（同步实现经 `ValueTask.FromResult` 零分配）、每次返回新实例、所有权随 `StreamContent` 转移；`JsonBody<T>`：惰性序列化一次、`ArrayPool<byte>` buffer 活到请求生命周期，归还点是 `JsonBody<T>.Dispose()`。
    验收：`JsonBody<T>` 在多次尝试中只序列化一次；buffer 在请求生命周期结束时归还（`ReadOnlyMemoryContent.Dispose()` 不参与归还）；序列化器实现里没有 `ArrayPool.Return`；重试期间同时打开的文件句柄数为 1。

16b. **`TRequestBodyContent` 归尝试生命周期** — 每次尝试 `Reset()` 尝试作用域的 `ResourceManager`，成功 `Promote`、失败在 `IOnRetry` 之后退避之前释放；`JsonBody<T>` 参数在实参绑定后立刻注册进请求作用域（不是序列化成功后）。
    验收：`IStreamFactory` 重试两次后第一个 `StreamContent`（含其 `Stream`）已释放；序列化抛异常时 buffer 仍被归还。

16c. **所有权真值表与诊断** — `JsonBody<T>` 参数 `true`/结果 `true`；`Stream`/`HttpContent` 参数 `false`/结果 `false`；其余参数 `false`/结果 `true`。
    验收：`[Body(TakeOwnershipOfArgument = false)] JsonBody<T>` 编译报错；`[Body]object` 编译报错。

17. **默认 Transport（`HttpClientProxy`）** — 依赖文档 `:2040` 一节。
    验收：`IAsyncEnumerable<T>` 返回时用 `HttpCompletionOption.ResponseHeadersRead`；`HttpRequestException`/`HttpIOException`/`SocketException`/`TimeoutRejectedException`/带 `TimeoutException` 内层的 `OperationCanceledException` 落在 predicate 的可重试集合内。

## P4 测试与基准

18. **回归测试**（每条对应一个已定决策，缺一条就代表决策没落地）：
    双重释放幂等 / LIFO 顺序 / `Reset()` 后 buffer 归还 / `Retry-After` 超过 `MaxDelay` 放弃 / 预算不足放弃 / 退避期取消 / `IOnRetry` 抛异常不漏释放 / `IOnError` 抛异常不替换原始异常 / 零配置方法不进 Polly / `Build()` 后不可变 / 泛型方法先 `Post<Stream>` 再 `Post<User>` 时后者的 `ValidateRequestBody` 不受前者影响、且 `AddRetryFor` 配置对两个单态化同时生效 / 未调用 `Build()` 时请求方法抛 `InvalidOperationException` / `AddRetryFor("NoSuchMethod")` 在 `Build()` 抛 `ArgumentException` / 并发首次调用泛型方法只会发布一份 pipeline（`CompareExchange` 语义）/ 无 `[Metadata]` 的方法 `ApiContext.Metadata` 为 `null` / 参数级 `[Metadata]` 值为 `null` 时字典里存在该 Key 且值为 `null` / 序列化抛异常后 `JsonBody<T>` 的 buffer 仍被归还（`ArrayPool` 泄漏检测） / `IStreamFactory` 重试两次后第一次的 `Stream` 已关闭。

19. **基准**（`src/Benchmark`）：零配置路径的分配字节数与耗时、配置 Retry 但一次成功、503 重试一次、退避中取消。
    验收：零配置路径不随 `Retry` 特性引入产生任何回归。

## 已知风险（实现时需回头确认）

- `ApiContext.Metadata` 是 `Dictionary<string, object?>?`，由源生成器在编译期决定是否生成实例化代码（方法或参数上存在 `[Metadata]` 才生成，容量 = 静态 Key 数 + 被修饰参数数）；参数值为 `null` 时写 `Key: null` 而非跳过；静态 Key 与参数级 Key 重名不做编译期消除，靠"静态先写、参数后写"覆盖。验收基线"每次请求仅两个分配"只在**无 `[Metadata]`** 的方法上成立，基准场景要分别测有/无 Metadata 两条路径。
- 泛型方法的 pipeline 在首个单态化时构建并共享（ADR `0001`）：已在设计上收敛为“共享语义等价”，但“predicate 不得引用方法类型参数”是运行期契约，无法静态检测（用户 predicate 是普通泛型方法），只能在文档与接口注释里约束。
- `Build()` 与首次请求的竞态已收敛为"单不可变 `BuiltConfig` 引用 + `Volatile`"，实现时不要退化成 `bool _isBuilt` 加独立数组字段（两个 store，ARM64 上可能重排）。
- `IStreamFactory` 的三条契约（同步、每次新实例、所有权转移）无法静态或运行期检测，返回同一实例会造成"第二次尝试发送已读尽的流"这类静默错误，只能靠文档与接口注释约束。
- `ResiliencePipeline` 没有公共 `Dispose`，槽位生命周期与接口组实例绑定；将来若加 CircuitBreaker 等持有 timer 的策略，CAS 失败方丢弃自己构建的 pipeline 会变成真泄漏。

## 已落地（保持与代码同步）

- **P0 全部**：`RequestId` / `RequestIdGenerator` / `ApiContext` / `ResourceManager` / 三个异常类型；`src/RestFetch.Tests` 有 14 个单元测试通过。
- **P1 属性**：18 个 Attribute 文件全部落地（`internal` + `[CompilerGenerated]`，无 `[EmbeddedAttribute]`——它在用户编译里不存在）。参数类型三态用 `enum TakeOwnershipOfBody`、时间用 `double` 秒 + `-1` 哨兵。
- **P1 运行时选项**：`RetryOptions<TResponse>` / `TimeoutOptions` / `RetryPredicateArguments<TResponse>`。
- **P1 序列化契约**：`IRequestBodySerializer{,<TRequestBody,TRequestBodyContent>,<TRequestBodyContent>}`、`IResponseBodyDeserializer{,<TResponse,TReturn>,<TResponse>}`、`RequestBodySerializer.Json`、`ResponseBodyDeserializer.Json`（只走 `JsonTypeInfo` 路径，`JsonContent.Create(object, Type, ...)` 带 `RequiresUnreferencedCode`/`RequiresDynamicCode`，AOT 下不成立）。
- **P2 第一阶段**：`RestFetchGenerator` 用 `RegisterPostInitializationOutput` 注入全部 Attribute（资源名排序，保证增量稳定）；`CreateSyntaxProvider` 发现接口组（`Parser` → `ApiGroupModel`/`ApiMethodModel`/`ParameterModel`，全部 record + `EquatableArray` + `LocationInfo`）；诊断 `RF0001`–`RF0007` 已实现并在样例工程验证全部命中。请求方法体生成尚未接入。

### 已决策

- 默认 JSON 序列化器的**快路径**走 `JsonSerializerContext` → `JsonTypeInfo<T>`（零反射、AOT 安全）；`JsonContext` 为 `null` 时**回退到反射**，与设计文档中的示例实现一致。反射回退集中在 `CreateByReflection` / `ParseByReflection` 两个私有方法里，用 `#pragma warning disable IL2026, IL3050` 局部消除裁剪告警，并在入口用 `RuntimeFeature.IsDynamicCodeSupported` 阻断 AOT 场景、抛出可执行的错误信息。用户（仓库所有者）明确授权该 suppression 与 `AGENTS.md` 的"禁止 suppression"规则冲突时以本决策为准。
- 已补 5 个测试覆盖两条路径 + `204 No Content`：`RequestBodySerializerFastPathUsesJsonTypeInfo` / `RequestBodySerializerFallbackUsesReflection` / `ResponseBodyDeserializerFastPathUsesJsonTypeInfo` / `ResponseBodyDeserializerFallbackUsesReflection` / `ResponseBodyDeserializerNoContentReturnsDefault`（测试总数 19，全绿）。

- **P2 运行时契约**（已完成，25 个测试全绿）：`IHttpClientProxyService<TResponse>` / `IHttpClientProxy<TSelf, TResponse>` / `IHttpClientProxy`、`IRestFetchApiService<TSelf, TResponse>` / `IRestFetchApi<TSelf, TResponse>` 及两个非泛型简写、`HttpClientProxyOptions`（`HttpClientProxyMessageHandlerOptions` / `HttpClientProxyFactoryOptions`）、默认传输 `HttpClientProxy`（`HttpRequestMessage` 与工厂产出的 `HttpClient` 一律交给 `ResourceManager`；`BaseAddress` 未标 `required`——标了会让 `new HttpClientProxy()` 与 `Create()` 两条路径都必须显式赋值，收益为零）。`ResourceManager.Register` 已按文档改名为 `TakeOwnership`。契约可用性由 `src/RestFetch.Tests/HttpClientProxyTests.cs`（含手写 `FakeApi` 实现 `static abstract Create` 四个重载 + 所有权共享/接管两条断言）证明。
- **下一步（P2 方法体生成）**：生成 `Client` 字段与四个 `Create`、`Build()`/`BuiltConfig`/`_config` 单字段发布、`Dispose()`；再按编译期信息生成每个方法的 URL 构造 / Header 合并 / Query 序列化 / Body 序列化 / 管道槽位 `SendAsync` / 反序列化 / 四次 Hook 调用。

### P2 方法体生成（已完成，端到端验证通过）

生成器现在会为每个接口组产出完整实现（`src/RestFetch.SourceGenerator/Emitter.cs`）：

- 类声明同时实现 `IDisposable` 与 `IRestFetchApi<TSelf>`；构造函数、`Create` 重载、10 个配置方法、`Build()`、`Dispose()` 全部生成。
- 每个请求方法生成公开的 `partial` 实现 + 私有 `__Xxx` 实现；URL 直接拼接（固定路径），`ApiContext` 参数化构造（`RequestIdGenerator.NextId()`、`Client.Options`、`httpMethod: global::RestFetch.GetAttribute.Method`）。
- **零成本路径**：`BuiltConfig.Pipelines[i]` 为 `null` 时不分配 `ResilienceContext`、不进 Polly，直接 `Client.SendAsync<TRequestBodyContent>(null, __context, __resourceManager, __token)`。
- **管道路径**：`ResilienceContextPool.Shared.Get(__token)` → `Properties.Set(ApiContextKey, __context)` → `ExecuteAsync(callback, __resilienceContext, state)` → `finally` 归还。回调是 `static` 的，状态用 4 元组 `(Client, __context, __resourceManager, __token)`，因此闭包零分配。
- 未 `Build()` 时抛 `InvalidOperationException`（取代被 Release 剥掉的 `Debug.Assert`）。
- 形态不受支持时：方法级报 `RF0008`，接口组级（嵌套/泛型/interface）报 `RF0009`，不生成代码。

实测（临时工程，已删除）四组场景全绿：零成本 1 次调用、`500 → 500 → 200` 共 3 次调用后成功、持续 500 共 3 次调用、未 `Build()` 抛 `InvalidOperationException`。

踩到的坑（已修，勿回退）：

1. `ExecuteAsync` 的正确重载是 `(callback, ResilienceContext context, TState state)`——context 在 state **之前**；参数顺序写反会因 `ResilienceContext → CancellationToken` 的隐式转换而选中 `(callback, TState, CancellationToken)`，报 `CS0411`/`CS8130`。
2. `AddRetry`/`AddTimeout` 在 `Polly.RetryResiliencePipelineBuilderExtensions` / `Polly.TimeoutResiliencePipelineBuilderExtensions`，生成文件里没有 `using`，必须写成 `global::Polly.RetryResiliencePipelineBuilderExtensions.AddRetry(__builder, options)`。
3. 属性类名是 PascalCase（`GetAttribute`），HttpMethod 常量名是 `GET`；生成 `global::RestFetch.GETAttribute.Method` 会 `CS0234`。
4. `SymbolDisplayFormat.FullyQualifiedFormat` 不带可空引用修饰符，返回类型会丢 `?` 并与用户的 `partial` 声明不匹配（`CS8819`）。
5. 配置字典的值类型必须可空（`Dictionary<string, RetryOptions<TResponse>?>`），否则 `AddRetryFor(name, null)` 触发 `CS8601`。

### P3 异常工厂（已完成）

- `src/RestFetch.Common/IExceptionFactory.cs`：`IExceptionFactory<in TResponse>`（`static abstract ValueTask<Exception?> CreateException(TResponse, ApiContext, CancellationToken)`）+ 非泛型 `IExceptionFactory: IExceptionFactory<HttpResponseMessage>`。
- `src/RestFetch.Core/DefaultExceptionFactory.cs`（早期版本同步不读体，**最终契约已改为异步读取错误响应体写入 `RestFetchApiException.ResponseBody`**）：`!IsSuccessStatusCode` → `RestFetchApiException`，`2xx` → `null`。
- `src/RestFetch.Common/RestFetchApiException.cs`：`RestFetchException` 派生，携带 `ApiMethodName`/`RequestId`/`Version`/`ReasonPhrase`/`StatusCode`，`ResponseBody` 为 `init`（自定义工厂按需填充）。
- 生成代码：拿到响应后立刻 `__resourceManager.TakeOwnership(__response)`（最后一次的 `TResponse` 归请求生命周期，中间尝试的由 Polly 释放，重复释放依赖 `Dispose()` 幂等），随后调用工厂，非 `null` 就 `throw`（走 `catch` → `DisposeSilently()`）。工厂解析链：方法级 `[ExceptionFactory<T>]` → 类型级 → `DefaultExceptionFactory`；`ConfigureAwait` 按同一优先级取值。
- 新增诊断 `RF0010`：`[ExceptionFactory<T>]` 的 `T` 没实现 `IExceptionFactory`/`IExceptionFactory<TResponse>`（遍历 `AllInterfaces`）。
- 新增 `src/RestFetch.Tests/ExceptionFactoryTests.cs` 4 个用例；总计 29 测试全绿。实测（临时工程，已删除）：默认工厂 `500` → `RestFetchApiException status=InternalServerError id=N`；`[ExceptionFactory<CustomFactory>(ConfigureAwait = true)]` → 自定义异常按方法名与 `RequestId` 生成。

### P3 Hook 生成（已完成，端到端验证通过）

- `src/RestFetch.Common/Hooks.cs`：`IBeforeSendHook<in TRequestBodyContent>`（+ 非泛型别名 `IBeforeSendHook`）、`IAfterResponseHook<in TResponse>`（+ 别名）、`IOnSuccess`、`IOnError`。
- 模型改为通用 `HookModel(string Kind, string TypeName, bool ConfigureAwait)` + `ApiGroupModel.Hooks`/`ApiMethodModel.Hooks`：`[ExceptionFactory]` 只是 Kind 之一，再加 Hook 只需在 `Parser.HookKinds` 表里加一行；方法级优先于类型级。
- 生成顺序按文档「Hook 调用顺序」：`BeforeSend` → `SendAsync`（含重试管道）→ `TakeOwnership(__response)` → `AfterResponse` → `ExceptionFactory` → 反序列化 → `OnSuccess` → `Dispose()` 返回；`catch` 里先 `OnError`（自身异常吞掉，保留原异常）再 `DisposeSilently()`。
- `BeforeSend` 只执行一次（请求维度，不在重试单元里）；body 实参当前恒为 `(HttpContent?)null`，等 `[Body]` 生成后替换为真实 content。
- 生成的调用必须写成 `BeforeSend((HttpContent?)null, ...)` 而不是 `BeforeSend<HttpContent>(null, ...)`：实现了非泛型别名（方法非泛型）时会因显式类型实参报 `CS0308`。
- `RF0010` 消息参数化为 成员名/类型名/接口名/Attribute 名，类型名用 `MinimallyQualifiedFormat`（诊断给用户看，代码生成才用 `global::` 全名）。
- 顺手修掉三个既有缺陷：① `DiagnosticDescriptors.Map` 只登记了 7 个 Id，`Get()` 用索引器，一旦触发 `RF0008`/`RF0009`/`RF0010` 就抛 `KeyNotFoundException` → 整个生成器静默失效（`CS8785`），现补齐全部登记并加 `Unregistered` 兜底；② 每个方法都生成同名 `__BuildUrl(int)` 私有方法，多方法时 `CS0111`，现按序号命名 `__BuildUrl{index}()`；③ `AddRetry`/`AddTimeout` 的 Polly 重载与本库重载同时存在，`AddRetry()` 无法调用（`CS0121`），现给自己的选项类型加 `= null` 默认值。
- `Directory.Build.props`：`CompilerGeneratedFilesOutputPath=GeneratedFiles` 目录在项目目录内，会被默认 `Compile` 通配包含，`-p:EmitCompilerGeneratedFiles=true` 之后二次编译出现 `CS0111`/`CS0579` 重复定义；已加入 `DefaultItemExcludes`。
- 实测（临时工程，已删）：`[on-success] body=Payload` / `body=<null>`（`Task` 方法）、方法级 `[OnError]` 覆盖类型级、`OnError` 自身抛异常被吞掉且原 `RestFetchApiException` 照常抛出；`RF0010` 报 `'NotAHook' 没有实现 RestFetch.IOnSuccess, 因此不能用于 '[OnSuccess<NotAHook>]' (成员: GetHealth)`。29 个测试全绿，生成器 Release 构建 0 warning。

### P3 `[Header]` 生成（已完成，端到端验证通过）

- 模型：`HeaderModel(string Key, string? Value)`（编译期静态头，`Value` 为 `null` 表示取消）+ `DynamicHeaderModel(string? Key)`（`Key` 为 `null` 表示 `IEnumerable<KeyValuePair<string,string>>` 展开）；`ApiMethodModel.StaticHeaders` 与 `ParameterModel.DynamicHeaders`。
- `Parser`：`ParseStaticHeaders` 收类型级/方法级（非双参数一律 `RF0003`），`MergeHeaders` 用 `StringComparer.OrdinalIgnoreCase` 建索引、后者覆盖前者、`Value is null` 的条目直接丢弃（取消），输出按首次出现排序；参数级校验：双参数 `RF0003`、单参数要求 `string`、无参要求 `IEnumerable<KeyValuePair<string,string>>`、同一参数多个 `[Header]` 报 `RF0006`。
- 生成代码：静态头落 `private static readonly global::System.Collections.Generic.KeyValuePair<string, string>[] __StaticHeaders{index}`（一键一份、常量数组、运行期零分配）；动态头落 `__BuildHeaders{index}(<动态参数>)`，`new List<KVP>(静态数 + 动态数)` + `AddRange(__StaticHeaders{index})` + 单键 `if (p is not null) __list.Add(new KVP("K", p))` + 展开 `if (p is not null) __list.AddRange(p)`；无任何头时直接传 `headers: null`（零分配）。
- `__headers` 必须在构造 `ApiContext` **之前**声明（`headers:` 是构造函数实参）；`ApiContext` 的 `Headers` 只读，下游 `HttpClientProxy` 对同名头走「`Remove` 再 `TryAddWithoutValidation`」以保证覆盖语义而非追加多值。
- 公开 `partial` 方法的参数表必须按用户声明原序原样重现（`DeclareParameters`），否则 `CS8799`/`CS0759`；实现声明上不复写默认值，否则 `CS1066`。
- 实测（临时工程，已删）：静态去重 + 方法覆盖类型 → `Foo=from-type, X-Both=method`；`[Header("X-Only", null)]` 取消成功；动态 `Content-Length=512` + 展开 `A=1, B=2`、`null` 的可空参数被跳过；`RF0003`×2 与 `RF0006` 均在编译期命中。29 个测试仍全绿，生成器 Release 构建 0 warning。

### P3 `[Param]` / 路径参数（已完成，端到端验证通过）

- 模型：`ParamModel(string? Alias, bool UrlEncode, string? SerializerType)` 挂在 `ParameterModel.Param` 上；`PathParameterModel(string Token, string Name, string? MemberPath, string ParameterName, string ParameterType, bool UrlEncode, string? SerializerType)` 为 `ApiMethodModel.PathParameters`（路径里每个 `{...}` 一条）。
- 解析：`ParseParamAttribute` 同时读构造函数参数（`[Param("uid")]`）与具名参数（`Alias`/`UrlEncode`）；泛型参数是 `ParamAttribute.AutoSerializer` 时 `SerializerType` 为 null（内置转换）。`ResolvePathParameters` 扫描 `{...}`：有成员路径（`{user.Id}`）时按**参数名**匹配并忽略 `Alias`，否则按 `Alias ?? 参数名`；未命中报 `RF0011`、`[Param]` 未被路径引用报 `RF0012`、`Alias` 为空串报 `RF0013`、两个参数对应同一名称报 `RF0014`。
- 生成：无占位符时仍是 `return string.Concat(<base>, "<path>");`（零分配）；有占位符时 `using var __builder = global::Cysharp.Text.ZString.CreateStringBuilder();` + 逐段 `__builder.Append(...)`，段表达式为 `字符串 ? 原值 : Convert.ToString(x, InvariantCulture)`，再按 `UrlEncode` 包 `Uri.EscapeDataString`；`__BuildUrlN` 的参数表按名字去重（成员路径可能引用同一参数多次）。
- （已被后续小节覆盖）自定义 `[Param<T>]` 转换器当时尚未实现，判别器在 `IsUnsupported` 里返回 true → `RF0008`；现在已支持 `IParamSerializer`/`IParamEncodeSerializer`，非法的实现报 `RF0022`。
- 实测（临时工程，已删）：`/user/{id}` + `[Param] int` → `/user/42`；`[Param("uid")]` → `/user/7`；`{user.Id}/{user.Name}` → `/user/5/a%20b%2Fc`；`[Param(UrlEncode = false)]` → `/user/a b/c`；`RF0005`/`RF0011`/`RF0012`/`RF0013`/`RF0014` 均在编译期命中。29 个测试仍全绿，生成器 Release 构建 0 warning。

### P3 `[Query]`（已完成，端到端验证通过）

- 运行时：新增 `src/RestFetch.WebUtilities/QueryStringSerializerHelper.cs` —— `Alias<TSerializer, T>(string aliasKey, T value) where TSerializer: IAliasQueryStringSerializer<T> where T: allows ref struct`、`ValueOnly<TSerializer, T>(T value) where TSerializer: IQueryStringSerializer<T> where T: allows ref struct`；存在的唯一目的是让生成代码不必写泛型约束就能调用静态抽象接口成员。
- 模型：`QueryModel(string? Alias, bool ValueOnly, string? SerializerType, bool IsNonNullableValueType)`（`SerializerType` 为 null → `global::RestFetch.WebUtilities.QueryString`）；`ParameterModel.Query`。
- 解析：`ParseQueryAttribute`（构造函数第 0 参为 alias，具名 `Alias`/`ValueOnly`）；`ImplementsQuerySerializer` 在 `[Query<T>]` 时要求 `T` 的 `AllInterfaces` 里存在 `RestFetch.WebUtilities.IAliasQueryStringSerializer<参数类型>`（`ValueOnly = false`）或 `IQueryStringSerializer<参数类型>`（`ValueOnly = true`），否则 `RF0015`；非泛型 `[Query]` 的默认序列化器由库保证，不做该检查；`Alias` 空串报 `RF0013`。
- 生成：`__BuildQueryN(...)` 用 `ZString.CreateStringBuilder()` 逐项 `Append`，项之间 `&`；每项包 `if (p is not null)`（不可空值类型不加）；调用点 `var __query = __BuildQueryN(...); if (__query.Length > 0) { __context.Url = string.Concat(__context.Url, "?", __query); }`，在 `__BuildUrlN` 之后。
- 实测：`[Query] int id` + `[Query("name")] string?` + `[Query(ValueOnly = true)] string` → `?id=42&tag1` 与 `?id=42&name=a%20b&tag1`（`Uri.OriginalString` 为编码后形态，`ToString()` 会解码显示成空格，不要误判）；`[Query<QueryString>] object` → `RF0015`。
- 注意：`__BuildQueryN` 每个可空参数都会分配一个 `string`（序列化器返回 `string`），这是 WebUtilities 现有契约决定的；零成本路径只在完全没有 `[Query]` 参数时成立。

### P3 `[Body]`（部分完成：Json/Raw/Stream/StreamFactory/JsonBody）

- 运行时：`src/RestFetch.Common/JsonBody.cs`（`ArrayPool<byte>` + 私有 `PooledBufferWriter`，`Dispose()` 唯一归还点，`implicit operator JsonBody<T>(T)`，`Create(T, JsonSerializerContext?)`）；`src/RestFetch.Common/IStreamFactory.cs`；`RequestBodySerializer` 新增 `Raw`/`StreamSerializer`/`StreamFactory`/`JsonBody` 四个嵌套序列化器（`Stream` 因 `CA1711` 改名 `StreamSerializer`）。
- 模型：`BodyModel(SerializerType, PayloadType, JsonContextType, TakeOwnershipOfArgument, TakeOwnershipOfSerializeResult, ConfigureAwait)`；`ParameterModel.Body`。
- 解析：按参数类型分发（`HttpContent`→`Raw`、`Stream`→`StreamSerializer`、`IStreamFactory`→`StreamFactory`、`JsonBody<T>`→`JsonBody`、其余→`Json`）；`[Body<T>]` 显式指定时只认这五个，其他报 `RF0016`；所有权按真值表 `JsonBody<T>`=(true,true)、`Stream`/`HttpContent`=(false,false)、其余=(false,true)，`TakeOwnershipOfArgument`/`TakeOwnershipOfSerializeResult` 可覆盖（枚举 `TakeOwnershipOfBody.Default/Take/Leave`），`JsonBody<T>` 设成 `Leave` 报 `RF0017`。
- 生成：序列化语句放在 `__Xxx` 的 `try` 开头（`BeforeSend` 之前），顺序为"参数所有权 → 序列化 → 结果所有权"；`__body` 通过 lambda 的 state 元组（第 5 元 `__transportBody`）传给 Polly 回调，静态 lambda 不能直接捕获。
- 实测：`[Body] User` → `JsonContent {"id":1,"name":"a"}`；`[Body] JsonBody<User>` → `ReadOnlyMemoryContent {"Id":2,"Name":"b"}`；`[Body] HttpContent` → `StringContent raw`；`RF0016`/`RF0017` 命中。
- 未做：`OctetStream`/`MultipartFormData`/`SystemString`/`ByteArray`/`ByteMemory`/`Form`/`JsonBuffered` 与自定义 `[Body<T>]` 序列化器（当前统一 `RF0016`）；`ValidateRequestBody`（`AllowUnsafeRequestBody` 的每次请求校验）仍未接入。

### P3 `[Response]`（已完成，端到端验证通过）

- 模型：`ResponseModel(SerializerType, JsonContextType, SkipNullableCheck, ConfigureAwait)`；`ApiMethodModel.Response`。
- 解析：`Parser.ParseResponseAttribute`（只认 `ResponseBodyDeserializer.Json`，其他报 `RF0018`；`JsonContext` 沿 `BaseType` 链校验必须是 `JsonSerializerContext` 派生，否则报 `RF0019`）。
- 生成：`ResponseBodyDeserializer.Json.Parse<返回类型>(__response, __context, <上下文>.Default 或 null, <skipNullableCheck>, __token)` + 按 `ConfigureAwait` 追加 `.ConfigureAwait(false)`（该选项语义为"是否需要 `ConfigureAwait(false)`"，`true` 才追加，与文档 `:788` 一致）。
- 契约变更：`IResponseBodyDeserializer` / `IResponseBodyDeserializer<TResponse, TReturn>` 的 `Parse` 新增 `bool skipNullableCheck` 形参（文档同步），内置 `Json` 不使用它。
- 实测：无上下文（反射）、`[Response(JsonContext = typeof(TestContext))]`（源生成）、`[Response(SkipNullableCheck = true, ConfigureAwait = true)]` 三种均返回正确；`RF0018`/`RF0019` 命中。

### 下一步（P3 余下）——已全部完成，见后续各节

- `[Header]`/`[Query]`/`[Param]`/`[Body]`/`[Response]` 的生成；路径参数替换；`Task<T>` 之外的返回形态；`IAsyncEnumerable<T>`；`OnSseEventError`。
- `[AllowAnyStatusCode]`（文档 `:1310` 的 TODO）：作为"不因响应码抛异常"的简写，避免为一个语义写一个工厂。
- 把 `Temp/gen` 那几组场景固化成 `RestFetch.Tests` 里的测试（需要 tests 项目以 `OutputItemType="Analyzer"` 引用生成器）。
### P3 特殊返回类型：`IAsyncEnumerable<T>`（已完成，端到端验证通过）

- `SseEventResult<T>`（`Value`/`Exception`/`ShouldRethrow`/`IsSuccess`）让生成的迭代器不必在 `try-catch` 内 `yield return`。
- `IOnSseEventError` 的成员是 `static virtual`，默认实现返回 `true`（跳过该事件并继续迭代）；`DefaultOnSseEventError` 作为生成代码的类型实参。
- 生成代码用 `while (true) { MoveNextAsync(); if (Exception is {} e) { if (!ShouldRethrow) continue; OnError(e); throw e; } yield return Value; }`，`OnError` 因此也能覆盖迭代期异常，`finally` 中 `DisposeAsync()` + `ResourceManager.Dispose()`。
- `ParseCore` 必须带 `[EnumeratorCancellation]` 且不能出现在接口签名上（否则 `CS8425`，Release 下是错误）。
- 迭代器路径同样需要 `EmitUrlBuilder`/`EmitQueryBuilder`，漏调会 `CS0103`。
- 未做：`elementType` 为 `string`/`SseItem<T>` 等原始事件形态、`ConfigureAwait` 应用到迭代器、`[AllowAnyStatusCode]`。

### P3 重试安全校验与 `[AllowAnyStatusCode]`（已完成，端到端验证通过）

- `DefaultRetryPredicate.ValidateHttpMethod(HttpMethod, RetryOptions<TResponse>?, ApiContext)`：`POST`/`PATCH`/`CONNECT` 在未设置 `AllowUnsafeHttpMethod` 时抛 `UnsafeRetryHTTPMethodException`。
- `DefaultRetryPredicate.ValidateRequestBody<TRequestBody>(TRequestBody?, RetryOptions<TResponse>?, ApiContext)`：`Stream` 一律拒绝，`HttpContent`/`HttpRequestMessage` 仅在 `AllowUnsafeRequestBody` 下放行，否则抛 `UnsafeRetryHTTPRequestBodyException`。
- `BuiltConfig` 增加 `RetryOptions<TResponse>?[] RetryOptions`；`Build()` 通过 `__BuildPipeline(name, out retryOptions)` 一次性冻结，热路径只读数组下标，不做字典查找。
- 校验只在配置了 RestFetch 形态的重试时执行（Polly 的 `RetryStrategyOptions` 与手写 pipeline 不参与，配置责任在用户）。
- `[AllowAnyStatusCode]`（类型/接口/方法）等价于"不生成异常工厂调用"，与 `[ExceptionFactory<T>]` 同时存在时本 Attribute 优先。
- 实测：`GET + retry` 正常、`POST + Stream`/`POST + HttpContent` 分别命中两种异常、`POST + Json`（`AllowUnsafeHttpMethod = true`）正常；`[AllowAnyStatusCode]` 的类型级与方法级都让 500 走正常反序列化，无属性时仍抛 `RestFetchApiException`。
- 未做（已由下一节完成）：把 `RetryAttribute`/`TimeoutAttribute` 的编译期配置接到 `Build()`。

### P3 编译期 `[Retry]`/`[Timeout]` 接入 `Build()`（已完成，端到端验证通过）

- 覆盖链（覆盖而非合并）：运行时方法级 > 编译时方法级 > 运行时类型级 > 编译时类型级，最终值冻结进 `BuiltConfig` 的 `RetryOptions`/`TimeoutOptions` 数组槽位。
- 类级生成四组按方法序号对齐的静态数组：`__CompileTimeRetryFor`/`__CompileTimeTimeoutFor`（方法级）与 `__CompileTimeRetry`/`__CompileTimeTimeout`（类型级，单元素）；`RetryInitializer`/`TimeoutInitializer` 把 `double` 秒渲染成 `TimeSpan.FromSeconds`，`Ignore` 或全未设置渲染成 `null`。Attribute 里的枚举以 `int` 读取（属性类在 EmbeddedResource 里，生成器看不到类型）。
- `__BuildPipeline(index, methodName, out retryOptions, out timeoutOptions)`：`out` 参数在任何 `return` 之前赋值；`__LookupExact` 只查运行时字典，编译期配置作为兜底。
- `MaxRetryAttempts` 的下界是 1（Polly 8.x 的 `ValidateObject` 拒绝 0，报 `ValidationException: The field MaxRetryAttempts must be between 1 and 2147483647`），因此 `[Retry(0)]` 在解析期被翻译成 `Ignore = true`；`BuiltConfig` 在 `Build()` 里对 `MaxRetryAttempts < 1`、`Delay < 0`、`MaxDelay < Delay` 抛 `ArgumentOutOfRangeException`，把配置错误暴露在配置期而不是首次请求的策略工厂里。
- 超时全部改由生成的代码实现（见 ADR 0006 的实测表）：总超时 = 入口 linked CTS，单次尝试超时 = `__Send` 辅助方法里每次尝试一个 linked CTS，捕获 `OperationCanceledException` 且外层未取消时抛 `RestFetchTimeoutException`；`catch` 里把总超时导致的 OCE 也换成语义明确的 `RestFetchTimeoutException`（`__error` 替换原异常，非替换时保留栈 `throw;`）。
- 回调里的 `ResilienceContext.CancellationToken` 不可用（`CanBeCanceled == false`），生成代码把 `__token` 放进 state 元组，发送时用它而不是策略上下文里的 token。
- 只配 `[Timeout]` 的方法不再建空管道：`__BuildPipeline` 的零成本判定只看 Retry/Polly 配置。
- 请求方法必须是实例方法：`_config`/`Client`/管道槽位都是实例状态，`static` 请求方法按不支持处理（`RF0008`）。
- 实测：`[Retry(2)]` 类型级 + `[Timeout(AttemptTimeout = 0.05)]` → `RestFetchTimeoutException`、calls=3；`[Retry(5)]` + `[Timeout(TotalTimeout = 0.05)]` → `RestFetchTimeoutException`、calls=1（退避期间 token 已取消，重试立即中止）；只配 `AttemptTimeout` → 超时且走零成本路径；`/fast` 重试一次成功 calls=1；无配置 calls=1。
### P3 `[Retry(Predicate)]` / `[Retry(OnRetry)]`（已完成，端到端验证通过）

- 新增 `src/RestFetch.Common/IRetryPredicate.cs`（`IRetryPredicate<TResponse>` + 非泛型别名）与 `IOnRetry.cs`（`IOnRetry<TResponse>` + 别名）；`DefaultRetryPredicate` 由 `static class` 改为 `sealed class DefaultRetryPredicate : IRetryPredicate`，`CreateShouldHandle` 返回的仍是静态 `ShouldHandle`。
- `RetryOptions<TResponse>` 新增 `Func<global::Polly.Retry.OnRetryArguments<TResponse>, ValueTask>? OnRetry`（注意 `OnRetryArguments<T>` 在 `Polly.Retry` 命名空间，不是 `Polly`）。
- 生成器：类级额外生成 `__ShouldHandleFor`（`Func<RetryOptions<T>, Func<RetryPredicateArguments<T>, ValueTask<bool>>>[]`）与 `__OnRetryFor`（`Func<OnRetryArguments<T>, ValueTask>?[]`）两个按方法序号对齐的数组，以及对应的 `__ShouldHandle{i}`/`__OnRetry{i}` 静态方法；覆盖语义与编译期 `RetryOptions` 一致（方法级 `[Retry]` 存在时不再继承类型级的 `Predicate`/`OnRetry`）。
- 运行时 `RetryOptions.ShouldHandle`/`OnRetry` 优先；只有"编译时配置胜出"（`__LookupExact(_retryFor, ...)` 与 `_retry` 都为 null）时才回落到 `Predicate` 生成的判定，保持"覆盖而非合并"。
- 自定义判定生成的是**本库**的 `RestFetch.RetryPredicateArguments<T>`，而 Polly 的 `ShouldHandle` 收的是自己的同名类型，生成代码里必须用 lambda 做一次转换（`args => __shouldHandle(new RetryPredicateArguments<T>(args.Context, args.Outcome, args.AttemptNumber))`）；直接赋值会报 `CS0029`。
- `EmitValidations` 改为按生效的 predicate 生成 `<Predicate>.ValidateRequestBody<T>(...)`；`DefaultRetryPredicate.ValidateHttpMethod` 只在默认判定下生成（自定义判定自带 `httpMethod` 参数，想在构建期拦住就写在 `CreateShouldHandle` 里）。
- 默认判定收敛为白名单：传输异常（`HttpRequestException`/`HttpIOException`/`SocketException`/`TimeoutRejectedException`/`RestFetchTimeoutException`/带内部 `TimeoutException` 的取消）+ 状态码 408/429/500/502/503/504；取消已请求时返回 false。加 `RestFetchTimeoutException` 是因为尝试超时必须可重试，否则与 `[Timeout]` 语义矛盾。
- 诊断：`RF0020 InvalidRetryPredicate`、`RF0021 InvalidOnRetry`（已登记进 `DiagnosticDescriptors.Map`）。
- 实测（临时工程，已删）：`CREATE predicate method=GET attempts=2` / `CREATE predicate method=POST attempts=1`（工厂按方法各执行一次）、`HANDLE #0..#2` + `ONRETRY #0..#1` + `calls=3`、带 body 的 `VALIDATE body=Payload`、非法类型触发 `RF0020`/`RF0021`。
- 未做：`ApiResponse<T>`、`HttpResponseMessage`/`Stream` 返回形态。

### P3 特殊返回形态：`ApiResponse<T>` / 原始响应 / `Stream`（已完成，端到端验证通过）

- 运行时新增 `src/RestFetch.Common/ApiResponse.cs`（`sealed record ApiResponse<T>(HttpStatusCode StatusCode, string? ReasonPhrase, string Url, T? Content, IEnumerable<KeyValuePair<string, IEnumerable<string>>>? Headers)`）与 `src/RestFetch.Common/ResponseStream.cs`（`sealed class ResponseStream : Stream`，委托读/写/定位，`Dispose()`/`DisposeAsync()` 一起释放内部流与 owner，幂等，内部流释放抛异常时 owner 仍会被释放）。
- `ResourceManager.Release<T>(T)`：把已注册资源摘出但不释放（就地左移保持 LIFO 顺序），只给"成功路径把响应交给调用方"的两种形态使用。
- 生成器：`ClassifyReturnShape(string?)` 返回 `Value`/`ApiResponse`/`RawResponse`/`Stream` 四态；比较前 `TrimEnd('?')`（`Task<HttpResponseMessage?>` 尾部有可空标注）；`ApiResponsePayloadType` 用首个 `<` 与最后一个 `>` 切割，不能按长度算（外层 `?` 会让长度公式差一，生成 `Parse<Payload?>>` 这类双尖括号）。
- `Task<TResponse>` 与 `Task<Stream>` 不生成异常工厂调用；`Stream` 分支 `new ResponseStream(await __response.Content.ReadAsStreamAsync(__token), __response)` 后 `Release(__response)`；`ApiResponse` 分支把 `Headers` 与 `Content.Headers` 合并后 `Enumerable.ToArray` 物化。
- 测试：`src/RestFetch.Tests/ResponseShapeTests.cs` 8 个用例（record 值语义、`ResponseStream` 双释放/异常路径/`DisposeAsync`、`Release` 不释放且保持 LIFO、未注册资源返回 false）。总数 37 全绿。
- 实测（临时工程，已删）：`API status=OK reason=Fine url=http://127.0.0.1/api id=7 name=a headers=Content-Type:application/json; charset=utf-8`、`RAW status=500 content=oops`（不抛异常）、`STREAM body=stream-body` + `STREAM disposed=ObjectDisposedException`。

### P3 `IAsyncEnumerable<T>` 的数据形态与迭代器路径修复（已完成，端到端验证通过）

- `src/RestFetch.Common/ResponseAsyncEnumerableDeserializer.cs` 重写为"共享行读取 + 可替换数据映射"：新增 `internal interface ISseDataMapper<TReturn> { static abstract TReturn? Map(string data, JsonSerializerContext? jsonContext); }` 与四个实现（`JsonDataMapper`/`RawStringDataMapper`/`JsonNodeDataMapper`/`JsonDocumentDataMapper`），核心 `ParseCore<TReturn, TMapper, TSseEventOnError>` 只做 SSE 分行、`data:` 拼接与 `IOnSseEventError` 分发，四个公开容器类 `Json`/`RawString`/`JsonNodeDeserializer`/`JsonDocumentDeserializer` 仅转发。用 `static abstract` 而不是 `Func<T>` 是为了每个迭代器零分配。
- 生成器 `ResolveAsyncEnumerableDeserializer(method, elementType)` 按元素类型选容器：`string` → `RawString`、`JsonNode` → `JsonNodeDeserializer`、`JsonDocument` → `JsonDocumentDeserializer`、其余 → `Json`；`[Response<T>]` 显式指定时优先。
- 迭代器路径的四个既有缺陷（此前 SSE 只在"无重试、无超时"的简化场景验证过，接入 `[Timeout]` 后才暴露）：
  1. `using var __totalCts = __timeoutOptions?.TotalTimeout is { } __totalTimeout ? ... : null;` 的模式变量作用域出不了三元表达式 → 改为先 `var __totalTimeout = __timeoutOptions?.TotalTimeout;`，`CancelAfter(__totalTimeout!.Value)`。
  2. `ExecuteAsync` 的 state 元组末尾写的是 `__token`，而迭代器里的局部变量叫 `__effectiveToken` → `CS0103` + `CS8821`（静态匿名函数被判定为引用 `this`）。
  3. `__config.Pipelines[i]` 在 `if (... is null)` 之后跨 lambda 再取一次，可空收窄丢失 → `CS8602`；改为先 `var __pipeline = __config.Pipelines[i];`。
  4. `catch (global::System.Exception __exception)` 在没配 `IOnError` 时变量未使用 → `CS0168`；改为无名的 `catch (global::System.Exception)`。
  另外 `AfterResponse`/`ExceptionFactory`/`OnSuccess`/`OnError` 在迭代器路径统一改用 `__effectiveToken`（总超时到期要能中断这些 Hook），`ValidateHttpMethod` 改为按生效的 predicate 生成。
- `IQueryStringSerializer` 调用的可空性缺陷：`[Query] string? name` 曾生成 `Alias<QueryString, string?>`，而默认 `QueryString` 实现的是 `IAliasQueryStringSerializer<string>` → `CS8631`。`QueryModel` 增加 `ValueTypeName`，可空引用类型去掉 `?` 后再作泛型实参（生成代码里参数已判过 null）；值类型保持 `int?` 原样。
- `src/RestFetch.Examples` 现在可编译可运行：新增 `src/RestFetch.Examples/C12.cs`（`[BaseAddress]`/`[Header]`/`[Param]`/`[Query]`/`[Retry]` 覆盖样例 + 不联网的 `MockProxy : IHttpClientProxy<MockProxy, HttpResponseMessage>`），`Program.cs` 用 `C12.Create(...)` + `Build()` 调用。顺带修掉 `RestFetch.Examples.csproj` 的一个真 bug：Release 下 SDK 会清空 `CompilerGeneratedFilesOutputPath`，`<Compile Remove="./$(...)/**/*.cs" />` 于是退化成 `./**/*.cs` 吃掉全部源码（`error CS5001: Program does not contain a static 'Main' method`），现加 `Condition="'$(CompilerGeneratedFilesOutputPath)' != ''"`。
- `src/RestFetch.Tests/ResponseShapeTests.cs` 的数组实参提为 `static readonly` 字段（Release 下 `CA1861` 是错误）。
- 构建状态：`dotnet build -c Release RestFetch.slnx` 全绿 0 warning 0 error；`dotnet test`（Debug）37/37。
- 后续：`data` 的流式反序列化（见下一节）。

### P3 自定义请求体序列化器 / 响应体反序列化器（已完成，端到端验证通过）

- 请求体：`[Body<TMySerializer>]` 接受实现 `IRequestBodySerializer<参数类型, HttpContent>`（closed：生成代码调用 `Serialize(...)` 不带类型实参）或 `IRequestBodySerializer<HttpContent>`（open：生成代码写 `Serialize<参数类型>(...)`）的类型；两者都不满足时仍报 `RF0016`（文案已改为"只支持内置序列化器"并给出名单）。非 `HttpContent` 的传输请求体（`TRequestBodyContent != HttpContent`）暂不支持，因为 `BeforeSend` 与资源接管都按 `HttpContent` 建模。
- 响应体：`[Response<TMyDeserializer>]` 接受实现 `IResponseBodyDeserializer<HttpResponseMessage, TReturn>`（closed：`Parse(...)` 不带类型实参）或 `IResponseBodyDeserializer<HttpResponseMessage>`（open：写 `Parse<TReturn>(...)`）的类型；否则报 `RF0018`。
- 生成器实现要点：`BodyModel.IsClosedSerializer`/`ResponseModel.IsClosedDeserializer` 两个布尔决定"带不带类型实参"；自定义序列化器的类型名不能加 `RequestBodySerializer.` 前缀（否则生成 `global::RestFetch.RequestBodySerializer.global::UpperSerializer` → `error CS7000: Unexpected use of an aliased name` + `CS0117`），故 `Parser` 里用 `isCustomSerializer` 区分。
- 泛型 `TReturn?` 的坑：`IResponseBodyDeserializer<in TResponse, TReturn>` 的返回类型对**值类型** `TReturn` 来说 `TReturn?` 就是 `TReturn`（没有 `struct` 约束），所以实现 `IResponseBodyDeserializer<HttpResponseMessage, int>` 必须写 `Task<int>`，写 `Task<int?>` 会报 `CS0738`。
- 实测（临时工程，已删）：`/u type=StringContent ct=text/x-upper body=ABC`（closed）、`/e ... ct=text/x-echo body=echo:42`（open）、`skipped=5`（closed 自定义反序列化器返回内容长度，默认 Json 路径返回 `12345`）。

### P3 其余内置请求体序列化器（已完成，端到端验证通过）

- `src/RestFetch.Common/RequestBodySerializer.cs` 补齐 7 个：`OctetStreamSerializer`（`Stream` → `StreamContent` + `application/octet-stream`）、`SystemString`（`string` → `StringContent`，`text/plain; charset=utf-8`）、`ByteArray`、`ByteMemory`（`ReadOnlyMemoryContent`，零拷贝）、`Form`（`IEnumerable<KeyValuePair<string,string?>>` → `a=1%202&b=`，`null` 值按空串，与 `FormUrlEncodedContent` 语义一致）、`JsonBuffered`（`ByteArrayContent` + `application/json`，可在 `BeforeSend` 里取字节做签名）、`MultipartFormData`（每个文件一个 part）。
- `JsonBuffered` 的快路径用**非泛型**重载 `JsonSerializer.SerializeToUtf8Bytes(value, typeof(TRequestBody), jsonContext)`：泛型重载会因 `JsonTypeInfo<TRequestBody>` 与形参 `JsonTypeInfo<TRequestBody?>` 的可空性差异报 `CS8620`；反射回退仍受 `RuntimeFeature.IsDynamicCodeSupported` 守卫并带 `IL2026/IL3050` pragma。
- 新增 `src/RestFetch.Common/RestFetchFileInfo.cs`：`(name, fileName, Func<Stream> openRead, contentType)` 为推荐形态（每次尝试拿新流，Retry 安全）；`(fileName, byte[], contentType)` 从内存构造（可重放）；`(fileName, Stream, contentType)` 只能发送一次（文档已写明）；`static FromFileInfo(FileInfo)` 把字段名固定为 `file`。
- 生成器：`Parser.IsFileLike` 让 `FileInfo`/`RestFetchFileInfo` 及其 `IEnumerable` **自动**落到 `MultipartFormData`（无需显式 `[Body<T>]`）；显式指定时允许 `JsonBuffered`/`SystemString`/`ByteArray`/`ByteMemory`/`Form`/`OctetStreamSerializer`/`MultipartFormData`，`RF0016` 的文案改为"只支持内置序列化器"并列出名单。
- 命名约束：`CA1711` 禁止类型名以 `Stream` 结尾，故文档表格里的 `OctetStream` 实际叫 `OctetStreamSerializer`（与既有 `StreamSerializer` 一致），设计文档表格已同步。
- 测试：`src/RestFetch.Tests/RequestBodySerializerTests.cs` 9 个用例（`SystemString`/`ByteArray`+`ByteMemory`/`Form` 编码/`JsonBuffered` 反射与 `JsonTypeInfo` 两路径/`OctetStreamSerializer` 内容类型/多文件与单文件 multipart/`FromFileInfo` 每次 Opening 新流）。总数 51 全绿，Release 构建 0 warning。
- 实测（临时工程，已删）：`/s type=StringContent ct=text/plain; charset=utf-8`、`/f ... body=a=1%202&b=`、`/j type=ByteArrayContent ct=application/json body={"Id":9}`、`/o ct=application/octet-stream`、`/mf ... body=f.txt`、`/one type=MultipartFormDataContent body=g.txt`（自动分派生效）。

### P3 SSE 元数据形态 `SseEvent` / `SseEvent<T>` / `SseItem<T>`（已完成，端到端验证通过）

- 运行时新增 `src/RestFetch.Common/SseEvent.cs`：`readonly struct SseEvent`（`Id`/`EventType`/`Data` 为 `string?`）与 `readonly struct SseEvent<T>`（`Data` 为 `T?`），都实现 `IEquatable<T>`/`==`/`!=`/`GetHashCode`，并提供 `SseEvent<string> → SseEvent` 的隐式转换（struct 无法互相继承，只保证布局一致）。
- `SseEventResult<T>` 增加 `Id`/`EventType` 两个属性与 `FromValue(value, id, eventType)`/`FromException(exception, shouldRethrow, id, eventType)` 重载；`CompleteAsync` 转发时保留元数据，因此 `IOnSseEventError` 跳过/重抛后元数据不丢。
- 解析器（`ResponseAsyncEnumerableDeserializer.ParseCore`）现在识别 `event:` 与 `id:` 行：`event` 只对当前消息生效、分发后重置；`id` 按 SSE 规范作为"最后事件 ID"跨消息保留（实测第三条消息没有 `id:` 时仍带着上一条的 `2`）。
- 生成器：`ApiMethodModel` 增加 `AsyncEnumerablePayloadType`/`AsyncEnumerableContainer`；`Parser.SseContainerKind` 只认三种已知容器（`System.Net.ServerSentEvents.SseItem<T>`、`RestFetch.SseEvent<T>`、非泛型 `RestFetch.SseEvent`），其余类型当"元素即 data 结果"处理。反序列化器只负责 `data → payload`，容器由生成代码在 `yield` 处构造：`new SseEvent<T>(__item.Id, __item.EventType, __item.Value)`、`new SseEvent(...)`、`new SseItem<T?>(__item.Value, __item.EventType ?? "message") { EventId = __item.Id }`（BCL 的 `EventId` 是 `init` 属性，不能先构造再赋值）。
- 泛型实参的可空性有两个坑：`Parse<TReturn>` 的 `TReturn` 必须是**去 `?`** 的形式（反序列化器返回 `SseEventResult<TReturn?>`），而 `__item` 的声明要补回 `?`；`SseItem<T?>` 的实参要用去 `?` 后的类型再补一个 `?`，直接拼原类型会得到 `User??`。
- 测试：`src/RestFetch.Tests/SseEventTests.cs` 5 个用例（元数据、隐式转换、相等性、成功/失败结果保留元数据与 `ShouldRethrow`）。总数 42 全绿。
- 实测（临时工程，已删）：`EVENT id=1 type=user data=11/a`、`RAW id=2 type=null data=plain-text`、`BCL eventId=2 type=user data=22`。
- 未做：`data` 的流式反序列化（设计文档 `:1636` 已标 `PARTIAL`）。

### P4 回归测试：生成代码端到端（已完成）

`src/RestFetch.Tests/GeneratedApiTests.cs` 在测试项目内直接声明接口组（`Directory.Build.targets` 的 `_InjectRestFetchSourceGeneratorLocally` 会把生成器 DLL 注入所有项目，测试项目无需额外 `OutputItemType="Analyzer"`），用 `ScriptedProxy`（按脚本出响应、记录 URL/头/体）覆盖 9 条路径：路径参数 + `[Query]`（含 `ValueOnly`）+ 静态/动态 `[Header]` 落到底层、`[Body]` JSON 序列化与 `Content-Type`、重试直到成功、重试耗尽抛最后状态码、`[Retry(0)]` 不回落类型级配置、Hook 顺序（成功/失败各一条）、SSE 逐元素产出。

这轮测试暴露并修掉了两个生成器缺陷：

- `IAfterResponseHook` 原本在 `ExecuteAsync` 之后执行（整条管道只跑一次），与文档顺序（`SendAsync → AfterResponse → CreateShouldHandle → OnRetry`）不符。现在 `TakeOwnership` + `AfterResponse` 都移进每次尝试的 `__Send<MethodName>` 里，中间尝试的响应归尝试生命周期（Polly 释放，重复释放依赖 `Dispose()` 幂等），最后一次随 `Promote` 进请求生命周期。
- `[Retry(Ignore = true)]` / `[Retry(0)]` / `[Timeout(Ignore = true)]` 在方法级原本会回落成类型级配置（例如给 POST 方法加 `[Retry(0)]` 仍然被类型级重试），与文档 `:1927`"可以在方法级通过它来忽略此方法"不符。现在生成 `__HasCompileTimeRetryFor`/`__HasCompileTimeTimeoutFor` 两个 bool 数组，方法级存在配置（哪怕是 `Ignore`）时短路覆盖链，不再回落。

### P4 基准（已完成）

`src/Benchmark/RestFetchBenchmarks.cs`，`NullProxy` 是不联网的 `IHttpClientProxy<NullProxy, HttpResponseMessage>`（直接返回空的 200 响应），四个场景：

| 场景 | 含义 |
|---|---|
| `TransportOnly` | 手工调 `IHttpClientProxyService.SendAsync` + 自建 `ResourceManager`，作为"传输层 + 响应对象"的基线 |
| `ZeroCostPath` | 无 `[Retry]`/`[Timeout]` 的 `Task Ping()`：不进 Polly、不分配 `ResilienceContext` |
| `WithRetryPipeline` | `[Retry(1, Delay = 0)]` 且首次即 200：管道存在但只有一次尝试 |
| `PathQueryAndHeaders` | `[Param]` + `[Query]` + 静态/动态 `[Header]` 全开 |

`--dry` 只做预热（CI 用），`--short` 用 `Job.ShortRun` 取数。本机（Hyper-V 虚拟机，`Job.ShortRun`，单次结果，非严格测量）：

| Method | Mean | Allocated | 相对 TransportOnly |
|---|---|---|---|
| `TransportOnly` | 13.0 ns | 208 B | 1.00× |
| `ZeroCostPath` | 40.4 ns | 456 B | 2.19× |
| `WithRetryPipeline` | 162.6 ns | 456 B | 2.19×（时间 4×） |
| `PathQueryAndHeaders` | 112.9 ns | 776 B | 3.73× |

两个结论已经可用：**零成本路径的框架自身开销 ≈ 248 B/次（`ApiContext` + `ResourceManager` 两个对象，与设计文档的"仅两个分配"一致），加一条 `Retry` 管道不增加稳态分配**（`ResilienceContextPool` 复用生效，只加约 120 ns 的策略调度成本）；`[Query]` 那 320 B 全在 `IQueryStringSerializer` 返回 `string` 的契约上（已在 `[Query]` 小节记为遗留项）。

### P3 类型级 `[Query]` 与文档 TODO 对账（历史记录 — 类型级 `[Query]` 后续已按设计文档收口移除，仅允许参数级标注）

- **类型级 `[Query]`**：`Parser.ParseGroup` 解析类型上的 `[Query]`，`ParseMethod`/`ParseParameter` 逐层下传；参数没写任何角色注解时按类型级配置成为查询参数（`ApplyGroupQuery` 只继承 `Alias`/`ValueOnly`/`Serializer`，`IsNonNullableValueType` 与泛型实参由具体参数类型决定）。参数上的 `[Param]`/`[Body]`/`[Header]`/`[Query]` 一律优先。`CancellationToken` 不参与。`[Query<T>]` 在类型上时同样会走 `RF0015` 校验。
- **文档 TODO 对账**（`docs/zh-cn/HTTP请求库设计文档.md`）：`:676` 类型级 `[Query]` → `DONE`；`:1790`/`:1791`/`:1792` 三条 `ApiContext` 池化 TODO → `DONE(不采纳)` 并写明 ADR 0003 的理由（逃逸后无归还点）；`:2323` "同名重载方法应报错" → `DONE`（改为共享 pipeline 槽位 + 警告级诊断，ADR 0001）。
- **`RF0018` 文案**：从"尚未实现, 目前只支持默认 Json"改为"不适用于该方法的返回类型: `Task<T>` 需要实现 `IResponseBodyDeserializer<HttpResponseMessage, 返回类型>`, `IAsyncEnumerable<T>` 需要实现 `IResponseAsyncEnumerableDeserializer<HttpResponseMessage>`"，覆盖文档 `:1642` 的"形状不匹配应当报错"。
- 新增测试 `ClassQueryApiTests` 两条：`/search?term=a%20b&page=2`（未注解参数自动成查询参数）、`/typed/7?name=n`（`[Param]` 优先于类型级 `[Query]`）。总数 62 全绿。

### P3/P4 SSE `data` 流式反序列化（已完成）

- **契约**：`ISseDataMapper<TReturn>.Map(in ReadOnlySequence<byte> data, JsonSerializerContext? jsonContext)` —— 映射器拿到的是**未解码的 UTF-8 字节序列**，可以直接喂给 `Utf8JsonReader`/`JsonDocument.Parse(ReadOnlySequence<byte>)`，不再先变成 `string`。四个实现：`JsonDataMapper<TReturn>`（`JsonTypeInfo<TReturn>` 快路径 + 反射回退）、`RawStringDataMapper<TReturn>`、`JsonNodeDataMapper<TReturn>`、`JsonDocumentDataMapper<TReturn>`。
- **解析器**：`ResponseAsyncEnumerableDeserializer.ParseCore` 改用 `PipeReader.Create(stream)`。每条 `data:` 行只记录为缓冲区里的若干 `ReadOnlyMemory<byte>` 段，分发时才用 `PayloadSegment : ReadOnlySequenceSegment<byte>` 串成一条序列，行间插入静态 `"
"` —— 负载字节零拷贝。
- **三个必须记住的坑**：
  1. `AdvanceTo` 不能越过尚未分发的事件（`lines` 里保存着它的切片），否则内存被回收后再读就是脏数据；但同时**不能重复解析**已解析的字节，否则 `data: xxx` 会被加两次。解法是 `pendingBytes`：记住从 `consumed` 到"解析停在哪"的偏移，每次读进来先 `result.Buffer.Slice(pendingBytes)`。
  2. 一行可能横跨多个管道段，所以 `lines` 存的是"段的列表"，`
` 必须插在**行边界**而不是段边界（否则 256 KB 负载会多出 64 个 `
`，实测 `actual=262208` vs `expected=262144`）。
  3. `yield` 不能出现在带 `catch` 的 `try` 里，取消只能用 `cancelled` 标志 + `break`；`finally` 里 `await reader.CompleteAsync()` 是允许的。
- **新增测试** `src/RestFetch.Tests/SseStreamingTests.cs` 8 条：多行 `data` 以 `
` 连接、注释行忽略、CRLF、3 字节分块下事件跨读存活、256 KB 单事件完整、`id` 跨事件保留、分块 JSON 解析、坏 JSON 交由 `DefaultOnSseEventError` 跳过（`ShouldRethrow == false`）。总数 **70** 全绿。
- 文档同步：`:662` SSE 解析器 TODO → `DONE`；`:1638` PARTIAL → `DONE`（写明两条代价：巨大事件会撑大管道缓冲、需要维护 `pendingBytes`）；`:1642`/`:1643` 两条返回类型校验 TODO → `DONE`（`RF0018` 形状感知）。

### P3 `[Param<T>]` 自定义转换器 + 角色叠加（已完成，端到端验证通过）

- **运行时**：`src/RestFetch.Common/IParamSerializer.cs` 定义 `IParamSerializer<in TValue, out TReturn>.Serialize(string aliasKey, TValue value)` 与 `IParamEncodeSerializer<in TValue, out TReturn>.Encode(string aliasKey, TValue value)`。两者的差别只在于"编码由谁负责"。
- **校验（`RF0022`）**：`Parser.ImplementsParamSerializer` 按 `UrlEncode` 决定期望接口 —— `true` 要求 `IParamEncodeSerializer<参数类型, TReturn>`，`false` 要求 `IParamSerializer<参数类型, TReturn>`；非泛型 `[Param]` 与 `[Param<...AutoSerializer>]` 走内置转换，不校验。实测：只实现 `IParamSerializer` 却写 `[Param<T>]`（`UrlEncode` 默认 `true`）时编译期报 `error RF0022`。
- **生成**：`Emitter.PathSegmentExpression` 在 `SerializerType is not null` 时生成 `Convert.ToString(<T>.Encode/.Serialize(<Literal(Alias 或参数名)>, value), CultureInfo.InvariantCulture)`，并**跳过** `Uri.EscapeDataString`（`Encode` 变体自己编码，否则 `a b` 会变成 `a%2520b`）。
- **角色叠加**：`Parser.ParseParameter` 不再因 `distinctRoles.Length > 1` 报 `RF0006`，`Param`/`Query`/`Body` 由 `distinctRoles.Contains(...)` 决定；`ResolvePathParameters` 的候选条件从 `candidate.Roles.Length != 1` 放宽为 `candidate.Param is not null`。`[Header]` + `[Param]`、`[Header]` + `[Query]` 现可修饰同一参数，只有"同类重复"（例如两个 `[Header]`）仍报 `RF0006`。
- **测试**：`src/RestFetch.Tests/ParamSerializerTests.cs` 6 条 —— `Serialize` 控制文本但不编码（`/slug/hello-world`）、`Encode` 只编码一次（`/enc/name%3Aa%20b`）、`TReturn = int` 走 `Convert.ToString`（`/double/42`）、无转换器时保留内置行为（`/builtin/a b/c`）、`[Param] [Header]` 同参数、`[Query] [Header]` 同参数。总数 **76** 全绿。
- **生成器取舍（`RestFetchGenerator`）**：有 Error 级诊断时**仍然生成代码**。跳过生成会让用户看到"必须实现 `IRestFetchApi.Create()`"这类误导性的 `CS0535`，真正原因 `RF00xx` 反而被埋没；照常生成时错误只落在出问题的那一个方法体上。此结论写在 `RegisterSourceOutput` 的注释里。
- **文档**：`docs/zh-cn/HTTP请求库设计文档.md:584`（`UrlEncode` 与接口配对 → DONE + `RF0022`）、`:594-596`（自定义转换器的求值方式、不叠加编码、角色可叠加）、`:485` 之后（`[Header]` 可与 `[Param]`/`[Query]`/`[Body]` 叠加）。

### P3 `[Query]` 参数级零分配（已完成，端到端验证通过）

- **契约（`RestFetch.WebUtilities`）**：新增 `IQueryStringWriter`（`AppendEncoded(scoped ReadOnlySpan<char>)` / `AppendRaw(span)` / `AppendRaw(char)`）、`ref struct ZStringQueryStringWriter`（持有 `ref Utf16ValueStringBuilder`，`AppendEncoded` 走 `UrlEncoder.Default.Encode`，缓冲区 >256 字符时用 `ArrayPool<char>`）、`IQueryStringAppender<in T>.Append<TWriter>(ref TWriter, ReadOnlySpan<char> aliasKey, T value)`，以及转发用的 `QueryStringSerializerHelper.Append<TSerializer, TWriter, T>`。`aliasKey.IsEmpty` 即 `ValueOnly = true`。
- **默认实现**：`QueryString<TEncoder>` 通过 `QueryString.Appender.cs` 为 `sbyte`/`short`/`int`/`long`/`byte`/`ushort`/`uint`/`ulong`/`float`/`double`/`decimal`/`string` 实现 appender；数字用 `TryFormat(..., CultureInfo.InvariantCulture)` 后**不编码**（与 `QueryString.g.cs` 的 `ToString(InvariantCulture)` 一致），Key 用 `AppendEncoded` 编码。
- **生成器**：`QueryModel` 增加 `IsAppender`；`Parser.UsesQueryAppender` 对显式 `[Query<T>]` 检查 `IQueryStringAppender<参数类型>`（比较前用 `WithValueAnnotation` 去掉 `?`，否则 `string?` 匹配不上 `IQueryStringAppender<string>`），无泛型参数时按内置标量名单判定（该名单必须与 `QueryString.Appender.cs` 同步）；`RF0015` 文案补 `IQueryStringAppender`。
- **URL 与 query 一次成型**：`EmitUrlBuilder` 现在生成 `var __builder = ZString.CreateStringBuilder(); try { ... } finally { __builder.Dispose(); }`，base address、路径段、查询串写进同一个 builder，只在末尾 `ToString()` 一次；`EmitQueryCall`/`EmitQueryBuilder` 已删除，`EmitBuildUrlCall` 的参数表是路径参数与查询参数的并集（按名字去重，同一参数可两用）。
- **两条硬约束（编译期实测）**：`AppendEncoded` 的 `scoped` 不能省（序列化器内 `stackalloc` 传参否则 `CS8350`）；生成代码不能用 `using var __builder`（using 变量不能 `ref` 传递，`CS1657`，改成普通变量加 `try/finally` 才不会漏掉池化缓冲区的归还）。
- **实测**：探针 10 万次 `id=42&name=a%20b&c`，字符串接口路径 80 B/op、appender 路径 64 B/op（即最终字符串本身）。基准 `PathQueryAndHeaders` 从 112.9 ns / 776 B 降到 95.2 ns / 568 B（`ZeroCostPath` 基线 456 B），时间与分配同时下降。`dotnet test` 76 通过、`dotnet build -c Release RestFetch.slnx` 0 warning 0 error。
- **文档**：`docs/zh-cn/HTTP请求库设计文档.md:656-670` 增 `IQueryStringWriter`/`IQueryStringAppender<T>` 契约、优先级（appender > 字符串接口）、默认支持的类型、URL 一次成型与"参数级零分配"的准确定义、以及上述两条硬约束。

### P3 `MediaTypeHeaderValue` 作为 Header 值 / 泛型方法的 `[Param] T`（已完成，端到端验证通过）

- **`MediaTypeHeaderValue`**：`Parser.IsFormattableHeaderValue` 沿 `BaseType` 链匹配 `System.Net.Http.Headers.MediaTypeHeaderValue` / `MediaTypeWithQualityHeaderValue`；`DynamicHeaderModel` 增加 `IsFormattable`，`Emitter` 在 `__BuildHeadersN` 里生成 `parameter.ToString()`（`null` 跳过）。实测 `new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" }` → `Content-Type: application/json; charset=utf-8`，`MediaTypeWithQualityHeaderValue { Quality = 0.5 }` → `application/json; q=0.5`。
- **泛型方法**：`ApiMethodModel` 增加 `TypeParameterList`（`<T, U>`）与 `Constraints`（` where T : ... `）。`Parser.Constraints` 只重排不改写（`class`/`struct`/`unmanaged`/`notnull` 必须在前、`new()` 必须在后），因为 partial 声明的两半约束必须逐字一致。类型形参表与约束必须同时出现在公开 `partial` 方法、私有 `__X`、`__BuildUrlN`、`__BuildHeadersN` 上；所有调用点显式写类型实参（`__BuildHeaders5<T>()` 的参数表里可能根本没有 `T`，推断会 `CS0411`）。
- **顺带修掉的两个形态限制**：① 请求方法没有 `CancellationToken` 参数时，生成代码原先把字面量 `cancellationToken` 当实参传（`CS0103`），现在传 `global::System.Threading.CancellationToken.None`，`IsUnsupported` 的"必须有 token 参数"限制随之删除；② `DeclareParameters` 在方法无参数时不再凭空补一个 `CancellationToken` 形参（那会让公开签名与用户声明不一致）。
- **测试**：`GeneratedApi.GetBookById<T>([Param] T book) where T : IBook` + `[Get("/books/{book.bid}/{book.user.uid}")]` → `http://example.test/books/7/9`；`GeneratedApiTests.TypedHeaderValuesAreFormattedThroughToString` / `NullTypedHeaderValueIsSkipped`。总数 **79** 全绿，`dotnet build -c Release RestFetch.slnx` 0 warning 0 error。
- **文档**：`docs/zh-cn/HTTP请求库设计文档.md:491`（`MediaTypeHeaderValue` → DONE）、`:600`（泛型形参 → DONE，含两半约束一致与显式类型实参两条实现约束）。

### P3 `IObservable<T>` 返回类型（已完成，端到端验证通过）

- **不新增反序列化器接口**：`IObservable<T>` 与 `IAsyncEnumerable<T>` 共用 `IResponseAsyncEnumerableDeserializer<TResponse>`、`ISseDataMapper<TReturn>`、`[OnSseEventError<T>]`、`SseEvent`/`SseEvent<T>`/`SseItem<T>` 全部既有契约。
- **运行时适配器** `src/RestFetch.Common/AsyncEnumerableObservable.cs`：`public sealed class AsyncEnumerableObservable<T> : IObservable<T>`，ctor 收 `Func<CancellationToken, IAsyncEnumerable<T>>`；`Subscribe` 每次新建 `Subscription`（自带 `CancellationTokenSource`）并启动 `PumpAsync`；`Dispose()` 置 `_disposed` + `Cancel()`（`ObjectDisposedException` 吞掉，请求已结束时属正常）；`PumpAsync` 在 `OnNext` 前检查 `_disposed`，正常结束 `OnCompleted`，异常 `OnError`，`OperationCanceledException` 且已取消时静默，`finally` 释放 CTS。
- **生成器**：`Parser.AsyncEnumerableElement` 同时认 `System.Collections.Generic.IAsyncEnumerable<T>` 与 `System.IObservable<T>`；`Parser.ReturnsObservable` 置 `ApiMethodModel.ReturnsObservable`，且 `ReturnsAsyncEnumerable = ReturnsAsyncEnumerable(...) || ReturnsObservable(...)`，从而复用 `EmitAsyncEnumerableMethod`；该方法里私有迭代器返回类型改成 `IAsyncEnumerable<elementType>`，公开方法体返回适配器，订阅令牌形参名 `__subscriptionToken`（用户声明了 `CancellationToken` 参数时替换该实参，否则追加）。
- **测试**：`GeneratedApi.StreamEventsAsObservable()`（`IObservable<string?>`，`[Get("/events-observable")]`）+ `RecordingObserver<T>`；`ObservableStreamsEventsAndCompletes`（`data: a`/`data: b` 两项 + `OnCompleted`）、`DisposingObservableSubscriptionCancelsTheRequest`。总数 **81** 全绿，Release 0 warning 0 error。
- **文档**：`docs/zh-cn/HTTP请求库设计文档.md:1656`（原 TODO → DONE，含四条语义约定）。
- **暂不做**：自定义 `Task` 类型（`:1657`）、OpenAPI（`:2333`）、u8 `string`（`:2343`，需要改接口）。

### P3 `[Metadata]` / `[IdGenerator<T>]` / `[HttpClientProxy<T>]` / 方法级 `[BaseAddress]`（已完成，端到端验证通过）

这四个属性此前只有 Attribute 定义与文档规格，生成器并未真正读取（`metadata` 恒为 `null`、ID 恒用 `RequestIdGenerator`、`Create()` 恒用 `HttpClientProxy`、`[BaseAddress]` 只认类型级）。现已接通：

- **模型**：`MetadataModel(string Key, string? Value)`；`ApiGroupModel.ProxyTypeName`/`IdGeneratorTypeName`；`ApiMethodModel.BaseAddress`/`IdGeneratorTypeName`/`StaticMetadata`；`ParameterModel.DynamicMetadata`。
- **解析**：`Parser.GetTypeArgumentAttribute(symbol, attributeName, requiredInterface, diagnostics)` 统一处理 `[HttpClientProxy<T>]`/`[IdGenerator<T>]`（未实现 `IHttpClientProxyService<HttpResponseMessage>` 报 `RF0023`、未实现 `IRequestIdGenerator` 报 `RF0024`）；`Parser.ParseStaticMetadata(ISymbol, ...)` 只接受两参数形式（`[Metadata(key)]` 在方法上报 `RF0004`，值 `null` 合法）；`ParseParameter` 里参数级 `[Metadata("key")]` 收进 `DynamicMetadata`，多于一个报 `RF0004`；`GetBaseAddress(ISymbol)` 现在方法级也会读。
- **生成**：`EmitInfrastructure` 用 `var proxyType = group.ProxyTypeName ?? "global::RestFetch.HttpClientProxy";` 驱动 `Create()`/`Create(string)`；`id: <IdGeneratorName(group, method)>.NextId()`（方法级 > 类型级 > 内置）；`metadata: <MetadataInitializer(method)>`（无声明时 `null`，否则 `new Dictionary<string, object?>(静态项 + 动态项)` 并逐项写值）；`EmitUrlBuilder` 的基地址改为 `method.BaseAddress ?? group.BaseAddress`。
- **形态约束**：`IsUnsupported` 里"没有角色注解的参数"不再一律判不支持——带 `[Metadata("key")]` 的参数是合法的（它只进字典，不进 URL/body）。
- **测试** `src/RestFetch.Tests/AttributeWiringTests.cs`：`FixedIdGenerator`（`NextId() => new(4242L)`）、`WiredProxy`（记录 `ApiContext`）、`WiredApi`（类型级 `[BaseAddress("http://type.test")]` + `[HttpClientProxy<WiredProxy>]` + `[IdGenerator<FixedIdGenerator>]`）；四条用例覆盖 Metadata 物化（`source` 静态 + `user` 动态）、ID 替换（`Id == 4242`）、工厂替换（`Create()` 返回 `WiredProxy`）、方法级 `[BaseAddress]` 覆盖（`http://method.test/override` vs `http://type.test/meta`）。总数 **85** 全绿，Release 0 warning 0 error（`Assert.Equal` 直接比对 `api.Client.BaseAddress` 期望 `null`：`[BaseAddress]` 在拼 URL 时使用，不写进代理）。
- **文档**：`docs/zh-cn/HTTP请求库设计文档.md` 的 `IdGenerator`、`HttpClientProxyAttribute`、`MetadataAttribute` 三节各补一段"生成器行为"（优先级、零分配、`RF0023`/`RF0024`/`RF0004`）。

### P4 策略与请求体的回归测试（已完成，90/90 通过）

补上了此前完全没有覆盖的五块行为，并因此发现并修掉两个真实缺陷。

- **`src/RestFetch.Tests/PolicyTests.cs`**：`OnlyServiceUnavailable : IRetryPredicate`（自定义判定：只有 503 或异常才重试）、`TrackingStreamFactory : IStreamFactory` + `TrackingStream : MemoryStream`（记录创建与释放次数）、`PolicyProxy`（按队列返回状态码、记录 `Calls` 与请求的 `Content-Type`）、`PolicyApi`（`[Retry(2, Predicate = typeof(...))]`、`[AllowAnyStatusCode]`、`[Timeout(AttemptTimeout = 0.05)]`、`[Body] JsonBody<PolicyPayload>`、`[Body] IStreamFactory`）。五条用例分别锁定：自定义判定替换默认判定、`[AllowAnyStatusCode]` 抑制异常工厂、尝试超时抛 `RestFetchTimeoutException`、`JsonBody` 的缓冲在请求结束即归还、工厂每次尝试产出新流。
- **缺陷 1：`JsonBody<T>` 不发 `Content-Type`。** `RequestBodySerializer.JsonBody.Serialize` 原样 `new ReadOnlyMemoryContent(...)` 就返回，`ReadOnlyMemoryContent` 不带任何媒体类型，线上得到的是一条没有 `Content-Type` 的 JSON 请求。现显式设置 `application/json`（与 `OctetStreamSerializer` 的写法一致）。
- **缺陷 2：`IStreamFactory` 只被调用一次。** 序列化发生在请求方法入口（`EmitBody`），重试时把同一个 `StreamContent` 反复交给传输层，第二次尝试发送的是已读到末尾的同一个流——直接违背 ADR `0008` 的"每次尝试由工厂产出新流"。修法：`EmitBody` 对 `RequestBodySerializer.StreamFactory` 只接管参数本身，不再生成 `__body`；`__Send{Method}` 增加 `IStreamFactory? __streamFactory` 形参，在**每次尝试**内部 `new StreamContent(__streamFactory.CreateStream())`，并在 `finally` 里只释放工厂产出的内容（调用方给的内容归请求生命周期）；为保持 `state` 元组元数不变，这类方法的第 4 元携带工厂本身而不是 `__body`。
- **环境提示**：`dotnet test -c Release` 在本机会报 `Invalid platform type: anycpu`（与代码无关），测试一律用 Debug 跑；`Release` 下 `CA1861` 是错误，数组实参要提为 `private static readonly` 字段。

### P3 BaseAddress 优先级（已完成，端到端验证通过）

- **规则**：编译时方法级 `[BaseAddress]` > 运行时 `IHttpClientProxyService.BaseAddress`（接口组类型级）> 编译时类型级 `[BaseAddress]`。运行时配置一律高于编译时配置，唯一例外是编译时的方法级配置——不存在"运行时的方法级 BaseAddress"接口（接口组实例只持有一个 proxy）。
- **实现**：`Emitter.EmitUrlBuilder` 生成 `method.BaseAddress is not null ? "<方法级字面量>" : group.BaseAddress is not null ? (Client.BaseAddress ?? "<类型级字面量>") : Client.BaseAddress`。方法级存在时**不生成**任何读取 `Client.BaseAddress` 的代码。
- **测试**：`AttributeWiringTests.RuntimeProxyBaseAddressIsUsedWhenNoMethodLevelBaseAddress`（运行时 `proxy.BaseAddress = "http://runtime.test"` → `/meta` 用运行时值；同一实例的 `[BaseAddress("http://method.test")]` 方法仍是编译时值）。总数 **91** 全绿。

### 依赖注入扩展 `RestFetch.Extensions`（历史初版 — 后续已重构为 Last-Write-Wins 覆盖语义 + 现代 Keyed DI，见文末小节与 `API.md` 第 7 节）

按"最简形态 + TryAdd 先注册者赢"重写，替换掉原先只作参考的 `HttpClientFactoryExtensions`。

- **文件**：`src/RestFetch.Extensions/RestFetchServiceCollectionExtensions.cs`（旧参考实现已删除）、`src/RestFetch.Extensions/README.md`（替换模板占位内容）。
- **API**（`extension(IServiceCollection)` 内的三个成员，均返回 `IHttpClientBuilder`，因此可以直接接 `ConfigurePrimaryHttpMessageHandler`）：
  - `AddRestFetchApi<TApiImpl>(string? baseAddress, string? httpClientName, Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure)`；
  - `AddRestFetchApi<TApi, TApiImpl>(...)`（`TApiImpl : class, TApi, IRestFetchApi<TApiImpl, HttpResponseMessage>`）；
  - `AddRestFetchApiService<TApiImpl>(...)`（只注册 keyed 服务，同一个实现可以注册多份配置）。
- **约定**：key 固定为 `typeof(TApiImpl)`；所有注册走 `TryAdd*`，因此替换传输实现只需在 `AddRestFetchApi` 之前用同一 key 注册 `IHttpClientProxyService<HttpResponseMessage>`；去掉了 `KeyedService.AnyKey` 兜底（拼错 key 直接抛 `InvalidOperationException`）与 `AddKeyedRestFetchApi<TKey, TApi, TApiImpl>`（同 key 双注册会静默覆盖用户注册）；接口组以 `Create(true, clientProxy)` 构造、不持有 proxy 所有权；客户端名默认 `typeof(TApiImpl).FullName`；`TResponse` 固定 `HttpResponseMessage`。
- **请求 ID 不走 DI**：仍由编译期决定的 `IRequestIdGenerator`（`[IdGenerator<T>]` 或默认 `RequestIdGenerator`）生成——取 ID 必须是无分配、可内联的静态调用。
- **不做 BaseAddress 尾斜杠归一化**（避免运行时 `TrimEnd` 与"用户看到什么就是什么"的预期背离）。
- **测试** `src/RestFetch.Tests/DependencyInjectionTests.cs`（6 条）：默认传输为 `HttpClientProxy` 且 `Build()` 已执行、`configure` 可设运行时 `BaseAddress`、`TApi`/`TApiImpl` 分离注册、预先注册的传输实现胜出（`TryAdd` 语义）、`AddRestFetchApiService` 只注册 keyed、重复调用幂等。总数 **97** 全绿。
- **坑**：`TApi` 不能是继承 `IRestFetchApi<...>` 的接口——静态抽象成员在接口继承链上没有 most specific implementation，当类型实参时 `CS8920`；测试里改用标记接口 `IGeneratedApiContract`。

### `await` 全量审计：`ConfigureAwait(false)` 语义统一（已完成，97/97 通过）

审计范围：源生成器产出的代码（用 `-p:EmitCompilerGeneratedFiles=true` 落到 `GeneratedFiles/**` 后逐行核对，共 154 处 `await`）+ 运行时（`RestFetch.Common`/`WebUtilities`/`Extensions` 共 11 处 `await`）。

- **语义统一**：`ConfigureAwait` 这个 `bool` 表示"是否保留调用方同步上下文"。默认 `false` → 生成的 `await` 追加 `.ConfigureAwait(false)`；设为 `true` → 不追加（保留上下文，例如要更新 UI）。
- **修掉的 3 处真实缺陷**：
  1. `Emitter.ConfigureAwaitSuffix(bool)` 的极性与文档相反（原实现 `true` 才追加），导致所有 Hook（`BeforeSend`/`AfterResponse`/`ExceptionFactory`/`OnSuccess`/`OnError`/`OnSseEventError`）以及默认的异常工厂/反序列化器在默认配置下**都**捕获调用方上下文——与文档「Hook 调用原则上 `ConfigureAwait(false)`」相反。现改为 `captureContext ? "" : ".ConfigureAwait(false)"`。
  2. `[Body]` 序列化处用的是内联三元（`body.ConfigureAwait ? ";" : ".ConfigureAwait(false);"`），极性与 `ConfigureAwaitSuffix` 相反，两处对同一个属性给出相反行为；现统一走 `ConfigureAwaitSuffix`。
  3. `Stream` 返回形态里的 `ReadAsStreamAsync` 复用了 `[Response(ConfigureAwait)]` 的开关，属于"把可配置语义套在无开关的框架调用上"；现改为无条件 `.ConfigureAwait(false)`。
- **运行时补漏**：`ResponseBodyDeserializer.JsonNodeDeserializer`/`JsonDocumentDeserializer` 原先用 `await using var stream = await ...`，`await using` 的 `DisposeAsync` 无法附加 `ConfigureAwait`（`ConfiguredAsyncDisposable` 不是 `Stream`，不能再声明成流类型），改为显式 `try/finally { await stream.DisposeAsync().ConfigureAwait(false); }`。
- **`await foreach`**：生成代码不使用 `await foreach`（迭代器刻意用 `bool MoveNextAsync()` + `yield`，以便在 `try-catch` 里调用 `IOnError`），唯一一处是运行时 `AsyncEnumerableObservable.PumpAsync`，已带 `.ConfigureAwait(false)`。
- **其余无开关调用点**（传输 `SendAsync`、Polly `ExecuteAsync`、迭代器 `MoveNextAsync`/`DisposeAsync`、`__Send*` 助手内部、`Timeout` 的 linked CTS 等待）本来就已带 `.ConfigureAwait(false)`，本次确认无遗漏。
- 文档：`docs/zh-cn/HTTP请求库设计文档.md` 的`` #### `ConfigureAwait(false)` ``（Body 一节）补"全库统一约定"两段；同时把 10 处示例里语义写反的 `(ConfigureAwait = true)` 改为 `(ConfigureAwait = false)`。

## 代码整洁性四件事（已完成）

- `ConfigureAwait` 的 `bool` 表示是否捕获同步上下文，不做语义反转：默认 `false` 生成 `.ConfigureAwait(false)`，设为 `true` 时直接生成 `await x`（不附带后缀，语义等价于 `.ConfigureAwait(true)`）；8 个 Attribute 的 XML 注释、`Style-Conventions.md` 与设计文档 `#### ConfigureAwait(false)` 一节同步。
- 新增 `src/RestFetch.Common/ThrowHelper.cs`：`Throw`/`ThrowArgumentNull<T>`/`ThrowObjectDisposed`/`ThrowArgumentOutOfRange`/`ThrowArgumentException`/`ThrowInvalidOperation`/`ThrowNotSupported`/`ThrowUnsafeRetryHttpMethod`/`ThrowUnsafeRetryHttpRequestBody`/`ThrowRestFetchTimeout`，全部 `[DoesNotReturn]`。运行时的 `throw new` 与生成代码里的 `throw new` 全部改为调用它。
- **实测约束**：Roslyn 不把 `[DoesNotReturn]` 用于确定赋值分析（`CS0165`）与"所有路径都返回"判断（`CS0161`）——`Temp/dnr`（跨程序集）与 `Temp/dnr2`（同程序集）都复现。因此 `catch` 末尾的裸 `throw;` 必须保留（它不构造异常）；`__Send*` 因此改成返回 `ValueTask<(HttpResponseMessage? Response, bool TimedOut)>`，由调用点 `if (__timedOut) { ThrowHelper.ThrowRestFetchTimeout(...); }` 翻译超时，避免 `try` 之后依赖确定赋值。
- 无子类的 `class`/`record` 一律 `sealed`（`QueryString<TEncoder>` 例外：`QueryString` 由它派生，且有 `protected` 成员）；`RestFetchException`/`HttpClientProxyOptions` 保持 `abstract`。6 个 Hook Attribute 已 `sealed`。
- "少于 10 行且最多一个 `if`"的非虚运行时方法标 `[MethodImpl(AggressiveInlining)]`（`RequestId`/`SseEvent`/`SseEventResult`/`ResourceManager` 内部方法/生成代码的 `Create` 与 `__ThrowIfBuilt`/`QueryStringSerializerHelper`/`ZStringQueryStringWriter.AppendRaw`）；`[MethodImpl]` 不能标在属性上（`CS0592`）。
- 四条约定已写入 `docs/zh-cn/Style-Conventions.md`（异常、类型与内联、`ConfigureAwait` 透传）。


## SSE 解析器迁移到 `RestFetch.WebUtilities`（已完成，100/100）

- **动机**：解析器原先在 `src/RestFetch.Common/ResponseAsyncEnumerableDeserializer.cs` 里，想复用它的场景（非 RestFetch 客户端）必须引入整个 Core 包。
- **新位置**（全部在 `src/RestFetch.WebUtilities/`，不依赖 Core）：
  - `SseEventParser.cs`：`ParseAsync<T, TMapper>(PipeReader, JsonSerializerContext?, CancellationToken)`；字节切片 + `PipeReader`，不复制 `data`、不产生中间 `string`；解析 `data:`/`event:`/`id:`/`retry:`（`event` 只对当前消息有效，`id`/`retry` 跨消息保留），兼容 CRLF，多行 `data` 以 `\n` 连接。
  - `SseEventResult.cs`：类 Rust `Result`，带 `Id`/`Event`/`Retry`/`Value`/`Exception`/`ShouldRethrow`/`IsSuccess` 与 `WithShouldRethrow(bool)`。解析器不抛业务异常，失败事件的 `ShouldRethrow` 初值为 `true`。
  - `ISseDataMapper.cs`：`ISseDataMapper<T>.Map(in ReadOnlySequence<byte>, JsonSerializerContext?)` + `SseJsonDataMapper<T>`/`SseRawStringDataMapper<T>`/`SseJsonNodeDataMapper<T>`/`SseJsonDocumentDataMapper<T>`。
  - `SseEvent.cs`（既有类型）补了 `SseEvent<string>` → `SseEvent` 的隐式转换；字段为 `Id`/`Event`/`Retry`/`Data`。
  - `ThrowHelper.cs`（`internal`）：本包独立的 `[DoesNotReturn]` 辅助，不依赖 Core 的同名类型。
- **Core 侧只剩适配**：`ResponseAsyncEnumerableDeserializer` 从 `HttpResponseMessage` 取流建 `PipeReader`，枚举解析器结果，把失败事件交给 `[OnSseEventError<T>]` 并改写 `ShouldRethrow`（实现者抛异常视为要求中断）。
- **依赖变化**：`src/RestFetch.Common/RestFetch.Common.csproj` 新增 `ProjectReference` 到 `RestFetch.WebUtilities`（`packages.lock.json` 已用 `--force-evaluate` 重算），因此 `RestFetch.Common` 包带上该依赖。
- **生成器**：容器类型名从 `global::RestFetch.SseEvent` 改为 `global::RestFetch.WebUtilities.SseEvent`，构造参数补 `__item.Retry`，BCL `SseItem<T>` 用 `__item.Event` 填充 `Event`；`Parser.SseContainerKind` 同步改名判定。
- **测试**：`SseEventTests` 重写（`Event`/`Retry`/`WithShouldRethrow`），`SseStreamingTests` 补 `RetryFieldIsParsedAndPersistsAcrossEvents` 与 `ParserIsUsableDirectlyOnPipeReader`（直接用 `PipeReader` 驱动 `SseEventParser`，证明不依赖 Core）→ 总数 **100** 全绿。

## CI 补上"测试 + Native AOT 冒烟"（已完成）

- **问题**：`.github/workflows/lint.yml` 与 `release.yml` 只做逐项目 `./build.sh`（即 `dotnet publish -c Release`）和打包，**从未跑过 `dotnet test`**，也没有任何真实 AOT 发布步骤——一个以 Native AOT 为核心卖点的库，这两条验证都是缺的。
- **测试**：两个 workflow 都加了 `dotnet test src/RestFetch.Tests/RestFetch.Tests.csproj -c Release`（lint 里始终执行、release 里在打包之前执行）。
- **AOT 冒烟**（`lint.yml`）：`sudo apt-get install -y clang zlib1g-dev`，然后
  `dotnet publish src/RestFetch.Examples/RestFetch.Examples.csproj -c Release -r linux-x64 -p:AotSmoke=true -p:RestoreLockedMode=false --self-contained -o ./artifacts/aot`，
  跑二进制并用 `grep -q 'User: 114514 - demo'` 断言。
- **三个实现约束（都踩过）**：
  1. 不能用 `-p:PublishAot=true`：全局属性会传给 `RestFetch.SourceGenerator`（`netstandard2.0`），报 `error NETSDK1207: Ahead-of-time compilation is not supported for the target framework`。改为项目内 `Condition="'$(AotSmoke)' == 'true'"` 的 `PublishAot`/`PublishTrimmed` 属性组。
  2. `-p:RestoreLockedMode=false` 是必需的：AOT 会引入 `Microsoft.DotNet.ILCompiler` / `Microsoft.NET.ILLink.Tasks` 与 RID，和 lockfile 不一致（`NU1004`）。注意这会把 lockfile 重写成带 RID 的形态，之后本地要按 `AGENTS.md` 的命令 `dotnet restore --use-lock-file --force-evaluate -p:Configuration=Release` 复原。
  3. 反射回退的 `IL2026`/`IL3050` **不能**用 `#pragma warning disable` 抑制（裁剪分析作用于 IL，源码 pragma 无效，`ilc` 直接退出码 1），必须用 `[UnconditionalSuppressMessage]`；共 5 处：`JsonBody<T>.SerializeByReflection`、`RequestBodySerializer.Json.CreateByReflection`、`RequestBodySerializer.JsonBuffered.SerializeByReflection`、`ResponseBodyDeserializer.Json.ParseByReflection`、`SseJsonDataMapper<T>.DeserializeByReflection`。
- **示例项目改动**：`src/RestFetch.Examples/C12.cs` 新增 `[JsonSerializable(typeof(User))] public sealed partial class ExampleJsonContext: JsonSerializerContext`，两个方法加 `[Response(JsonContext = typeof(ExampleJsonContext))]`；`AotSmoke` 属性组里设 `JsonSerializerIsReflectionEnabledByDefault=false`，让冒烟同时验证"所有 JSON 都走源生成 `JsonTypeInfo`"。实测 `dotnet publish ... -r win-x64 -p:AotSmoke=true` 生成的原生可执行文件输出 `User: 114514 - demo`（退出码 0）。
- **顺带修掉**：`src/RestFetch.Tests`/`src/RestFetch.Examples`/`src/Benchmark` 的 Release 属性组里显式写 `PlatformTarget=anycpu`，导致 `dotnet test -c Release` 报 `Invalid platform type: anycpu. Valid platform types are X86, X64, ...`；删掉该行后由 SDK 使用默认值（需要特指架构时仍用 `-p:Arch=x64`）。

## OpenAPI 编译前置代码生成与 `rfapi` Native AOT CLI（已完成，103/103）

决策依据见 [ADR-0012](./adr/0012-openapi-precompilation-codegen.md)；全过程边缘情况与踩坑记录见 [OpenAPI 边缘情况与实战踩坑手册](./OpenApi-Edge-Cases-and-Pitfalls.md)。

- **Phase 1（MVP）**：纯内存引擎 `RestFetch.OpenApi`（`Microsoft.OpenApi` 3.11.1 + YAML）与 CLI 工具 `RestFetch.OpenApi.Cli`（`rfapi`，.NET 11 RID 专属 Native AOT 打包矩阵 `win-x64`/`osx-arm64`/`linux-x64`/`linux-arm64`/`any` + `openapi-cli.yml` 9/9 CI + `release.yml` 顺序发布）；支持属性式 `sealed record`、`JsonStringEnumConverter<TEnum>`、整数枚举 `x-enumNames`、确定性排序与 `RFOPEN001`–`RFOPEN007` 结构化诊断。
- **Phase 2（高级 Schema 与响应形态）**：`allOf` 组合展平、`discriminator` 多态（`[JsonPolymorphic]`/`[JsonDerivedType]` + 重复判别值拦截）、OpenAPI 3.1 `const`、`text/event-stream` SSE（`IAsyncEnumerable<SseEvent<T?>>`）、`multipart/form-data`（`RestFetchFileInfo[]`）与 `ReturnApiResponse`（`Task<ApiResponse<T?>>`）。
- **Phase 3（MSBuild 编译前置增量集成）**：`RestFetchOpenApiGenerateTask` + `build/` / `buildTransitive/` + `build/tasks/net11.0/` 自包含打包；基于确定性 Manifest 与内容对比保时间戳实现零重编增量构建、`@(FileWrites)` 清理与 VS FUTDC。
- **工程化与 C# 15 `union`**：
  - Tag/Path Glob 过滤（`IncludeTags`/`ExcludeTags`/`IncludePaths`/`ExcludePaths`）配合 `IncludeUnusedSchemas = false` DTO Tree-shaking；
  - `rfapi init`、AOT 零反射 JSONC `rfapi.json`、`--client` 选择性生成与远程 `-H|--header` `${ENV_VAR}` 展开；
  - 无 `discriminator` 的 `oneOf`/`anyOf` 与 OpenAPI 3.1 多类型 Schema 默认映射为 **C# 15 `union`**（多对象无遮蔽自动附加 `JsonUnionTypeStructuralClassifier`，冲突/遮蔽/字符串枚举自动降级 `JsonNode` + `RFOPEN002`，支持 `UseCSharp15Unions = false` / `--no-csharp15-unions` 关闭）。
- **真实工业规范压测与同步修复**：GitHub REST API（13.62 MB，8,003 文件 / 1,281 端点，含线上零反射实调 `GET /repos/TeyvatNoah/RestFetch`）与 OpenAI OpenAPI 3.1（1.31 MB，1,280 文件 / 148 端点）均实现全链路 `0 Warning(s), 0 Error(s)`，顺手根治了 `SYSLIB1031`、`SYSLIB1227`、`SYSLIB1242`、非致命 OpenAPI lint 容错、路由占位符自动补齐、手写无基类 `partial class` 伴随文件被跳过、`[Body] JsonNode` 误拦及可空值类型 `[Body] TUnion?` C# 15 模式匹配拆包问题。

## Core JSON 默认选项双路径拆分（已完成，103/103）

- `RequestBodySerializer` 与 `ResponseBodyDeserializer` 分别拆分为 `DefaultAotOptions`（零反射、CamelCase、CJK `JavaScriptEncoder`、反序列化内置 12 种 `EmptyStringTo*Converter`）与懒加载 `ReflectionDefaults.Options`（仅在 `JsonSerializer.IsReflectionEnabledByDefault` 为 `true` 时访问，Native AOT 下可被 ILLink 完整裁剪；不传 `JsonContext` 在 AOT 下抛 `ThrowHelper.ThrowAotReflectionUnavailable`，JIT 下正常回退反射）。
- `JsonOptionsCache` 删除废弃的 `DefaultOptions`，为序列化/反序列化默认 AOT 配置分别维护单层 `ConditionalWeakTable` 快速路径（`GetForDefaultSerializer` / `GetForDefaultDeserializer`）。

## 原生 Rust 传输层（Hyper / Impersonate）、`[TransportDefaults]` 与现代 Keyed DI（已完成，118/118）

前期 PoC 评估见 [Hyper-Transport-PoC-Report.md](./Hyper-Transport-PoC-Report.md)；全过程架构决策、指纹实测与踩坑记录见 [Native-Transports-Decisions-and-Pitfalls.md](./Native-Transports-Decisions-and-Pitfalls.md)。

- **`[TransportDefaults]`（`RestFetch.Common` + `RestFetch.SourceGenerator`）**：自定义 `IHttpClientProxy<TSelf, TResponse>` 可声明默认 `ExceptionFactory`、`RetryPredicate`、`BodySerializer`、`ResponseDeserializer`（支持与 `RestFetch.ResponseBodyDeserializer` 同构的完整嵌套套件或单类型回退）与 `AsyncEnumerableDeserializer`，彻底消除自定义传输层的逐方法样板与 `RF0026`。
- **`RestFetch.Transport.Hyper`（纯 Rust `hyper 1.x` + `rustls 0.23`）**：独立 `rf_hyper_*` C-ABI、零拷贝 `BodySpan` + 拉模式 `rf_hyper_body_read` 流式背压、代际句柄表 + `oneshot` 精确一次取消、纯 Rust gzip/deflate/brotli、HTTP/HTTPS `CONNECT` 代理、安全重定向、Keyed DI（`ScopedBaseAddressHyperProxy` 共享 Tokio runtime 且隔离 `BaseAddress`）、4-RID 单 `.nupkg` 打包与 9/9 CI 矩阵（`hyper-transport.yml`）。
- **`RestFetch.Transport.Impersonate`（Rust `wreq 6` + `wreq-util 3` + BoringSSL）**：独立 `rf_imp_*` C-ABI（与 Hyper 进程内零符号冲突共存）、字符串化 `BrowserProfile`（100+ 浏览器 Profile 含 Chrome 149 / Edge 148 / Firefox 151 / Safari 26.4 / Opera / OkHttp / `Random` / `WeightedRandom`）与 `BrowserPlatform`、gzip/deflate/br/zstd、Cookie Store、HTTP/HTTPS/SOCKS5/SOCKS5h 代理、Keyed DI、4-RID 单 `.nupkg` 打包与 9/9 CI 矩阵（`impersonate-transport.yml`）。
- **指纹实测与离线回归套件**：通过 `https://tls.peet.ws/api/all` 线上实测验证 Chrome 149 / Edge 148 / Firefox 151 / Safari 26.4 的 JA4、GREASE、CertComp、ALPS、`X25519MLKEM768`、Akamai H2 与 Header 线序；在 `ImpersonateTransportTests` 新增零外部依赖的本地 TCP TLS `ClientHello` 字节级解析回归测试套件。
- **`RestFetch.Extensions` 覆盖语义重构**：移除易致 `AddHttpClient` 脑裂的隐式 `TryAdd*`，全部 `Add*` 升级为标准 Last-Write-Wins 原子覆盖，新增 `AddKeyedRestFetchApi`、`AddKeyedHttpClientProxyService`、`AddRestFetchApiWithProxy`、`AddKeyedRestFetchApiWithProxy` 与显式幂等 `TryAddDefaultHttpClientProxyService`。
- **验证状态**：本地 `dotnet test -c Release src/RestFetch.Tests/RestFetch.Tests.csproj` **118/118 全绿**（0 warning, 0 error）；GitHub Actions `Hyper Transport` 与 `Impersonate Transport` 4-OS 矩阵（`win-x64`/`linux-x64`/`linux-arm64`/`osx-arm64`）全绿。

## 内置 `ByteArray` 响应反序列化器与自动分发（已完成，165/165 托管测试全绿）

- **运行时反序列化器**：在 `RestFetch.Core` 的 `ResponseBodyDeserializer` 以及原生传输层 `HyperResponseDeserializer`、`ImpersonateResponseDeserializer` 中对称新增 `ByteArray : IResponseBodyDeserializer<TResponse, byte[]>` 与 `ApiResponse.ParseByteArray(...)`；不强制校验 `Content-Type`，对 `204`/`304`/`ContentLength == 0` 返回静态缓存的空数组 `Array.Empty<byte>()`，不移交 `TResponse` 所有权给调用方（由 `ResourceManager` 在方法返回前自动释放）。`HyperResponse` / `ImpersonateResponse` 同步新增 `ReadAsByteArray()` / `ReadAsByteArrayAsync(CancellationToken)`（缓冲模式下直接从 `BodySpan` 单次拷贝，流式模式下按 `ContentLength` 预分配）。
- **元数据与源生成器自动分发**：`ReturnTypeKind` 追加 `ByteArray`；`IsFullResponseDeserializerSuite` 纳入 `ByteArray` 校验；`ModelExtractor` 与 `MethodEmitter` 自动识别 `Task<byte[]>`、`ValueTask<byte[]>`、`Task<byte[]?>`、`ValueTask<byte[]?>`、`Task<ApiResponse<byte[]>>`、`ValueTask<ApiResponse<byte[]>>` 并分别分发到 `{root}.ByteArray.Parse(...)` 与 `{root}.ApiResponse.ParseByteArray(...)`（不误报 `RestFetch0100`，保持与 `Json`/`PlainText` 一致的异常工厂、`TotalTimeout`、`OnSuccess` 及非空检查语义）。
- **测试与文档**：新增 `ByteArrayDeserializerTests`（覆盖直接调用、任意 `Content-Type`、空响应体、所有权自动释放、`OnSuccess` / `ReturnTypeInfo`、`[AllowAnyStatusCode]`、非空检查、`CSharpGeneratorDriver` 生成代码与无 `RestFetch0100` 诊断）并扩展 `HyperTransportTests` / `ImpersonateTransportTests`；同步更新中英文 `README`、`API.md`、设计文档、`Native-Transports-Decisions-and-Pitfalls.md`、各包 `README` 及 `skills/restfetch/`。
