# 重试中 `TResponse` 的释放归 Polly，其余重复释放依赖 `Dispose()` 幂等

Polly v8 的 `RetryResilienceStrategy<T>.ExecuteCore` 在真的要重试时，于 `OnRetry` 之后、退避之前对被丢弃的结果调用 `DisposeHelper.TryDisposeSafeAsync`；而 `isLastAttempt || !handle` 为真时直接返回结果、不释放。因此：`TResponse` 的释放责任属于 Polly（最后一次尝试的结果除外，它由请求生命周期接管）；`HttpRequestMessage`/`HttpContent`/`Stream` 等其他中间资源由尝试作用域的 `ResourceManager` 接管。两处登记同一资源导致的重复释放是允许的——本项目依赖 `IDisposable.Dispose()` 幂等这一 C# 契约，不额外做去重记账。

**Status**: accepted。

**Consequences**:
- 泛型约束收紧为 `TResponse : IDisposable`：Polly 的 `TryDisposeSafeAsync` 是按接口模式匹配的，未实现时静默跳过并造成泄漏，编译器是唯一能拦住它的地方。
- 幂等只保证"重复调用不抛"，不保证生命周期正确。仍然禁止的是**过早释放**：任何需要存活到 `IOnSuccess`/`IExceptionFactory` 的资源都不得登记在尝试作用域（见 ADR-0002 的 `Promote`）。
- 使用者若实现自己的 `TResponse`，必须保证 `Dispose()` 幂等；这从"建议"升级为本项目的前置要求。
- 不引入任何去重记账（引用计数、已释放集合等）——那会把幂等契约重新变成运行时开销。
- Transport proxy（`IHttpClientProxy<TSelf, TResponse>`）是否释放由 `sharedClient`（即生成的 `_ownedClient`）决定；proxy 自身的 `Dispose()` 是否幂等、能否重入由用户负责，同样不做事后检测。
