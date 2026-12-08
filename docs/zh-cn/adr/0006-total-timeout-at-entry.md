# 总超时用入口处的 linked CancellationTokenSource，而非 Polly 外层 Timeout

`TotalTimeout` 的语义是"从请求方法入口开始、包含参数序列化与 Hook 的整个请求预算"，而 Polly 的 `Timeout` 策略只能在 `ExecuteAsync` 开始后才计时，覆盖不到 `IRequestIdGenerator`、`IParamSerializer`、`IQueryStringSerializer` 与 `ValidateRequestBody`（它们都在管道之前执行）。因此在请求方法入口创建链接调用方 token 的 `CancellationTokenSource.CancelAfter(TotalTimeout)`，下游统一使用它，预算耗尽后在最外层包装成 `RestFetchTimeoutException`。

这是对最初决议的修订：原本计划把 `AttemptTimeout` 交给 Polly 的内层 `Timeout` 策略。实现期用独立探针实测 Polly.Core 8.9（handler 延迟 100ms、`Timeout` 50ms、`MaxRetryAttempts = 2`、`Delay = Zero`，三种组合）后否决了这条路：

| 组合 | 结果 |
| --- | --- |
| 只有 `Timeout` | 抛 `TimeoutRejectedException`，但回调里 `CancellationToken.CanBeCanceled == false` |
| `AddTimeout` 后 `AddRetry`（timeout 在外层） | 抛 `TimeoutRejectedException`，只调用 1 次 |
| `AddRetry` 后 `AddTimeout`（timeout 在内层） | 三次调用各约 110ms 全部完成，`ShouldHandle` 只看到成功响应——超时完全失效 |

原因是 Polly 不会把被 `Timeout` 策略派生的可取消 token 转发进用户回调，内层超时既不能中断正在进行的 IO，也不会进入 `ShouldHandle` 判定。因此 `AttemptTimeout` 也改由生成的 `__Send` 辅助方法在每次尝试里新建一个链到外层 token 的 CTS 并 `CancelAfter`，捕获 `OperationCanceledException` 且外层未取消时抛 `RestFetchTimeoutException`（让 `ShouldHandle` 能看到"这次尝试超时了"）。用户显式传入的 Polly `TimeoutStrategyOptions` 仍通过 `AddTimeout` 原样生效，那是用户自己的组合，库不做干预。

**Status**: accepted。

**Consequences**:
- 必须自己维护"剩余预算"（记录截止时间戳），退避前据此判断是否还值得重试——这正是外层 Polly Timeout 做不到的（见 `0005-backoff-scheduling.md`）。
- 超时与用户主动取消共用同一条 token 链，区分二者只能靠记录"是否已过截止时间"，不能靠 token 来源。
- 序列化阶段也可能被总超时打断，因此序列化器抛出的 `OperationCanceledException` 在语义上归属"总超时"而非"用户取消"。
- 单次尝试超时是"每次尝试一个 linked CTS"，因此每次尝试多一次分配（仅在配置了 `AttemptTimeout` 时发生）；不配超时的路径连 `CancellationTokenSource` 都不需要，零成本路径保持不变。
- 由于尝试的超时以异常形式暴露给 `ShouldHandle`，默认判定会把超时当成可重试失败；要禁止这一点，用户可自定义 `RetryOptions.ShouldHandle` 按异常类型过滤。
- 流式与所有权移交返回形态（`Task<Stream>`、`Task<TResponse>`、`IAsyncEnumerable<T>`、`IObservable<T>`）的 `TotalTimeout` 仅覆盖到“收到响应头（含重试）并准备移交/开始迭代”为止，建连成功后即取消/释放总超时计时器，后续流式消费期仅受调用方传入的 `CancellationToken` 控制，避免类级 `[Timeout]` 误杀长连接 SSE 或大文件下载。
