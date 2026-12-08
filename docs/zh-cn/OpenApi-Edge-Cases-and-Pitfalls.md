# OpenAPI 代码生成、C# 15 / STJ 与 Native AOT 边缘情况与踩坑手册

本文档系统记录 `RestFetch.OpenApi`、`RestFetch.OpenApi.Cli`（`rfapi`）、`RestFetch.SourceGenerator` 与 `RestFetch.Core` 在 Phase 1–3 开发、C# 15 `union` 适配、多平台 Native AOT CI 打包，以及两大真实工业级 OpenAPI 规范全量压测中暴露并解决的边缘情况与底层陷阱：

- **GitHub REST API**（官方 `api.github.com.json`，13.62 MB，生成 8,003 文件 / 4,130 DTO / 3,562 枚举 / 264 C# 15 `union` / 46 API / 1,281 端点，零反射编译 `0 Warning(s), 0 Error(s)`，并完成线上实调）
- **OpenAI API**（官方 `manual_spec/openapi.yaml`，1.31 MB OpenAPI 3.1 YAML，生成 1,280 文件 / 691 DTO / 518 枚举 / 47 C# 15 `union` / 23 API / 148 端点，零反射编译 `0 Warning(s), 0 Error(s)`）

每条记录均给出**现象 → 根因 → 解决方案 → 回归测试**，避免后续重构踩回同一类坑。

---

## 一、真实 OpenAPI 3.0 / 3.1 规范解析与 `Microsoft.OpenApi` v3 踩坑

### 1.0 `Microsoft.OpenApi` v3（3.11.1）与 v1/v2 的破坏性差异与 YAML / BOM 探测
- **YAML 读取器需显式注册**：`Microsoft.OpenApi` v3 不再默认内置 YAML 解析，必须额外引入 `Microsoft.OpenApi.YamlReader` 并在 `OpenApiReaderSettings` 上显式调用 `readerSettings.AddYamlReader()`；同时 `OpenApiDocument.Load(stream, format, settings)` 需要传入 `"json"` 或 `"yaml"`。
- **UTF-8 BOM 干扰格式探测**：带 BOM（`0xEF 0xBB 0xBF`）的 JSON 规范若直接看首字节会被误判为 YAML；[OpenApiCodeGenerator.cs](../../src/RestFetch.OpenApi/OpenApiCodeGenerator.cs) 的 `DetectFormat` 必须先跳过 UTF-8 BOM 及前导空白，再判断首个有效字节是否为 `'{'`。
- **`JsonSchemaType` 位掩码与 `OpenApiSchemaReference`**：v3 移除了旧版字符串 `Type` 与 `bool Nullable`，改为 `JsonSchemaType` 位标志（`Null` 作为独立 bit，需用 `(t & JsonSchemaType.Null) != 0` 与 `t & ~JsonSchemaType.Null` 分离可空性与核心类型）；组件引用不再是带 `Reference` 属性的普通 `OpenApiSchema`，而是独立的 `OpenApiSchemaReference`（通过 `schemaRef.Reference.Id` 定位组件键、`schemaRef.Target` 访问解析目标）。

### 1.1 真实规范自带非致命 OpenAPI Lint 校验错误
- **现象**：GitHub `api.github.com.json` 存在 3 条 OpenAPI 校验违例（如 `discriminator` 属性未写入 `required`、两条路径签名冲突）；OpenAI `openapi.yaml` 存在 `$recursiveAnchor` / `min_items` 等非标准字段。`Microsoft.OpenApi` 虽然已成功产出完整 `OpenApiDocument`，但仍会向 `readResult.Diagnostic.Errors` 写入条目；原先将其一律作为致命 `RFOPEN001` Error，导致直接中止生成。
- **方案**：在 [OpenApiCodeGenerator.cs](../../src/RestFetch.OpenApi/OpenApiCodeGenerator.cs) 中判定 `hasUsableDocument`（`Document` 非空且含 `Paths` / `Components.Schemas` / `Info.Title`）。文档可用时，将 `readResult.Diagnostic.Errors` 降级为 `RFOPEN001` **Warning**（常规构建放行，`--strict` / `Strict="true"` 仍严格拦截）；真正损坏无法解析的文档维持致命 **Error** 且不写盘。
- **回归测试**：`OpenApiUnionTests.GenerateDowngradesNonFatalOpenApiSpecLintErrorsToWarningsWhenDocumentIsUsable`。

