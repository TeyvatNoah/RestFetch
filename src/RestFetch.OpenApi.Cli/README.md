# RestFetch.OpenApi.Cli (`rfapi`)

English | [简体中文](./README-zh.md)

**`rfapi`** is the official OpenAPI 3.0 / 3.1 (Swagger 2.0 compatible) code generation CLI for [RestFetch](https://github.com/TeyvatNoah/RestFetch). Packaged and distributed as **.NET 11 RID-specific Native AOT** binaries for instant startup, it transforms JSON/YAML OpenAPI specs into C# client source code that is 100% compatible with `RestFetch.SourceGenerator`, `System.Text.Json` source generation, and Native AOT.

## Installation

```bash
# Stable release
dotnet tool install -g RestFetch.OpenApi.Cli

# Prerelease
dotnet tool install -g RestFetch.OpenApi.Cli --prerelease
```

Ships with native AOT platform packages automatically matched by `dotnet` at install time (less common platforms automatically fall back to the portable `any` package):
- `win-x64` (Native AOT)
- `osx-arm64` (Native AOT)
- `linux-x64` (Native AOT)
- `linux-arm64` (Native AOT)
- `any` (cross-platform portable fallback)

### Standalone Native Binaries (GitHub Releases)

You can also download self-contained Native AOT archives (requiring no .NET SDK/runtime) directly from [GitHub Releases](https://github.com/TeyvatNoah/RestFetch/releases):
- `rfapi-<version>-win-x64.zip`
- `rfapi-<version>-osx-arm64.tar.gz`
- `rfapi-<version>-linux-x64.tar.gz`
- `rfapi-<version>-linux-arm64.tar.gz`
- `rfapi-SHA256SUMS.txt` (SHA-256 checksums)

## Quick Start

```bash
# Generate multi-file client from a local YAML/JSON spec (defaults to Models/, Apis/, and *JsonContext.RestFetch.g.cs)
rfapi generate -i ./petstore.yaml -o ./Generated -n MyApp.Clients.Petstore --clean

# Generate a single-file internal client directly from a remote URL (supports custom auth headers and ${ENV_VAR} expansion)
rfapi generate -i https://api.example.com/openapi.json -H "Authorization: Bearer ${API_TOKEN}" -o ./Generated -n MyApp.Petstore --include-tag Pets --no-unused-schemas --single-file --accessibility internal

# Initialize a multi-client project config rfapi.json and batch-generate from it
rfapi init
rfapi generate
# Or generate only a specific client
rfapi generate --client petstore
```

### `rfapi.json` Project Configuration

`rfapi init` creates a starter `rfapi.json` in the current directory (supports JSONC comments and trailing commas; relative `input`/`output` paths resolve relative to the config file directory; `headers` supports `${ENV_VAR}` environment variable expansion):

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

#### Complete `rfapi.json` `clients[]` Field Reference

| Field | Type | Description | Default |
| --- | --- | --- | --- |
| `name` | `string` | Client identifier (used for `--client <name>` filtering) | — |
| `input` | `string` | **Required**; local path (resolved relative to config file directory) or `http(s)://` URL | — |
| `output` | `string` | Output directory (resolved relative to config file directory) | `./Generated` |
| `namespace` | `string` | C# namespace | `RestFetch.Generated` |
| `contextName` | `string` | Custom `JsonSerializerContext` class name | Derived from `info.title` |
| `defaultGroup` | `string` | Default group name for untagged endpoints | `Default` |
| `accessibility` | `string` | `"public"` or `"internal"` | `"public"` |
| `groupByTag` | `bool` | Split API groups by first tag | `true` |
| `singleFile` | `bool` | Merge output into a single `.RestFetch.g.cs` file | `false` |
| `immutableCollections` | `bool` | Use `IReadOnlyList<T>` for arrays | `false` |
| `useCSharp15Unions` | `bool` | Emit C# 15 `union` for discriminator-less unions and multi-type schemas | `true` |
| `returnApiResponse` | `bool` | Wrap responses in `Task<ApiResponse<T?>>` | `false` |
| `emitBaseAddress` | `bool` | Emit static `[BaseAddress]` | `true` |
| `emitXmlDocs` | `bool` | Emit XML documentation comments | `true` |
| `ignoreNullValuesWhenWriting` | `bool` | Ignore `null` properties when writing JSON | `true` |
| `includeUnusedSchemas` | `bool` | Set to `false` with filters to enable DTO tree-shaking | `true` |
| `includeTags` / `excludeTags` | `string[]` | Tag allowlist/denylist (case-insensitive; `exclude` takes precedence) | `[]` |
| `includePaths` / `excludePaths` | `string[]` | Path glob allowlist/denylist (supports `*` and `?`; `exclude` takes precedence) | `[]` |
| `headers` | `object` | HTTP headers sent when fetching remote URLs (supports `${ENV_VAR}` expansion) | `{}` |
| `clean` / `strict` | `bool` | Remove stale `*.RestFetch.g.cs` before writing / exit with code `2` on warnings | `false` |

### Real-World Example: Selective Generation from a Massive Spec (GitHub REST API)

```bash
# Extract only repository and branch endpoints, automatically tree-shaking 4,000+ schemas
rfapi generate \
  -i https://raw.githubusercontent.com/github/rest-api-description/main/descriptions/api.github.com/api.github.com.json \
  -o ./Generated/GitHub \
  -n MyApp.GitHub \
  --include-path "/repos/{owner}/{repo}" \
  --include-path "/repos/{owner}/{repo}/branches" \
  --no-unused-schemas \
  --clean
```

When `-i|--input` is omitted, `rfapi generate` automatically looks for `./rfapi.json` in the current directory (or a path passed via `-c|--config <path>`), supports selecting individual entries with `--client <name>`, and lets command-line `-H|--header`, `--clean`, and `--strict` override or append to config values.

All generated API groups are `sealed partial class` declarations. You can place hand-written extension files (such as `PetsApi.Custom.cs`) in the same directory — `--clean` **only removes `*.RestFetch.g.cs`** and never touches hand-written code.

Use the generated client directly with `RestFetch.Core`:

```csharp
using MyApp.Clients.Petstore;
using RestFetch;

using var client = RestFetchService.For<PetsApi>().Build();
var pets = await client.ListPetsAsync(limit: 20);
```

## `rfapi init` Options

| Option | Description | Default |
| --- | --- | --- |
| `-o, --output <path>` | Target path for the generated config file | `./rfapi.json` |
| `-f, --force` | Force overwrite if the target file already exists | Off |

## `rfapi generate` Options

| Option | Description | Default |
| --- | --- | --- |
| `-i, --input <path-or-url>` | Local `.json`/`.yaml`/`.yml` path or `http(s)://` URL (falls back to `-c` or `./rfapi.json` when omitted) | — |
| `-c, --config <path>` | Path to `rfapi.json` config file | `./rfapi.json` (auto-detected) |
| `--client <name>` | Generate only the named client(s) when using a config file (repeatable or comma-separated) | All clients |
| `-o, --output <dir>` | Output directory for generated files | `./Generated` |
| `-n, --namespace <ns>` | C# namespace for generated code | `RestFetch.Generated` |
| `--context-name <name>` | Custom `JsonSerializerContext` class name | Derived from `info.title` |
| `--default-group <name>` | Default group name for untagged endpoints | `Default` |
| `--accessibility <mod>` | Generated type visibility: `public` or `internal` | `public` |
| `-H, --header <k:v>` | HTTP header attached when fetching remote URL specs (`Key: Value` or `Key=Value`, supports `${ENV_VAR}`, repeatable) | — |
| `--include-tag <tag>` | Generate only endpoints matching the specified tag(s) (repeatable or comma-separated, case-insensitive) | All |
| `--exclude-tag <tag>` | Exclude endpoints matching the specified tag(s) (takes precedence over `--include-tag`, repeatable or comma-separated) | None |
| `--include-path <glob>` | Generate only endpoints matching the path glob (`*` and `?`, repeatable or comma-separated) | All |
| `--exclude-path <glob>` | Exclude endpoints matching the path glob (takes precedence over `--include-path`, repeatable or comma-separated) | None |
| `--no-tag-grouping` | Disable grouping by tag and merge all endpoints into a single default API class | Off |
| `--single-file` | Merge all output into a single `.RestFetch.g.cs` file | Off |
| `--immutable-collections` | Use `IReadOnlyList<T>` instead of `List<T>` for arrays | Off |
| `--no-csharp15-unions` | Disable C# 15 `union` generation for discriminator-less unions and multi-type schemas; fall back to `JsonNode` | Off |
| `--return-api-response` | Wrap JSON/text responses in `Task<ApiResponse<T?>>` (exposes status code and headers) | Off |
| `--no-base-address` | Do not emit static `[BaseAddress]` from `servers[0].url` | Off |
| `--no-xml-docs` | Do not emit XML documentation comments | Off |
| `--include-nulls` | Do not set `DefaultIgnoreCondition = WhenWritingNull` | Off |
| `--no-unused-schemas` | Emit only `components.schemas` referenced by generated endpoints | Off |
| `--clean` | Delete existing `*.RestFetch.g.cs` files in the output directory before writing (leaves hand-written `.cs` untouched) | Off |
| `--strict` | Exit with code `2` if any `Warning` diagnostic is emitted | Off |
| `--no-spinner` | Disable terminal spinner (automatically disabled when stdout is redirected) | Off |

## Exit Codes

| Exit Code | Meaning |
| --- | --- |
| `0` | Generation succeeded (`Info` diagnostics, or `Warning` diagnostics without `--strict`, still return `0`) |
| `1` | Invalid arguments, file/network read failure, or OpenAPI parse error (`RFOPEN001`; neither cleans nor writes to disk) |
| `2` | `--strict` is enabled and at least one `Warning` diagnostic was emitted |

## Shell Completion

`rfapi` includes a built-in `completion` subcommand supporting `bash`, `zsh`, `fish`, and `powershell`:

```powershell
# PowerShell (can be added to $PROFILE)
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

## Further Reading

- [RestFetch.OpenApi Engine & MSBuild Integration Guide](../RestFetch.OpenApi/README.md)
- [OpenAPI Edge Cases and Pitfalls](../../docs/en-us/OpenApi-Edge-Cases-and-Pitfalls.md)
