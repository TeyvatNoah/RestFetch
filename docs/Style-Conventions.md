 # 代码风格

 本项目不完全遵循 C# 惯用风格.

 本项目中不会优先采用 Property(Getter/Setter, 除非为了内部可变等必要场景) 而是优先采用 Field

 本项目中不会采用 4 空格或 8 空格作为缩进而是采用 Tab

 本项目中使用 K&R 的 brace style 而不是 Allman 风格

 其他方面采用 C# 惯用风格

## 异常

- 运行时代码与源生成器生成的代码都不在热路径上写 `throw new`, 一律调用 `RestFetch.Common.ThrowHelper` 里对应的 `[DoesNotReturn]` 辅助方法; 这样同一个异常只在一个地方构造, 热路径也不会因为异常构造逻辑而膨胀.
- 唯一的例外是 `catch` 块里的裸 `throw;`: 它不构造异常, 只是把当前异常按原栈重新抛出. **不要**把它改写成 `ThrowHelper.Throw(exception)`, 因为 Roslyn 目前既不把 `[DoesNotReturn]` 用于确定赋值分析(`CS0165`)也不用于"所有路径都返回"的判断(`CS0161`), 改了会让生成代码编译失败(已实测).
- `ThrowHelper.Throw(Exception)` 内部用 `ExceptionDispatchInfo.Capture(...).Throw()` 保留原始栈.

## 类型与内联

- 没有被继承的 `class`/`record` 一律 `sealed`; `abstract` 只留给确实要给用户派生的类型(`RestFetchException`、`HttpClientProxyOptions`). 生成的 18 个 Attribute 里, 只有带子类的(`HttpMethodAttribute` 与四个泛型基类)保持可继承, 其余 Hook Attribute 都是 `sealed`.
- 运行时里"少于 10 行且最多一个 `if`"的非虚方法标 `[MethodImpl(MethodImplOptions.AggressiveInlining)]`; 启动期一次性执行的方法(依赖注入扩展方法、`Build()`、`Create()`)和虚/重写方法不标.
- `ConfigureAwait` 开关的 `bool` 表示"是否保留调用方同步上下文"，不做语义反转：默认 `false` 生成 `.ConfigureAwait(false)`，设为 `true` 时直接生成 `await x`（不附带后缀，语义等价于 `.ConfigureAwait(true)`）。
