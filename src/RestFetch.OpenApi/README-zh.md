# RestFetch.OpenApi

[English](./README.md) | 简体中文

**RestFetch.OpenApi** 是 [RestFetch](https://github.com/TeyvatNoah/RestFetch) 的 OpenAPI 3.0 / 3.1（兼容 Swagger 2.0）编译前置代码生成引擎。它将 JSON/YAML OpenAPI 契约纯内存转换为 100% 兼容 `RestFetch.SourceGenerator`、`System.Text.Json` 源生成与 **Native AOT 零反射** 的 C# 源码。

> 如果你希望直接在命令行生成代码，请安装配套的 Native AOT 工具包 **[RestFetch.OpenApi.Cli](https://www.nuget.org/packages/RestFetch.OpenApi.Cli)**（命令名 `rfapi`）。

## 特性

- **零外部 SDK 泄漏**：基于 `Microsoft.OpenApi` + `Microsoft.OpenApi.YamlReader` 解析 JSON/YAML，纯内存输出 `ImmutableArray<GeneratedSourceFile>`，无磁盘 I/O 副作用。
- **Native AOT 原生友好**：
  - DTO 生成为属性式 `sealed record`（含 `[JsonPropertyName]`、`required` 与可空注解、`[JsonExtensionData]`），支持 `allOf` 组合展平、OpenAPI 3.1 `const`、`oneOf`/`anyOf`/`allOf` + `discriminator` 的 STJ AOT 多态（`[JsonPolymorphic]` / `[JsonDerivedType]`），以及无 `discriminator` 的 `oneOf`/`anyOf` 与 OpenAPI 3.1 多类型 Schema 自动映射为 **C# 15 `union`**（多对象分支自动附加 `JsonUnionTypeStructuralClassifier`）。
  - 字符串枚举生成泛型 `[JsonConverter(typeof(JsonStringEnumConverter<TEnum>))]` 与 `[JsonStringEnumMemberName]`；整数枚举支持 `x-enumNames` / `x-enum-varnames`。
  - 自动汇总全部模型及顶层集合类型，生成 `sealed partial class <Prefix>JsonContext : JsonSerializerContext`。
  - API 组生成为 `sealed partial class <Tag>Api : IRestFetchApi<TSelf>`，零同名重载、全限定类型名，原生支持 JSON、Form、`multipart/form-data`（`RestFetchFileInfo[]`）、二进制流、`text/event-stream` SSE 流（`IAsyncEnumerable<SseEvent<T?>>`）以及可选 `ApiResponse<T?>` 包装。
- **确定性与可预测降级**：输出按名称与路径稳定排序（Git diff 友好）；遇到暂不支持的复杂特性输出结构化 `OpenApiDiagnostic`（`RFOPEN001`–`RFOPEN007`）并安全降级，保证生成结果始终可编译。

## 快速开始

### 方式一：MSBuild 编译前置增量集成（推荐，无需手跑 CLI）

在项目中安装 `RestFetch.Core` 与 `RestFetch.OpenApi`（`PrivateAssets="all"` 仅作构建期依赖，不污染运行时产物），并通过 `<RestFetchOpenApi>` 声明 OpenAPI 文件即可在 `dotnet build` 时自动增量生成并喂给 `RestFetch.SourceGenerator` 与 `System.Text.Json` 源生成：

```xml
<ItemGroup>
  <PackageReference Include="RestFetch.Core" Version="0.3.0" />
  <PackageReference Include="RestFetch.OpenApi" Version="0.3.0" PrivateAssets="all" />
</ItemGroup>

<ItemGroup>
  <RestFetchOpenApi Include="petstore.yaml"
                    Namespace="MyApp.Clients.Petstore"
                    IncludeTags="Pets;Orders"
                    ExcludePaths="/internal/*"
                    IncludeUnusedSchemas="false"
                    ReturnApiResponse="false"
                    Strict="false" />
</ItemGroup>
```

- 产物自动输出到 `$(IntermediateOutputPath)RestFetch.OpenApi/<OutputSubDir>/`，不污染源码树。
- 严格支持增量构建（规范未改时跳过代码生成与 `CoreCompile`）、内容未变保留时间戳、`dotnet clean` 自动清理（`@FileWrites`）以及 Visual Studio Fast Up-to-Date Check（`UpToDateCheckInput`）。
- 若同项目包含多个同名 OpenAPI 文件（如 `v1/openapi.yaml` 与 `v2/openapi.yaml`），请分别设置不同的 `OutputSubDir` 元数据；可通过 `<EnableRestFetchOpenApiGeneration>false</EnableRestFetchOpenApiGeneration>` 全局关闭。

### 方式二：编程调用

```bash
dotnet add package RestFetch.OpenApi
```

```csharp
using RestFetch.OpenApi;

var spec = await File.ReadAllTextAsync("petstore.yaml");

var result = OpenApiCodeGenerator.Generate(spec, new OpenApiGeneratorOptions {
	Namespace = "MyApp.Clients.Petstore",
	SingleFile = false,
	GroupByTag = true,
	EmitBaseAddress = true,
	EmitXmlDocs = true,
	IgnoreNullValuesWhenWriting = true,
	IncludeUnusedSchemas = true,
	UseImmutableCollections = false,
	ClassAccessibility = "public"
});

if (result.HasErrors) {
	foreach (var d in result.Diagnostics) {
		Console.Error.WriteLine($"[{d.Code}] ({d.Location}): {d.Message}");
	}
	return;
}

foreach (var file in result.Files) {
	Console.WriteLine($"=== {file.RelativePath} ===");
	Console.WriteLine(file.Content);
}
```

## `OpenApiGeneratorOptions` 配置项

| 属性 | 默认值 | 说明 |
| --- | --- | --- |
| `Namespace` | `"RestFetch.Generated"` | 所有生成的 DTO、枚举、`JsonSerializerContext` 与 API 组的统一命名空间 |
| `JsonContextName` | `null` | 自定义 `JsonSerializerContext` 类名；默认由 `info.title` 派生（回退 `OpenApiJsonContext`） |
| `DefaultGroupName` | `"Default"` | 无 Tag 操作或关闭 Tag 分组时的默认 API 组名（生成 `<Name>Api`） |
| `GroupByTag` | `true` | 是否按首个 Tag 拆分 API 组；`false` 时全部合并至单一默认组 |
| `SingleFile` | `false` | `false` 按目录拆分 `Models/`、`Apis/` 与 `JsonContext`；`true` 合并输出为单个 `.RestFetch.g.cs` |
| `EmitBaseAddress` | `true` | 从 `servers[0].url` 展开并生成静态 `[BaseAddress]`（相对路径自动拼入各方法路由） |
| `EmitXmlDocs` | `true` | 从 `summary` / `description` / `default` / `readOnly` / `writeOnly` 生成 XML 文档注释 |
| `IgnoreNullValuesWhenWriting` | `true` | 在 `JsonSerializerContext` 上标注 `DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull` |
| `IncludeUnusedSchemas` | `true` | 是否输出未直接被端点引用的 `components.schemas`；设为 `false` 并配合 Tag/Path 过滤可对大型规范做 DTO Tree-shaking |
| `IncludeTags` | `[]` | 仅保留命中指定 OpenAPI Tag（大小写不敏感，无 Tag 端点匹配 `DefaultGroupName`）的端点；MSBuild 元数据支持 `;`/`,` 分隔 |
| `ExcludeTags` | `[]` | 排除命中指定 Tag 的端点（优先级高于 `IncludeTags`）；MSBuild 元数据支持 `;`/`,` 分隔 |
| `IncludePaths` | `[]` | 仅保留命中 Glob 模式（支持 `*` 与 `?`，如 `/v1/pets*`）的路径；MSBuild 元数据支持 `;`/`,` 分隔 |
| `ExcludePaths` | `[]` | 排除命中 Glob 模式的路径（优先级高于 `IncludePaths`）；MSBuild 元数据支持 `;`/`,` 分隔 |
| `UseImmutableCollections` | `false` | 数组 Schema 映射为 `IReadOnlyList<T>`（默认 `List<T>`） |
| `UseCSharp15Unions` | `true` | 将无 `discriminator` 的 `oneOf`/`anyOf` 与 OpenAPI 3.1 多类型联合映射为 C# 15 `union`（不可区分的分支自动回退 `JsonNode` + `RFOPEN002`） |
| `ReturnApiResponse` | `false` | 将 JSON/文本响应包装为 `Task<ApiResponse<T?>>`（保留状态码与响应头；SSE 与 `Stream` 保持不变） |
| `ClassAccessibility` | `"public"` | 生成类型可见性：`"public"` 或 `"internal"` |

## 诊断码

| 诊断码 | 默认级别 | 说明 |
| --- | --- | --- |
| `RFOPEN001` | `Error` | OpenAPI 文档语法/格式解析错误（中止输出，不返回任何文件） |
| `RFOPEN002` | `Warning` | 复杂组合 Schema、多类型联合或未解析 `$ref` 降级为 `JsonNode` |
| `RFOPEN003` | `Warning` | 暂不支持的请求/响应媒体类型（跳过请求体或响应回退为 `Task<string>`） |
| `RFOPEN004` | `Warning` | 深层嵌套或无结构对象型 Query 参数跳过（单层对象 Query 会自动展平） |
| `RFOPEN005` | `Warning` | `in: cookie` 参数跳过（RestFetch 默认禁用隐式 Cookie 容器） |
| `RFOPEN006` | `Info` | 缺失 `servers` 或模板变量无默认值，省略静态 `[BaseAddress]` |
| `RFOPEN007` | `Warning` | 不支持的非标准 HTTP 动词已跳过 |

---

## 高级能力使用说明（Phase 2 / Phase 3 / C# 15）

### 1. 组合 Schema、多态（`discriminator`）与 C# 15 `union`

- **`allOf` 组合展平**：自动递归合并对象属性、`required` 与 `additionalProperties`，生成单一 `sealed record`。
- **带 `discriminator` 的多态（`oneOf` / `anyOf` / `allOf`）**：自动识别显式 `discriminator.mapping` 或 OpenAPI 3.1 `const`/单值 `enum` 判别值，生成 `[JsonPolymorphic]` / `[JsonDerivedType]` 抽象基 `record` 与派生 `sealed record`（自动剔除基类重复属性与判别属性，零 `CS0108`；若多个子类共享同一判别值触发 `SYSLIB1242` 风险则自动放弃 `[JsonPolymorphic]` 并转交联合或降级）：
  ```csharp
  Animal animal = await petsApi.GetAnimalAsync("cat-1");
  var sound = animal switch {
  	Cat c => $"Meow ({c.Lives})",
  	Dog d => $"Woof ({d.Breed})",
  	_ => "Unknown"
  };
  ```
- **无 `discriminator` 的 `oneOf` / `anyOf` 与 OpenAPI 3.1 多类型联合（C# 15 `union`）**：
  - 默认 `UseCSharp15Unions = true`：
    - 异构 JSON Token（如 `oneOf: [string, integer, boolean, Pet]` 或 `type: ["string", "array", "null"]`）直接生成 `public union Foo(...);`，STJ 源生成器零反射按 JSON Token 路由；
    - 多对象无 `discriminator`（如 `oneOf: [Pet, ApiError]`）在结构无遮蔽时自动附加 `[JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]`；
    - 同 Token 冲突（如 `integer | number`、`string | uuid`）、对象结构遮蔽或含 `[JsonConverter]` 字符串枚举分支时，自动回退为 `JsonNode` 并输出带原因的 `RFOPEN002`；
    - 如需兼容非 C# 15 消费端，可设 `UseCSharp15Unions = false`（MSBuild `<UseCSharp15Unions>false</UseCSharp15Unions>`）全部回退 `JsonNode`。
  ```csharp
  PetOrError result = await api.SubmitUnionAsync("hello");
  switch (result.Value) {
  	case Pet pet:
  		Console.WriteLine(pet.Name);
  		break;
  	case ApiError err:
  		Console.WriteLine($"{err.Code}: {err.Message}");
  		break;
  }
  ```

### 2. 流式 SSE、Multipart 文件上传与 `ApiResponse<T>`

- **`text/event-stream`（SSE）**：当端点 `200` 响应声明 `text/event-stream` 时，自动生成 `IAsyncEnumerable<SseEvent<T?>>`（OpenAPI 3.2 `itemSchema` 或常规 `schema` 均可识别，自动挂载 `JsonContext`）：
  ```csharp
  await foreach (var evt in chatApi.StreamCompletionsAsync(req, ct)) {
  	Console.Write(evt.Data?.Delta);
  }
  ```
- **`multipart/form-data`**：自动生成 `[Body<RequestBodySerializer.MultipartFormData>] RestFetchFileInfo[]`，直接传入一个或多个 `new RestFetchFileInfo("file", fileInfo.Name, fileInfo)`（或 `new RestFetchFileInfo(fileInfo)`）即可上传。
- **`ApiResponse<T?>` 包装**：设置 `ReturnApiResponse = true`（MSBuild `<ReturnApiResponse>true</ReturnApiResponse>`）后，JSON/文本端点返回 `Task<ApiResponse<T?>>`，可读取 `StatusCode`、`Headers` 与 `Content`（`Stream` 与 SSE 方法保持原样）。

### 3. Tag / Path 过滤与大型规范 DTO Tree-shaking

面对 GitHub（13+ MB / 1,200+ 端点）或 OpenAI 这类超大型规范，建议结合 `IncludeTags` / `ExcludeTags` / `IncludePaths` / `ExcludePaths`（支持 `*`、`?` Glob，`Exclude` 优先级高于 `Include`）与 `IncludeUnusedSchemas = false` 仅生成业务需要的最小切片：

```xml
<ItemGroup>
  <RestFetchOpenApi Include="api.github.com.json"
                    Namespace="MyApp.GitHub"
                    IncludePaths="/repos/{owner}/{repo};/repos/{owner}/{repo}/branches"
                    IncludeUnusedSchemas="false" />
</ItemGroup>
```

### 4. 手写 `partial` 扩展与踩坑参考

生成的每个 API 组均为 `sealed partial class`，可在同命名空间下新增手写伴随文件（无需重复声明 `: IRestFetchApi<...>`）补充鉴权头、重试或生命周期 Hook：

```csharp
namespace MyApp.GitHub;

[RestFetch.Header("User-Agent", "MyApp/1.0")]
[RestFetch.Retry(MaxRetryAttempts = 3)]
public sealed partial class ReposApi;
```

> 更多真实规范（GitHub / OpenAI）边界处理、STJ `SYSLIB1031`/`SYSLIB1227`/`SYSLIB1242` 与 Native AOT 踩坑细节，见 [OpenAPI 边缘情况与实战踩坑手册](../../docs/zh-cn/OpenApi-Edge-Cases-and-Pitfalls.md)。
