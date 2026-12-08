---
status: accepted
---

# OpenAPI Code Generation Uses Pre-Compilation Codegen Rather Than a Parallel Roslyn Source Generator

RestFetch's OpenAPI module uses a standalone pure in-memory code generation engine (`RestFetch.OpenApi`) and a pre-compilation CLI tool (`RestFetch.OpenApi.Cli` / `rfapi`, later extended with MSBuild `BeforeTargets="CoreCompile"` integration) to emit DTOs, `JsonSerializerContext`, and RestFetch API groups to `.RestFetch.g.cs` source files prior to `CoreCompile`, rather than implementing a Roslyn Source Generator running in parallel with `RestFetch.SourceGenerator`.

## Considered Options

- **Pre-compilation code generation (chosen)**: generated outputs become ordinary C# compilation units before `CoreCompile`, allowing both `RestFetch.SourceGenerator` and `System.Text.Json.SourceGeneration` to analyze them completely.
- **Standalone parallel Roslyn Source Generator (rejected)**: Roslyn mandates that all Source Generators within a single compilation phase are isolated from each other and can only read the initial Compilation. API groups and DTOs emitted by a parallel OpenAPI source generator would be invisible to both `RestFetch.SourceGenerator` and `System.Text.Json.SourceGeneration`, directly breaking the generation pipeline and the zero-reflection Native AOT goal.
- **Inlining into `RestFetch.SourceGenerator` as a single-stage emitter (rejected)**: even if `RestFetch.SourceGenerator` itself were bypassed, `System.Text.Json.SourceGeneration` still could not see the emitted DTOs and `JsonSerializerContext`; furthermore, pulling OpenAPI/YAML parsers into a `netstandard2.0` analyzer causes severe dependency packaging and incremental caching degradation.

## Consequences

- `RestFetch.OpenApi` can target modern `.NET` directly and reuse Microsoft's official `Microsoft.OpenApi` v3 ecosystem with zero `netstandard2.0` analyzer constraints and native AOT compatibility.
- Users can freely attach custom policies such as `[BeforeSend]`, `[Retry]`, and `[OnError]` to generated API groups via same-name `partial class` files, and the generated source can be inspected directly via IDE go-to-definition and version control.
- Synchronization of generated files and cleanup of orphaned files must be handled via `--clean` (cleaning only `*.RestFetch.g.cs`) and the subsequent MSBuild target.
