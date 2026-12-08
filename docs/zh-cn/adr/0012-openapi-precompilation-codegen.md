---
status: accepted
---

# OpenAPI 代码生成采用编译前置形态而非并行 Roslyn Source Generator

RestFetch 的 OpenAPI 模块采用独立纯内存代码生成引擎（`RestFetch.OpenApi`）与前置 CLI 工具（`RestFetch.OpenApi.Cli` / `rfapi`，后续扩展 MSBuild `BeforeTargets="CoreCompile"` 集成），在 `CoreCompile` 之前将生成的 DTO、`JsonSerializerContext` 与 RestFetch 接口组落盘为 `.RestFetch.g.cs` 源码，而不实现为与 `RestFetch.SourceGenerator` 并行的 Roslyn Source Generator。

## Considered Options

- **编译前置代码生成（选定）**：生成物在 `CoreCompile` 之前即成为常规 C# 编译单元，可同时被 `RestFetch.SourceGenerator` 与 `System.Text.Json.SourceGeneration` 完整分析。
- **独立并行 Roslyn Source Generator（拒绝）**：Roslyn 规定同一编译阶段内的所有 Source Generator 彼此隔离，均只能读取初始 Compilation。并行 OpenAPI 源生成器输出的接口组与 DTO 对 `RestFetch.SourceGenerator` 与 `System.Text.Json.SourceGeneration` 均不可见，会直接破坏生成链与 Native AOT 零反射目标。
- **内联进 `RestFetch.SourceGenerator` 单阶段直出（拒绝）**：即便绕过 `RestFetch.SourceGenerator` 自身，仍无法让 `System.Text.Json.SourceGeneration` 看到其生成的 DTO 与 `JsonSerializerContext`；且 `netstandard2.0` 分析器引入 OpenAPI/YAML 解析器会带来严重的依赖打包与增量缓存劣化。

## Consequences

- `RestFetch.OpenApi` 可直接面向现代 `.NET` 并复用微软官方 `Microsoft.OpenApi` v3 生态，零 `netstandard2.0` 分析器约束，且天然兼容 Native AOT。
- 用户可通过同名 `partial class` 文件自由为生成的接口组附加 `[BeforeSend]`、`[Retry]`、`[OnError]` 等自定义策略，且生成的源码可被 IDE 跳转与版本控制直接审阅。
- 需要通过 `--clean`（仅清理 `*.RestFetch.g.cs`）与后续 MSBuild Target 解决生成文件的同步与孤儿文件清理问题。