### 1.2 路由模板占位符与 `parameters` 失配（`RF0012`）
- **现象**：OpenAI `CertificatesApi` 在路由模板中写了 `/organization/certificates/{certificate_id}` 与 `/organization/projects/{project_id}/certificates`，但在 `parameters` 中要么漏声明对应路径参数，要么将 `certificate_id` 误拼成 `cert_id`。生成出的 `[Param("cert_id")]` 会触发 `RestFetch.SourceGenerator` 的 `RF0012` 编译错误。
- **方案**：[OperationMapper.cs](../../src/RestFetch.OpenApi/OperationMapper.cs) 先从 `routeTemplate` 提取有序 `{placeholder}` 集合：
  1. 声明了 `in: path` 但未出现在 `routeTemplate` 中的孤立参数直接跳过并发 Warning；
  2. `routeTemplate` 中存在但规范漏声明的占位符自动补齐必填 `string` 类型的 `[Param("<placeholder>")]`。
- **回归测试**：`OpenApiUnionTests.GenerateSynthesizesMissingPathParamsSkipsOrphanPathParamsAndUnwrapsSingleBranchUnions`。

### 1.3 单分支 `oneOf` / `anyOf` / `allOf` 与 OpenAPI 3.1 多 Flag `JsonSchemaType`
- **现象**：
  - OpenAI 规范中存在大量仅含 1 个非空分支的 `oneOf: [X]`（如 `ThreadStreamEvent`）或 `anyOf: [T, { type: "null" }]`。
  - `Microsoft.OpenApi` 3.11.1 会将 OpenAPI 3.1 的 `type: ["string", "integer"]` 折叠进同一个 `JsonSchemaType` 位掩码（`BitOperations.PopCount((uint)coreType) > 1`），若只做 `switch (coreType)` 会落入 `default`。
- **方案**：
  - `TryUnwrapNullableUnion` 统一解包所有“恰好 1 个非空分支”的 `oneOf`/`anyOf`（有 `null` 分支则提升 `IsNullable = true`）。
  - 通过 `BitOperations.PopCount((uint)coreType) > 1` 显式拦截多 Flag 类型，优先映射为 C# 15 `union`（冲突如 `integer|number` 时降级 `JsonNode` + `RFOPEN002`）。

### 1.4 标识符、关键字与 `record` 隐式成员冲突
- **现象**：
  - `sealed record` 编译器隐式合成 `EqualityContract`、`Clone`、`ToString`、`Equals`、`GetHashCode`、`PrintMembers` 等成员，规范属性同名时触发 `CS0102` / `CS0114`；属性名与所属类名相同触发 `CS0542`。
  - C# 关键字参数若生成为 `@class`，Roslyn 中 `IParameterSymbol.Name` 返回的是剥离 `@` 后的 `"class"`，在 `RestFetch.SourceGenerator` 中拼接成局部变量/形参会引发语法错误。
  - 枚举值包含空串 `""`、`+1`/`-1`、`application/json`、`v1.0-beta` 或纯符号时无法直接作为 C# 标识符。
  - 路径/查询参数为 `uuid`、`date-time`、`date` 或枚举时，`QueryString.Serialize` / `ParamSerializer` 并不支持直接接收复杂值类型。
- **方案**：
  - `IdentifierHelper.MakeSafeMemberName` 避开所有 `record` 保留成员名及宿主类型名（追加 `Value`）。
  - `IdentifierHelper.ToCamelCase` 对 C# 关键字追加 `Param` 后缀（如 `classParam`、`protectedParam`）并保留原始 wire 别名 `[Query("protected")]`。
  - 字符串枚举通过 `[JsonStringEnumMemberName("<raw>")]` 保真原始 wire 值并对空串/纯符号生成安全名称（`Empty` / `Value`）；整数枚举支持 `x-enumNames` / `x-enum-varnames` 并保留精确数值。
  - `OperationMapper` 通过 `NormalizePathParamType` / `NormalizeQueryParamType` 将不受支持的路径/查询标量安全归一化为 `string`。
- **回归测试**：`OpenApiEdgeCaseTests.GenerateReservedRecordMembersKeywordsAndSpecialCharEnumsAreSanitized`。

