# OpenAPI Code Generation, C# 15 / STJ, and Native AOT Edge Cases and Pitfalls Handbook

This document systematically records the edge cases and low-level traps uncovered and resolved across `RestFetch.OpenApi`, `RestFetch.OpenApi.Cli` (`rfapi`), `RestFetch.SourceGenerator`, and `RestFetch.Core` during Phases 1–3 development, C# 15 `union` adaptation, multi-platform Native AOT CI packaging, and full-scale stress testing against two real-world industrial OpenAPI specifications:

- **GitHub REST API** (official `api.github.com.json`, 13.62 MB; generates 8,003 files / 4,130 DTOs / 3,562 enums / 264 C# 15 `union`s / 46 APIs / 1,281 endpoints; compiles with zero reflection and `0 Warning(s), 0 Error(s)`, verified against live API calls)
- **OpenAI API** (official `manual_spec/openapi.yaml`, 1.31 MB OpenAPI 3.1 YAML; generates 1,280 files / 691 DTOs / 518 enums / 47 C# 15 `union`s / 23 APIs / 148 endpoints; compiles with zero reflection and `0 Warning(s), 0 Error(s)`)

Every entry documents **Symptom → Root Cause → Solution → Regression Test** to prevent future refactors from reintroducing the same classes of bugs.

---

## 1. Real-World OpenAPI 3.0 / 3.1 Parsing and `Microsoft.OpenApi` v3 Pitfalls

### 1.0 Breaking Differences in `Microsoft.OpenApi` v3 (3.11.1) vs v1/v2 and YAML / BOM Detection
- **YAML reader requires explicit registration**: `Microsoft.OpenApi` v3 no longer bundles YAML parsing by default; you must add `Microsoft.OpenApi.YamlReader` and explicitly call `readerSettings.AddYamlReader()` on `OpenApiReaderSettings`. In addition, `OpenApiDocument.Load(stream, format, settings)` requires passing `"json"` or `"yaml"`.
- **UTF-8 BOM interferes with format detection**: A JSON specification starting with a UTF-8 BOM (`0xEF 0xBB 0xBF`) is misclassified as YAML if only the first raw byte is inspected. `DetectFormat` in [OpenApiCodeGenerator.cs](../../src/RestFetch.OpenApi/OpenApiCodeGenerator.cs) must skip any UTF-8 BOM and leading whitespace before checking whether the first significant byte is `'{'`.
- **`JsonSchemaType` bitmask and `OpenApiSchemaReference`**: v3 removes the legacy string `Type` and `bool Nullable` properties in favor of the `JsonSchemaType` flags enum (`Null` is an independent bit, requiring `(t & JsonSchemaType.Null) != 0` and `t & ~JsonSchemaType.Null` to separate nullability from the core type). Component references are no longer plain `OpenApiSchema` objects with a `Reference` property; they are distinct `OpenApiSchemaReference` instances (using `schemaRef.Reference.Id` for the component key and `schemaRef.Target` for the resolved target).

### 1.1 Real-World Specs Contain Non-Fatal OpenAPI Lint Validation Errors
- **Symptom**: GitHub's `api.github.com.json` contains 3 OpenAPI validation violations (such as a `discriminator` property missing from `required`, and two colliding path signatures); OpenAI's `openapi.yaml` contains non-standard fields like `$recursiveAnchor` and `min_items`. Even though `Microsoft.OpenApi` produces a complete `OpenApiDocument`, it still populates `readResult.Diagnostic.Errors`. Previously, treating all entries as fatal `RFOPEN001` Errors aborted generation outright.
- **Solution**: [OpenApiCodeGenerator.cs](../../src/RestFetch.OpenApi/OpenApiCodeGenerator.cs) evaluates `hasUsableDocument` (`Document` is non-null and contains `Paths` / `Components.Schemas` / `Info.Title`). When the document is usable, `readResult.Diagnostic.Errors` are downgraded to `RFOPEN001` **Warnings** (normal builds proceed while `--strict` / `Strict="true"` still fails the build); genuinely broken, unparseable documents remain fatal **Errors** and write nothing to disk.
- **Regression Test**: `OpenApiUnionTests.GenerateDowngradesNonFatalOpenApiSpecLintErrorsToWarningsWhenDocumentIsUsable`.

### 1.2 Mismatch Between Route Template Placeholders and `parameters` (`RF0012`)
- **Symptom**: OpenAI's `CertificatesApi` declares routes `/organization/certificates/{certificate_id}` and `/organization/projects/{project_id}/certificates`, yet in `parameters` either omits the matching path parameter or misspells `certificate_id` as `cert_id`. Emitting `[Param("cert_id")]` triggers `RF0012` compile errors from `RestFetch.SourceGenerator`.
- **Solution**: [OperationMapper.cs](../../src/RestFetch.OpenApi/OperationMapper.cs) first extracts the ordered `{placeholder}` set from `routeTemplate`:
  1. Orphan `in: path` parameters not present in `routeTemplate` are skipped with a Warning;
  2. Placeholders present in `routeTemplate` but omitted from the spec are automatically synthesized as required `string` parameters with `[Param("<placeholder>")]`.
- **Regression Test**: `OpenApiUnionTests.GenerateSynthesizesMissingPathParamsSkipsOrphanPathParamsAndUnwrapsSingleBranchUnions`.

### 1.3 Single-Branch `oneOf` / `anyOf` / `allOf` and Multi-Flag OpenAPI 3.1 `JsonSchemaType`
- **Symptom**:
  - OpenAI's spec contains many `oneOf: [X]` schemas with only a single non-null branch (e.g., `ThreadStreamEvent`) or `anyOf: [T, { type: "null" }]`.
  - `Microsoft.OpenApi` 3.11.1 folds OpenAPI 3.1 `type: ["string", "integer"]` into a single `JsonSchemaType` bitmask (`BitOperations.PopCount((uint)coreType) > 1`), which falls through to `default` under a plain `switch (coreType)`.
- **Solution**:
  - `TryUnwrapNullableUnion` uniformly unwraps every `oneOf`/`anyOf` containing exactly one non-null branch (lifting `IsNullable = true` if a `null` branch is present).
  - Multi-flag types are explicitly intercepted via `BitOperations.PopCount((uint)coreType) > 1` and mapped to C# 15 `union` when unambiguous (falling back to `JsonNode` + `RFOPEN002` on conflicts such as `integer|number`).

### 1.4 Identifiers, Keywords, and Implicit `record` Member Collisions
- **Symptom**:
  - The compiler implicitly synthesizes `EqualityContract`, `Clone`, `ToString`, `Equals`, `GetHashCode`, and `PrintMembers` on `sealed record` types; colliding spec property names cause `CS0102` / `CS0114`, and properties matching their enclosing type name trigger `CS0542`.
  - If a C# keyword parameter is emitted as `@class`, Roslyn's `IParameterSymbol.Name` returns `"class"` stripped of `@`, producing syntax errors when `RestFetch.SourceGenerator` splices it into generated locals or parameter lists.
  - Enum values such as `""`, `+1`/`-1`, `application/json`, `v1.0-beta`, or pure punctuation cannot be used directly as C# identifiers.
  - When path/query parameters have schema formats like `uuid`, `date-time`, `date`, or enums, `QueryString.Serialize` / `ParamSerializer` do not accept arbitrary complex value types directly.
- **Solution**:
  - `IdentifierHelper.MakeSafeMemberName` avoids all reserved `record` member names and the enclosing type name (appending `Value`).
  - `IdentifierHelper.ToCamelCase` appends `Param` to C# keywords (e.g., `classParam`, `protectedParam`) while preserving the original wire alias via `[Query("protected")]`.
  - String enums preserve exact wire values via `[JsonStringEnumMemberName("<raw>")]` and sanitize empty/symbol-only names to safe identifiers (`Empty` / `Value`); integer enums honor `x-enumNames` / `x-enum-varnames` while preserving exact numeric values.
  - `OperationMapper` safely normalizes unsupported path/query scalar types to `string` via `NormalizePathParamType` / `NormalizeQueryParamType`.
- **Regression Test**: `OpenApiEdgeCaseTests.GenerateReservedRecordMembersKeywordsAndSpecialCharEnumsAreSanitized`.

### 1.5 Four-Tier Name Collision Precedence, Zero Method Overloads, and Byte-Level Determinism
- **Symptom**:
  - A spec may define component schemas named `OrdersApi` or `OrdersJsonContext`, colliding with generated API group classes or the `JsonSerializerContext`.
  - Duplicate `operationId`s under the same tag would produce overloaded methods, triggering RestFetch's `RF0027` overload resilience-pipeline warning (ADR-0001 keys the pipeline cache by method name).
  - Changes in JSON/YAML key ordering cause noisy Git diffs in generated code.
- **Solution**:
  - Strictly enforces four-tier precedence for unique type names: `components.schemas` > `JsonSerializerContext` > API group classes > anonymous inline schemas; lower-priority collisions are disambiguated deterministically with numeric suffixes (`OrdersApi2`, `OrdersJsonContext2`).
  - Duplicate method names within the same group always receive numeric suffixes (`GetOrdersAsync` / `GetOrders2Async`), guaranteeing **zero same-name overloads**.
  - All dictionaries (`paths`, `components.schemas`, `properties`, `discriminator.mapping`) and generated file lists are sorted stably with `StringComparer.Ordinal`, achieving **byte-for-byte deterministic output** across arbitrary key reordering.
- **Regression Tests**: `OpenApiGeneratorTests.GenerateSingleFileAndTypeCollisionsAndMethodCollisionsAreDeterministic`, `OpenApiEdgeCaseTests.GenerateOutputIsByteForByteDeterministicAcrossKeyReordering`.

### 1.6 Cycle Breaking, Polymorphic Inheritance Order (`CS0108`), and `readOnly` / `writeOnly` Semantics
- **Cycle breaking**: Self-referential and mutually recursive schemas (e.g., `Node.parent -> Node` or `Union -> Pet -> Union`) detect back-edges via `_resolvingComponents` and immediately return a placeholder `TypeRef` with accurate `IsValueType` (`false` for objects, `true` for enums/unions), preventing stack overflows.
- **Polymorphic inheritance ordering and `CS0108`**: Derived subclasses may be resolved alphabetically before their base class. A pre-pass `DiscoverPolymorphicHierarchies()` scans all `discriminator` hierarchies up front; `ResolvePolymorphicDerivedComponent` forces base-class resolution first and strips the discriminator property and base-declared properties from derived types, preventing both `CS0108` member-hiding warnings and STJ discriminator property conflicts.
- **`readOnly` / `writeOnly` downgrade**: OpenAPI specs frequently list response-only `id` (`readOnly: true`) or request-only `password` (`writeOnly: true`) inside `required`. Emitting C# `required` would guarantee failures when constructing request bodies or deserializing responses. Both are downgraded to non-`required` nullable properties and documented in XML comments as `(Read-only)` / `(Write-only)`.

### 1.7 `servers`, Parameter Overrides, Object Queries, Media Types, and Multi-Status Responses
- **Relative `servers[0].url` and template variables**: Relative paths (e.g., `/api/v1`) are automatically prepended to each method's route template rather than emitted into `[BaseAddress]`; missing `servers` or template variables without defaults omit `[BaseAddress]` and emit `RFOPEN006` Info.
- **Component `$ref`s and parameter overrides**: `parameters`, `requestBodies`, and `responses` all resolve `$ref`s; operation-level parameters override matching path-item-level parameters keyed by `(name, in)`; Swagger 2.0 documents are automatically upgraded via `Microsoft.OpenApi`.
- **Object query and cookie parameters**: Flat single-level `object` query parameters are expanded into per-property `[Query("prop")]` parameters; deeply nested or unstructured object queries are skipped with `RFOPEN004`; `in: cookie` parameters are skipped with `RFOPEN005` (RestFetch disables implicit cookie containers by default).
- **Media types and multi-status responses**: Matching `application/json` strips `; charset=utf-8` parameters and accepts `*+json` suffixes (such as `application/vnd.github+json` and `application/problem+json`); endpoints declaring both `200` (with payload) and `204` (empty body) automatically widen the return type to `Task<T?>` so a runtime `204` does not throw `ReturnTypeException`; `ReturnApiResponse = true` wraps only JSON/text endpoints without breaking `Stream` or SSE `IAsyncEnumerable`.
- **Regression Tests**: `OpenApiEdgeCaseTests.GenerateComponentRefsForParametersRequestBodiesResponsesAndPathParamOverrides`, `GenerateSwagger20DocumentUpgradesAndGeneratesCleanly`, `OpenApiPhase2Tests.GeneratePhase2ReturnApiResponseWrapsJsonAndTextButNotSse`.

---

## 2. C# 15 `union`, `System.Text.Json` Source Generation, and Native AOT Pitfalls

### 2.1 STJ Synthesized Wrapper Property Name Collisions (`SYSLIB1031` → Runtime `NotSupportedException`)
- **Symptom**: GitHub's spec defines both `repository` (containing nullable enum property `RepositoryMergeCommitMessage?`) and `nullable-repository` (containing enum `NullableRepositoryMergeCommitMessage`). By default, the STJ source generator names the context property for `Nullable<RepositoryMergeCommitMessage>` as `NullableRepositoryMergeCommitMessage`, colliding with the latter and raising `SYSLIB1031`. **Worse still, STJ skips generating metadata for the second type, causing a runtime `NotSupportedException` under zero-reflection Native AOT!**
- **Solution**: Before emitting `JsonSerializerContext`, [OpenApiCodeGenerator.cs](../../src/RestFetch.OpenApi/OpenApiCodeGenerator.cs) scans all generated types: whenever a simple name collides with `Nullable<ValueType>`, `List<T>`, `IReadOnlyList<T>`, or `DictionaryString<T>`, it automatically attaches an explicit `[JsonSerializable(typeof(...), TypeInfoPropertyName = "<Name>Type")]` (even under `IncludeUnusedSchemas = false`, ensuring transitively reachable colliding types are covered), completely eliminating `SYSLIB1031` and runtime failures.
- **Regression Test**: `OpenApiUnionTests.GenerateDisambiguatesStjNullableWrapperPropertyCollisionsWithTypeInfoPropertyName`.

### 2.2 Three Hard Constraints of C# 15 `union` + `JsonUnionTypeStructuralClassifier` (`SYSLIB1227` / Runtime `NotSupportedException`)
- **Symptoms and Empirical Rules** (.NET 11.0.100, `JsonSerializerIsReflectionEnabledByDefault=false`):
  1. **Heterogeneous JSON token unions** (e.g., `public union ScalarOrPet(string, int, bool, Pet);`): Work out of the box with the STJ source generator—zero reflection, zero attributes, zero warnings.
  2. **Multi-object unions without a `discriminator`** (e.g., `public union PetOrError(Pet, ApiError);`): Trigger `SYSLIB1227` and fail at deserialization by default; adding the built-in .NET 11 attribute `[JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]` enables unambiguous structural discrimination with zero reflection.
  3. **Three cases that must be intercepted at codegen time and safely downgraded to `JsonNode` + `RFOPEN002`**:
     - **Same JSON scalar/collection token collision**: e.g., `integer | number` (both `Number`), `string | uuid` (both `String`), `Array<A> | Array<B>` (both `Array`).
     - **Structural object shadowing**: The exact rule verified from `JsonUnionTypeStructuralClassifier.ValidatePocoObjectCases` is: for any two POCO branches $(A, B)$, if $P(A) \subseteq P(B)$ and $R(B) \subseteq P(A)$ (where $P$ is the set of recognized JSON property names and $R$ is the set of `required` properties), then $B$ completely shadows $A$ and constructing `JsonTypeInfo` throws `NotSupportedException`. Likewise, if any object branch has `[JsonExtensionData]` or is `Dictionary<string, T>`, it cannot be disambiguated from another object branch.
     - **String enums with `[JsonConverter]`** (GitHub's `GistsCreateRequest.public: oneOf [bool, enum["true","false"]]`): The STJ analyzer cannot statically constrain the JSON token kind of a type using a custom `JsonConverter` (including `JsonStringEnumConverter<T>`), raising `SYSLIB1227`; integer enums (no custom converter) are safely classified as `Number`.
- **Solution**: `TryValidateUnionCases` + `HasStructuralShadowing` in [SchemaResolver.cs](../../src/RestFetch.OpenApi/SchemaResolver.cs) mirror STJ's runtime classification theorem precisely during code generation—emitting C# 15 `union` only when valid, and otherwise emitting `RFOPEN002` with the specific reason and falling back to `JsonNode`.
- **Regression Tests**: `OpenApiUnionTests.GenerateMapsUntaggedUnionsAndMultiTypeSchemasToCSharp15Unions`, `GenerateFallsBackToJsonNodeWithRFOPEN002ForAmbiguousOrShadowedUnions`, `GenerateFallsBackToJsonNodeForUnionContainingStringEnum`.

### 2.3 Duplicate Polymorphic Discriminator Values (`SYSLIB1242`)
- **Symptom**: OpenAI's Responses API `Item` includes both `InputMessage` (`type: "message"`) and `OutputMessage` (`type: "message"`) under the same `oneOf + discriminator(type)`. Emitting two `[JsonDerivedType(..., "message")]` attributes triggers `SYSLIB1242` and throws at runtime.
- **Solution**: Added discriminator-value deduplication checks in `SchemaResolver.DiscoverPolymorphicHierarchies()`. When duplicate discriminator values exist, `[JsonPolymorphic]` is abandoned and the schema automatically falls through to C# 15 `union` (structural classification) or `JsonNode` + `RFOPEN002`.
- **Regression Test**: `OpenApiUnionTests.GenerateRejectsDuplicatePolymorphicDiscriminatorValuesAndAvoidsSyslib1242`.

### 2.4 `typeof(List<T?>)` NRT Error (`CS8639`)
- **Symptom**: `[JsonSerializable(typeof(List<Pet?>))]` fails under NRT with `CS8639` because a reference-type `?` cannot appear inside `typeof(...)` (whereas value-type `typeof(int?)` is valid).
- **Solution**: `TypeRef` distinguishes `RenderType()` from `RenderTypeForTypeof()`, keeping `?` only for value types and stripping it from reference types inside `typeof(...)`.

### 2.5 `RestFetch.Core` Default AOT vs Reflection `JsonSerializerOptions` and Trimming Boundaries
- **Pitfalls**:
  1. Annotating a static field with `[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(JsonSerializer))]` forces ILLink to preserve the entire `JsonSerializer` reflection graph in every Native AOT app, while static initialization eagerly allocates `JavaScriptEncoder` and 12 converters.
  2. `JsonSerializerOptions.Encoder` **is fully supported at runtime under source generation and Native AOT** (only the `[JsonSourceGenerationOptions]` attribute syntax lacks an `Encoder` property). Omitting a CJK-friendly `Encoder` from AOT default options causes Chinese characters to be escaped as `\u4E2D\u6587`.
  3. After splitting the single `DefaultOptions` into `RequestBodySerializer.DefaultAotOptions` and `ResponseBodyDeserializer.DefaultAotOptions`, `JsonOptionsCache` must maintain dedicated single-level `ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions>` fast paths for each so the 80% hot path does not regress to two-level CWT lookups.
- **Solution**: Removed `[DynamicDependency]`, isolated reflection defaults inside nested `ReflectionDefaults` guarded by `JsonSerializer.IsReflectionEnabledByDefault` (a trim-time constant feature switch) so Native AOT dead-code-eliminates it completely; added single-level `GetForDefaultSerializer` / `GetForDefaultDeserializer` fast paths in [JsonOptionsCache.cs](../../src/RestFetch.Core/JsonOptionsCache.cs).

---

## 3. `RestFetch.SourceGenerator` Coordination and C# 15 Syntax Traps

### 3.1 Hand-Written Companion `partial class FooApi;` Appearing First Silently Skips the API Group
- **Symptom**: Following the recommended pattern, users place `[Header("User-Agent", ...)] public sealed partial class ReposApi;` in a hand-written `ReposApi.Custom.cs` file (without repeating `: IRestFetchApi<ReposApi>`). When that file precedes the generated `ReposApi.RestFetch.g.cs` in compilation order, `IsCandidateType` skips the hand-written declaration (no `BaseList`), while `Extract` on the generated declaration checked `typeSymbol.DeclaringSyntaxReferences.FirstOrDefault()`, hit the hand-written declaration, and returned `null`—silently skipping the entire API group and causing `CS8795` / `CS0535`.
- **Solution**: Updated [ModelExtractor.cs](../../src/RestFetch.SourceGenerator/ModelExtractor.cs) to select the **first candidate declaration with a `BaseList`** in `DeclaringSyntaxReferences` as the unique extraction anchor.
- **Regression Test**: `OpenApiUnionTests.GeneratedCSharp15UnionsCompileCleanlyWithRestFetchSourceGenerator` (deliberately places the baseless `ItemsApi.Custom.cs` first in the syntax tree list).

### 3.2 Allowing Polymorphic Base Classes and `JsonNode` Through `[Body]` Abstract-Type Check (`RF0010`)
- **Symptom**: `RF0010` previously rejected every `abstract class` used as a `[Body]`, falsely flagging polymorphic base classes annotated with `[JsonPolymorphic]` / `[JsonConverter]` as well as STJ's natively supported abstract DOM type `System.Text.Json.Nodes.JsonNode` (triggering 40 `RF0010` errors across the full GitHub spec).
- **Solution**: `ModelExtractor.HasJsonPolymorphicOrConverterAttribute` explicitly permits `System.Text.Json.Nodes.JsonNode` (and subclasses) as well as types carrying `[JsonPolymorphic]`, `[JsonDerivedType]`, or `[JsonConverter]`.

### 3.3 Nullable Value-Type `[Body] TUnion?` and the C# 15 `union` Double-Unwrapping Trap
- **Symptom**:
  1. For an optional C# 15 `union?` request body (value type `Nullable<TUnion>`), generated code `if (body is not null) { Serialize<TUnion>(body, ...); }` fails with `CS1503` because `is not null` does not unwrap `Nullable<T>`, which further breaks overload resolution on the enclosing Polly `ExecuteAsync(async (__pollyCtx) => ...)` call (picking the `CancellationToken` overload) and cascades into a storm of `CS1061` errors.
  2. **An even subtler C# 15 trap**: Changing it to `if (body is { } __bodyVal)` in C# 15 does not just unwrap `Nullable<T>` on `Nullable<TUnion>`—it **continues unwrapping `union.Value`**, inferring `__bodyVal` as `object` instead of `TUnion`!
- **Solution**: `BodyParamSpec` explicitly tracks `IsNullableValueType`. [MethodEmitter.cs](../../src/RestFetch.SourceGenerator/MethodEmitter.cs) uniformly emits `if (body.HasValue) { ... Serialize<T>(body.Value, ...); }` for nullable value types while keeping `if (body is not null)` for reference types.

---

## 4. ZString, MSBuild, Native AOT Packaging, and Cross-Platform CI Pitfalls

### 4.1 `ZString.CreateStringBuilder(true)` Nested-Usage Crash
- **Symptom**: `CreateStringBuilder(notNested: true)` uses a single `[ThreadStatic]` slot, throwing `NestedStringBuilderCreationException` when OpenAPI emission performs nested string formatting (e.g., method emission invoking property doc-comment or string-escaping helpers).
- **Solution**: Consistently use the `ArrayPool`-backed `ZString.CreateStringBuilder()` (default `notNested: false`) across code-generation paths that may nest.

### 4.2 MSBuild Task NuGet Packaging and Incremental Builds
- **Task dependency isolation**: `Microsoft.Build.Framework` and `Microsoft.Build.Utilities.Core` must declare `PrivateAssets="all" ExcludeAssets="runtime"` (and were upgraded to `18.12.2` to clear the `NU1903` vulnerability warning from `17.12.6`).
- **Eliminating `NU5100`**: The task assembly and its private runtime dependencies (`Microsoft.OpenApi.dll`, `SharpYaml.dll`, `ZString.dll`, etc.) must be packed into `build/tasks/net11.0/` rather than top-level `tasks/`; collecting `@(RuntimeCopyLocalItems)` via `DependsOnTargets="ResolvePackageAssets"` packages them dynamically without hardcoding NuGet cache versions in `.csproj`.
- **Zero-recompile incremental builds**: The target skips via `Inputs` (spec files + `.csproj`) and `Outputs` (deterministic manifest file); the task compares content before writing to preserve file `mtime` when unchanged, avoiding unnecessary `CoreCompile` runs; all outputs are registered in `@(FileWrites)` for clean `dotnet clean` behavior, and inputs are registered in `@(UpToDateCheckInput)` for Visual Studio FUTDC.
- **Duplicate `GeneratedFiles/**` compilation and `MSB5029`**: After `RestFetch.OpenApi.Cli.csproj` introduced STJ `RfapiConfigJsonContext`, a previously hardcoded Debug `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` caused `CS0102`/`CS0579` on the second build. Removing the hardcoded property and using literal `<Compile Remove="GeneratedFiles/**" />` (never `$(CompilerGeneratedFilesOutputPath)/**`, which triggers `MSB5029` when empty) resolved it cleanly.

### 4.3 .NET 11 RID-Specific Native AOT Tool Packaging and Cross-Platform CI
- **`NU5017` symbol-package conflict**: RID pointer tool packages contain no packable source symbols; `RestFetch.OpenApi.Cli.csproj` must set `<IncludeSymbols>false</IncludeSymbols>` explicitly and guard `PublishAot` / `PublishTrimmed` with `Condition="'$(RuntimeIdentifier)' != 'any'"` to protect the portable fallback package.
- **NuGet push order**: For `.NET 11` RID-specific tool packages, **all RID child packages (`win-x64` / `osx-arm64` / `linux-x64` / `linux-arm64` / `any`) must be pushed first, followed by the top-level pointer package `RestFetch.OpenApi.Cli.<version>.nupkg` last**, or index validation fails.
- **Cross-platform scripting and test details**:
  - When `lint.yml` ran `dotnet publish -c Release` across the entire repo, `RestFetch.OpenApi.Cli` (`PublishAot=true`) failed in generic lint runners lacking native AOT linker toolchains. `lint.yml` now runs `dotnet build -c Release` for `RestFetch.OpenApi.Cli`, delegating full 4-platform Native AOT packing and install verification to the dedicated `openapi-cli.yml` workflow.
  - macOS's default Bash 3.2 under `set -u` treats expanding an empty array `${ARR[@]}` as an unbound variable; switched to an always-non-empty `BASE_ARGS=(pack ...)`.
  - `Nuget.Config` must never hardcode the Windows path `C:\Program Files (x86)\Microsoft SDKs\NuGetPackages\`, which triggers `NU1301` on macOS/Linux.
  - On Linux CI, coarse timer granularity between `CancellationTokenSource.CancelAfter` and `Stopwatch.GetTimestamp()` can differ by milliseconds; adding `(__totalCts is not null && __totalCts.IsCancellationRequested)` to the `TotalTimeout` check eliminated intermittent flakes.
  - After running a local AOT publish smoke test with `-r <rid> -p:RestoreLockedMode=false` in a lockfile-enabled repository, remember to restore `packages.lock.json` and verify solution-wide lockfile cleanliness with `dotnet restore -p:Configuration=Release`.

### 4.4 `rfapi` CLI Details and Test Pitfalls
- **`--clean` failure protection**: On parse failure (`RFOPEN001` Error), exit immediately with code `1` and **never run `--clean` to delete existing `*.RestFetch.g.cs` files**, preventing a broken spec from wiping working project code; furthermore, `--clean` matches only `*.RestFetch.g.cs` and never touches user-authored `partial` files.
- **Spinner redirection guard**: The `Kurukuru` spinner pollutes output or throws when stdout is redirected (CI, pipes, or in-process unit tests), so it is gated uniformly on `!noSpinner && !Console.IsOutputRedirected`.
- **Trimming SourceLink metadata from dynamic `--version`**: Under Release/SourceLink builds, `AssemblyInformationalVersionAttribute` looks like `0.1.0+abcdef123`; `ResolveToolVersion()` strips everything from `+` onward so `rfapi --version` outputs clean SemVer.
- **Cross-platform integration tests**: Remote `-H|--header` tests use `TcpListener(IPAddress.Loopback, 0)` instead of `HttpListener`, completely avoiding Windows URL ACL permission issues and Linux/macOS CI port conflicts; MSBuild Task unit tests alias `using MsBuildTaskItem = Microsoft.Build.Utilities.TaskItem;` to disambiguate from `System.Threading.Tasks.Task` (`CS0104`).
