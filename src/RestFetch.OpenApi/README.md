# RestFetch.OpenApi

English | [简体中文](./README-zh.md)

**RestFetch.OpenApi** is the pre-compile OpenAPI 3.0 / 3.1 (Swagger 2.0 compatible) code generation engine for [RestFetch](https://github.com/TeyvatNoah/RestFetch). It transforms JSON/YAML OpenAPI contracts entirely in memory into C# source code that is 100% compatible with `RestFetch.SourceGenerator`, `System.Text.Json` source generation, and **zero-reflection Native AOT**.

> If you prefer generating code directly from the command line, install the companion Native AOT tool **[RestFetch.OpenApi.Cli](https://www.nuget.org/packages/RestFetch.OpenApi.Cli)** (command name `rfapi`).

## Features

- **Zero External SDK Leakage**: Parses JSON/YAML via `Microsoft.OpenApi` + `Microsoft.OpenApi.YamlReader` and emits `ImmutableArray<GeneratedSourceFile>` purely in memory with no disk I/O side effects.
- **Native AOT Ready by Design**:
  - DTOs are generated as property-based `sealed record` types (with `[JsonPropertyName]`, `required` and nullable annotations, and `[JsonExtensionData]`), supporting `allOf` composition flattening, OpenAPI 3.1 `const`, `oneOf`/`anyOf`/`allOf` + `discriminator` STJ AOT polymorphism (`[JsonPolymorphic]` / `[JsonDerivedType]`), and automatic mapping of discriminator-less `oneOf`/`anyOf` and OpenAPI 3.1 multi-type schemas to **C# 15 `union`** (auto-attaching `JsonUnionTypeStructuralClassifier` for multi-object variants).
  - String enums generate generic `[JsonConverter(typeof(JsonStringEnumConverter<TEnum>))]` and `[JsonStringEnumMemberName]`; integer enums support `x-enumNames` / `x-enum-varnames`.
  - Automatically aggregates all models and top-level collection types into a `sealed partial class <Prefix>JsonContext : JsonSerializerContext`.
  - API groups are emitted as `sealed partial class <Tag>Api : IRestFetchApi<TSelf>` with zero same-name overloads and fully qualified type names, natively supporting JSON, Form, `multipart/form-data` (`RestFetchFileInfo[]`), binary streams, `text/event-stream` SSE streams (`IAsyncEnumerable<SseEvent<T?>>`), and optional `ApiResponse<T?>` wrapping.
- **Deterministic & Predictable Degradation**: Output is stably sorted by name and path (Git diff friendly); unsupported complex constructs emit structured `OpenApiDiagnostic` entries (`RFOPEN001`–`RFOPEN007`) and degrade safely so generated code always compiles.

## Quick Start

### Option 1: Pre-Compile Incremental MSBuild Integration (Recommended, No Manual CLI Runs)

Install `RestFetch.Core` and `RestFetch.OpenApi` (`PrivateAssets="all"` keeps it strictly a build-time dependency without polluting runtime outputs), then declare OpenAPI files via `<RestFetchOpenApi>` to trigger incremental generation during `dotnet build` and feed directly into `RestFetch.SourceGenerator` and `System.Text.Json` source generation:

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

- Outputs are written to `$(IntermediateOutputPath)RestFetch.OpenApi/<OutputSubDir>/`, keeping the source tree clean.
- Strictly supports incremental builds (skips generation and `CoreCompile` when the spec is unchanged), preserves timestamps when content is unchanged, cleans automatically on `dotnet clean` (`@FileWrites`), and integrates with Visual Studio Fast Up-to-Date Check (`UpToDateCheckInput`).
- If the same project contains multiple OpenAPI files with identical filenames (e.g., `v1/openapi.yaml` and `v2/openapi.yaml`), assign distinct `OutputSubDir` metadata to each; set `<EnableRestFetchOpenApiGeneration>false</EnableRestFetchOpenApiGeneration>` to disable generation globally.

### Option 2: Programmatic Invocation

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

## `OpenApiGeneratorOptions` Configuration

| Property | Default | Description |
| --- | --- | --- |
| `Namespace` | `"RestFetch.Generated"` | Unified namespace for all generated DTOs, enums, `JsonSerializerContext`, and API groups |
| `JsonContextName` | `null` | Custom `JsonSerializerContext` class name; derived from `info.title` by default (falls back to `OpenApiJsonContext`) |
| `DefaultGroupName` | `"Default"` | Default API group name for untagged operations or when tag grouping is disabled (generates `<Name>Api`) |
| `GroupByTag` | `true` | Whether to split API groups by the first tag; when `false`, merges all endpoints into a single default group |
| `SingleFile` | `false` | `false` splits output into `Models/`, `Apis/`, and `JsonContext`; `true` merges everything into a single `.RestFetch.g.cs` |
| `EmitBaseAddress` | `true` | Expands `servers[0].url` into a static `[BaseAddress]` (relative paths are automatically prepended to method routes) |
| `EmitXmlDocs` | `true` | Generates XML doc comments from `summary` / `description` / `default` / `readOnly` / `writeOnly` |
| `IgnoreNullValuesWhenWriting` | `true` | Annotates `JsonSerializerContext` with `DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull` |
| `IncludeUnusedSchemas` | `true` | Whether to emit `components.schemas` not referenced by any endpoint; set `false` with Tag/Path filters for DTO tree-shaking on large specs |
| `IncludeTags` | `[]` | Keep only endpoints matching the specified OpenAPI tags (case-insensitive; untagged endpoints match `DefaultGroupName`); MSBuild metadata supports `;`/`,` delimiters |
| `ExcludeTags` | `[]` | Exclude endpoints matching the specified tags (takes precedence over `IncludeTags`); MSBuild metadata supports `;`/`,` delimiters |
| `IncludePaths` | `[]` | Keep only paths matching glob patterns (`*` and `?`, e.g., `/v1/pets*`); MSBuild metadata supports `;`/`,` delimiters |
| `ExcludePaths` | `[]` | Exclude paths matching glob patterns (takes precedence over `IncludePaths`); MSBuild metadata supports `;`/`,` delimiters |
| `UseImmutableCollections` | `false` | Maps array schemas to `IReadOnlyList<T>` (default `List<T>`) |
| `UseCSharp15Unions` | `true` | Maps discriminator-less `oneOf`/`anyOf` and OpenAPI 3.1 multi-type unions to C# 15 `union` (ambiguous variants automatically fall back to `JsonNode` + `RFOPEN002`) |
| `ReturnApiResponse` | `false` | Wraps JSON/text responses in `Task<ApiResponse<T?>>` (preserves status code and response headers; SSE and `Stream` remain unchanged) |
| `ClassAccessibility` | `"public"` | Visibility of generated types: `"public"` or `"internal"` |

## Diagnostics

| Diagnostic Code | Default Severity | Description |
| --- | --- | --- |
| `RFOPEN001` | `Error` | OpenAPI document syntax/format parse error (aborts generation and returns no files) |
| `RFOPEN002` | `Warning` | Complex composite schema, multi-type union, or unresolved `$ref` degraded to `JsonNode` |
| `RFOPEN003` | `Warning` | Unsupported request/response media type (skips request body or falls back to `Task<string>` response) |
| `RFOPEN004` | `Warning` | Deeply nested or unstructured object query parameter skipped (single-level object queries are flattened automatically) |
| `RFOPEN005` | `Warning` | `in: cookie` parameter skipped (RestFetch disables implicit cookie containers by default) |
| `RFOPEN006` | `Info` | Missing `servers` or template variable without a default value; static `[BaseAddress]` omitted |
| `RFOPEN007` | `Warning` | Unsupported non-standard HTTP verb skipped |

---

## Advanced Usage (Phase 2 / Phase 3 / C# 15)

### 1. Composite Schemas, Polymorphism (`discriminator`), and C# 15 `union`

- **`allOf` Composition Flattening**: Recursively merges object properties, `required` sets, and `additionalProperties` into a single `sealed record`.
- **Polymorphism with `discriminator` (`oneOf` / `anyOf` / `allOf`)**: Automatically recognizes explicit `discriminator.mapping` or OpenAPI 3.1 `const`/single-value `enum` discriminators, emitting `[JsonPolymorphic]` / `[JsonDerivedType]` abstract base `record` and derived `sealed record` types (automatically stripping duplicate base and discriminator properties for zero `CS0108`; if multiple derived types share the same discriminator value and risk `SYSLIB1242`, `[JsonPolymorphic]` is automatically dropped in favor of union or fallback):
  ```csharp
  Animal animal = await petsApi.GetAnimalAsync("cat-1");
  var sound = animal switch {
  	Cat c => $"Meow ({c.Lives})",
  	Dog d => $"Woof ({d.Breed})",
  	_ => "Unknown"
  };
  ```
- **Discriminator-less `oneOf` / `anyOf` & OpenAPI 3.1 Multi-Type Unions (C# 15 `union`)**:
  - Default `UseCSharp15Unions = true`:
    - Heterogeneous JSON tokens (e.g., `oneOf: [string, integer, boolean, Pet]` or `type: ["string", "array", "null"]`) directly emit `public union Foo(...);`, allowing the STJ source generator to dispatch by JSON token with zero reflection;
    - Multi-object unions without `discriminator` (e.g., `oneOf: [Pet, ApiError]`) automatically attach `[JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]` when structures do not shadow each other;
    - Same-token conflicts (e.g., `integer | number`, `string | uuid`), shadowed object structures, or string-enum variants with `[JsonConverter]` automatically fall back to `JsonNode` with an explanatory `RFOPEN002`;
    - For compatibility with non-C# 15 consumers, set `UseCSharp15Unions = false` (MSBuild `<UseCSharp15Unions>false</UseCSharp15Unions>`) to fall back all unions to `JsonNode`.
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

### 2. Streaming SSE, Multipart File Uploads, and `ApiResponse<T>`

- **`text/event-stream` (SSE)**: When an endpoint's `200` response declares `text/event-stream`, automatically generates `IAsyncEnumerable<SseEvent<T?>>` (supports both OpenAPI 3.2 `itemSchema` and standard `schema`, with `JsonContext` wired automatically):
  ```csharp
  await foreach (var evt in chatApi.StreamCompletionsAsync(req, ct)) {
  	Console.Write(evt.Data?.Delta);
  }
  ```
- **`multipart/form-data`**: Automatically generates `[Body<RequestBodySerializer.MultipartFormData>] RestFetchFileInfo[]`; pass one or more `new RestFetchFileInfo("file", fileInfo.Name, fileInfo)` (or `new RestFetchFileInfo(fileInfo)`) instances to upload.
- **`ApiResponse<T?>` Wrapping**: Setting `ReturnApiResponse = true` (MSBuild `<ReturnApiResponse>true</ReturnApiResponse>`) wraps JSON/text endpoints in `Task<ApiResponse<T?>>` so callers can inspect `StatusCode`, `Headers`, and `Content` (`Stream` and SSE methods stay unchanged).

### 3. Tag / Path Filtering & Large-Spec DTO Tree-Shaking

For massive specs like GitHub (13+ MB / 1,200+ endpoints) or OpenAI, combine `IncludeTags` / `ExcludeTags` / `IncludePaths` / `ExcludePaths` (supports `*` and `?` globs; `Exclude` takes precedence over `Include`) with `IncludeUnusedSchemas = false` to generate only the minimal slice your application needs:

```xml
<ItemGroup>
  <RestFetchOpenApi Include="api.github.com.json"
                    Namespace="MyApp.GitHub"
                    IncludePaths="/repos/{owner}/{repo};/repos/{owner}/{repo}/branches"
                    IncludeUnusedSchemas="false" />
</ItemGroup>
```

### 4. Hand-Written `partial` Extensions & Pitfalls Reference

Every generated API group is a `sealed partial class`. Add a companion hand-written file in the same namespace (no need to repeat `: IRestFetchApi<...>`) to attach authentication headers, retries, or lifecycle hooks:

```csharp
namespace MyApp.GitHub;

[RestFetch.Header("User-Agent", "MyApp/1.0")]
[RestFetch.Retry(MaxRetryAttempts = 3)]
public sealed partial class ReposApi;
```

> For more real-world spec edge cases (GitHub / OpenAI), STJ `SYSLIB1031`/`SYSLIB1227`/`SYSLIB1242`, and Native AOT troubleshooting details, see [OpenAPI Edge Cases and Pitfalls](../../docs/en-us/OpenApi-Edge-Cases-and-Pitfalls.md).