### 1.5 四级命名防撞优先级、零方法重载与字节级确定性
- **现象**：
  - 规范自身可能定义名为 `OrdersApi` 或 `OrdersJsonContext` 的组件 Schema，与自动生成的 API 分组类或 `JsonSerializerContext` 同名冲突。
  - 同一 Tag 下出现重复 `operationId` 若生成同名重载，会触发 RestFetch 的 `RF0027` 重载弹性管道警告（ADR-0001 按方法名索引管道缓存）。
  - JSON/YAML 键顺序变化会导致生成代码 Git diff 抖动。
- **方案**：
  - 严格按四级优先级分配唯一类型名：`components.schemas` > `JsonSerializerContext` > API 分组类 > 匿名内联 Schema；低优先级冲突者按确定性数字后缀消歧（`OrdersApi2`、`OrdersJsonContext2`）。
  - 同组内重复方法名统一分配数字后缀（`GetOrdersAsync` / `GetOrders2Async`），做到**零同名重载**。
  - 所有字典（`paths`、`components.schemas`、`properties`、`discriminator.mapping`）与生成文件清单按 `StringComparer.Ordinal` 稳定排序，实现跨键顺序重排的**字节级确定性输出**。
- **回归测试**：`OpenApiGeneratorTests.GenerateSingleFileAndTypeCollisionsAndMethodCollisionsAreDeterministic`、`OpenApiEdgeCaseTests.GenerateOutputIsByteForByteDeterministicAcrossKeyReordering`。

### 1.6 循环引用破环、多态继承顺序（`CS0108`）与 `readOnly` / `writeOnly` 语义
- **循环引用破环**：自引用/互引用 Schema（如 `Node.parent -> Node` 或 `Union -> Pet -> Union`）通过 `_resolvingComponents` 检测回边，立即返回带正确 `IsValueType`（对象 `false`、枚举/联合 `true`）的占位 `TypeRef`，防止递归栈溢出。
- **多态继承顺序与 `CS0108`**：派生子类按字母序可能早于基类解析。通过前置阶段 `DiscoverPolymorphicHierarchies()` 预扫描全部 `discriminator` 层级，在 `ResolvePolymorphicDerivedComponent` 中强制先解析基类，并从子类中剔除判别属性与基类已声明属性，避免 `CS0108` 隐藏基类成员警告与 STJ 判别属性冲突。
- **`readOnly` / `writeOnly` 降级**：OpenAPI 常将响应专有的 `id`（`readOnly: true`）或请求专有的 `password`（`writeOnly: true`）同时列在 `required` 中；若直接生成 C# `required`，会导致构造请求体或反序列化响应体必然失败。统一降级为非 `required` 可空属性并在 XML 注释中标明 `(Read-only)` / `(Write-only)`。

### 1.7 `servers`、参数覆盖、对象型 Query、媒体类型与多状态码响应
- **相对 `servers[0].url` 与模板变量**：相对路径（如 `/api/v1`）自动拼入各方法路由模板前缀而非写入 `[BaseAddress]`；缺失 `servers` 或模板变量无默认值时省略 `[BaseAddress]` 并发 `RFOPEN006` Info。
- **组件 `$ref` 与参数覆盖**：`parameters`、`requestBodies`、`responses` 均支持 `$ref` 解引用；Operation 级参数按 `(name, in)` 覆盖 PathItem 级同名参数；Swagger 2.0 经 `Microsoft.OpenApi` 自动升级处理。
- **对象型 Query 与 Cookie 参数**：单层 `object` Query 参数自动展平为逐属性 `[Query("prop")]`；深层嵌套或无结构对象 Query 跳过并发 `RFOPEN004`；`in: cookie` 跳过并发 `RFOPEN005`（RestFetch 默认禁用隐式 Cookie 容器）。
- **媒体类型与多状态码**：匹配 `application/json` 时自动剥离 `; charset=utf-8` 参数并兼容 `*+json`（如 `application/vnd.github+json`、`application/problem+json`）；端点同时声明 `200`（带载荷）与 `204`（空响应）时自动将返回值提升为 `Task<T?>`，防止运行期 `204` 触发 `ReturnTypeException`；`ReturnApiResponse = true` 仅包装 JSON/文本端点，不破坏 `Stream` 与 SSE `IAsyncEnumerable`。
- **回归测试**：`OpenApiEdgeCaseTests.GenerateComponentRefsForParametersRequestBodiesResponsesAndPathParamOverrides`、`GenerateSwagger20DocumentUpgradesAndGeneratesCleanly`、`OpenApiPhase2Tests.GeneratePhase2ReturnApiResponseWrapsJsonAndTextButNotSse`。

