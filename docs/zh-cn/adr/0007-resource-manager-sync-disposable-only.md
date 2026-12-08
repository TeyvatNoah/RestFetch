# ResourceManager 只管理同步的 IDisposable 引用对象

`ResourceManager` 的两个释放点（退避前的尝试作用域清理、请求方法末尾）都在同步上下文里，因此它只接受引用类型的 `IDisposable`：注册 `struct` 资源会被装箱、释放的是副本；接受纯 `IAsyncDisposable` 就只能 sync-over-async（`DisposeAsync().AsTask().GetAwaiter().GetResult()`），在 AOT/受限线程池或带同步上下文的环境里会死锁。需要异步释放的资源（DB 连接等）由 Hook 内部 `await using` 自行管理，不进入请求生命周期。

**Status**: accepted。

**Consequences**:
- `HttpResponseMessage`/`HttpContent`/`Stream`/`JsonBody<T>` 全部实现 `IDisposable`，实际场景没有被挡在门外；被挡住的只是"只能异步释放"的类型，而那类类型的正确归属本来就在 Hook 自己手里。
- 因为不存在 `struct` 入口，也就不需要运行期检测"这个对象是不是值类型"，少一条防御分支。
- 清理过程中 `Dispose()` 抛异常不中断后续释放：异常路径上吞掉（不聚合、不塞 `Exception.Data`，`IOnError` 只看到原始异常），正常返回路径上抛第一个。这是全库唯一静默丢弃异常的地方。
