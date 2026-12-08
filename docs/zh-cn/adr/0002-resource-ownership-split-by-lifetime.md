# 重试下的资源所有权按生命周期分层

重试使一次请求产生多个"尝试"，而资源不能统一拖到请求结束才释放（`IStreamFactory` 每次产出的 `Stream` 会积压）。因此资源所有权分为两层：**请求生命周期**（请求方法入口 → 返回值持有者接管所有权）与**尝试生命周期**（单次尝试 → 该尝试的中间资源被释放）。尝试作用域拥有独立的 `ResourceManager` 对象（复用 + `Reset()`，不换对象，Hook 持稳定引用）；一次尝试成功时，通过显式 `Promote` 把需要存活到 `IOnSuccess`/`IExceptionFactory` 的资源上移到请求作用域；失败尝试在 `IOnRetry` 之后、退避延迟之前释放并 `Reset()`。归属由"重放方式"决定：重新包装同一缓冲的（如 `JsonBody<T>` 的 `ArrayPool` buffer）归请求生命周期，经工厂重新产出的（`IStreamFactory` 的 `Stream`）归尝试生命周期。

**Status**: accepted。

**Consequences**:
- 只有显式 `Promote` 的资源能跨尝试存活；忘记 `Promote` 的响应会在下一次尝试前被释放，`OnSuccess` 里访问即失效——这是可检测的确定性错误，好于静默积压到请求结束。
- `Reset()` 必须把 `ArrayPool` 租借的 buffer 归还并清空列表，否则对象复用会把上一轮的资源再释放一次。
- `TResponse` 不进入这一分层（见 ADR-0004）。