---

## 二、C# 15 `union`、`System.Text.Json` 源生成与 Native AOT 踩坑

### 2.1 STJ 合成包装属性名撞车（`SYSLIB1031` → 运行期 `NotSupportedException`）
- **现象**：GitHub 规范同时存在 `repository`（含可空枚举属性 `RepositoryMergeCommitMessage?`）与 `nullable-repository`（含同名枚举 `NullableRepositoryMergeCommitMessage`）。STJ 源生成器默认将 `Nullable<RepositoryMergeCommitMessage>` 的上下文属性命名为 `NullableRepositoryMergeCommitMessage`，与后者撞车并报 `SYSLIB1031`；**更重要的是 STJ 会跳过第二个类型的元数据生成，导致运行期在零反射 AOT 模式下直接抛出 `NotSupportedException`！**
- **方案**：[OpenApiCodeGenerator.cs](../../src/RestFetch.OpenApi/OpenApiCodeGenerator.cs) 在生成 `JsonSerializerContext` 前扫描全部生成类型：凡是简单名匹配 `Nullable<ValueType>`、`List<T>`、`IReadOnlyList<T>`、`DictionaryString<T>` 的类型，自动附加显式 `[JsonSerializable(typeof(...), TypeInfoPropertyName = "<Name>Type")]`（即使在 `IncludeUnusedSchemas = false` 模式下也会为传递命中的撞车类型补齐该特性），彻底清零 `SYSLIB1031` 与运行期异常。
- **回归测试**：`OpenApiUnionTests.GenerateDisambiguatesStjNullableWrapperPropertyCollisionsWithTypeInfoPropertyName`。

### 2.2 C# 15 `union` + `JsonUnionTypeStructuralClassifier` 的 3 类硬约束（`SYSLIB1227` / 运行期 `NotSupportedException`）
- **现象与实测结论**（.NET 11.0.100，`JsonSerializerIsReflectionEnabledByDefault=false`）：
  1. **异构 JSON Token 联合**（如 `public union ScalarOrPet(string, int, bool, Pet);`）：STJ 源生成器开箱即用，零反射、零特性、零警告。
  2. **多对象无 `discriminator` 联合**（如 `public union PetOrError(Pet, ApiError);`）：默认触发 `SYSLIB1227` 并在反序列化时报错；加上 .NET 11 内置特性 `[JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]` 即可在零反射模式下按属性结构无歧义判别。
  3. **必须编译期拦截并安全降级 `JsonNode` + `RFOPEN002` 的 3 种情况**：
     - **同 JSON 标量/集合 Token 冲突**：如 `integer | number`（同为 `Number`）、`string | uuid`（同为 `String`）、`Array<A> | Array<B>`（同为 `Array`）。
     - **对象结构遮蔽**：实测 `JsonUnionTypeStructuralClassifier.ValidatePocoObjectCases` 的精确规则为——对任意两个 POCO 分支 $(A, B)$，若 $P(A) \subseteq P(B)$ 且 $R(B) \subseteq P(A)$（其中 $P$ 为可识别 JSON 属性名集合，$R$ 为 `required` 属性集合），则 $B$ 完全遮蔽 $A$，构造 `JsonTypeInfo` 时直接抛 `NotSupportedException`；同时若任一对象分支含 `[JsonExtensionData]` 或为 `Dictionary<string, T>`，也无法与另一对象区分。
     - **带 `[JsonConverter]` 的字符串枚举**（GitHub `GistsCreateRequest.public: oneOf [bool, enum["true","false"]]`）：STJ 分析器无法静态限定带自定义 `JsonConverter`（含 `JsonStringEnumConverter<T>`）的 JSON Token 类型，会触发 `SYSLIB1227`；整型枚举（无自定义 Converter）则可安全归类为 `Number`。
