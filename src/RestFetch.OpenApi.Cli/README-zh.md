# RestFetch.OpenApi.Cli (`rfapi`)

[English](./README.md) | 简体中文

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

### 独立原生二进制分发（GitHub Releases）

也可直接从 [GitHub Releases](https://github.com/TeyvatNoah/RestFetch/releases) 下载无需 .NET 运行时的独立 Native AOT 压缩包：
- `rfapi-<version>-win-x64.zip`
- `rfapi-<version>-osx-arm64.tar.gz`
- `rfapi-<version>-linux-x64.tar.gz`
- `rfapi-<version>-linux-arm64.tar.gz`
- `rfapi-SHA256SUMS.txt`（SHA-256 校验文件）

## 快速开始

```bash
# 从本地 YAML/JSON 生成多文件客户端（默认分 Models/、Apis/ 与 *JsonContext.RestFetch.g.cs）
rfapi generate -i ./petstore.yaml -o ./Generated -n MyApp.Clients.Petstore --clean

# 直接从远程 URL 生成单文件 internal 客户端（支持自定义鉴权头与 ${ENV_VAR} 展开）
rfapi generate -i https://api.example.com/openapi.json -H "Authorization: Bearer ${API_TOKEN}" -o ./Generated -n MyApp.Petstore --include-tag Pets --no-unused-schemas --single-file --accessibility internal

# 初始化多客户端项目配置文件 rfapi.json，并一键按配置批量生成
rfapi init
rfapi generate
# 或仅生成指定客户端
rfapi generate --client petstore
```

### `rfapi.json` 项目配置文件

`rfapi init` 会在当前目录创建一份示例 `rfapi.json`（支持 JSONC 注释与尾逗号，相对 `input`/`output` 路径按配置文件所在目录解析，`headers` 支持 `${ENV_VAR}` 环境变量展开）：

```jsonc
{
  "clients": [
    {
      "name": "petstore",
      "input": "./openapi.yaml",
      "output": "./Generated/Petstore",
      "namespace": "MyApp.Clients.Petstore",
      "includeTags": ["Pets"],
      "excludePaths": ["/internal/*"],
      "includeUnusedSchemas": false,
      "useCSharp15Unions": true,
      "returnApiResponse": false,
      "clean": true,
      "strict": false,
      "headers": {
        "Authorization": "Bearer ${API_TOKEN}"
      }
    }
  ]
}
```

#### `rfapi.json` `clients[]` 完整字段说明

| 字段 | 类型 | 说明 | 默认值 |
| --- | --- | --- | --- |
| `name` | `string` | 客户端标识（供 `--client <name>` 过滤） | — |
| `input` | `string` | **必填**，本地路径（相对配置文件目录解析）或 `http(s)://` URL | — |
| `output` | `string` | 输出目录（相对配置文件目录解析） | `./Generated` |
| `namespace` | `string` | C# 命名空间 | `RestFetch.Generated` |
| `contextName` | `string` | 自定义 `JsonSerializerContext` 类名 | 由 `info.title` 派生 |
| `defaultGroup` | `string` | 无 Tag 端点默认分组名 | `Default` |
| `accessibility` | `string` | `"public"` 或 `"internal"` | `"public"` |
| `groupByTag` | `bool` | 按首个 Tag 拆分 API 组 | `true` |
| `singleFile` | `bool` | 合并输出为单个 `.RestFetch.g.cs` | `false` |
| `immutableCollections` | `bool` | 数组使用 `IReadOnlyList<T>` | `false` |
| `useCSharp15Unions` | `bool` | 无 `discriminator` 联合与多类型 Schema 生成 C# 15 `union` | `true` |
| `returnApiResponse` | `bool` | 包装为 `Task<ApiResponse<T?>>` | `false` |
| `emitBaseAddress` | `bool` | 生成静态 `[BaseAddress]` | `true` |
| `emitXmlDocs` | `bool` | 生成 XML 注释 | `true` |
| `ignoreNullValuesWhenWriting` | `bool` | 忽略 `null` 属性写入 | `true` |
| `includeUnusedSchemas` | `bool` | 设为 `false` 配合过滤启用 DTO Tree-shaking | `true` |
| `includeTags` / `excludeTags` | `string[]` | Tag 白名单/黑名单（大小写不敏感，`exclude` 优先） | `[]` |
| `includePaths` / `excludePaths` | `string[]` | 路径 Glob 白名单/黑名单（支持 `*` 与 `?`，`exclude` 优先） | `[]` |
| `headers` | `object` | 拉取远程 URL 时的 HTTP 请求头（支持 `${ENV_VAR}` 展开） | `{}` |
| `clean` / `strict` | `bool` | 写入前清理旧 `*.RestFetch.g.cs` / 将 Warning 视为退出码 `2` | `false` |

### 实战示例：从超大型规范（如 GitHub REST API）按需裁剪生成

```bash
# 仅提取仓库与分支接口，自动对 4,000+ Schema 做 Tree-shaking
rfapi generate \
  -i https://raw.githubusercontent.com/github/rest-api-description/main/descriptions/api.github.com/api.github.com.json \
  -o ./Generated/GitHub \
  -n MyApp.GitHub \
  --include-path "/repos/{owner}/{repo}" \
  --include-path "/repos/{owner}/{repo}/branches" \
  --no-unused-schemas \
  --clean
```

当未传入 `-i|--input` 时，`rfapi generate` 会自动查找当前目录下的 `./rfapi.json`（也可通过 `-c|--config <path>` 指定路径），并支持通过 `--client <name>` 仅生成指定条目，以及用命令行 `-H|--header`、`--clean`、`--strict` 覆盖或追加。

生成的 API 组均为 `sealed partial class`，你可以在同目录下编写手写扩展文件（如 `PetsApi.Custom.cs`），搭配 `--clean` 每次重新生成时**仅清理 `*.RestFetch.g.cs`**，不会误删任何手写代码。

生成后配合 `RestFetch.Core` 直接使用：

```csharp
using MyApp.Clients.Petstore;
using RestFetch;

using var client = RestFetchService.For<PetsApi>().Build();
var pets = await client.ListPetsAsync(limit: 20);
```

## `rfapi init` 参数说明

| 参数 | 说明 | 默认值 |
| --- | --- | --- |
| `-o, --output <path>` | 生成配置文件的目标路径 | `./rfapi.json` |
| `-f, --force` | 若目标文件已存在，强制覆盖 | 关闭 |

## `rfapi generate` 参数说明

| 参数 | 说明 | 默认值 |
| --- | --- | --- |
| `-i, --input <path-or-url>` | 本地 `.json`/`.yaml`/`.yml` 路径或 `http(s)://` URL（省略时回退至 `-c` 或 `./rfapi.json`） | — |
| `-c, --config <path>` | 指定 `rfapi.json` 配置文件路径 | `./rfapi.json`（自动探测） |
| `--client <name>` | 使用配置文件时仅生成指定名称的客户端（可重复或逗号分隔） | 全部客户端 |
| `-o, --output <dir>` | 生成文件输出目录 | `./Generated` |
| `-n, --namespace <ns>` | 生成代码的 C# 命名空间 | `RestFetch.Generated` |
| `--context-name <name>` | 自定义 `JsonSerializerContext` 类名 | 由 `info.title` 派生 |
| `--default-group <name>` | 无 Tag 端点的默认分组名 | `Default` |
| `--accessibility <mod>` | 生成类型可见性：`public` 或 `internal` | `public` |
| `-H, --header <k:v>` | 拉取远程 URL 规范时附加的 HTTP 请求头（`Key: Value` 或 `Key=Value`，支持 `${ENV_VAR}`，可重复） | — |
| `--include-tag <tag>` | 仅生成命中指定 Tag 的端点（可重复或逗号分隔，大小写不敏感） | 全部 |
| `--exclude-tag <tag>` | 排除命中指定 Tag 的端点（优先级高于 `--include-tag`，可重复或逗号分隔） | 无 |
| `--include-path <glob>` | 仅生成命中路径 Glob（支持 `*` 与 `?`）的端点（可重复或逗号分隔） | 全部 |
| `--exclude-path <glob>` | 排除命中路径 Glob 的端点（优先级高于 `--include-path`，可重复或逗号分隔） | 无 |
| `--no-tag-grouping` | 禁用按 Tag 分组，全部端点合并到单一默认 API 类 | 关闭 |
| `--single-file` | 合并输出为单个 `.RestFetch.g.cs` 文件 | 关闭 |
| `--immutable-collections` | 数组类型使用 `IReadOnlyList<T>` 替代 `List<T>` | 关闭 |
| `--no-csharp15-unions` | 禁用无 `discriminator` 联合与多类型 Schema 的 C# 15 `union` 生成，统一回退 `JsonNode` | 关闭 |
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

## 更多参考

- [RestFetch.OpenApi 引擎与 MSBuild 集成说明](../RestFetch.OpenApi/README-zh.md)
- [OpenAPI 边缘情况与实战踩坑手册](../../docs/zh-cn/OpenApi-Edge-Cases-and-Pitfalls.md)
