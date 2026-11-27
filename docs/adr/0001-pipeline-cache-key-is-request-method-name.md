# Pipeline 缓存键采用请求方法名

Resilience pipeline 在 `Build()` 时按编译期方法序号预先构建进 `ResiliencePipeline<TResponse>?[]`，`Build()` 之后再配置一律抛 `InvalidOperationException`；`AddRetryFor(nameof(X))` 也在 `Build()` 时解析成下标。索引单位是"请求方法名"，因此源生成的重载方法之间、以及泛型请求方法的不同单态化之间共享同一份 pipeline 与 `RetryOptions`。

## 为什么不用更精确的键

替代方案是用封闭泛型的完全限定名做键（`"Ns.IFoo`1.Get[T]"`）。这会让运行时配置 API 变成无法用 `nameof` 表达、也无法手写的字符串，用户侧的可发现性与可维护性代价高于共享带来的代价。共享本身在设计上是可控的，前提是下面两条约束成立。

## 让共享在语义上等价的两条约束

1. `IRetryPredicate.CreateShouldHandle` 只在 pipeline 构建阶段执行一次，且只允许校验**与泛型无关**的一次性配置——实际上只有 HTTP Method（来自 `[Post]` 这类 Attribute，编译期固定）。它**不得**判定 body：body 的判定依据是调用时传入的实例，一旦在构建阶段做判定，结论就会被绑定到首个单态化（先 `Post<Stream>` 再 `Post<User>` 会让后者被连坐；先 `Post<User>` 再 `Post<Stream>` 则完全不报错）。body 的安全性统一由每请求执行的 `ValidateRequestBody` 承担，它由生成代码直接调用，天生是正确单态化的。
2. `CreateShouldHandle` 返回的 predicate 必须 `static`，且不得引用方法的任何类型参数（含 `typeof(TRequestBody)`）——`static` 匿名函数引用类型参数是合法的，因为类型参数不是捕获，但一样会绑定到首个单态化。predicate 只能使用 `args` 与编译期常量。

满足这两条后，共享的 predicate 在所有单态化下语义等价，缺陷降级为性能问题。

## 附带约束

`TResponse` 必须与方法类型参数无关：槽位数组的类型 `ResiliencePipeline<TResponse>?[]` 声明在接口组实例上，`TResponse` 若随类型参数变化则该字段无法声明。默认 Transport 下 `TResponse = HttpResponseMessage` 恒成立；自定义 `IHttpClientProxy<TSelf, TResponse>` 时必须遵守这一条。

## Polly pipeline 不可释放（已核实）

Polly 8.9.0 的 `ResiliencePipeline` 与 `ResiliencePipeline<T>` 没有实现任何接口——`GetInterfaces()` 为空，既非 `IDisposable` 也非 `IAsyncDisposable`；释放能力在 `internal` 的 `ComponentDisposeHelper`，只有 `ResiliencePipelineRegistry` 能调到。因此：

- 槽位里的 pipeline 生命周期与接口组实例同生共死，`Dispose()` 无处可调，只能由 GC 回收。Retry/Timeout 不持有 timer 或句柄，所以当前策略下不是泄漏。
- 泛型方法槽位懒构建时，`Interlocked.CompareExchange` 的失败方只能把自己构建的那份丢给 GC（构建是纯函数，无副作用）。
- 硬约束：一旦引入 CircuitBreaker 这类内部持有 `ScheduledTaskExecutor`/`CircuitStateController`（实现 `IDisposable`）的策略，丢弃即真泄漏，必须改成“赢家构建、失败方等待”（`TaskCompletionSource`）。

## Status

accepted

## Consequences

- 同一方法名的不同重载无法各自持有独立的 Retry/Timeout 配置，最后写入者生效且无提示。缓解手段是编译期诊断（对配置了 Retry/Timeout 的重载或泛型请求方法发警告级诊断），而不是改变缓存键。
- 非泛型方法的槽位在 `Build()` 内一次性构建完；泛型方法的槽位只能在首个单态化的首次调用时构建（`Interlocked.CompareExchange` 发布，允许两个线程各构建一次——构建是纯函数、无副作用；读路径是 `Volatile.Read`，不用 `Lazy<T>`，也不加锁）。
- body 不合法的泛型方法只能等到请求发出前的 `ValidateRequestBody` 才抛异常，比"构建 pipeline 时"晚一步，但结论总属于当前这次调用，不会错位。
- 配置阶段单线程（无锁，检查就是 `_config is null`），`Build()` 后配置抛 `InvalidOperationException`；`AddRetryFor` 传入不存在的方法名在 `Build()` 时抛 `ArgumentException`。
- 状态用一个不可变 `BuiltConfig` 引用发布（`Volatile.Write`/`Volatile.Read`），不用 `bool _isBuilt` + 独立数组两个 store；未 `Build()` 时请求方法抛 `InvalidOperationException`，不用 `Debug.Assert`（Release 下被剥掉）。
- 无配置的方法槽位为 `null`，热路径直接 `SendAsync`，不分配 `ResilienceContext`（零成本路径）。