- **方案**：[SchemaResolver.cs](../../src/RestFetch.OpenApi/SchemaResolver.cs) 的 `TryValidateUnionCases` + `HasStructuralShadowing` 在代码生成期精确镜像 STJ 的运行时判别定理，满足条件才发射 C# 15 `union`，否则输出带具体原因的 `RFOPEN002` 并降级为 `JsonNode`。
- **回归测试**：`OpenApiUnionTests.GenerateMapsUntaggedUnionsAndMultiTypeSchemasToCSharp15Unions`、`GenerateFallsBackToJsonNodeWithRFOPEN002ForAmbiguousOrShadowedUnions`、`GenerateFallsBackToJsonNodeForUnionContainingStringEnum`。

### 2.3 多态重复 Discriminator 值（`SYSLIB1242`）
- **现象**：OpenAI Responses API 的 `Item` 在同一 `oneOf + discriminator(type)` 下同时包含 `InputMessage`（`type: "message"`）与 `OutputMessage`（`type: "message"`）。发射两个 `[JsonDerivedType(..., "message")]` 会触发 `SYSLIB1242` 并在运行期抛异常。
- **方案**：`SchemaResolver.DiscoverPolymorphicHierarchies()` 增加判别值去重校验；存在重复判别值时放弃 `[JsonPolymorphic]`，自动落入 C# 15 `union`（结构判别）或 `JsonNode` + `RFOPEN002`。
- **回归测试**：`OpenApiUnionTests.GenerateRejectsDuplicatePolymorphicDiscriminatorValuesAndAvoidsSyslib1242`。

### 2.4 `typeof(List<T?>)` NRT 错误（`CS8639`）
- **现象**：`[JsonSerializable(typeof(List<Pet?>))]` 在开启 NRT 时因引用类型 `?` 不能出现在 `typeof(...)` 中而报 `CS8639`（值类型 `typeof(int?)` 则合法）。
- **方案**：`TypeRef` 区分 `RenderType()` 与 `RenderTypeForTypeof()`，在 `typeof(...)` 渲染中仅保留值类型的 `?`，剥离引用类型的 `?`。

### 2.5 `RestFetch.Core` 默认 AOT vs 反射 `JsonSerializerOptions` 与裁剪边界
- **踩坑点**：
  1. 在静态字段上标注 `[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(JsonSerializer))]` 会迫使 ILLink 在所有 Native AOT 应用中保留 `JsonSerializer` 的完整反射树，且静态构造会提前分配 `JavaScriptEncoder` 与 12 个 Converter。
  2. `JsonSerializerOptions.Encoder` **运行期完全支持源生成与 Native AOT**（仅 `[JsonSourceGenerationOptions]` 特性语法不支持 `Encoder` 属性）；若不在 AOT 默认选项中设置 CJK `Encoder`，中文字符会被转义为 `\u4E2D\u6587`。
  3. 当默认选项从单个 `DefaultOptions` 拆分为 `RequestBodySerializer.DefaultAotOptions` 与 `ResponseBodyDeserializer.DefaultAotOptions` 后，`JsonOptionsCache` 必须分别为二者维护单层 `ConditionalWeakTable<JsonSerializerContext, JsonSerializerOptions>` 快速路径，避免 80% 热路径退化为双层 CWT 查找。
- **方案**：移除 `[DynamicDependency]`，将反射配置收敛到嵌套类 `ReflectionDefaults` 并以 `JsonSerializer.IsReflectionEnabledByDefault`（裁剪期常量开关）保护，使其在 Native AOT 中被完全死代码消除；[JsonOptionsCache.cs](../../src/RestFetch.Core/JsonOptionsCache.cs) 提供 `GetForDefaultSerializer` / `GetForDefaultDeserializer` 单层快速路径。

---

## 三、`RestFetch.SourceGenerator` 协同与 C# 15 语法陷阱

### 3.1 手写 `partial class FooApi;` 伴随文件排在首位导致 API 组被静默跳过
- **现象**：用户按推荐做法在手写文件 `ReposApi.Custom.cs` 中添加 `[Header("User-Agent", ...)] public sealed partial class ReposApi;`（未重复写 `: IRestFetchApi<ReposApi>`）。当该文件在编译列表里排在生成文件 `ReposApi.RestFetch.g.cs` 之前时，`IsCandidateType` 跳过无 `BaseList` 的手写声明，而 `Extract` 处理生成声明时又检查 `typeSymbol.DeclaringSyntaxReferences.FirstOrDefault()`，命中了手写声明从而直接返回 `null`——整个 API 组被静默跳过，导致 `CS8795` / `CS0535`。
- **方案**：[ModelExtractor.cs](../../src/RestFetch.SourceGenerator/ModelExtractor.cs) 改为查找 `DeclaringSyntaxReferences` 中**第一个带 `BaseList` 的候选声明**作为唯一提取锚点。
- **回归测试**：`OpenApiUnionTests.GeneratedCSharp15UnionsCompileCleanlyWithRestFetchSourceGenerator`（刻意将无基类的 `ItemsApi.Custom.cs` 置于语法树首位）。

