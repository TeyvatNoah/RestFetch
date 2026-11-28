# RestFetch.OpenApi.Cli (`rfapi`)

**`rfapi`** 是 [RestFetch](https://github.com/TeyvatNoah/RestFetch) 官方 OpenAPI 3.0 / 3.1（兼容 Swagger 2.0）代码生成命令行工具，基于 **.NET 11 RID 专属 Native AOT** 打包分发，启动即用，可将 JSON/YAML OpenAPI 规范转换为 100% 兼容 `RestFetch.SourceGenerator`、`System.Text.Json` 源生成与 Native AOT 的 C# 客户端源码。

## 安装

```bash
# 正式版
dotnet tool install -g RestFetch.OpenApi.Cli

# 预览版
dotnet tool install -g RestFetch.OpenApi.Cli --prerelease
```

内置支持以下原生 AOT 平台包，安装时由 `dotnet` 自动匹配（冷门平台自动回退至便携 `any` 包）：
- `win-x64`（Native AOT）
- `osx-arm64`（Native AOT）
- `linux-x64`（Native AOT）
- `linux-arm64`（Native AOT）
- `any`（跨平台便携兜底）

## 快速开始

```bash
# 从本地 YAML/JSON 生成多文件客户端（默认分 Models/、Apis/ 与 *JsonContext.RestFetch.g.cs）
rfapi generate -i ./petstore.yaml -o ./Generated -n MyApp.Clients.Petstore --clean

# 直接从远程 URL 生成单文件 internal 客户端
rfapi generate -i https://petstore3.swagger.io/api/v3/openapi.json -o ./Generated -n MyApp.Petstore --single-file --accessibility internal
```

生成的 API 组均为 `sealed partial class`，你可以在同目录下编写手写扩展文件（如 `PetsApi.Custom.cs`），搭配 `--clean` 每次重新生成时**仅清理 `*.RestFetch.g.cs`**，不会误删任何手写代码。

生成后配合 `RestFetch.Core` 直接使用：

```csharp
using MyApp.Clients.Petstore;
using RestFetch;

using var client = RestFetchService.For<PetsApi>().Build();
var pets = await client.ListPetsAsync(limit: 20);
```

## `rfapi generate` 参数说明

| 参数 | 说明 | 默认值 |
| --- | --- | --- |
| `-i, --input <path-or-url>` | **必填**，本地 `.json`/`.yaml`/`.yml` 路径或 `http(s)://` URL | — |
| `-o, --output <dir>` | 生成文件输出目录 | `./Generated` |
| `-n, --namespace <ns>` | 生成代码的 C# 命名空间 | `RestFetch.Generated` |
| `--context-name <name>` | 自定义 `JsonSerializerContext` 类名 | 由 `info.title` 派生 |
| `--default-group <name>` | 无 Tag 端点的默认分组名 | `Default` |
| `--accessibility <mod>` | 生成类型可见性：`public` 或 `internal` | `public` |
| `--no-tag-grouping` | 禁用按 Tag 分组，全部端点合并到单一默认 API 类 | 关闭 |
| `--single-file` | 合并输出为单个 `.RestFetch.g.cs` 文件 | 关闭 |
| `--immutable-collections` | 数组类型使用 `IReadOnlyList<T>` 替代 `List<T>` | 关闭 |
| `--return-api-response` | 将 JSON/文本响应包装为 `Task<ApiResponse<T?>>`（暴露状态码与响应头） | 关闭 |
| `--no-base-address` | 不从 `servers[0].url` 生成静态 `[BaseAddress]` | 关闭 |
| `--no-xml-docs` | 不生成 XML 文档注释 | 关闭 |
| `--include-nulls` | 不设置 `DefaultIgnoreCondition = WhenWritingNull` | 关闭 |
| `--no-unused-schemas` | 仅输出被端点引用的 `components.schemas` | 关闭 |
| `--clean` | 写入前清理输出目录下已有的 `*.RestFetch.g.cs`（不触碰手写 `.cs`） | 关闭 |
| `--strict` | 存在任意 `Warning` 诊断时返回退出码 `2` | 关闭 |
| `--no-spinner` | 禁用终端 Spinner（stdout 重定向时自动关闭） | 关闭 |

## 退出码

| 退出码 | 含义 |
| --- | --- |
| `0` | 生成成功（存在 `Info` 或非 `--strict` 模式下的 `Warning` 仍返回 `0`） |
| `1` | 参数错误、文件/网络读取失败或 OpenAPI 解析错误（`RFOPEN001`，此时不清理也不写盘） |
| `2` | 开启 `--strict` 且存在至少一条 `Warning` 诊断 |

## Shell 自动补全

`rfapi` 内置 `completion` 子命令，支持 `bash`、`zsh`、`fish`、`powershell`：

```powershell
# PowerShell（可写入 $PROFILE）
rfapi completion powershell | Out-String | Invoke-Expression
```

```bash
# Bash
source <(rfapi completion bash)

# Zsh
source <(rfapi completion zsh)

# Fish
rfapi completion fish | source
```
