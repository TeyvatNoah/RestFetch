# RestFetch

RestFetch 是一个面向 Native AOT 与 IL 裁剪环境的 C# Roslyn 源生成声明式 HTTP 客户端库，与底层传输实现解耦，提供方法级与类型级全生命周期控制。

## Language

### 核心抽象

**HTTP 接口组 (API Group)**:
由 `partial class` 或 `partial interface` 声明并实现 `IRestFetchApi<TSelf, TResponse>` 的声明式 HTTP 端点集合，共享同一个传输代理实例与类级配置（禁止 `struct`）。
_Avoid_: Client, Service, Controller

**传输代理 (Transport Proxy)**:
封装底层 HTTP 实现（默认 `SocketsHttpHandler`，也可替换为其他 FFI/自定义传输）并执行单次请求的抽象 `IHttpClientProxyService<TResponse>`。
_Avoid_: HttpClient, Handler

**弹性配置冻结 (Configuration Freeze)**:
调用 `Build()` 将接口组上所有编译期与运行期策略一次性构建并不可变发布的过程；冻结后禁止修改配置，冻结前禁止发起请求。
_Avoid_: 初始化, Compile

### 请求体与响应体

**请求体转换器 (Request Body Converter)**:
将请求方法声明的 `[Body]` 参数转换为传输请求体的无副作用纯转换单元（公开接口名暂保留为 `IRequestBodySerializer`）。
_Avoid_: 请求体序列化器

**传输请求体 (Transport Request Body)**:
经请求体转换器产出、交由传输代理 `SendAsync<TRequestBodyContent>` 在方法级接收的底层载体（默认传输下为 `HttpContent`）；无请求体端点为 `null`。
_Avoid_: 序列化结果, Request Body

**缓冲请求体 (Buffered Body)**:
负载已完整落入内存（如 `JsonBody<T>`、`JsonBuffered`、`byte[]`），可跨尝试安全重放并允许 `BeforeSend` 读取字节用于签名的请求体形态。
_Avoid_: 缓存请求体

**流式请求体 (Streaming Body)**:
负载未完整落入内存、按需流式读取的请求体形态；裸 `Stream` 不可重放，需重试时通过 `IStreamFactory` 在每次尝试重新产出新流。
_Avoid_: 非缓冲请求体

**原始响应 (Raw Response)**:
传输代理直接返回的底层响应对象 `TResponse`（默认实现为 `HttpResponseMessage`）；方法直接返回它时跳过异常工厂并将释放所有权移交调用方。
_Avoid_: Response, HttpResponse

### 生命周期与作用域

**请求作用域 (Request Scope)**:
从请求方法入口到返回值持有者接管所有权（或异常退出）的资源与上下文生命周期，跨所有重试尝试存活。
_Avoid_: 全局作用域

**尝试作用域 (Attempt Scope)**:
单次重试单元（请求体转换 → `BeforeSend` → `SendAsync` → `AfterResponse`）的资源与可变请求状态生命周期；每次重试前自动将 `Url` 与 `Headers` 恢复至请求初始基线，成功时将需延续的资源上移（`Promote`）至请求作用域，失败时在退避前释放并重置。
_Avoid_: 重试作用域, 单次请求生命周期

### OpenAPI 代码生成

**OpenAPI 代码生成引擎 (OpenAPI Codegen Engine)**:
位于 `CoreCompile` 之前、将 OpenAPI 契约文档转换为确定性 DTO、`JsonSerializerContext` 与 RestFetch 接口组源码的无副作用纯内存转换管线（`RestFetch.OpenApi`），由前置 CLI（`rfapi`）或构建目标驱动。
_Avoid_: OpenAPI 源生成器, Swagger 插件

**降级类型 (Fallback Schema Type)**:
当 OpenAPI Schema 无法在当前阶段无歧义静态映射为强类型 C# 结构时，生成器退化输出为 `JsonNode` 并同步产出结构化诊断码的受控兼容类型。
_Avoid_: 动态类型, 跳过类型, object 兜底
