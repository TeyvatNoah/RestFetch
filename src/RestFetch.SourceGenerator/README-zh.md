# RestFetch.SourceGenerator

[English](./README.md) | 简体中文

[RestFetch](https://github.com/TeyvatNoah/RestFetch) 的 Roslyn 增量源生成器（`netstandard2.0`）。

> 通常无需单独安装本包——安装 **[RestFetch.Core](https://www.nuget.org/packages/RestFetch.Core)** 会自动以 Roslyn 分析器方式引入 `RestFetch.SourceGenerator`。

## 编译期生成能力

- **内置声明式特性注入**：通过 `RegisterPostInitializationOutput` 自动注入全部 RestFetch 特性（`[Get]`、`[Post]`、`[Put]`、`[Delete]`、`[Patch]`、`[Head]`、`[Options]`、`[BaseAddress]`、`[Header]`、`[Param]`、`[Query]`、`[Body]`、`[Response]`、`[Retry]`、`[Timeout]`、`[BeforeSend]`、`[AfterResponse]`、`[OnSuccess]`、`[OnError]`、`[ExceptionFactory]`、`[OnSseEventError]`、`[HttpClientProxy]`、`[Metadata]` 等）。
- **零反射客户端代码生成**：为标注特性的 `partial class` 与 `partial interface` 在编译期生成静态分发请求构造、路径/查询参数编码、序列化/反序列化调度、Polly v8 弹性管道、分作用域 `ResourceManager` 资源释放以及流式 / SSE 状态机代码。
- **完备编译期诊断**：在编译期即时报告 `RF0001`–`RF0031` 与 `RestFetch0100`（Native AOT `JsonContext` 提示），避免把契约错误拖到运行时。

## 查看生成的源码

在构建时传入以下参数即可将生成的 C# 文件输出到 `GeneratedFiles/` 目录：

```shell
dotnet build -p:EmitCompilerGeneratedFiles=true
```

## 相关文档

- [项目主页](https://github.com/TeyvatNoah/RestFetch/blob/main/README-zh.md)
- [API 参考手册与编译期诊断码（`RF0001`–`RF0031`）](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/zh-cn/API.md)
