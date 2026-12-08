# 不池化 `ApiContext`

`ApiContext` 是 `class`，但它会逃逸出请求方法的控制范围：被存入 `ResilienceContext.Properties`、被用户 Hook 捕获（典型用途是异步日志），对返回 `IAsyncEnumerable<T>` 的请求方法而言还会活过请求方法本身直到迭代结束。池化要求一个"归还点"，而这里不存在任何安全的归还点——归还后用户仍持引用即 use-after-free，且 `IAsyncEnumerable<T>` 场景根本无法界定归还时刻。因此明确不实现对象池，改为"瘦身 + 共享不变部分"：`Id`/`ClassName`/`MethodName` 等每次请求不变的内容放到可在实例间共享的只读对象上，`ApiContext` 只保留每次请求真正变化的部分。

**Status**: accepted。此决定明确推翻设计文档 `docs/zh-cn/HTTP请求库设计文档.md:1733-1735` 中"实现为对象池"的 TODO。

**Consequences**:
- 每条请求仍有一次小对象分配；以分配换取所有权正确性是本项目的取舍方向（与"零分配优先"在冲突处让位于可证明的正确性）。
- 若将来确需消除这次分配，正确方向是缩小对象并复用其引用的共享部分，而不是池化会逃逸的对象。
