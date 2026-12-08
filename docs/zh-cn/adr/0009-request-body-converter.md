# ADR 0009: 请求体转换器与传输请求体

## Context

早期的术语把负责"把用户声明的 body 类型变成可发送内容"的类型叫「请求体序列化器」（`IRequestBodySerializer`），并顺带把 `BeforeSend` 的 `body` 参数理解成"已序列化的结果"。这个理解在两种情况下是错的：

- 许多语言的 HTTP 库只有 Request / Response 两个抽象，而 BCL 多出一个 `HttpContent`。为了让 RestFetch 不绑死 BCL，`BeforeSend` 的 body 参数必须是泛型的，它的类型是**底层传输实现所要求的形态**，而不是用户在方法签名里声明的类型。默认实现下是 `HttpContent`；别的传输实现可能是 `RequestMessage` 或别的什么。
- 流式请求体（`Stream`、`IStreamFactory`）从不"序列化"：转换器只是把它包成 `StreamContent`，字节从未落进可读内存。此时 `body` 非 `null` 但内容未被序列化；而浏览器/网关侧要做签名时需要的恰好是字节。

## Decision

把两个概念分开命名，并以此定义 `BeforeSend` 的契约：

- **请求体转换器 (Request body converter)**：把用户声明的 body 类型转换为传输请求体。它**不一定**做序列化，流式场景只是包装。类型名 `IRequestBodySerializer` 暂不改（避免在无收益的时点做 API 重命名，见「Consequences」）。
- **传输请求体 (Transport request body)**：即 `TRequestBodyContent`。默认实现下是 `HttpContent`。**仅当请求方法没有请求体（`GET`/`HEAD` 等）时为 `null`**；有请求体时它一定非 null。
- `BeforeSend` 位于**尝试作用域（Retry 执行单元内，每次尝试执行）**，与 `AfterResponse` 对称，从而支持重试时重算带时间戳/nonce 的签名、刷新过期鉴权 Token，并在流式请求体下看到每次尝试新产出的实例。
- `BeforeSend` 收到的 body 是否"已序列化"取决于形态：**缓冲**（`JsonBody<T>`、`JsonBuffered`）→ 已序列化、可读字节、可跨尝试重复发送；**流式**（`Stream`、`IStreamFactory`）→ 未序列化、读即消费、每次尝试都是新实例。

因此"对 body 签名并追加到 URL/Headers"的有效前提是：请求体为缓冲形态，且对 `ApiContext.Url` 与 `ApiContext.Headers` 的修改遵守重试幂等约定（不因重复尝试而把签名参数或请求头追加多次）。

## Status

accepted（已修订：`BeforeSend` 从请求维度改为尝试维度，与 Retry 执行单元及 `AfterResponse` 对齐）

## Consequences

- `BeforeSend` 不能假设 body 有字节；对未知形态做签名会静默签错，这一点无法在编译期检测，只能靠文档与形态表约束。
- 术语表新增「传输请求体」「缓冲」「流式」三条，并把「请求体序列化器」改名为「请求体转换器」，`_Avoid_` 里明确列出"序列化器"。
- 公开类型名（`IRequestBodySerializer`、`RequestBodySerializer.Json`、`BodyAttribute.TakeOwnershipOfSerializeResult`）仍然是 `Serializer` 语汇。重命名会波及 Attribute 命名参数（二进制与源码兼容性）与文档全篇；决定留待 1.0 之前统一做，现在只在文档与术语表里纠正理解。
- 序列化器契约（借用/所有权/真值表）不变，见 ADR 0008。
