# RestFetch API 参考手册

本文档提供 **RestFetch** 所有公开 API、特性（Attribute）、配置选项、扩展契约、异常体系、工具类与编译期诊断码的完整说明。所有签名与默认值均严格对齐当前代码实现。

## 目录

- [1. 特性（Attributes）](#1-特性attributes)
  - [1.1 HTTP 方法特性](#11-http-方法特性)
  - [1.2 地址与传输代理特性](#12-地址与传输代理特性)
  - [1.3 参数映射特性](#13-参数映射特性)
  - [1.4 响应与状态码特性](#14-响应与状态码特性)
  - [1.5 生命周期 Hook 与 ID 生成特性](#15-生命周期-hook-与-id-生成特性)
  - [1.6 重试与超时特性](#16-重试与超时特性)
- [2. 客户端入口与核心接口](#2-客户端入口与核心接口)
  - [2.1 `RestFetchService`](#21-restfetchservice)
  - [2.2 `IRestFetchApi` 与 `IRestFetchApiService`](#22-irestfetchapi-与-irestfetchapiservice)
  - [2.3 `IHttpClientProxy` 与 `HttpClientProxy`](#23-ihttpclientproxy-与-httpclientproxy)
  - [2.4 `HttpClientProxyOptions`](#24-httpclientproxyoptions)
- [3. 请求上下文、返回值与资源管理](#3-请求上下文返回值与资源管理)
  - [3.1 `ApiContext` 与 `ApiResponse<T>`](#31-apicontext-与-apiresponset)
  - [3.2 `RequestId` 与 `IRequestIdGenerator`](#32-requestid-与-irequestidgenerator)
  - [3.3 `ReturnTypeInfo`](#33-returntypeinfo)
  - [3.4 `HeaderCollection` 与 `HeaderEntry`](#34-headercollection-与-headerentry)
  - [3.5 `ResourceManager`](#35-resourcemanager)
  - [3.6 请求体与流式辅助类型](#36-请求体与流式辅助类型)
- [4. 序列化器与反序列化器](#4-序列化器与反序列化器)
  - [4.1 路径参数序列化器（`IParamSerializer` / `ParamSerializer`）](#41-路径参数序列化器iparamserializer--paramserializer)
  - [4.2 请求体序列化器（`IRequestBodySerializer` / `RequestBodySerializer`）](#42-请求体序列化器irequestbodyserializer--requestbodyserializer)
  - [4.3 响应反序列化器（`IResponseBodyDeserializer` / `ResponseBodyDeserializer`）](#43-响应反序列化器iresponsebodydeserializer--responsebodydeserializer)
  - [4.4 辅助 JSON 转换器](#44-辅助-json-转换器)
- [5. 生命周期 Hook 与弹性契约](#5-生命周期-hook-与弹性契约)
  - [5.1 Hook 接口与默认实现](#51-hook-接口与默认实现)
  - [5.2 重试与超时配置模型](#52-重试与超时配置模型)
  - [5.3 请求执行时序](#53-请求执行时序)
- [6. 异常体系](#6-异常体系)
- [7. 依赖注入扩展（`RestFetch.Extensions`）](#7-依赖注入扩展restfetchextensions)
- [8. HTTP 工具库（`RestFetch.WebUtilities`）](#8-http-工具库restfetchwebutilities)
- [9. 编译期诊断码速查表](#9-编译期诊断码速查表)
- [10. 原生 Rust Hyper 传输层（`RestFetch.Transport.Hyper`）](#10-原生-rust-hyper-传输层restfetchtransporthyper)
- [11. 浏览器指纹模拟传输层（`RestFetch.Transport.Impersonate`）](#11-浏览器指纹模拟传输层restfetchtransportimpersonate)

---

## 1. 特性（Attributes）

所有特性均由 `RestFetch.SourceGenerator` 在编译期以 `[EmbeddedAttribute]` 注入到用户程序集的 `RestFetch` 命名空间中（可见性为 `internal`），零运行时反射元数据膨胀。

### 1.1 HTTP 方法特性

均继承自 `HttpMethodAttribute(string method, string path = "/")`，仅可标注于方法（`AllowMultiple = false`）：

| 特性 | HTTP 动词 | 构造签名 | 说明 |
|---|---|---|---|
| `[Get(path)]` | `GET` | `GetAttribute(string path = "/")` | `path` 支持相对路径、含 `{placeholder}` 的路径模板、静态查询串（如 `"/items?v=1"`）或完整绝对 URL（`http://`/`https://`） |
| `[Post(path)]` | `POST` | `PostAttribute(string path = "/")` | 默认被 `DefaultRetryPredicate` 视为非幂等动词 |
| `[Put(path)]` | `PUT` | `PutAttribute(string path = "/")` | |
| `[Patch(path)]` | `PATCH` | `PatchAttribute(string path = "/")` | 默认被 `DefaultRetryPredicate` 视为非幂等动词 |
| `[Delete(path)]` | `DELETE` | `DeleteAttribute(string path = "/")` | |
| `[Head(path)]` | `HEAD` | `HeadAttribute(string path = "/")` | |
| `[Options(path)]` | `OPTIONS` | `OptionsAttribute(string path = "/")` | |
| `[Connect(path)]` | `CONNECT` | `ConnectAttribute(string path = "/")` | 默认被 `DefaultRetryPredicate` 视为非幂等动词 |
| `[Trace(path)]` | `TRACE` | `TraceAttribute(string path = "/")` | |

### 1.2 地址与传输代理特性

#### `[BaseAddress]`
- **适用目标**：`Class | Interface | Method`（`AllowMultiple = false`）
- **构造函数**：`BaseAddressAttribute(string baseAddress)`（不允许传 `null`，否则触发 `RF0005`）
- **成员**：`public readonly string BaseAddress`
- **优先级**：方法级 `[BaseAddress]` > 运行时 `Client.BaseAddress` > 类型级 `[BaseAddress]`。若方法路由本身为绝对 URL，则完全忽略基地址。

#### `[HttpClientProxy<TProxy>]`
- **适用目标**：`Class | Interface`（`AllowMultiple = false`）
- **泛型参数**：`TProxy` 必须实现 `IHttpClientProxy<TProxy, TResponse>`（默认不标注时为 `RestFetch.HttpClientProxy`）。
- **成员**：
  | 成员 | 类型 | 默认值 | 说明 |
  |---|---|---|---|
  | `Proxy` | `Type` | `typeof(TProxy)` | 只读代理类型 |
  | `ConfigureAwait` | `bool` | `false` | 控制生成代码中 `await Client.SendAsync(...).ConfigureAwait(...)` 的行为 |

#### `[TransportDefaults]`
- **定义位置**：`RestFetch.Common`（`RestFetch.TransportDefaultsAttribute`，公开可见以便独立传输包引用）
- **适用目标**：`Class`（`AllowMultiple = false`，`Inherited = true`），标注在自定义 `IHttpClientProxy<TSelf, TResponse>` 实现类上。
- **作用**：为自定义非 `HttpResponseMessage` 传输代理声明默认处理器套件，使所有使用 `[HttpClientProxy<TProxy>]` 的 API 组自动继承默认异常工厂、重试谓词、请求体序列化器与响应反序列化器，无需逐方法重复标注特性（同时避免 `RF0026`）。方法级/类级显式标注的特性优先级始终高于 `[TransportDefaults]`。
- **成员**：
  | 成员 | 类型 | 默认值 | 说明 |
  |---|---|---|---|
  | `ExceptionFactory` | `Type?` | `null` | 默认异常工厂（需实现 `IExceptionFactory<TResponse>`） |
  | `RetryPredicate` | `Type?` | `null` | 默认重试谓词（需实现 `IRetryPredicate<TResponse>`） |
  | `BodySerializer` | `Type?` | `null` | 默认请求体序列化器（需实现 `IRequestBodySerializer<TRequestBodyContent>`） |
  | `ResponseDeserializer` | `Type?` | `null` | 默认响应反序列化器：既可指向暴露 `Stream`/`PlainText`/`ByteArray`/`JsonNode`/`JsonDocument`/`Json`/`ApiResponse`/`AsyncEnumerable` 嵌套类型的完整套件（镜像 `RestFetch.ResponseBodyDeserializer`），也可指向单个 `IResponseBodyDeserializer<TResponse>` |
  | `AsyncEnumerableDeserializer` | `Type?` | `null` | 当 `ResponseDeserializer` 未提供嵌套 `AsyncEnumerable` 套件时的默认流式反序列化器（`IResponseAsyncEnumerableDeserializer<TResponse>`） |

### 1.3 参数映射特性

> **参数规则**：请求方法的每个参数都必须标注下述特性之一，唯一免注解参数为 `CancellationToken`（每方法最多一个，否则 `RF0007`）；不支持 `ref`/`in`/`out`（`RF0008`）；允许单参数叠加多个非互斥角色特性（如 `[Param][Metadata("uid")] int id`）。

#### `[Param]` / `[Param<TSerializer>]`
- **适用目标**：`Parameter`（`AllowMultiple = false`）
- **默认序列化器**：`RestFetch.ParamSerializer`
- **构造函数**：
  - `ParamAttribute()` — 使用 C# 参数名匹配路径占位符 `{paramName}` 或嵌套属性 `{paramName.Prop}`
  - `ParamAttribute(string alias)` — 指定占位符别名
- **成员**：
  | 成员 | 类型 | 默认值 | 说明 |
  |---|---|---|---|
  | `Serializer` | `Type` | `typeof(TSerializer)` | 自定义路径序列化器（需实现 `IParamSerializer<T, TReturn>` 或 `IParamEncodeSerializer<T, TReturn>`） |
  | `Alias` | `string?` | `null` | 路径占位符别名 |
  | `UrlEncode` | `bool` | `true` | 是否对替换值进行 URL 编码 |

#### `[Query]` / `[Query<TSerializer>]`
- **适用目标**：`Parameter`（`AllowMultiple = false`）
- **默认序列化器**：`RestFetch.WebUtilities.QueryString`
- **构造函数**：
  - `QueryAttribute()` — 使用 C# 参数名作为查询键
  - `QueryAttribute(string alias)` — 指定查询键别名（不可为空串，否则 `RF0013`）
- **成员**：
  | 成员 | 类型 | 默认值 | 说明 |
  |---|---|---|---|
  | `Serializer` | `Type` | `typeof(TSerializer)` | 自定义查询序列化器（优先分派 `IQueryStringAppender<T>` 零分配快路径，其次回退 `IAliasQueryStringSerializer<T>` / `IQueryStringSerializer<T>`） |
  | `Alias` | `string?` | `null` | 查询键名 |
  | `ValueOnly` | `bool` | `false` | 为 `true` 时不输出 `key=` 前缀，仅序列化值片段 |

#### `[Header]`
- **适用目标**：`Class | Interface | Method | Parameter`（`AllowMultiple = true`）
- **构造函数**：
  - `HeaderAttribute()` — 仅用于参数级，标注实现了 `IEnumerable<KeyValuePair<string, string>>` 的动态请求头集合参数
  - `HeaderAttribute(string key)` — 仅用于参数级，标注 `string` 或 `MediaTypeHeaderValue` 参数
  - `HeaderAttribute(string key, string? value)` — 仅用于类/接口/方法级，声明静态请求头；**传 `value: null` 表示显式取消从基接口或类型级继承的同名静态头**
- **覆盖优先级**：动态参数 Header > 方法级静态 Header > 类型级静态 Header > 基接口静态 Header。

#### `[Metadata]`
- **适用目标**：`Method | Parameter`（`AllowMultiple = true`）
- **构造函数**：
  - `MetadataAttribute()` — 仅用于参数级，标注 `IEnumerable<KeyValuePair<string, object?>>` 集合参数
  - `MetadataAttribute(string key)` — 仅用于参数级，将该参数值写入 `ApiContext.Metadata[key]`（值为 `null` 时依然写入 `key: null`）
  - `MetadataAttribute(string key, object? value)` — 仅用于方法级，写入静态元数据
- **语义**：键比较器为 `StringComparer.OrdinalIgnoreCase`；不会作为 HTTP 请求头发送；在默认 `HttpClientProxy` 中同步透传至 `HttpRequestMessage.Options`。

#### `[Body]` / `[Body<TSerializer>]`
- **适用目标**：`Parameter`（每方法最多一个，否则 `RF0009`）
- **默认序列化器**：未显式指定泛型参数时，源生成器按参数类型自动路由到内置转换器（见 [4.2 节](#42-请求体序列化器irequestbodyserializer--requestbodyserializer)），常规对象回退至 `RequestBodySerializer.Json`。
- **构造函数**：
  - `BodyAttribute()`
  - `BodyAttribute(Type context)` — 直接设置 `JsonContext`
- **成员**：
  | 成员 | 类型 | 默认值 | 说明 |
  |---|---|---|---|
  | `Serializer` | `Type` | `typeof(TSerializer)` | 请求体转换器类型 |
  | `JsonContext` | `Type?` | `null` | `System.Text.Json.Serialization.JsonSerializerContext` 派生类型（AOT 推荐；仅作纯元数据 `IJsonTypeInfoResolver` 使用，序列化选项统一由运行时 `SerializerOptions` 或 RestFetch 默认选项控制，`[JsonSourceGenerationOptions]` 不生效） |
  | `ConfigureAwait` | `bool` | `false` | 控制 `await TSerializer.Serialize(...).ConfigureAwait(...)` |
  | `TakeOwnershipOfSerializeResult` | `bool` | `false` | 是否将转换器返回的 `IDisposable` 注册进尝试级 `ResourceManager` 自动释放（内置转换器新创建的 `HttpContent` 由系统自动接管；`RequestBodySerializer.Raw` 透传外部 `HttpContent` 时默认不释放，需显式开启此项才释放） |
  | `TakeOwnershipOfArgument` | `bool` | `false` | 是否在方法入口将原始请求体参数本身注册进请求级 `ResourceManager` 释放（**对 `JsonBody<T>` 参数自动强制为 `true`**） |

### 1.4 响应与状态码特性

#### `[Response]` / `[Response<TDeserializer>]`
- **适用目标**：`Method`（`AllowMultiple = false`）
- **构造函数**：
  - `ResponseAttribute()`
  - `ResponseAttribute(Type context)` — 直接设置 `JsonContext`
- **成员**：
  | 成员 | 类型 | 默认值 | 说明 |
  |---|---|---|---|
  | `Deserializer` | `Type` | `typeof(TDeserializer)` | 响应反序列化器类型；未显式指定泛型参数时按返回类型自动路由（见 [4.3 节](#43-响应反序列化器iresponsebodydeserializer--responsebodydeserializer)） |
  | `JsonContext` | `Type?` | `null` | `JsonSerializerContext` 派生类型（AOT 推荐；仅作纯元数据 `IJsonTypeInfoResolver` 使用，反序列化选项统一由运行时 `DeserializerOptions` 或 RestFetch 默认选项控制，`[JsonSourceGenerationOptions]` 不生效） |
  | `ConfigureAwait` | `bool` | `false` | 控制反序列化 `await` 的 `ConfigureAwait` |
  | `SkipNullableCheck` | `bool` | `false` | 为 `true` 时关闭“非空返回类型收到 `null` 抛 `ReturnTypeException`”的运行时校验 |

#### `[AllowAnyStatusCode]`
- **适用目标**：`Class | Interface | Method`（`AllowMultiple = false`）
- **作用**：跳过 `IExceptionFactory` 状态码检查，使非 2xx 响应也直接进入反序列化与 `OnSuccess`。

### 1.5 生命周期 Hook 与 ID 生成特性

以下特性均适用于 `Class | Interface | Method`（`AllowMultiple = false`），方法级覆盖类型级，均包含 `public bool ConfigureAwait = false`（`IdGenerator` 除外）：

| 特性 | 泛型约束 / 契约 | 说明 |
|---|---|---|
| `[BeforeSend<THook>]` | `IBeforeSendHook<TBody>`、`IBeforeSendHook` 或 `IBeforeSendHookAny` | 每次尝试发送请求前调用（可修改 `Url`/`Headers`/`Metadata`） |
| `[AfterResponse<THook>]` | `IAfterResponseHook<TResponse>` 或 `IAfterResponseHook` | 每次尝试收到响应后调用（位于 Polly 管道内部） |
| `[ExceptionFactory<TFactory>]` | `IExceptionFactory<TResponse>` 或 `IExceptionFactory` | 映射响应为异常；默认 `DefaultExceptionFactory`；返回 `null` 表示放行 |
| `[OnSuccess<THook>]` | `IOnSuccess` | 请求与反序列化全部成功后调用（流式/原始响应时 `body` 为 `null`） |
| `[OnError<THook>]` | `IOnError` | 请求任一阶段抛错时调用（内部二次异常会被吞掉以保留原始异常） |
| `[OnSseEventError<THook>]` | `IOnSseEventError` | SSE 单条事件解析失败时调用；默认 `DefaultOnSseEventError`（跳过） |
| `[IdGenerator<TGenerator>]` | `IRequestIdGenerator` | 生成每次请求的 `ApiContext.Id`；默认 `RequestIdGenerator`（原子递增 `long`） |

### 1.6 重试与超时特性

#### `[Retry]`
- **适用目标**：`Class | Interface | Method`（`AllowMultiple = false`）
- **构造函数**：`RetryAttribute()`、`RetryAttribute(int maxRetryAttempts)`
- **成员**：
  | 成员 | 类型 | 特性默认值 | 实际生效默认值 | 说明 |
  |---|---|---|---|---|
  | `MaxRetryAttempts` | `int` | `-1`（未设置） | `3` | 最大重试次数（不含首次尝试） |
  | `Delay` | `double` | `-1`（未设置） | `2.0`（秒） | 基础退避延迟（秒） |
  | `MaxDelay` | `double` | `-1`（未设置） | 无上限 | 最大退避延迟上限（秒）；服务端 `Retry-After` 超过此值时直接放弃重试 |
  | `UseJitter` | `bool` | `false` | `false` | 是否启用 ±25% 随机抖动 |
  | `BackoffType` | `Polly.DelayBackoffType` | `Constant` | `Constant` | 退避曲线：`Constant` / `Linear` / `Exponential` |
  | `Ignore` | `bool` | `false` | `false` | 为 `true` 时禁用从类型级继承的重试配置 |
  | `AllowUnsafeHttpMethod` | `bool` | `false` | `false` | 是否允许重试 `POST` / `PATCH` / `CONNECT` |
  | `AllowUnsafeRequestBody` | `bool` | `false` | `false` | 是否允许重试 `HttpContent` / `HttpRequestMessage`（`Stream` 永不允许） |
  | `Predicate` | `Type?` | `null` | `DefaultRetryPredicate` | 自定义重试谓词（需实现 `IRetryPredicate<TResponse>`，校验 `RF0020`） |
  | `OnRetry` | `Type?` | `null` | `NoOpRetryHandler<TResponse>` | 重试回调（需实现 `IOnRetry<TResponse>`，校验 `RF0021`） |

#### `[Timeout]`
- **适用目标**：`Class | Interface | Method`（`AllowMultiple = false`）
- **构造函数**：`TimeoutAttribute()`、`TimeoutAttribute(double totalTimeout)`
- **成员**：
  | 成员 | 类型 | 默认值 | 说明 |
  |---|---|---|---|
  | `AttemptTimeout` | `double` | `-1`（未设置） | 单次尝试超时（秒）；超时后包装为 `RestFetchTimeoutException(IsAttemptTimeout = true)` 并可被默认重试谓词重试 |
  | `TotalTimeout` | `double` | `-1`（未设置） | 整次请求总预算超时（秒）；普通请求覆盖至反序列化完成，流式/原始响应覆盖至建连并收到响应头；超时包装为 `RestFetchTimeoutException(IsAttemptTimeout = false)` |
  | `Ignore` | `bool` | `false` | 为 `true` 时禁用从类型级继承的超时配置 |

---

## 2. 客户端入口与核心接口

### 2.1 `RestFetchService`

位于命名空间 `RestFetch`，用于以静态泛型方式实例化生成的 API 组：

```csharp
// 默认 HttpResponseMessage 响应类型
RestFetchService.For<TApi>()
RestFetchService.For<TApi>(string baseAddress)
RestFetchService.For<TApi>(IHttpClientProxyService<HttpResponseMessage> client) // sharedClient = true
RestFetchService.For<TApi>(bool sharedClient, IHttpClientProxyService<HttpResponseMessage> client)

// 自定义 TResponse 响应类型
RestFetchService<TResponse>.For<TApi>(...)
RestFetchService<THttpClient, TResponse>.For<TApi>(...)
```

- `sharedClient: true`（默认传入外部 `client` 时）：API 组 `Dispose()` **不会**释放该 `client`。
- `sharedClient: false`（无参或仅传 `baseAddress` 时）：API 组拥有内部创建的 `client`，并在自身 `Dispose()` 时释放它。

### 2.2 `IRestFetchApi` 与 `IRestFetchApiService`

每个生成的 API 组（`partial class` 或 `partial interface` 的嵌套 `Impl`）均实现 `IRestFetchApi<TSelf, TResponse>`（默认特化 `IRestFetchApi<TSelf>`）及 `IDisposable`，并生成静态字段 `public static readonly ResiliencePropertyKey<ApiContext> ApiContextKey` 供 Polly 回调读取上下文。

**运行时配置方法**（**全部必须在 `.Build()` 之前调用**，否则抛出 `InvalidOperationException`；未调用 `.Build()` 即发请求同样抛出 `InvalidOperationException`）：

| 方法 | 说明 |
|---|---|
| `AddRetry(RetryOptions<TResponse>? options)` | 设置/覆盖 API 组级重试配置 |
| `AddRetry(RetryStrategyOptions<TResponse>? options)` | 传入原生 Polly v8 `RetryStrategyOptions<TResponse>` |
| `AddRetryFor(string methodName, RetryOptions<TResponse>? options)` | 按方法名设置单个方法的重试配置（方法不存在抛 `ArgumentException`；若该方法存在同名重载会广播到所有重载并触发 `RF0027` 警告） |
| `AddRetryFor(string methodName, RetryStrategyOptions<TResponse>? options)` | 为单个方法传入原生 Polly 重试策略 |
| `AddTimeout(TimeoutOptions? options)` | 设置/覆盖 API 组级超时配置 |
| `AddTimeout(TimeoutStrategyOptions? options)` | 传入原生 Polly v8 `TimeoutStrategyOptions` |
| `AddTimeoutFor(string methodName, TimeoutOptions? options)` | 按方法名设置单个方法的超时配置 |
| `AddTimeoutFor(string methodName, TimeoutStrategyOptions? options)` | 为单个方法传入原生 Polly 超时策略 |
| `AddResiliencePipeline(ResiliencePipeline<TResponse> pipeline)` | 注入完整手写 Polly 管道（**与 `Retry`/`Timeout` 配置互斥**，`Build()` 时冲突抛出 `InvalidOperationException`） |
| `AddResiliencePipelineFor(string methodName, ResiliencePipeline<TResponse> pipeline)` | 为单个方法注入完整手写 Polly 管道 |
| `Build()` | 冻结配置并预编译各方法弹性管道数组，返回 `this`；之后可安全多线程并发调用 |

**配置优先级**（从高到低）：
1. 运行时方法级 `Add*For(methodName, ...)`
2. 编译期方法级 `[Retry]` / `[Timeout]`
3. 运行时类型级 `Add*(...)`
4. 编译期类型级 `[Retry]` / `[Timeout]`

### 2.3 `IHttpClientProxy` 与 `HttpClientProxy`

```csharp
public interface IHttpClientProxyService<TResponse>: IDisposable where TResponse: IDisposable {
	string? BaseAddress { get; set; }
	object? Options { get; init; }
	Task<TResponse> SendAsync<TRequestBodyContent>(
		TRequestBodyContent? body,
		ApiContext context,
		ResourceManager resourceManager,
		CancellationToken token);
}

public interface IHttpClientProxy<TSelf, TResponse>: IHttpClientProxyService<TResponse>
	where TResponse: IDisposable
	where TSelf: IHttpClientProxyService<TResponse> {
	static abstract TSelf Create(string? baseAddress);
}
```

默认实现 `HttpClientProxy` 构造函数：
- `HttpClientProxy()` — 创建内置优化配置的 `SocketsHttpHandler`（`AllowAutoRedirect = true`、`AutomaticDecompression = All`、`PooledConnectionLifetime = 2min`、`MaxConnectionsPerServer = 100`、`UseCookies = false`、TLS 1.2/1.3）
- `HttpClientProxy(HttpMessageHandler handler)` — 接管传入 `handler`（`SharedHandler = false`）
- `HttpClientProxy(HttpClientProxyOptions options)` — 通过联合选项完整定制

### 2.4 `HttpClientProxyOptions`

C# 15 `readonly union`，支持两种形态：

- **`HttpClientProxyCommonOptions`**（公共基类）：
  | 字段 | 类型 | 默认值 | 说明 |
  |---|---|---|---|
  | `SerializerOptions` | `JsonSerializerOptions?` | `null` | 全局 JSON 请求体序列化选项（与方法级 `JsonContext` 自动组合并缓存于 `JsonOptionsCache`） |
  | `DeserializerOptions` | `JsonSerializerOptions?` | `null` | 全局 JSON 响应体反序列化选项 |
  | `CompletionOption` | `HttpCompletionOption` | `ResponseHeadersRead` | 传给 `HttpClient.SendAsync` 的完成模式 |
- **`HttpClientProxyMessageHandlerOptions(HttpMessageHandler handler)`**：
  - `Handler`：底层消息处理器
  - `SharedHandler`（默认 `false`）：为 `true` 时 `HttpClientProxy.Dispose()` 不释放该 `Handler`
- **`HttpClientProxyFactoryOptions(Func<HttpClient> factory)`**：
  - `Factory`：按请求获取 `HttpClient` 的工厂委托（用于 `IHttpClientFactory`，**不会**被 `ResourceManager` 提前释放）

---

## 3. 请求上下文、返回值与资源管理

### 3.1 `ApiContext` 与 `ApiResponse<T>`

#### `ApiContext`（`sealed class`）
| 成员 | 类型 | 说明 |
|---|---|---|
| `Id` | `RequestId` | 当前请求唯一 ID（跨重试保持不变） |
| `Client` | `object` | 当前使用的 `IHttpClientProxyService<TResponse>` 实例 |
| `Options` | `object?` | `Client.Options` 快照 |
| `MethodName` | `string` | C# 请求方法名 |
| `ClassName` | `string` | API 组完整类型名 |
| `HttpMethod` | `HttpMethod` | HTTP 动词 |
| `Metadata` | `Dictionary<string, object?>?` | 请求元数据字典（大小写不敏感，无元数据时为 `null`） |
| `ReturnsAsyncEnumerable` | `bool` | 是否为流式/Observable 方法 |
| `Url` | `string` | 完整请求 URL（`BeforeSend` 可读写，重试前自动恢复基线） |
| `Headers` | `HeaderCollection?` | 请求头集合（无头时为 `null`，可通过 `EnsureHeaders()` 懒创建） |
| `ReturnTypeInfo` | `ReturnTypeInfo` | 编译期缓存的返回类型元信息 |
| `EnsureHeaders()` | `HeaderCollection` | 确保 `Headers` 非空并返回之 |

#### `ApiResponse<T>`（`sealed record`）
```csharp
public sealed record ApiResponse<T>(
	HttpStatusCode StatusCode,
	string? ReasonPhrase,
	string Url,
	T? Content,
	IEnumerable<KeyValuePair<string, IEnumerable<string>>>? Headers
);
```

### 3.2 `RequestId` 与 `IRequestIdGenerator`

- `RequestId`（`readonly struct`）：同时支持无装箱 `long`（`IsNumeric == true`）与 `string` 两种 ID，提供隐式转换与值语义相等性。
- `IRequestIdGenerator`：`static abstract RequestId NextId();`
- `RequestIdGenerator`：内置线程安全 `Interlocked.Increment` 数值 ID 生成器。

### 3.3 `ReturnTypeInfo`

描述方法的返回形态（非泛型方法在 API 组内以 `static readonly` 缓存，零每请求分配）：
- `ReturnType`（`Type`）：解包后的载荷类型
- `IsNullable`（`bool`）、`SkipNullableCheck`（`bool`）、`IsGenericParameter`（`bool`）
- `ReturnTypeKind`：`Other`、`Void`、`Text`、`Stream`、`RawResponse`、`JsonNode`、`JsonDocument`、`ApiResponse`、`SseEvent`、`SseItem`、`SseData`、`ByteArray`
- `WrapperKind`：`Task`、`TaskT`、`ValueTask`、`ValueTaskT`、`AsyncEnumerable`、`Observable`

### 3.4 `HeaderCollection` 与 `HeaderEntry`

- `HeaderEntry(string key, string value, bool isOverride = true)`：不可变值类型请求头条目。
- `HeaderCollection`：支持静态只读数组 Copy-on-Write 共享 + 2 个内联动态槽位（常规请求零 `List` 分配）：
  - `Add(string key, string value)` / `Add(HeaderEntry entry)`：追加头（`IsOverride = false`）
  - `Set(string key, string value)`：按大小写不敏感替换所有同名头并设为 `IsOverride = true`
  - `Remove(string key)`：按大小写不敏感移除同名头
  - `CaptureSnapshot()` / `RestoreSnapshot(in HeaderSnapshot)`：供重试管道在每次尝试前无损还原基线

### 3.5 `ResourceManager`

同步、无锁、4 槽内联的确定性 LIFO 资源管理器（小请求零溢出 `List` 分配）：
- `TakeOwnership<T>(T resource)`：接管资源所有权并返回该资源（若管理器已释放则立即释放传入资源）
- `Absolve(IDisposable resource)` / `Release(IDisposable resource)`：移交所有权（例如返回 `Stream` 或原始 `HttpResponseMessage` 给调用方）
- `Promote<T>(T resource)`：将尝试级资源提升到父级（请求级）`ResourceManager`
- `Reset(bool swallowExceptions = false)`：逆序释放当前托管资源并清空，供下一次重试复用
- `Dispose()` / `DisposeOnError()`：逆序释放全部资源；`DisposeOnError()` 吞掉释放异常以防遮蔽业务异常

### 3.6 请求体与流式辅助类型

- **`JsonBody<T>`**：实现 `IDisposable`；提供 `JsonBody(T value)` 与预编码 UTF-8 字节构造 `JsonBody(ReadOnlySpan<byte> utf8Json)`；支持 `T` 隐式转换；首次 `Create(...)` 借助 `[ThreadStatic]` 复用 `Utf8JsonWriter` 将 JSON 写入 `ArrayPool<byte>` 缓冲，后续重试直接复用同一字节切片，`Dispose()` 归还数组池。
- **`RestFetchFileInfo`**：`readonly struct`，封装表单字段名 `Name`、上传文件名 `FileName`、`FileInfo File` 与可选媒体类型 `string? ContentType`；提供 `(string name, string fileName, FileInfo file, string? contentType = null)` 与 `(FileInfo fileInfo, string? contentType = null)` 构造及与 `FileInfo` 的双向隐式转换。
- **`IStreamFactory`**：`string ContentType { get; }` + `ValueTask<Stream> CreateAsync(CancellationToken cancellationToken = default)`，用于在重试场景每次尝试按需异步打开新流。
- **`ResponseStream(Stream inner, IDisposable response)`**：`Stream` 包装器，`Dispose`/`DisposeAsync` 时先释放内部流再释放底层响应对象。
- **`SingleUseAsyncEnumerable<T>`**：保护流式方法仅允许迭代一次，并自动链接方法级与 `WithCancellation(...)` 两个 `CancellationToken`。
- **`AsyncEnumerableObservable<T>`**：将冷流适配为 `IObservable<T>`，`Dispose()` 订阅句柄即取消请求。

---

## 4. 序列化器与反序列化器

### 4.1 路径参数序列化器（`IParamSerializer` / `ParamSerializer`）

- `IParamSerializer<in TValue, out TReturn>`：`static abstract TReturn Serialize(string aliasKey, TValue value);`
- `IParamEncodeSerializer<in TValue, out TReturn>`：`static abstract TReturn Encode(string aliasKey, TValue value);`（当 `[Param(UrlEncode = true)]` 时优先调用）
- `ParamSerializer`：内置支持 `string`、全部基础数值类型、`bool`（`"true"`/`"false"`）与 `Guid`；源生成器对内置标量还直接走 `ISpanFormattable` 栈上格式化以消除临时字符串分配。

### 4.2 请求体序列化器（`IRequestBodySerializer` / `RequestBodySerializer`）

自定义转换器接口：
- `IRequestBodySerializer<TRequestBodyContent>`（开放泛型 `Serialize<TRequestBody>(...)`）
- `IRequestBodySerializer<in TRequestBody, TRequestBodyContent>`（具体类型 `Serialize(TRequestBody? ...)`）
- `IRequestBodySerializer`（`TRequestBodyContent = HttpContent` 简写）

`RequestBodySerializer` 内置全部 12 个转换器及默认 `[Body]` 自动路由规则：

| 内置转换器 | 支持的参数类型 | 输出 `Content-Type` | 默认 `[Body]` 自动路由 |
|---|---|---|---|
| `RequestBodySerializer.Json` | 任意 `T` | `application/json; charset=utf-8`（流式 `JsonContent`） | 默认回退 |
| `RequestBodySerializer.JsonBuffered` | 任意 `T` | `application/json; charset=utf-8`（`ByteArrayContent`） | 需显式指定 |
| `RequestBodySerializer.JsonBody` | `JsonBody<T>` | `application/json; charset=utf-8`（`ReadOnlyMemoryContent` + `Content-Length`） | 自动路由 |
| `RequestBodySerializer.Form` | `IEnumerable<KeyValuePair<string, string?>>` | `application/x-www-form-urlencoded` | 需显式指定 |
| `RequestBodySerializer.SystemString` | `string` | `text/plain; charset=utf-8` | 自动路由 |
| `RequestBodySerializer.ByteArray` | `byte[]` | 无默认（可配合 `[Header]`） | 自动路由 |
| `RequestBodySerializer.ByteMemory` | `ReadOnlyMemory<byte>` | 无默认 | 自动路由 |
| `RequestBodySerializer.Stream` | `Stream` | 无默认 | 自动路由 |
| `RequestBodySerializer.OctetStream` | `Stream` | `application/octet-stream` | 需显式指定 |
| `RequestBodySerializer.StreamFactory` | `IStreamFactory` | `factory.ContentType` | 自动路由 |
| `RequestBodySerializer.MultipartFormData` | `FileInfo`、`RestFetchFileInfo` 及对应 `IEnumerable<>` | `multipart/form-data` | 自动路由 |
| `RequestBodySerializer.Raw` | `HttpContent` | 保持原 `HttpContent` | 自动路由 |

### 4.3 响应反序列化器（`IResponseBodyDeserializer` / `ResponseBodyDeserializer`）

自定义反序列化器接口：
- 非流式：`IResponseBodyDeserializer<TResponse>`、`IResponseBodyDeserializer<TResponse, TReturn>`、`IResponseBodyDeserializer`
- 流式：`IResponseAsyncEnumerableDeserializer<TResponse>`、`IResponseAsyncEnumerableDeserializer<TResponse, TReturn>`、`IResponseAsyncEnumerableDeserializer`（产出 `IAsyncEnumerable<SseEventResult<TReturn?>>`）

`ResponseBodyDeserializer` 内置路由规则：
- `string` → `ResponseBodyDeserializer.PlainText`
- `byte[]` → `ResponseBodyDeserializer.ByteArray`（接受任意 `Content-Type`，`204`/`304`/`ContentLength == 0` 返回空数组 `[]`；底层响应在返回前自动释放）
- `Stream` → `ResponseBodyDeserializer.Stream`（包装为 `ResponseStream`）
- `JsonNode` → `ResponseBodyDeserializer.JsonNode`
- `JsonDocument` → `ResponseBodyDeserializer.JsonDocument`
- `ApiResponse<T>` → `ResponseBodyDeserializer.ApiResponse.ParseString` / `ParseByteArray` / `ParseJsonNode` / `ParseJsonDocument` / `ParseJson<T>`
- 其他 `T` → `ResponseBodyDeserializer.Json`（校验 `application/json` 或 `*+json`，UTF-8 直读快路径）
- `IAsyncEnumerable<SseEvent>` / `SseEvent<T>` / `SseItem<T>` / `T` → `ResponseBodyDeserializer.AsyncEnumerable.ParseSse*` 或 `ParseJsonOrSse<T>`

### 4.4 辅助 JSON 转换器

内置全部 12 种空字符串宽容转换器（将 JSON 中的空字符串 `""` 或 `null` 反序列化为可空基元类型的 `null`，带引号数字如 `"42"` 仍拒绝，序列化时正常输出原值或 `null`），均默认注册在 `ResponseBodyDeserializer.DefaultAotOptions` 中：

- `EmptyStringToSByteConverter`（`JsonConverter<sbyte?>`）
- `EmptyStringToByteConverter`（`JsonConverter<byte?>`）
- `EmptyStringToShortConverter`（`JsonConverter<short?>`）
- `EmptyStringToUInt16Converter`（`JsonConverter<ushort?>`）
- `EmptyStringToIntConverter`（`JsonConverter<int?>`）
- `EmptyStringToUInt32Converter`（`JsonConverter<uint?>`）
- `EmptyStringToLongConverter`（`JsonConverter<long?>`）
- `EmptyStringToUInt64Converter`（`JsonConverter<ulong?>`）
- `EmptyStringToDecimalConverter`（`JsonConverter<decimal?>`）
- `EmptyStringToFloatConverter`（`JsonConverter<float?>`）
- `EmptyStringToDoubleConverter`（`JsonConverter<double?>`）
- `EmptyStringToBoolConverter`（`JsonConverter<bool?>`）

---

## 5. 生命周期 Hook 与弹性契约

### 5.1 Hook 接口与默认实现

| 接口 | 静态方法签名 | 默认实现 |
|---|---|---|
| `IBeforeSendHook<TBody>` / `IBeforeSendHook` | `Task BeforeSend(TBody? body, ApiContext context, ResourceManager resourceManager, CancellationToken token)` | 无 |
| `IBeforeSendHookAny` | `Task BeforeSend<TBody>(TBody? body, ApiContext context, ResourceManager resourceManager, CancellationToken token)` | 无 |
| `IAfterResponseHook<TResponse>` / `IAfterResponseHook` | `Task AfterResponse(TResponse resp, ApiContext context, ResourceManager resourceManager, CancellationToken token)` | 无 |
| `IExceptionFactory<TResponse>` / `IExceptionFactory` | `ValueTask<Exception?> CreateException(TResponse resp, ApiContext context, CancellationToken token)` | `DefaultExceptionFactory`（非 2xx 读取错误体并生成 `RestFetchApiException`） |
| `IOnSuccess` | `Task OnSuccess<TResponseBody>(TResponseBody? body, ApiContext context, CancellationToken token)` | 无 |
| `IOnError` | `Task OnError(Exception? e, ApiContext context, CancellationToken token)` | 无 |
| `IOnSseEventError` | `Task<bool> OnSseEventError(Exception exp, ApiContext context, CancellationToken cancellationToken)` | `DefaultOnSseEventError`（返回 `true` 跳过异常事件） |

### 5.2 重试与超时配置模型

#### `RetryOptions<TResponse>`（`sealed record`）
| 参数 | 类型 | 默认值 | 说明 |
|---|---|---|---|
| `MaxRetryAttempts` | `int?` | `null`（生效 `3`） | 最大重试次数 |
| `Delay` | `double?` | `null`（生效 `2.0`） | 基础延迟（秒） |
| `MaxDelay` | `double?` | `null` | 最大延迟上限（秒），用于限制退避与 `Retry-After` |
| `UseJitter` | `bool?` | `null`（生效 `false`） | 是否开启 ±25% 随机抖动 |
| `BackoffType` | `DelayBackoffType` | `Constant` | 退避策略 |
| `Ignore` | `bool` | `false` | 禁用重试 |
| `AllowUnsafeHttpMethod` | `bool` | `false` | 放行 `POST`/`PATCH`/`CONNECT` |
| `AllowUnsafeRequestBody` | `bool` | `false` | 放行 `HttpContent`/`HttpRequestMessage` |
| `CreateShouldHandle` | `Func<...>?>` | `null` | 运行时覆盖 `IRetryPredicate.CreateShouldHandle` |
| `OnRetry` | `Func<OnRetryArguments<TResponse>, ValueTask>?` | `null` | 运行时覆盖重试回调 |
| `ValidateRequestBody` | `Action<object?, RetryOptions<TResponse>?, ApiContext>?` | `null` | 运行时覆盖请求体安全性校验 |
| `ValidateHttpMethod` | `Action<HttpMethod, RetryOptions<TResponse>?, ApiContext>?` | `null` | 运行时覆盖 HTTP 方法安全性校验 |
| `RetryAfterExtractor` | `Func<TResponse, TimeSpan?>?` | `null`（`HttpResponseMessage` 默认提取 `Headers.RetryAfter`） | 自定义 `Retry-After` 提取器 |

#### `TimeoutOptions`（`sealed record`）
- `AttemptTimeout`（`double? = null`）：单次尝试超时（秒）
- `TotalTimeout`（`double? = null`）：请求总预算超时（秒）
- `Ignore`（`bool = false`）：禁用超时

#### `DefaultRetryPredicate`
- **默认重试状态码**：`408`、`429`、`500`、`502`、`503`、`504`。
- **默认重试异常**：`HttpRequestException`、`HttpIOException`、`SocketException`、`TimeoutRejectedException`、`RestFetchTimeoutException { IsAttemptTimeout: true }`、以及内部异常为 `TimeoutException` 的取消异常。
- **异常隔离**：若异常发生在 `BeforeSend` / `AfterResponse` / 请求体序列化阶段（`AttemptExecutionState.InTransport == false`），默认谓词**不触发重试**。

### 5.3 请求执行时序

```text
入口守卫 (_disposed / _config)
  └─> 注册请求级拥有参数 (如 JsonBody<T>) 到 ResourceManager
  └─> 初始化 TotalTimeout 链接 CTS
  └─> 生成 RequestId、构建 ApiContext / URL / Headers / Metadata
  └─> 若启用 Retry：前置校验 HttpMethod 与 RequestBody 安全性
  └─> [单次或 Polly 弹性尝试循环]
        ├─ 重试前：Reset 尝试级 ResourceManager，还原 Url 与 HeaderSnapshot
        ├─ 启动 AttemptTimeout 链接 CTS
        ├─ 请求体序列化 (IRequestBodySerializer)
        ├─ BeforeSend Hook
        ├─ Client.SendAsync(...)  <-- InTransport = true
        ├─ AfterResponse Hook
        └─ Polly 判定是否重试（含 Retry-After <= MaxDelay 与剩余 TotalTimeout 预算检查）
  └─> (流式/原始响应在此处释放 TotalTimeout CTS)
  └─> ExceptionFactory 检查状态码（RawResponse / [AllowAnyStatusCode] 跳过）
  └─> ResponseBodyDeserializer 反序列化（普通响应在此检查非空约束）
  └─> OnSuccess Hook
  └─> (若任一阶段失败：TotalTimeout 归因包装 → OnError Hook → 重抛原异常)
  └─> finally：释放 CTS 与 ResourceManager（Stream/RawResponse 已 Absolve 移交调用方）
```

---

## 6. 异常体系

所有库专属异常继承自抽象基类 `RestFetchException`：

| 异常类型 | 关键成员 | 触发场景 |
|---|---|---|
| `RestFetchApiException` | `MethodName`, `RequestId`, `HttpVersion`, `ReasonPhrase`, `StatusCode`, `ResponseBody` | `DefaultExceptionFactory` 收到非 2xx HTTP 状态码 |
| `RestFetchTimeoutException` | `MethodName`, `RequestId`, `Timeout`, `IsAttemptTimeout` | 触发 `AttemptTimeout`（`true`）或 `TotalTimeout`（`false`） |
| `ReturnTypeException` | `MethodName`, `ClassName` | 非空返回类型收到 `null`（如 `204 No Content`）且未设置 `SkipNullableCheck = true` |
| `RestFetchHeaderException` | `Key`, `Value` | `HttpClientProxy` 写入无效头，或在无请求体时写入 `Content-Type` 等内容头 |
| `RestFetchRetryException` | `Message` | 重试安全校验拒绝非幂等动词或不可重放请求体 |
| `RestFetchContentException` | `Message` | `HttpClientProxy` 收到非 `HttpContent` 类型的请求体内容 |

---

## 7. 依赖注入扩展（`RestFetch.Extensions`）

通过 C# 扩展块 `extension(IServiceCollection services)` 提供以下注册方法。所有 **`Add*` 方法均遵循 .NET 标准 Last-Write-Wins（覆盖语义）**，每次调用分配独立的内部 `proxyKey` 与命名 `HttpClient`，确保重复注册或测试宿主覆写（如 `ConfigureTestServices`）时原子替换代理、API 与 `IHttpClientBuilder` 配置，避免 `TryAdd*` + `AddHttpClient` 导致的配置脑裂；仅 `TryAddDefaultHttpClientProxyService` 为显式幂等注册：

```csharp
// 默认 HttpClientProxy API 注册（覆盖语义）
IHttpClientBuilder AddRestFetchApi<TApiImpl>(
	string? baseAddress = null,
	string? httpClientName = null,
	Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
	HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
	where TApiImpl: class, IRestFetchApi<TApiImpl, HttpResponseMessage>;

IHttpClientBuilder AddRestFetchApi<TApi, TApiImpl>(
	string? baseAddress = null,
	string? httpClientName = null,
	Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
	HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HttpResponseMessage>;

// 现代 Keyed API 注册（覆盖语义，按 object serviceKey 隔离）
IHttpClientBuilder AddKeyedRestFetchApi<TApiImpl>(
	object serviceKey,
	string? baseAddress = null,
	string? httpClientName = null,
	Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
	HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
	where TApiImpl: class, IRestFetchApi<TApiImpl, HttpResponseMessage>;

IHttpClientBuilder AddKeyedRestFetchApi<TApi, TApiImpl>(
	object serviceKey,
	string? baseAddress = null,
	string? httpClientName = null,
	Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
	HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HttpResponseMessage>;

// 绑定到已注册的任意 Keyed IHttpClientProxyService<TResponse>（通用，兼容任意自定义传输层）
IServiceCollection AddRestFetchApiWithProxy<TApiImpl, TResponse>(
	object proxyKey,
	Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
	where TResponse: IDisposable
	where TApiImpl: class, IRestFetchApi<TApiImpl, TResponse>;

IServiceCollection AddRestFetchApiWithProxy<TApi, TApiImpl, TResponse>(
	object proxyKey,
	Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
	where TResponse: IDisposable
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, TResponse>;

IServiceCollection AddKeyedRestFetchApiWithProxy<TApiImpl, TResponse>(
	object serviceKey,
	object proxyKey,
	Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
	where TResponse: IDisposable
	where TApiImpl: class, IRestFetchApi<TApiImpl, TResponse>;

IServiceCollection AddKeyedRestFetchApiWithProxy<TApi, TApiImpl, TResponse>(
	object serviceKey,
	object proxyKey,
	Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
	where TResponse: IDisposable
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, TResponse>;

// Keyed HttpClientProxy 服务注册与幂等兜底
IHttpClientBuilder AddKeyedHttpClientProxyService(
	object proxyKey,
	string? baseAddress = null,
	string? httpClientName = null,
	HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null);

IHttpClientBuilder TryAddDefaultHttpClientProxyService(string? httpClientName = null);
```

- `AddRestFetchApi<TApi, TApiImpl>` / `AddKeyedRestFetchApi<TApi, TApiImpl>`：将纯业务契约接口 `TApi` 与具体类 `TApiImpl` 指向同一个单例实例。**注意**：受限于 C# `CS8920`（含 `static abstract` 成员的接口不可直接作为泛型实参），`TApi` 应为不含 `IRestFetchApi<,>` 的纯契约接口。
- `Add*WithProxy`：可复用任意预先通过 Keyed Singleton 注册的 `IHttpClientProxyService<TResponse>`（含自定义传输代理）。
- 返回的 `IHttpClientBuilder` 可继续链式配置 `ConfigureHttpClient`、`AddHttpMessageHandler` 等标准扩展。

---

## 8. HTTP 工具库（`RestFetch.WebUtilities`）

可完全脱离 `RestFetch.Core` 单独安装使用：

### QueryString 与零分配编码
- **`QueryString`** / **`QueryString<TEncoder>`**：可变查询字符串集合，支持 `Parse` / `TryParse`、`Add` / `Set` / `Remove`、`ToUriComponent()`、`Value`（带 `?` 前缀）与 `Serialize(...)`。
- **`FastQueryString`** / **`FastQueryString<TEncoder>`**：基于 `Utf16ValueStringBuilder` 的轻量一次性查询字符串构造器（`IDisposable`）。
- **零分配序列化契约**：
  - `IQueryStringWriter`：`AppendEncoded(ReadOnlySpan<char>)`、`AppendRaw(ReadOnlySpan<char>)`、`AppendRaw(char)`
  - `IQueryStringAppender<in T>`：`static abstract void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, T value)`
  - `QueryStringBuilderWriter`：`ref struct`，结合 `SearchValues<char>` SIMD 跳过编码 + `stackalloc char[256]` 栈编码 + `ISpanFormattable` `AppendFormatted<T>`
- **URL 编解码**：
  - `IURLEncoder` / `UrlHelper`：Encode 采用 `UrlEncoder.Default`（基准实测最优），Decode 采用 SIMD `IndexOf('%')` + `stackalloc byte[256]` 查表解码（全场景优于 `Uri.UnescapeDataString` 且零额外分配）。

### SSE 流式解析器
- **`SseEventParser`**：基于 `PipeReader` + SIMD 行/冒号扫描的零拷贝 SSE 解析器（支持 UTF-8 BOM、`\r\n`/`\r`/`\n`、跨消息 `id`/`retry` 持久化、单行 `data:` 零 `List` 分配、多行 `data:` 零拷贝 `ReadOnlySequence<byte>` 拼接）：
  - `ParseDataAsync<T, TMapper>(Stream/PipeReader, mapper, [bool leaveOpen = true], ct)`
  - `ParseEventsAsync<T, TMapper>(Stream/PipeReader, mapper, [bool leaveOpen = true], ct)`
  - `ParseEventsAsync(Stream, [bool leaveOpen = true], ct)`
  - `ParseSseItemsAsync<T, TMapper>(Stream, mapper, [bool leaveOpen = true], ct)`
- **`SseEvent<T>`** / **`SseEvent`**：`readonly struct`，包含 `Id`、`Event`、`Retry`、`Data`。
- **`SseEventResult<T>`**：`readonly struct`，封装每条事件的成功值（`IsSuccess` / `Value`）或隔离异常（`IsError` / `Error`）。
- **`ISseDataMapper<out TReturn>`**：内置 `StringSseDataMapper`、`JsonNodeSseDataMapper`、`JsonDocumentSseDataMapper`、`JsonTypeInfoSseDataMapper<T>`、`JsonOptionsSseDataMapper<T>`、`DelegateSseDataMapper<T>`。

---

## 9. 编译期诊断码速查表

| 诊断 ID | 级别 | 触发原因 | 修复建议 |
|---|---|---|---|
| `RF0001` | Error | 在 `struct` 上声明 API 组 | 仅支持 `partial class` 与 `partial interface` |
| `RF0002` | Error | API 组或其外层嵌套类型缺少 `partial` 修饰符 | 为类型及所有外层包含类型添加 `partial` |
| `RF0003` | Error | `[Header]` 用法非法（如静态位缺 value、参数位类型不匹配） | 检查构造函数与标注位置是否对应 |
| `RF0004` | Error | `[Metadata]` 用法非法 | 检查构造函数与标注位置是否对应 |
| `RF0005` | Error | `[BaseAddress]` 传入 `null` | 提供非空基地址字符串 |
| `RF0006` | Error | 请求方法参数未标注角色特性 | 添加 `[Param]`/`[Query]`/`[Header]`/`[Metadata]`/`[Body]`（仅 `CancellationToken` 可免注解） |
| `RF0007` | Error | 方法声明了多个 `CancellationToken` 参数 | 每方法最多保留一个 `CancellationToken` |
| `RF0008` | Error | 参数使用了 `ref`/`in`/`out` 修饰符 | 改为按值传递 |
| `RF0009` | Error | 方法声明了多个 `[Body]` 参数 | 每方法最多一个 `[Body]` 参数 |
| `RF0010` | Error | `[Body]` 参数类型或选项非法 | 检查参数类型与转换器约束 |
| `RF0011` | Error | `[Param]` 用法非法（如嵌套属性路径不存在） | 检查别名与嵌套成员可访问性 |
| `RF0012` | Error | 路由模板中未找到与 `[Param]` 匹配的 `{placeholder}` | 对齐路径占位符名称与参数名/别名 |
| `RF0013` | Error | `[Query]` 别名为 `null` 或空字符串 | 提供非空查询键名，或改用 `ValueOnly = true` |
| `RF0014` | Error | 方法上存在重复的 `[Param]` 别名 | 确保每个路径占位符别名唯一 |
| `RF0015` | Error | `[Query<TSerializer>]` 序列化器与参数类型或 `ValueOnly` 不兼容 | 实现匹配的 `IQueryStringAppender<T>` / `IAliasQueryStringSerializer<T>` / `IQueryStringSerializer<T>` |
| `RF0016` | Error | `[Body<TSerializer>]` 转换器未实现兼容的 `IRequestBodySerializer` | 核对转换器泛型参数与请求体/传输体类型 |
| `RF0017` | Error | 方法返回类型不受支持 | 使用 `Task` / `ValueTask` / `Task<T>` / `ValueTask<T>` / `IAsyncEnumerable<T>` / `IObservable<T>` |
| `RF0018` | Error | `[Response<TDeserializer>]` 反序列化器未实现兼容接口 | 实现对应的 `IResponseBodyDeserializer` 或 `IResponseAsyncEnumerableDeserializer` |
| `RF0019` | Error | `JsonContext` 未继承 `JsonSerializerContext` | 传入标注了 `[JsonSerializable]` 的 `JsonSerializerContext` 子类 |
| `RF0020` | Error | `[Retry(Predicate = ...)]` 未实现 `IRetryPredicate<TResponse>` | 实现匹配的 `IRetryPredicate<TResponse>` |
| `RF0021` | Error | `[Retry(OnRetry = ...)]` 未实现 `IOnRetry<TResponse>` | 实现匹配的 `IOnRetry<TResponse>` |
| `RF0022` | Error | `[Param<TSerializer>]` 未实现兼容的 `IParamSerializer` / `IParamEncodeSerializer` | 实现匹配的路径参数序列化接口 |
| `RF0023` | Error | Hook 类型未实现对应契约接口 | 检查 Hook 实现接口及 `TResponse`/`TRequestBodyContent` 类型参数 |
| `RF0024` | Error | 多接口继承产生冲突特性声明（如两个基接口声明了不同 `[BaseAddress]`） | 在派生接口上显式重新声明以消歧 |
| `RF0025` | Error | `partial interface` API 组包含无 HTTP 特性且无默认实现的抽象方法 | 为该方法添加 HTTP 特性或提供默认接口实现 |
| `RF0026` | Error | 使用自定义非 `HttpResponseMessage` 的 `TResponse` 时缺少默认或显式处理器 | 在自定义代理类上标注 `[TransportDefaults(...)]`，或在 API 方法上显式标注 `[Response<...>]`、`[ExceptionFactory<...>]` 等处理器 |
| `RF0027` | Warning | 同名重载方法共享运行时 `Add*For(nameof(Method))` 配置键 | 编译期特性按重载独立；运行时 `Add*For` 会广播至所有同名重载（包含从类型级继承 `[Retry]`/`[Timeout]` 的重载），建议需要独立运行时策略时区分方法名 |
| `RF0028` | Error | 同一方法或同一参数重复标注了互斥特性 | 移除重复的 `HttpMethod` 特性、`[Response]`/`[Response<T>]` 或同一参数上的重复 `[Param]`/`[Query]`/`[Header]`/`[Metadata]` |
| `RF0029` | Error | `[Timeout]` 配置非法（负数/非有限数或 `AttemptTimeout > TotalTimeout`） | 修正超时参数为合法非负有限值，并确保 `AttemptTimeout <= TotalTimeout` |
| `RF0030` | Warning | `AttemptTimeout * (MaxRetryAttempts + 1) > TotalTimeout` | 增大 `TotalTimeout` 或减少重试次数/单次超时，避免后续重试被总超时提前截断 |
| `RF0031` | Error | `[Retry]` 配置非法（负数/非有限数或 `MaxDelay < Delay`） | 修正重试次数、延迟与最大延迟为合法非负有限值，并确保 `MaxDelay >= Delay` |
| `RestFetch0100` | Info | JSON 序列化/反序列化未指定 `JsonContext` | 若目标为 Native AOT，请补充 `JsonContext = typeof(...)` 以避免反射回退失败 |

---

## 10. 原生 Rust Hyper 传输层（`RestFetch.Transport.Hyper`）

基于纯 Rust `hyper 1.x` + `rustls 0.23` (`ring`) + `flate2` / `brotli-decompressor` 构建的高吞吐、低托管分配传输包（仅依赖 `RestFetch.Common`，自带 `win-x64` / `linux-x64` / `linux-arm64` / `osx-arm64` 原生动态库 `restfetch_hyper`）。

### 10.1 `HyperProxy` 与默认处理器套件

`HyperProxy` 实现 `IHttpClientProxy<HyperProxy, HyperResponse>` 并内置 `[TransportDefaults]`：
- `ExceptionFactory = typeof(HyperExceptionFactory)`（非 2xx 映射为 `RestFetchApiException`）
- `RetryPredicate = typeof(HyperRetryPredicate)`（默认重试 `408`/`429`/`500`/`502`/`503`/`504` 与瞬态传输/尝试超时异常，解析 `Retry-After`）
- `BodySerializer = typeof(HyperRequestBodySerializer)`（支持 `HyperRequestBody`、`string`、`byte[]`、`ReadOnlyMemory<byte>`、`Stream`、`IStreamFactory`、`FileInfo`/`RestFetchFileInfo` 文件多部分上传及 AOT/反射 JSON 池化序列化；表单提交需显式标注 `[Body<HyperRequestBodySerializer.Form>]`）
- `ResponseDeserializer = typeof(HyperResponseDeserializer)`（完整嵌套套件：`Stream`、`PlainText`、`ByteArray`、`JsonNode`、`JsonDocument`、`Json`、`ApiResponse`、`AsyncEnumerable`）

构造函数：
- `HyperProxy()` — 使用默认 `HyperClientOptions`
- `HyperProxy(HyperClientOptions options)` — 快照配置并初始化独立 Tokio runtime 与连接池
- `HyperProxy.Create(string? baseAddress)` — `IHttpClientProxy` 静态工厂

### 10.2 `HyperClientOptions` 与 `HyperHttpVersionMode`

| 属性 | 类型 | 默认值 | 说明 |
|---|---|---|---|
| `HttpVersionMode` | `HyperHttpVersionMode` | `Auto` | 协议协商：`Auto`（HTTPS ALPN 自动 H2/H1）、`Http1Only`、`Http2PriorKnowledge`（含明文 `h2c`） |
| `AutomaticDecompression` | `bool` | `true` | 自动透明解压 `gzip`、`deflate`、`br` |
| `AllowAutoRedirect` | `bool` | `true` | 自动跟随 301/302/303/307/308 重定向（跨源自动剥离 `Authorization`/`Cookie`） |
| `MaxAutomaticRedirections` | `byte` | `10` | 最大重定向跳数 |
| `DangerAcceptInvalidCertificates` | `bool` | `false` | 跳过 TLS 证书校验（仅限开发/测试自签证书） |
| `MaxIdleConnectionsPerHost` | `int` | `64` | 每主机最大空闲连接数 |
| `PooledConnectionIdleTimeout` | `TimeSpan` | `90s` | 空闲连接回收超时 |
| `ConnectTimeout` | `TimeSpan?` | `null` | TCP/TLS 建连超时 |
| `WorkerThreads` | `int` | `0` | Tokio 工作线程数（`0` 表示按 `available_parallelism().clamp(2, 4)` 自动选取 2–4 个工作线程） |
| `ProxyAddress` | `string?` | `null` | 显式 `http://` / `https://` 代理地址（未设时自动尊重 `HTTP_PROXY` / `HTTPS_PROXY` / `NO_PROXY`） |
| `DefaultUserAgent` | `string?` | `null` | 默认 `User-Agent` |
| `SerializerOptions` | `JsonSerializerOptions?` | `null` | 传输级 JSON 请求体序列化选项 |
| `DeserializerOptions` | `JsonSerializerOptions?` | `null` | 传输级 JSON 响应体反序列化选项 |

### 10.3 `HyperResponse`、`HyperRequestBody` 与 `HyperTransportException`

- **`HyperResponse`**（`sealed class : IDisposable`）：
  - 状态与元信息：`StatusCode`、`IsSuccessStatusCode`、`IsStreaming`、`Version`、`ReasonPhrase`、`BodyLength`、`HeaderCount`、`ContentType`、`MediaType`、`ContentLength`
  - 零拷贝读取：`ReadOnlySpan<byte> BodySpan`（缓冲模式下直指 Rust `Bytes` 内存，仅在 `Dispose()` 前有效）、`TryGetHeaderValue(string name)`（无分配大小写不敏感 ASCII 扫描）、`SnapshotHeaders()`、`ReadAsString()`、`ReadAsStringAsync(CancellationToken)`、`ReadAsByteArray()`、`ReadAsByteArrayAsync(CancellationToken)`、`AsStream()`（流式模式下返回带背压的拉模式 `Stream`）
- **`HyperRequestBody`**（`sealed class : IDisposable`）：池化字节缓冲，自动归还 `ArrayPool<byte>.Shared`；静态工厂 `FromString(string text, string contentType = "text/plain; charset=utf-8")`、`FromBytes(ReadOnlyMemory<byte> bytes, string contentType = "application/octet-stream")`；成员 `ContentType`、`Length`、`AsMemory()`、`AsSpan()`。
- **`HyperTransportException(int errorCode, string message) : HttpRequestException`**：携带原生 C-ABI 错误码 `ErrorCode`。

### 10.4 Keyed DI 扩展（`HyperServiceCollectionExtensions`）

```csharp
IServiceCollection TryAddDefaultHyperTransport(Action<HyperClientOptions>? configure = null);
IServiceCollection AddHyperTransport(Action<HyperClientOptions>? configure = null);
IServiceCollection AddKeyedHyperTransport(object transportKey, Action<HyperClientOptions>? configure = null);

IServiceCollection AddHyperRestFetchApi<TApiImpl>(
	string? baseAddress = null,
	object? transportKey = null,
	Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
	where TApiImpl: class, IRestFetchApi<TApiImpl, HyperResponse>;

IServiceCollection AddHyperRestFetchApi<TApi, TApiImpl>(
	string? baseAddress = null,
	object? transportKey = null,
	Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HyperResponse>;

IServiceCollection AddKeyedHyperRestFetchApi<TApiImpl>(
	object serviceKey,
	string? baseAddress = null,
	object? transportKey = null,
	Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
	where TApiImpl: class, IRestFetchApi<TApiImpl, HyperResponse>;

IServiceCollection AddKeyedHyperRestFetchApi<TApi, TApiImpl>(
	object serviceKey,
	string? baseAddress = null,
	object? transportKey = null,
	Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
	where TApi: class
	where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HyperResponse>;
```

- 省略 `transportKey` 时自动复用默认共享 `HyperProxy`（单 Tokio runtime），并通过轻量级 `ScopedBaseAddressHyperProxy` 视图为每个 API 隔离独立的 `BaseAddress`；所有 `Add*` 方法均为 Last-Write-Wins 覆盖语义。

---

## 11. 浏览器指纹模拟传输层（`RestFetch.Transport.Impersonate`）

基于 Rust `wreq 6` + `wreq-util 3` + **BoringSSL** 的浏览器级 TLS（JA3/JA4、GREASE、Cert Compression、ALPS、Post-Quantum `X25519MLKEM768`、扩展随机排列）与 HTTP/2（Akamai SETTINGS/WINDOW_UPDATE/伪头与 Header 线序）仿真传输包（仅依赖 `RestFetch.Common`，自带 4-RID 原生库 `restfetch_impersonate`，与 `restfetch_hyper` 进程内零符号冲突共存）。

### 11.1 `ImpersonateProxy` 与默认处理器套件

`ImpersonateProxy` 实现 `IHttpClientProxy<ImpersonateProxy, ImpersonateResponse>` 并内置 `[TransportDefaults]`（`ImpersonateExceptionFactory`、`ImpersonateRetryPredicate`、`ImpersonateRequestBodySerializer`、`ImpersonateResponseDeserializer` 完整嵌套套件；表单提交需显式标注 `[Body<ImpersonateRequestBodySerializer.Form>]`）。

构造函数：
- `ImpersonateProxy()` — 默认模拟 `BrowserProfile.Chrome149`
- `ImpersonateProxy(BrowserProfile profile, BrowserPlatform platform = default)` — 便捷快捷构造
- `ImpersonateProxy(ImpersonateClientOptions options)` — 完整选项构造
- `ImpersonateProxy.Create(string? baseAddress)` — `IHttpClientProxy` 静态工厂

### 11.2 `BrowserProfile`、`BrowserPlatform` 与 `ImpersonateClientOptions`

- **`BrowserProfile`**（`readonly record struct BrowserProfile(string Name)`）：
  - 特殊模式：`None`（关闭指纹模拟，使用普通 BoringSSL 默认配置）、`Random`（等概率随机）、`WeightedRandom`（按真实浏览器份额加权随机）
  - 预置静态 Profile：`Chrome120`/`Chrome131`/`Chrome136`/`Chrome142`/`Chrome145`/`Chrome147`/`Chrome148`/`Chrome149`、`Edge131`/`Edge136`/`Edge142`/`Edge147`/`Edge148`、`Firefox128`/`Firefox136`/`Firefox142`/`Firefox148`/`Firefox150`/`Firefox151`/`FirefoxAndroid135`、`Safari17Dot6`/`Safari18`/`Safari18Dot5`/`Safari26`/`Safari26Dot2`/`Safari26Dot4`/`SafariIos18Dot1Dot1`/`SafariIos26Dot2`、`Opera120`/`Opera130`/`Opera131`、`OkHttp4Dot12`/`OkHttp5`
  - 扩展逃生舱：`BrowserProfile.FromName(string name)` 支持直接传入 `wreq-util` 任意 100+ 合法 `emulation-serde` Profile 名称（如 `"chrome_100"`、`"safari_ipad_18"`）
- **`BrowserPlatform`**（`readonly record struct BrowserPlatform(string Name)`）：`Default`、`Windows`、`MacOS`、`Linux`、`Android`、`Ios`（控制模拟头部的 `Sec-Ch-Ua-Platform` 与 `User-Agent` 平台标识）。
- **`ImpersonateClientOptions`**（相比 `HyperClientOptions` 新增/差异项）：
  | 属性 | 类型 | 默认值 | 说明 |
  |---|---|---|---|
  | `Profile` | `BrowserProfile` | `BrowserProfile.Chrome149` | 目标浏览器 TLS/HTTP2/Header 指纹档案 |
  | `Platform` | `BrowserPlatform` | `BrowserPlatform.Default` | 目标操作系统平台 |
  | `EmulateHttp2` | `bool` | `true` | 是否启用浏览器 HTTP/2 帧设置与伪头顺序仿真 |
  | `EmulateHeaders` | `bool` | `true` | 是否自动注入目标浏览器的默认请求头及精确线序 |
  | `HttpVersionMode` | `ImpersonateHttpVersionMode` | `Auto` | `Auto` / `Http1Only` / `Http2PriorKnowledge` |
  | `AutomaticDecompression` | `bool` | `true` | 自动透明解压 `gzip`、`deflate`、`br`、**`zstd`** |
  | `EnableCookieStore` | `bool` | `false` | 启用内置跨重定向/跨请求会话 Cookie 存储（默认关闭以保持无状态安全） |
  | `ProxyAddress` | `string?` | `null` | 支持 `http://`、`https://`、**`socks5://`**、**`socks5h://`**（远端 DNS 解析） |
  | `DefaultUserAgent` | `string?` | `null` | 显式覆写 `User-Agent`；留空则保留模拟浏览器自带 `User-Agent` |
  | 其余连接池与序列化属性 | 同 `HyperClientOptions` | — | `AllowAutoRedirect` (`true`)、`MaxAutomaticRedirections` (`10`)、`DangerAcceptInvalidCertificates` (`false`)、`MaxIdleConnectionsPerHost` (`64`)、`PooledConnectionIdleTimeout` (`90s`)、`ConnectTimeout` (`null`)、`WorkerThreads` (`0`)、`SerializerOptions`、`DeserializerOptions` |

### 11.3 `ImpersonateResponse`、`ImpersonateRequestBody` 与 Keyed DI 扩展

- **`ImpersonateResponse`**、**`ImpersonateRequestBody`** 与 **`ImpersonateTransportException`** 拥有与 `Hyper*` 完全对等的零拷贝 `BodySpan`、拉模式 `AsStream()`、池化字节缓冲与原生 `ErrorCode` 契约。
- **`ImpersonateServiceCollectionExtensions`** 提供完整对等的现代 Keyed DI 注册方法（均支持 `ScopedBaseAddressImpersonateProxy` 隔离 `BaseAddress` 与 Last-Write-Wins 覆盖语义）：
  - `TryAddDefaultImpersonateTransport(Action<ImpersonateClientOptions>? configure = null)`
  - `AddImpersonateTransport(Action<ImpersonateClientOptions>? configure = null)`
  - `AddKeyedImpersonateTransport(object transportKey, Action<ImpersonateClientOptions>? configure = null)`
  - `AddImpersonateRestFetchApi<TApiImpl>(...)` / `AddImpersonateRestFetchApi<TApi, TApiImpl>(...)`
  - `AddKeyedImpersonateRestFetchApi<TApiImpl>(...)` / `AddKeyedImpersonateRestFetchApi<TApi, TApiImpl>(...)`