### 3.2 `[Body]` 抽象类型 `RF0010` 放行多态基类与 `JsonNode`
- **现象**：`RF0010` 原先一刀切禁止所有 `abstract class` 作为 `[Body]`，误杀了带 `[JsonPolymorphic]` / `[JsonConverter]` 的多态基类以及 STJ 原生支持的抽象 DOM 类型 `System.Text.Json.Nodes.JsonNode`（GitHub 全量规范中触发了 40 处 `RF0010`）。
- **方案**：`ModelExtractor.HasJsonPolymorphicOrConverterAttribute` 放行 `System.Text.Json.Nodes.JsonNode`（及其子类）以及标注了 `[JsonPolymorphic]`、`[JsonDerivedType]`、`[JsonConverter]` 的类型。

### 3.3 可空值类型 `[Body] TUnion?` 与 C# 15 `union` 模式匹配二次拆包大坑
- **现象**：
  1. 可选的 C# 15 `union?` 请求体（值类型 `Nullable<TUnion>`）在生成代码 `if (body is not null) { Serialize<TUnion>(body, ...); }` 中，由于 `is not null` 不拆包 `Nullable<T>`，触发 `CS1503`，并进一步导致外层 Polly `ExecuteAsync(async (__pollyCtx) => ...)` 重载推导错选 `CancellationToken` 重载，级联出大量 `CS1061`。
  2. **更隐蔽的 C# 15 陷阱**：若改成 `if (body is { } __bodyVal)`，在 C# 15 中对 `Nullable<TUnion>` 做 `{ }` 模式匹配不仅会拆掉 `Nullable<T>`，还会**继续拆包 `union.Value`**，把 `__bodyVal` 推导成 `object` 而非 `TUnion`！
- **方案**：`BodyParamSpec` 显式区分 `IsNullableValueType`；在 [MethodEmitter.cs](../../src/RestFetch.SourceGenerator/MethodEmitter.cs) 中对可空值类型统一发射 `if (body.HasValue) { ... Serialize<T>(body.Value, ...); }`，对引用类型保持 `if (body is not null)`。

---

## 四、ZString、MSBuild、Native AOT 打包与跨平台 CI 踩坑

### 4.1 `ZString.CreateStringBuilder(true)` 嵌套崩溃
- **现象**：`CreateStringBuilder(notNested: true)` 使用 `[ThreadStatic]` 单槽缓冲区，在 OpenAPI 代码发射存在嵌套拼接（如方法发射内部调用属性文档或字符串转义拼接）时直接抛出 `NestedStringBuilderCreationException`。
- **方案**：在可能存在嵌套调用的代码生成路径中统一使用基于 `ArrayPool` 的 `ZString.CreateStringBuilder()`（默认 `notNested: false`）。

### 4.2 MSBuild Task NuGet 打包与增量构建
- **Task 依赖隔离**：`Microsoft.Build.Framework` 与 `Microsoft.Build.Utilities.Core` 必须声明 `PrivateAssets="all" ExcludeAssets="runtime"`（同时升级至 `18.12.2` 消除 `17.12.6` 的 `NU1903` 漏洞告警）。
- **消除 `NU5100`**：Task 程序集及其私有运行时依赖（`Microsoft.OpenApi.dll`、`SharpYaml.dll`、`ZString.dll` 等）必须打包到 `build/tasks/net11.0/` 而非顶层 `tasks/`；通过 `DependsOnTargets="ResolvePackageAssets"` 收集 `@(RuntimeCopyLocalItems)` 动态打包，无需在 `.csproj` 中硬编码 NuGet 缓存版本号。
- **零重编增量构建**：Target 通过 `Inputs`（规范文件 + `.csproj`）与 `Outputs`（确定性 Manifest 文件）控制跳过；Task 写盘前对比内容，内容未变则保留文件 mtime，避免触发后续无谓的 `CoreCompile`；产物全部注册进 `@(FileWrites)` 保证 `dotnet clean` 清理干净，输入注册进 `@(UpToDateCheckInput)` 适配 Visual Studio FUTDC。
- **`GeneratedFiles/**` 重复编译与 `MSB5029`**：`RestFetch.OpenApi.Cli.csproj` 引入 STJ `RfapiConfigJsonContext` 后，原先 Debug 硬编码的 `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` 导致二次构建报 `CS0102`/`CS0579`；移除硬编码并用字面量 `<Compile Remove="GeneratedFiles/**" />`（不要用可能为空的 `$(CompilerGeneratedFilesOutputPath)/**`，否则触发 `MSB5029`）。

