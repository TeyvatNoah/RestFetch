# RestFetch.WebUtilities

[English](./README.md) | 简体中文

源自 [RestFetch](https://github.com/TeyvatNoah/RestFetch) 的独立、AOT 友好、零/低分配 HTTP 工具库，可脱离 `RestFetch.Core` 单独安装使用。

## 安装

```shell
dotnet add package RestFetch.WebUtilities
```

## 核心组件

- **高吞吐 URL 编解码（`UrlHelper` 与 `FormEncoder`）**：
  - 面向热路径优化的 UTF-8 / UTF-16 百分号编解码（`UrlHelper.EncodeURIComponent` / `UrlHelper.DecodeURIComponent`）与 `application/x-www-form-urlencoded` 编码（`FormEncoder`）。
  - 提供基于 `Span` 与 `ZString` 的快速路径，完整覆盖多字节 CJK 与代理对（Emoji）边界。
- **零分配查询串序列化（`QueryString`、`FastQueryString`、`IQueryStringAppender<T>`）**：
  - 提供 `QueryString`、`QueryString.Parse` / `QueryString.TryParse` 强类型查询串操作与序列化。
  - 通过 `IQueryStringAppender<T>` + `IQueryStringWriter` 实现静态分发、参数级零堆分配的查询串拼接。
- **SIMD 硬件加速 SSE 流式解析器（`SseEventParser`、`SseEvent<T>`、`ISseDataMapper<T>`）**：
  - 完整遵循 WHATWG Server-Sent Events 规范，结合 `SearchValues<byte>` / SIMD 扫描换行符进行流式增量解析。
  - 支持 `event`、`id`、`retry`、多行 `data` 拼接、UTF-8 BOM 剥离，以及基于 `SseEventResult<T>` 的逐事件错误隔离。

## 快速开始

```csharp
using RestFetch.WebUtilities;

// URL 编码与查询串序列化
var encoded = UrlHelper.EncodeURIComponent("hello world & 中文");
var query = new QueryString()
	.Set("page", "1")
	.Set("q", "restfetch")
	.Set("tag", "aot")
	.ToString();

// 流式解析 Server-Sent Events (SSE)
await foreach (var result in SseEventParser.ParseEventsAsync(responseStream, ct)) {
	if (result.IsSuccess) {
		var evt = result.Value;
		Console.WriteLine($"[{evt.Event}] id={evt.Id}: {evt.Data}");
	}
}
```

## 相关文档

- [API 参考手册（WebUtilities 章节）](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/zh-cn/API.md)
- [URL 编解码基准测试报告](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/zh-cn/UrlCodec-Benchmark-Report.md)
