# Body 序列化器的借用契约与所有权真值表

序列化器被定义为无副作用的纯函数，在重试下会对**同一个** `TRequestBodyContent` 重复使用（`JsonBody<T>` 路径），因此"序列化器返回的对象"与"序列化器读取的输入内存"必须是两套生命周期：序列化器只**借用**输入内存（`ArrayPool` buffer、`JsonBody<T>` 持有的切片），绝不归还；归还只发生在 `JsonBody<T>.Dispose()`。同时 `TRequestBodyContent` 本身归**尝试生命周期**管理（见 ADR-0002）：尝试成功时 `Promote` 到请求作用域，尝试失败时在该次尝试结束前释放。这一层拆分是必需的——`IStreamFactory`/`FileInfo` 每次尝试都打开新的文件句柄，若攒到请求结束才释放，重试期间就同时持有多个已打开句柄（Windows 上文件被锁）。

**Status**: accepted。

**Consequences**:
- `[Body(TakeOwnershipOfArgument = false)] JsonBody<T>` 由源生成器报错：buffer 的唯一归还点是 `JsonBody<T>.Dispose()`，参数所有权不在请求方法手上时没有任何人能保证归还。
- `JsonBody<T>` 采用惰性序列化：`implicit operator JsonBody<T>(T)` 仅包裹目标值，不分配、不租借 `ArrayPool`，也不在调用方现场序列化（确保能拿到方法级 `[Body(JsonContext = ...)]` 且避免进入请求方法前参数求值异常导致池化 buffer 泄漏）；首次 `Serialize` 时才借用 `ArrayPool` 序列化并缓存，且参数必须在进入请求方法并绑定实参后**立刻**注册进请求作用域的 `ResourceManager`。
- 任何序列化器实现里出现 `ArrayPool<byte>.Shared.Return(...)` 都是 bug；`ReadOnlyMemoryContent.Dispose()` 是 no-op，也不归还。
- 所有权默认值固定为三档：`JsonBody<T>` → 参数 `true`(强制)/结果 `true`；`Stream`/`HttpContent` → 参数 `false`/结果 `false`；其余 → 参数 `false`/结果 `true`。
- `IStreamFactory.CreateAsync(CancellationToken)` 为异步工厂（返回 `ValueTask<Stream>`，同步实现经 `ValueTask.FromResult` 零分配）、每次返回新实例、所有权随 `StreamContent` 转移，工厂自身不得缓存 `Stream`；返回同一实例或已释放实例属用户违约，框架不检测（与 ADR-0004 的处置原则一致）。
- `[Body]object` 或无多态元数据的抽象基类参数在编译期报错，不回退运行期类型判断：序列化器选择是编译期行为，一旦允许普通 `object` 就必须做 `is` 链或反射，与零反射/AOT 定位冲突。**（后续修订：为支持 OpenAPI 3.0/3.1 多态与动态 JSON，源生成器放行 `JsonNode` 以及标注了 `[JsonPolymorphic]` / `[JsonDerivedType]` / `[JsonConverter]` 的抽象多态基类，详见 `docs/zh-cn/OpenApi-Edge-Cases-and-Pitfalls.md`。）**
- Body 压缩不做：压缩属传输层（`IHttpClientProxy` 或 `DelegatingHandler`），进入序列化层会同时污染 `Content-Length` 计算与"能否重放"判断（压缩流天然不可重放）。
