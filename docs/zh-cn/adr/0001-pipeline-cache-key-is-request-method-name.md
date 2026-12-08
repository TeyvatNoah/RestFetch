# Pipeline 槽位按方法声明独立分配，运行时配置键采用请求方法名

Resilience pipeline 在 `Build()` 时按**每个请求方法声明的编译期独立序号**预先构建进 `ResiliencePipeline<TResponse>?[]`，`Build()` 之后再配置一律抛 `InvalidOperationException`；因此同名重载之间的编译期 `[Retry]`/`[Timeout]`/`HttpMethod`/`Predicate`/`OnRetry` 各自独立、互不污染。而运行时配置 API（`AddRetryFor(nameof(X))`、`AddTimeoutFor(nameof(X))`、`AddResiliencePipelineFor(nameof(X))`）的键仍是“请求方法名”，在 `Build()` 时将配置**广播应用到名为 `X` 的全部重载槽位**，泛型请求方法的不同单态化共享同一个方法声明槽位。

## 为什么不用更精确的键

替代方案是用封闭泛型的完全限定名做键（`"Ns.IFoo`1.Get[T]"`）。这会让运行时配置 API 变成无法用 `nameof` 表达、也无法手写的字符串，用户侧的可发现性与可维护性代价高于共享带来的代价。共享本身在设计上是可控的，前提是下面两条约束成立。

## 让共享在语义上等价的约束

1. `IRetryPredicate.CreateShouldHandle(RetryOptions<TResponse>? retryOptions, HttpMethod httpMethod)` 已移除 `<TRequestBody>` 与 `body` 参数，只在 `Build()` 时一次性执行，完全与泛型方法单态化和请求实参解耦。body 的安全性统一由每请求执行的 `ValidateRequestBody` 承担（由生成代码按当前单态化直接调用），HTTP Method 的安全性统一由每请求执行的 `ValidateHttpMethod` 承担（已纳入 `IRetryPredicate` 接口，提供 `static virtual` 默认实现）。
2. `CreateShouldHandle` 返回的 predicate 建议声明为 `static`，只使用 `args` 与编译期常量/冻结配置，不捕获任何请求级可变状态。

满足这两条后，所有方法（**包括泛型方法**）的槽位均在 `Build()` 内一次性构建完毕，共享的 predicate 在所有单态化下语义等价，彻底消除泛型方法的运行期懒构建与 CAS 竞争。

## 附带约束

`TResponse` 必须与方法类型参数无关：槽位数组的类型 `ResiliencePipeline<TResponse>?[]` 声明在接口组实例上，`TResponse` 若随类型参数变化则该字段无法声明。默认 Transport 下 `TResponse = HttpResponseMessage` 恒成立；自定义 `IHttpClientProxy<TSelf, TResponse>` 时必须遵守这一条。

## Polly pipeline 不可释放（已核实）

Polly 8.9.0 的 `ResiliencePipeline` 与 `ResiliencePipeline<T>` 没有实现任何接口——`GetInterfaces()` 为空，既非 `IDisposable` 也非 `IAsyncDisposable`；释放能力在 `internal` 的 `ComponentDisposeHelper`，只有 `ResiliencePipelineRegistry` 能调到。因此：

- 槽位里的 pipeline 生命周期与接口组实例同生共死，`Dispose()` 无处可调，只能由 GC 回收。Retry/Timeout 不持有 timer 或句柄，所以当前策略下不是泄漏。
- 由于 `CreateShouldHandle` 去泛型化，所有槽位均在 `Build()` 内一次性构建完毕，不再存在多线程懒构建 CAS 失败后丢弃 pipeline 的泄漏风险（即使将来引入 `CircuitBreaker` 这类内部持有 `IDisposable` 状态的策略也不会因懒构建竞争而泄漏）。

## Status

accepted（已修订：`CreateShouldHandle` 去泛型化并移除泛型方法运行期懒构建）

## Consequences

- 同名重载的编译期 `[Retry]`/`[Timeout]`/`HttpMethod`/`Predicate`/`OnRetry` 各自拥有独立槽位、互不污染；但运行时按方法名配置（`AddRetryFor(nameof(X))` 等）会广播到全部同名重载，无法按重载区分，对此通过编译期警告级诊断提示。
- 所有方法（含泛型方法）的槽位都在 `Build()` 内一次性构建完，热路径仅剩 `Volatile.Read(ref _config)` 加常量数组下标读取，无懒构建分支、无锁、无 `Lazy<T>`。
- body 不合法的泛型方法只能等到请求发出前的 `ValidateRequestBody` 才抛异常，比"构建 pipeline 时"晚一步，但结论总属于当前这次调用，不会错位。
- 配置阶段单线程（无锁，检查就是 `_config is null`），`Build()` 后配置抛 `InvalidOperationException`；`AddRetryFor` 传入不存在的方法名在 `Build()` 时抛 `ArgumentException`。
- 状态用一个不可变 `BuiltConfig` 引用发布（`Volatile.Write`/`Volatile.Read`），不用 `bool _isBuilt` + 独立数组两个 store；未 `Build()` 时请求方法抛 `InvalidOperationException`，不用 `Debug.Assert`（Release 下被剥掉）。
- 无配置的方法槽位为 `null`，热路径直接 `SendAsync`，不分配 `ResilienceContext`（零成本路径）。