### 4.3 .NET 11 RID 专属 Native AOT Tool 打包与跨平台 CI
- **`NU5017` 符号包冲突**：RID 指针工具包不包含可打包的源码符号，`RestFetch.OpenApi.Cli.csproj` 需显式设 `<IncludeSymbols>false</IncludeSymbols>`，并对 `PublishAot` / `PublishTrimmed` 加上 `Condition="'$(RuntimeIdentifier)' != 'any'"` 保护便携回退包。
- **NuGet 推送顺序**：`.NET 11` RID 专属工具包必须**先推送所有 RID 子包（`win-x64` / `osx-arm64` / `linux-x64` / `linux-arm64` / `any`），最后推送顶层指针包 `RestFetch.OpenApi.Cli.<version>.nupkg`**，否则索引校验失败。
- **跨平台脚本与测试细节**：
  - `lint.yml` 对全库执行 `dotnet publish -c Release` 时，因 `RestFetch.OpenApi.Cli` 开启了 `PublishAot=true`，在不装 AOT 链接器工具链的通用 lint 任务中会失败；改为在 `lint.yml` 对 `RestFetch.OpenApi.Cli` 走 `dotnet build -c Release`，将完整 4 平台 Native AOT 打包与实装验证交给专属 `openapi-cli.yml`。
  - macOS 默认 Bash 3.2 开启 `set -u` 时展开空数组 `${ARR[@]}` 会报 unbound variable，改用始终非空的 `BASE_ARGS=(pack ...)`。
  - `Nuget.Config` 不能硬编码 Windows 路径 `C:\Program Files (x86)\Microsoft SDKs\NuGetPackages\`，否则 macOS/Linux 上触发 `NU1301`。
  - Linux CI 上 `CancellationTokenSource.CancelAfter` 粗粒度定时器与 `Stopwatch.GetTimestamp()` 存在毫秒级偏差，在 `TotalTimeout` 判定中补充检查 `(__totalCts is not null && __totalCts.IsCancellationRequested)` 消除偶发失败。
  - 在锁定模式仓库中执行带 `-r <rid> -p:RestoreLockedMode=false` 的本地 AOT 发布冒烟后，记得还原 `packages.lock.json` 并用 `dotnet restore -p:Configuration=Release` 校验全方案锁定干净。

### 4.4 `rfapi` CLI 细节与测试避坑
- **`--clean` 失败保护**：解析失败（`RFOPEN001` Error）时直接返回退出码 `1`，**绝不触发 `--clean` 清理旧 `*.RestFetch.g.cs`**，避免损坏规范误删项目原有可用代码；同时 `--clean` 只匹配 `*.RestFetch.g.cs`，绝不触碰用户手写的 `partial` 文件。
- **Spinner 重定向保护**：`Kurukuru` Spinner 在 stdout 重定向（CI、管道或进程内单测）下会污染输出或报错，统一按 `!noSpinner && !Console.IsOutputRedirected` 决定是否启用。
- **动态 `--version` 截断 SourceLink 元数据**：`AssemblyInformationalVersionAttribute` 在 Release/SourceLink 构建下形如 `0.1.0+abcdef123`，`ResolveToolVersion()` 需截断 `+` 之后部分，保证 `rfapi --version` 输出干净 SemVer。
- **跨平台集成测试**：远程 `-H|--header` 测试使用 `TcpListener(IPAddress.Loopback, 0)` 替代 `HttpListener`，彻底避开 Windows URL ACL 权限与 Linux/macOS CI 端口冲突；MSBuild Task 单测中用 `using MsBuildTaskItem = Microsoft.Build.Utilities.TaskItem;` 消歧 `System.Threading.Tasks.Task`（`CS0104`）。
