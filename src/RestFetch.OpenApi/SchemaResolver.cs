using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.OpenApi;

namespace RestFetch.OpenApi;

internal sealed class SchemaResolver {
	private sealed record PolymorphicDerivedEntry(string ComponentKey, string DiscriminatorValue);

	private sealed record PolymorphicBaseInfo(
		string DiscriminatorPropertyName,
		ImmutableArray<PolymorphicDerivedEntry> Derived);

	private sealed record FlattenedObjectSpec(
		Dictionary<string, IOpenApiSchema> Properties,
		HashSet<string> Required,
		bool HasExtensionData,
		string? Description);

	private readonly OpenApiDocument _document;
	private readonly OpenApiGeneratorOptions _options;
	private readonly UniqueNameAllocator _typeNames;
	private readonly List<OpenApiDiagnostic> _diagnostics;

	private readonly Dictionary<string, string> _componentSchemaNames = new(StringComparer.Ordinal);
	private readonly Dictionary<string, TypeRef> _componentTypeRefs = new(StringComparer.Ordinal);
	private readonly HashSet<string> _resolvingComponents = new(StringComparer.Ordinal);
	private readonly Dictionary<string, PolymorphicBaseInfo> _polymorphicBases = new(StringComparer.Ordinal);
	private readonly Dictionary<string, (string BaseKey, string DiscriminatorPropertyName)> _derivedToBase = new(StringComparer.Ordinal);
	private readonly Dictionary<string, ObjectModel> _objects = new(StringComparer.Ordinal);
	private readonly Dictionary<string, EnumModel> _enums = new(StringComparer.Ordinal);
	private readonly Dictionary<string, UnionModel> _unions = new(StringComparer.Ordinal);
	private readonly SortedSet<string> _jsonSerializableTypes = new(StringComparer.Ordinal);

	public SchemaResolver(
		OpenApiDocument document,
		OpenApiGeneratorOptions options,
		UniqueNameAllocator typeNames,
		List<OpenApiDiagnostic> diagnostics) {
		_document = document;
		_options = options;
		_typeNames = typeNames;
		_diagnostics = diagnostics;
	}

	/// <summary>
	/// 阶段 1 (Q14): 优先为 components.schemas 中的显式命名 Schema 保留 C# 类型名，确保最高防撞优先级。
	/// </summary>
	public void ReserveComponentSchemaNames() {
		if (_document.Components?.Schemas is not { Count: > 0 } schemas) {
			return;
		}

		foreach (var key in schemas.Keys.OrderBy(static k => k, StringComparer.Ordinal)) {
			var desired = IdentifierHelper.MakeSafeTypeName(key);
			var allocated = _typeNames.Allocate(desired);
			_componentSchemaNames[key] = allocated;
		}
	}

	/// <summary>
	/// 预扫描 components.schemas 中的 discriminator 多态层级（oneOf/anyOf 或 allOf 继承），
	/// 以便子类无论解析先后都能正确继承抽象基 record 并剔除冲突的判别属性。
	/// </summary>
	public void DiscoverPolymorphicHierarchies() {
		if (_document.Components?.Schemas is not { Count: > 0 } schemas) {
			return;
		}

		foreach (var baseKey in schemas.Keys.OrderBy(static k => k, StringComparer.Ordinal)) {
			var schema = schemas[baseKey];
			var disc = schema.Discriminator;
			if (disc is null || string.IsNullOrWhiteSpace(disc.PropertyName)) {
				continue;
			}

			var propName = disc.PropertyName;
			var subToWire = new Dictionary<string, string>(StringComparer.Ordinal);
			var hasUnion = schema.OneOf is { Count: > 0 } || schema.AnyOf is { Count: > 0 };

			// 1. 显式 discriminator.mapping
			if (disc.Mapping is { Count: > 0 }) {
				foreach (var (wireValue, targetRef) in disc.Mapping.OrderBy(static kv => kv.Key, StringComparer.Ordinal)) {
					var subKey = targetRef.Reference.Id;
					if (!string.IsNullOrEmpty(subKey)
						&& !string.Equals(subKey, baseKey, StringComparison.Ordinal)
						&& schemas.ContainsKey(subKey)
						&& !subToWire.ContainsKey(subKey)) {
						subToWire[subKey] = wireValue;
					}
				}
			}

			// 2. oneOf / anyOf 分支检查与隐式映射
			if (hasUnion) {
				var branches = schema.OneOf is { Count: > 0 } ? schema.OneOf : schema.AnyOf!;
				var allBranchesValid = true;
				foreach (var branch in branches) {
					if (branch.Type == JsonSchemaType.Null) {
						continue;
					}

					if (branch is not OpenApiSchemaReference { Reference.Id: { Length: > 0 } subKey }
						|| string.Equals(subKey, baseKey, StringComparison.Ordinal)
						|| !schemas.TryGetValue(subKey, out var subSchema)
						|| !IsObjectOrAllOfObject(subSchema)) {
						allBranchesValid = false;
						break;
					}

					if (!subToWire.ContainsKey(subKey)) {
						subToWire[subKey] = TryExtractDiscriminatorValueFromSubtype(subSchema, propName) ?? subKey;
					}
				}

				if (!allBranchesValid) {
					continue;
				}
			} else {
				// 3. OpenAPI 3.0 经典 allOf 继承模式: 其他组件通过 allOf 引用此 baseKey
				foreach (var candidateKey in schemas.Keys.OrderBy(static k => k, StringComparer.Ordinal)) {
					if (string.Equals(candidateKey, baseKey, StringComparison.Ordinal)) {
						continue;
					}

					var candidateSchema = schemas[candidateKey];
					if (HasDirectAllOfRefTo(candidateSchema, baseKey) && !subToWire.ContainsKey(candidateKey)) {
						subToWire[candidateKey] = TryExtractDiscriminatorValueFromSubtype(candidateSchema, propName) ?? candidateKey;
					}
				}
			}

			if (subToWire.Count == 0) {
				continue;
			}

			// 校验单继承约束、对象兼容性与判别值唯一性（STJ SYSLIB1242 要求每个派生类型判别值唯一）
			var validHierarchy = true;
			var seenDiscriminators = new HashSet<string>(StringComparer.Ordinal);
			foreach (var (subKey, wireVal) in subToWire) {
				if (!seenDiscriminators.Add(wireVal)
					|| _derivedToBase.ContainsKey(subKey)
					|| _polymorphicBases.ContainsKey(subKey)
					|| !schemas.TryGetValue(subKey, out var subSchema)
					|| !IsObjectOrAllOfObject(subSchema)) {
					validHierarchy = false;
					break;
				}
			}

			if (!validHierarchy) {
				continue;
			}

			var derived = subToWire
				.OrderBy(static kv => kv.Value, StringComparer.Ordinal)
				.ThenBy(static kv => kv.Key, StringComparer.Ordinal)
				.Select(static kv => new PolymorphicDerivedEntry(kv.Key, kv.Value))
				.ToImmutableArray();

			_polymorphicBases[baseKey] = new PolymorphicBaseInfo(propName, derived);
			foreach (var entry in derived) {
				_derivedToBase[entry.ComponentKey] = (baseKey, propName);
			}
		}
	}

	/// <summary>
	/// 阶段 2 (Q16): 若 IncludeUnusedSchemas 为 true，解析所有 components.schemas 并注册至 JsonSerializerContext。
	/// </summary>
	public void ResolveAllComponentSchemas() {
		if (!_options.IncludeUnusedSchemas || _document.Components?.Schemas is not { Count: > 0 } schemas) {
			return;
		}

		foreach (var key in schemas.Keys.OrderBy(static k => k, StringComparer.Ordinal)) {
			var typeRef = ResolveComponentSchema(key);
			RegisterJsonType(typeRef);
		}
	}

	public void RegisterJsonType(TypeRef typeRef) {
		switch (typeRef.Kind) {
			case TypeRefKind.Primitive:
			case TypeRefKind.NamedObject:
			case TypeRefKind.NamedEnum:
			case TypeRefKind.NamedUnion:
			case TypeRefKind.Array:
			case TypeRefKind.Dictionary:
			case TypeRefKind.ByteArray:
			case TypeRefKind.JsonNode:
				_jsonSerializableTypes.Add(typeRef.GetRootTypeofName());
				break;
		}
	}

	public TypeRef ResolveSchema(IOpenApiSchema? schema, string suggestedName, string location, bool allowStreamBinary = false) {
		if (schema is null) {
			return CreateJsonNodeRef(isNullable: true);
		}

		// 1. 组件 $ref 引用
		if (schema is OpenApiSchemaReference schemaRef) {
			var refId = schemaRef.Reference.Id;
			var refNullable = HasNullType(schemaRef);
			if (!string.IsNullOrEmpty(refId) && _componentSchemaNames.ContainsKey(refId)) {
				var resolved = ResolveComponentSchema(refId);
				return refNullable ? resolved.WithNullable(true) : resolved;
			}

			if (schemaRef.Target is not null) {
				var targetResolved = ResolveInlineSchema(schemaRef.Target, suggestedName, location, allowStreamBinary);
				return refNullable ? targetResolved.WithNullable(true) : targetResolved;
			}

			_diagnostics.Add(new(
				OpenApiDiagnosticCodes.SchemaFallbackToJsonNode,
				OpenApiDiagnosticSeverity.Warning,
				location,
				$"Unresolved schema reference '{refId ?? "<null>"}'; falling back to JsonNode."));
			return CreateJsonNodeRef(isNullable: true);
		}

		return ResolveInlineSchema(schema, suggestedName, location, allowStreamBinary);
	}

	private TypeRef ResolveComponentSchema(string componentKey) {
		if (_componentTypeRefs.TryGetValue(componentKey, out var cached)) {
			return cached;
		}

		var typeName = _componentSchemaNames[componentKey];
		var fqn = FormatTypeFqn(typeName);
		var schema = _document.Components!.Schemas![componentKey];

		// 循环引用破环：先返回占位对象/枚举/联合引用
		if (!_resolvingComponents.Add(componentKey)) {
			if (IsPotentialUnionSchema(schema, componentKey)) {
				return new TypeRef(
					TypeRefKind.NamedUnion,
					fqn,
					IsValueType: true,
					IsNullable: HasNullType(schema));
			}

			var isEnum = schema.Enum is { Count: > 0 } && !IsObjectSchema(schema);
			return new TypeRef(
				isEnum ? TypeRefKind.NamedEnum : TypeRefKind.NamedObject,
				fqn,
				IsValueType: isEnum,
				IsNullable: HasNullType(schema));
		}

		try {
			TypeRef resolved;
			if (_polymorphicBases.TryGetValue(componentKey, out var polyBase)) {
				resolved = ResolvePolymorphicBaseComponent(componentKey, typeName, schema, polyBase);
			} else if (_derivedToBase.TryGetValue(componentKey, out var derivedInfo)) {
				resolved = ResolvePolymorphicDerivedComponent(componentKey, typeName, schema, derivedInfo.BaseKey, derivedInfo.DiscriminatorPropertyName);
			} else {
				resolved = ResolveNamedOrInline(schema, typeName, $"components.schemas.{componentKey}", isExplicitComponent: true);
			}

			_componentTypeRefs[componentKey] = resolved;
			return resolved;
		} finally {
			_resolvingComponents.Remove(componentKey);
		}
	}

	private TypeRef ResolvePolymorphicBaseComponent(
		string baseKey,
		string typeName,
		IOpenApiSchema schema,
		PolymorphicBaseInfo polyBase) {
		var fqn = FormatTypeFqn(typeName);
		var location = $"components.schemas.{baseKey}";
		var isNullable = HasNullType(schema)
			|| (schema.OneOf is { Count: > 0 } oneOf && oneOf.Any(static b => b.Type == JsonSchemaType.Null))
			|| (schema.AnyOf is { Count: > 0 } anyOf && anyOf.Any(static b => b.Type == JsonSchemaType.Null));

		var derivedRefs = ImmutableArray.CreateBuilder<PolymorphicSubtype>(polyBase.Derived.Length);
		foreach (var entry in polyBase.Derived) {
			var subTypeName = _componentSchemaNames[entry.ComponentKey];
			derivedRefs.Add(new PolymorphicSubtype(FormatTypeFqn(subTypeName), entry.DiscriminatorValue));
		}

		// 基类自身的属性（若为 allOf/object 则收集属性，同时剔除 discriminator 属性以防 STJ 运行时冲突）
		FlattenedObjectSpec? baseSpec = null;
		if (schema.AllOf is { Count: > 0 }) {
			TryFlattenAllOfObject(schema, skipComponentKey: null, out baseSpec);
		}

		var props = baseSpec?.Properties ?? (schema.Properties is not null
			? new Dictionary<string, IOpenApiSchema>(schema.Properties, StringComparer.Ordinal)
			: new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal));
		var reqSet = baseSpec?.Required ?? (schema.Required is not null
			? new HashSet<string>(schema.Required, StringComparer.Ordinal)
			: new HashSet<string>(StringComparer.Ordinal));
		var hasExtData = baseSpec?.HasExtensionData ?? (schema.AdditionalProperties is not null);

		// 剔除与 [JsonPolymorphic(TypeDiscriminatorPropertyName = ...)] 冲突的判别属性
		props.Remove(polyBase.DiscriminatorPropertyName);

		BuildObjectCore(
			objName: typeName,
			description: schema.Description ?? baseSpec?.Description,
			properties: props,
			requiredSet: reqSet,
			location: location,
			hasExtensionData: hasExtData,
			isAbstract: true,
			baseTypeFqn: null,
			discriminatorPropertyName: polyBase.DiscriminatorPropertyName,
			derivedTypes: derivedRefs.ToImmutable(),
			reservedBaseMemberNames: null);

		var baseTypeRef = new TypeRef(TypeRefKind.NamedObject, fqn, IsValueType: false, IsNullable: isNullable);
		_componentTypeRefs[baseKey] = baseTypeRef;
		RegisterJsonType(baseTypeRef);

		// 确保所有派生子类也已解析并注册至 JsonSerializerContext
		foreach (var entry in polyBase.Derived) {
			var subRef = ResolveComponentSchema(entry.ComponentKey);
			RegisterJsonType(subRef);
		}

		return baseTypeRef;
	}

	private TypeRef ResolvePolymorphicDerivedComponent(
		string subKey,
		string typeName,
		IOpenApiSchema schema,
		string baseKey,
		string discriminatorPropertyName) {
		var fqn = FormatTypeFqn(typeName);
		var location = $"components.schemas.{subKey}";

		// 先确保基类已解析，以便过滤已声明的基类属性并防止 C# CS0108 隐藏警告
		var baseTypeName = _componentSchemaNames[baseKey];
		if (!_objects.ContainsKey(baseTypeName)) {
			ResolveComponentSchema(baseKey);
		}

		HashSet<string>? baseJsonNames = null;
		HashSet<string>? baseCSharpNames = null;
		if (_objects.TryGetValue(baseTypeName, out var baseModel)) {
			baseJsonNames = new HashSet<string>(StringComparer.Ordinal);
			baseCSharpNames = new HashSet<string>(StringComparer.Ordinal);
			foreach (var bp in baseModel.Properties) {
				baseJsonNames.Add(bp.JsonName);
				baseCSharpNames.Add(bp.CSharpName);
			}
		}

		FlattenedObjectSpec? flattened;
		if (schema.AllOf is { Count: > 0 }) {
			if (!TryFlattenAllOfObject(schema, skipComponentKey: baseKey, out flattened)) {
				flattened = new FlattenedObjectSpec(
					schema.Properties is not null
						? new Dictionary<string, IOpenApiSchema>(schema.Properties, StringComparer.Ordinal)
						: new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal),
					schema.Required is not null
						? new HashSet<string>(schema.Required, StringComparer.Ordinal)
						: new HashSet<string>(StringComparer.Ordinal),
					schema.AdditionalProperties is not null,
					schema.Description);
			}
		} else {
			flattened = new FlattenedObjectSpec(
				schema.Properties is not null
					? new Dictionary<string, IOpenApiSchema>(schema.Properties, StringComparer.Ordinal)
					: new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal),
				schema.Required is not null
					? new HashSet<string>(schema.Required, StringComparer.Ordinal)
					: new HashSet<string>(StringComparer.Ordinal),
				schema.AdditionalProperties is not null,
				schema.Description);
		}

		flattened!.Properties.Remove(discriminatorPropertyName);
		if (baseJsonNames is not null) {
			foreach (var existing in baseJsonNames) {
				flattened.Properties.Remove(existing);
			}
		}

		BuildObjectCore(
			objName: typeName,
			description: schema.Description ?? flattened.Description,
			properties: flattened.Properties,
			requiredSet: flattened.Required,
			location: location,
			hasExtensionData: flattened.HasExtensionData,
			isAbstract: false,
			baseTypeFqn: FormatTypeFqn(baseTypeName),
			discriminatorPropertyName: null,
			derivedTypes: default,
			reservedBaseMemberNames: baseCSharpNames);

		return new TypeRef(TypeRefKind.NamedObject, fqn, IsValueType: false, IsNullable: HasNullType(schema));
	}

	private TypeRef ResolveInlineSchema(IOpenApiSchema schema, string suggestedName, string location, bool allowStreamBinary) {
		return ResolveNamedOrInline(schema, suggestedName, location, isExplicitComponent: false, allowStreamBinary);
	}

	private TypeRef ResolveNamedOrInline(
		IOpenApiSchema schema,
		string typeNameHint,
		string location,
		bool isExplicitComponent,
		bool allowStreamBinary = false) {
		var isNullable = HasNullType(schema);

		// 0. 组合 Schema 处理 (allOf / oneOf / anyOf)
		if (schema.OneOf is { Count: > 0 } || schema.AnyOf is { Count: > 0 }) {
			// OpenAPI 3.1: anyOf/oneOf: [T, { type: null }] 可空联合解包
			if (TryUnwrapNullableUnion(schema, out var unwrapped, out var isNullUnion)) {
				var inner = ResolveSchema(unwrapped, typeNameHint, location, allowStreamBinary);
				return isNullUnion || isNullable ? inner.WithNullable(true) : inner;
			}

			// C# 15 union: 无 discriminator 的 oneOf / anyOf 强类型联合
			if (_options.UseCSharp15Unions) {
				if (TryResolveCompositeUnion(schema, typeNameHint, location, isExplicitComponent, isNullable, out var unionRef, out var fallbackReason)) {
					return unionRef!;
				}

				if (!string.IsNullOrEmpty(fallbackReason)) {
					_diagnostics.Add(new(
						OpenApiDiagnosticCodes.SchemaFallbackToJsonNode,
						OpenApiDiagnosticSeverity.Warning,
						location,
						$"Composite schema (oneOf/anyOf without discriminator) could not be mapped to a C# 15 union ({fallbackReason}); falling back to JsonNode."));
					return CreateJsonNodeRef(isNullable: isNullable);
				}
			}

			_diagnostics.Add(new(
				OpenApiDiagnosticCodes.SchemaFallbackToJsonNode,
				OpenApiDiagnosticSeverity.Warning,
				location,
				"Composite schema (oneOf/anyOf without mappable discriminator) is not statically mapped; falling back to JsonNode."));
			return CreateJsonNodeRef(isNullable: isNullable);
		}

		if (schema.AllOf is { Count: > 0 } allOfList) {
			// 单个 allOf 包装 $ref（无额外自身属性且非显式组件）直接透传目标类型
			if (!isExplicitComponent
				&& allOfList.Count == 1
				&& (schema.Properties is null || schema.Properties.Count == 0)
				&& schema.AdditionalProperties is null) {
				var inner = ResolveSchema(allOfList[0], typeNameHint, location, allowStreamBinary);
				return isNullable ? inner.WithNullable(true) : inner;
			}

			// Phase 2A: 展平对象 allOf 组合为单一 sealed record
			if (TryFlattenAllOfObject(schema, skipComponentKey: null, out var flattened)
				&& (isExplicitComponent || flattened!.Properties.Count > 0 || flattened.HasExtensionData)) {
				var objName = isExplicitComponent
					? typeNameHint
					: _typeNames.Allocate(IdentifierHelper.MakeSafeTypeName(typeNameHint, "Model"));
				BuildObjectCore(
					objName: objName,
					description: schema.Description ?? flattened!.Description,
					properties: flattened!.Properties,
					requiredSet: flattened.Required,
					location: location,
					hasExtensionData: flattened.HasExtensionData,
					isAbstract: false,
					baseTypeFqn: null,
					discriminatorPropertyName: null,
					derivedTypes: default,
					reservedBaseMemberNames: null);
				return new TypeRef(TypeRefKind.NamedObject, FormatTypeFqn(objName), IsValueType: false, IsNullable: isNullable);
			}

			_diagnostics.Add(new(
				OpenApiDiagnosticCodes.SchemaFallbackToJsonNode,
				OpenApiDiagnosticSeverity.Warning,
				location,
				"Composite allOf schema contains non-object or unresolvable branches; falling back to JsonNode."));
			return CreateJsonNodeRef(isNullable: isNullable);
		}

		var coreType = GetCoreSchemaType(schema);

		// OpenAPI 3.1 多类型联合 (如 type: ["string", "integer"]) -> 优先映射为 C# 15 union，冲突时降级 JsonNode + RFOPEN002
		if (BitOperations.PopCount((uint)coreType) > 1) {
			if (_options.UseCSharp15Unions) {
				if (TryResolveMultiTypeUnion(schema, coreType, typeNameHint, location, isExplicitComponent, isNullable, out var multiUnionRef, out var multiFallbackReason)) {
					return multiUnionRef!;
				}

				if (!string.IsNullOrEmpty(multiFallbackReason)) {
					_diagnostics.Add(new(
						OpenApiDiagnosticCodes.SchemaFallbackToJsonNode,
						OpenApiDiagnosticSeverity.Warning,
						location,
						$"Multi-type schema '{coreType}' could not be mapped to a C# 15 union ({multiFallbackReason}); falling back to JsonNode."));
					return CreateJsonNodeRef(isNullable: isNullable);
				}
			}

			_diagnostics.Add(new(
				OpenApiDiagnosticCodes.SchemaFallbackToJsonNode,
				OpenApiDiagnosticSeverity.Warning,
				location,
				$"Multi-type schema '{coreType}' is not statically mapped; falling back to JsonNode."));
			return CreateJsonNodeRef(isNullable: isNullable);
		}

		// 1. 枚举 (string 或 integer)
		if (schema.Enum is { Count: > 0 } enumValues && (coreType is JsonSchemaType.String or JsonSchemaType.Integer || coreType == 0)) {
			var isIntEnum = coreType == JsonSchemaType.Integer
				|| (coreType == 0 && enumValues.All(static v => v is JsonValue jv && jv.TryGetValue<long>(out _)));
			var enumName = isExplicitComponent
				? typeNameHint
				: _typeNames.Allocate(IdentifierHelper.MakeSafeTypeName(typeNameHint, "Enum"));
			BuildEnum(enumName, schema, isIntEnum);
			return new TypeRef(TypeRefKind.NamedEnum, FormatTypeFqn(enumName), IsValueType: true, IsNullable: isNullable);
		}

		// 2. 数组
		if (coreType == JsonSchemaType.Array || schema.Items is not null) {
			var elemRef = ResolveSchema(schema.Items, typeNameHint + "Item", location + ".items");
			var elemTypeStr = elemRef.RenderType();
			var elemTypeofStr = elemRef.RenderTypeForTypeof();
			var colType = _options.UseImmutableCollections
				? $"global::System.Collections.Generic.IReadOnlyList<{elemTypeStr}>"
				: $"global::System.Collections.Generic.List<{elemTypeStr}>";
			var typeofColType = _options.UseImmutableCollections
				? $"global::System.Collections.Generic.IReadOnlyList<{elemTypeofStr}>"
				: $"global::System.Collections.Generic.List<{elemTypeofStr}>";
			return new TypeRef(TypeRefKind.Array, colType, IsValueType: false, IsNullable: isNullable, ElementType: elemRef, TypeofTypeName: typeofColType);
		}

		// 3. 对象 / 字典
		if (IsObjectSchema(schema)) {
			var hasProps = schema.Properties is { Count: > 0 };
			var hasExplicitAdditionalProps = schema.AdditionalProperties is not null;

			// 仅 additionalProperties 无 properties -> Dictionary<string, T> (Q13)
			if (!hasProps && hasExplicitAdditionalProps) {
				var valRef = ResolveSchema(schema.AdditionalProperties, typeNameHint + "Value", location + ".additionalProperties");
				var dictType = $"global::System.Collections.Generic.Dictionary<string, {valRef.RenderType()}>";
				var typeofDictType = $"global::System.Collections.Generic.Dictionary<string, {valRef.RenderTypeForTypeof()}>";
				return new TypeRef(TypeRefKind.Dictionary, dictType, IsValueType: false, IsNullable: isNullable, ElementType: valRef, TypeofTypeName: typeofDictType);
			}

			// 空 object 无属性 -> 显式组件仍生成空 record，匿名内联映射为 Dictionary<string, JsonNode?>
			if (!hasProps && !isExplicitComponent) {
				return new TypeRef(
					TypeRefKind.Dictionary,
					"global::System.Collections.Generic.Dictionary<string, global::System.Text.Json.Nodes.JsonNode?>",
					IsValueType: false,
					IsNullable: isNullable,
					TypeofTypeName: "global::System.Collections.Generic.Dictionary<string, global::System.Text.Json.Nodes.JsonNode>");
			}

			var objName = isExplicitComponent
				? typeNameHint
				: _typeNames.Allocate(IdentifierHelper.MakeSafeTypeName(typeNameHint, "Model"));
			BuildObjectCore(
				objName: objName,
				description: schema.Description,
				properties: schema.Properties,
				requiredSet: schema.Required,
				location: location,
				hasExtensionData: hasExplicitAdditionalProps,
				isAbstract: false,
				baseTypeFqn: null,
				discriminatorPropertyName: null,
				derivedTypes: default,
				reservedBaseMemberNames: null);
			return new TypeRef(TypeRefKind.NamedObject, FormatTypeFqn(objName), IsValueType: false, IsNullable: isNullable);
		}

		// 4. OpenAPI 3.1 const 单值类型推断（无显式 type 时）
		if (coreType == 0 && !string.IsNullOrEmpty(schema.Const)) {
			return InferConstPrimitive(schema.Const, isNullable);
		}

		// 5. 标量与 format 映射
		return ResolvePrimitive(coreType, schema.Format, isNullable, allowStreamBinary);
	}

	private void BuildEnum(string enumName, IOpenApiSchema schema, bool isIntEnum) {
		if (_enums.ContainsKey(enumName)) {
			return;
		}

		var extNames = TryReadEnumExtensionNames(schema);
		var underlying = isIntEnum && string.Equals(schema.Format, "int64", StringComparison.OrdinalIgnoreCase)
			? "long"
			: "int";
		var memberNames = new UniqueNameAllocator();
		var members = ImmutableArray.CreateBuilder<EnumMemberModel>();
		var values = schema.Enum!;

		for (var i = 0; i < values.Count; ++i) {
			var node = values[i];
			if (node is null) {
				continue;
			}

			if (isIntEnum) {
				if (!TryReadInt64(node, out var num)) {
					continue;
				}

				var desired = extNames is not null && i < extNames.Count && !string.IsNullOrWhiteSpace(extNames[i])
					? IdentifierHelper.MakeSafeTypeName(extNames[i], IdentifierHelper.FormatNumericEnumName(num))
					: IdentifierHelper.FormatNumericEnumName(num);
				var memberName = memberNames.Allocate(desired);
				members.Add(new(memberName, num.ToString(CultureInfo.InvariantCulture), num, null));
			} else {
				var rawStr = node is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : node.ToJsonString();
				var desired = rawStr.Length == 0
					? "Empty"
					: IdentifierHelper.MakeSafeTypeName(rawStr, "Value");
				var memberName = memberNames.Allocate(desired);
				members.Add(new(memberName, rawStr, null, null));
			}
		}

		_enums[enumName] = new EnumModel(
			enumName,
			schema.Description,
			IsStringEnum: !isIntEnum,
			UnderlyingType: underlying,
			Members: members.ToImmutable());
	}

	private void BuildObjectCore(
		string objName,
		string? description,
		IDictionary<string, IOpenApiSchema>? properties,
		ISet<string>? requiredSet,
		string location,
		bool hasExtensionData,
		bool isAbstract,
		string? baseTypeFqn,
		string? discriminatorPropertyName,
		ImmutableArray<PolymorphicSubtype> derivedTypes,
		HashSet<string>? reservedBaseMemberNames) {
		if (_objects.ContainsKey(objName)) {
			return;
		}

		var propNameAllocator = new UniqueNameAllocator();
		if (hasExtensionData) {
			propNameAllocator.TryReserveExact("ExtensionData");
		}

		if (reservedBaseMemberNames is not null) {
			foreach (var basePropName in reservedBaseMemberNames) {
				propNameAllocator.TryReserveExact(basePropName);
			}
		}

		var props = ImmutableArray.CreateBuilder<PropertyModel>();
		if (properties is { Count: > 0 }) {
			foreach (var propKey in properties.Keys.OrderBy(static k => k, StringComparer.Ordinal)) {
				var propSchema = properties[propKey];
				var propLocation = $"{location}.properties.{propKey}";
				var suggestedSubName = objName + IdentifierHelper.ToPascalCase(propKey, "Prop");
				var propTypeRef = ResolveSchema(propSchema, suggestedSubName, propLocation);

				var schemaRequired = requiredSet is not null && requiredSet.Contains(propKey);
				var isReadOnly = propSchema.ReadOnly;
				var isWriteOnly = propSchema.WriteOnly;

				// Q3 + Q5: readOnly/writeOnly 降级为非 required 可空; 非 required 一律可空
				bool effectiveRequired;
				bool effectiveNullable;
				if (isReadOnly || isWriteOnly) {
					effectiveRequired = false;
					effectiveNullable = true;
				} else if (schemaRequired) {
					effectiveRequired = true;
					effectiveNullable = propTypeRef.IsNullable;
				} else {
					effectiveRequired = false;
					effectiveNullable = true;
				}

				var csName = propNameAllocator.Allocate(IdentifierHelper.MakeSafeMemberName(propKey, objName, "Property"));
				var defaultDesc = propSchema.Default?.ToJsonString()
					?? (!string.IsNullOrEmpty(propSchema.Const) ? $"\"{propSchema.Const}\" (const)" : null);

				props.Add(new PropertyModel(
					CSharpName: csName,
					JsonName: propKey,
					TypeRef: propTypeRef.WithNullable(effectiveNullable),
					IsRequired: effectiveRequired,
					IsNullable: effectiveNullable,
					IsReadOnly: isReadOnly,
					IsWriteOnly: isWriteOnly,
					DefaultDescription: defaultDesc,
					Description: propSchema.Description));
			}
		}

		_objects[objName] = new ObjectModel(
			Name: objName,
			Description: description,
			Properties: props.ToImmutable(),
			HasExtensionData: hasExtensionData,
			IsAbstract: isAbstract,
			BaseTypeFqn: baseTypeFqn,
			DiscriminatorPropertyName: discriminatorPropertyName,
			DerivedTypes: derivedTypes);
	}

	private bool TryFlattenAllOfObject(IOpenApiSchema root, string? skipComponentKey, out FlattenedObjectSpec? spec) {
		var properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
		var required = new HashSet<string>(StringComparer.Ordinal);
		var visited = new HashSet<string>(StringComparer.Ordinal);
		var hasExtensionData = false;
		string? description = root.Description;

		if (!CollectAllOfRecursive(root, skipComponentKey, visited, properties, required, ref hasExtensionData, ref description)) {
			spec = null;
			return false;
		}

		spec = new FlattenedObjectSpec(properties, required, hasExtensionData, description);
		return true;
	}

	private bool CollectAllOfRecursive(
		IOpenApiSchema schema,
		string? skipComponentKey,
		HashSet<string> visitedRefs,
		Dictionary<string, IOpenApiSchema> properties,
		HashSet<string> required,
		ref bool hasExtensionData,
		ref string? description) {
		if (schema is OpenApiSchemaReference schemaRef) {
			var refId = schemaRef.Reference.Id;
			if (!string.IsNullOrEmpty(refId)) {
				if (string.Equals(refId, skipComponentKey, StringComparison.Ordinal)) {
					return true;
				}

				if (!visitedRefs.Add(refId)) {
					return true;
				}

				if (_document.Components?.Schemas is not null && _document.Components.Schemas.TryGetValue(refId, out var compSchema)) {
					return CollectAllOfRecursive(compSchema, skipComponentKey, visitedRefs, properties, required, ref hasExtensionData, ref description);
				}
			}

			if (schemaRef.Target is not null) {
				return CollectAllOfRecursive(schemaRef.Target, skipComponentKey, visitedRefs, properties, required, ref hasExtensionData, ref description);
			}

			return false;
		}

		if (schema.OneOf is { Count: > 0 } || schema.AnyOf is { Count: > 0 }) {
			return false;
		}

		var core = GetCoreSchemaType(schema);
		if (core != 0 && core != JsonSchemaType.Object) {
			return false;
		}

		if (string.IsNullOrWhiteSpace(description) && !string.IsNullOrWhiteSpace(schema.Description)) {
			description = schema.Description;
		}

		if (schema.AllOf is { Count: > 0 } allOf) {
			foreach (var branch in allOf) {
				if (!CollectAllOfRecursive(branch, skipComponentKey, visitedRefs, properties, required, ref hasExtensionData, ref description)) {
					return false;
				}
			}
		}

		if (schema.Properties is { Count: > 0 } ownProps) {
			foreach (var (k, v) in ownProps) {
				properties[k] = v;
			}
		}

		if (schema.Required is { Count: > 0 } ownReq) {
			foreach (var r in ownReq) {
				required.Add(r);
			}
		}

		if (schema.AdditionalProperties is not null) {
			hasExtensionData = true;
		}

		return true;
	}

	private bool IsObjectOrAllOfObject(IOpenApiSchema schema) {
		if (schema.OneOf is { Count: > 0 } || schema.AnyOf is { Count: > 0 }) {
			return false;
		}

		if (schema.Enum is { Count: > 0 }) {
			return false;
		}

		if (IsObjectSchema(schema)) {
			return true;
		}

		if (schema.AllOf is { Count: > 0 }) {
			return TryFlattenAllOfObject(schema, skipComponentKey: null, out _);
		}

		return false;
	}

	private static bool HasDirectAllOfRefTo(IOpenApiSchema schema, string targetKey) {
		if (schema.AllOf is not { Count: > 0 } allOf) {
			return false;
		}

		foreach (var branch in allOf) {
			if (branch is OpenApiSchemaReference { Reference.Id: { Length: > 0 } id }
				&& string.Equals(id, targetKey, StringComparison.Ordinal)) {
				return true;
			}
		}

		return false;
	}

	private static string? TryExtractDiscriminatorValueFromSubtype(IOpenApiSchema subSchema, string discriminatorPropName) {
		if (TryReadConstOrSingleEnum(subSchema.Properties, discriminatorPropName, out var found)) {
			return found;
		}

		if (subSchema.AllOf is { Count: > 0 } allOf) {
			foreach (var branch in allOf) {
				if (branch is not OpenApiSchemaReference
					&& TryReadConstOrSingleEnum(branch.Properties, discriminatorPropName, out found)) {
					return found;
				}
			}
		}

		return null;
	}

	private static bool TryReadConstOrSingleEnum(
		IDictionary<string, IOpenApiSchema>? properties,
		string propName,
		out string? value) {
		value = null;
		if (properties is null || !properties.TryGetValue(propName, out var propSchema)) {
			return false;
		}

		if (!string.IsNullOrEmpty(propSchema.Const)) {
			value = propSchema.Const;
			return true;
		}

		if (propSchema.Enum is { Count: 1 } singleEnum
			&& singleEnum[0] is JsonValue jv
			&& jv.TryGetValue<string>(out var enumStr)
			&& !string.IsNullOrEmpty(enumStr)) {
			value = enumStr;
			return true;
		}

		return false;
	}

	private static TypeRef InferConstPrimitive(string constValue, bool isNullable) {
		if (string.Equals(constValue, "true", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(constValue, "false", StringComparison.OrdinalIgnoreCase)) {
			return new(TypeRefKind.Primitive, "bool", IsValueType: true, isNullable);
		}

		if (int.TryParse(constValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) {
			return new(TypeRefKind.Primitive, "int", IsValueType: true, isNullable);
		}

		if (long.TryParse(constValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) {
			return new(TypeRefKind.Primitive, "long", IsValueType: true, isNullable);
		}

		return new(TypeRefKind.Primitive, "string", IsValueType: false, isNullable);
	}

	private static TypeRef ResolvePrimitive(JsonSchemaType coreType, string? format, bool isNullable, bool allowStreamBinary) {
		switch (coreType) {
			case JsonSchemaType.Integer:
				return string.Equals(format, "int64", StringComparison.OrdinalIgnoreCase)
					? new(TypeRefKind.Primitive, "long", IsValueType: true, isNullable)
					: new(TypeRefKind.Primitive, "int", IsValueType: true, isNullable);

			case JsonSchemaType.Number:
				if (string.Equals(format, "float", StringComparison.OrdinalIgnoreCase)) {
					return new(TypeRefKind.Primitive, "float", IsValueType: true, isNullable);
				}

				if (string.Equals(format, "decimal", StringComparison.OrdinalIgnoreCase)) {
					return new(TypeRefKind.Primitive, "decimal", IsValueType: true, isNullable);
				}

				return new(TypeRefKind.Primitive, "double", IsValueType: true, isNullable);

			case JsonSchemaType.Boolean:
				return new(TypeRefKind.Primitive, "bool", IsValueType: true, isNullable);

			case JsonSchemaType.String:
				if (string.Equals(format, "uuid", StringComparison.OrdinalIgnoreCase)) {
					return new(TypeRefKind.Primitive, "global::System.Guid", IsValueType: true, isNullable);
				}

				if (string.Equals(format, "date-time", StringComparison.OrdinalIgnoreCase)) {
					return new(TypeRefKind.Primitive, "global::System.DateTimeOffset", IsValueType: true, isNullable);
				}

				if (string.Equals(format, "date", StringComparison.OrdinalIgnoreCase)) {
					return new(TypeRefKind.Primitive, "global::System.DateOnly", IsValueType: true, isNullable);
				}

				if (string.Equals(format, "time", StringComparison.OrdinalIgnoreCase)) {
					return new(TypeRefKind.Primitive, "global::System.TimeOnly", IsValueType: true, isNullable);
				}

				if (string.Equals(format, "uri", StringComparison.OrdinalIgnoreCase)) {
					return new(TypeRefKind.Primitive, "global::System.Uri", IsValueType: false, isNullable);
				}

				if (string.Equals(format, "byte", StringComparison.OrdinalIgnoreCase)) {
					return new(TypeRefKind.ByteArray, "byte[]", IsValueType: false, isNullable);
				}

				if (string.Equals(format, "binary", StringComparison.OrdinalIgnoreCase)) {
					return allowStreamBinary
						? new(TypeRefKind.Stream, "global::System.IO.Stream", IsValueType: false, isNullable)
						: new(TypeRefKind.ByteArray, "byte[]", IsValueType: false, isNullable);
				}

				return new(TypeRefKind.Primitive, "string", IsValueType: false, isNullable);

			default:
				return CreateJsonNodeRef(isNullable: true);
		}
	}

	public static TypeRef CreateJsonNodeRef(bool isNullable)
		=> new(TypeRefKind.JsonNode, "global::System.Text.Json.Nodes.JsonNode", IsValueType: false, isNullable);

	public static bool HasNullType(IOpenApiSchema schema)
		=> schema.Type is { } t && (t & JsonSchemaType.Null) != 0;

	public static JsonSchemaType GetCoreSchemaType(IOpenApiSchema schema)
		=> schema.Type is { } t ? (t & ~JsonSchemaType.Null) : (JsonSchemaType)0;

	public static bool IsObjectSchema(IOpenApiSchema schema) {
		var core = GetCoreSchemaType(schema);
		return core == JsonSchemaType.Object
			|| schema.Properties is { Count: > 0 }
			|| schema.AdditionalProperties is not null;
	}

	private static bool TryUnwrapNullableUnion(IOpenApiSchema schema, out IOpenApiSchema? nonNullBranch, out bool hasNullBranch) {
		nonNullBranch = null;
		hasNullBranch = false;

		var list = schema.OneOf is { Count: > 0 } ? schema.OneOf : schema.AnyOf;
		if (list is null || list.Count == 0) {
			return false;
		}

		IOpenApiSchema? candidate = null;
		var nonNullCount = 0;
		foreach (var item in list) {
			if (item.Type == JsonSchemaType.Null) {
				hasNullBranch = true;
			} else {
				candidate = item;
				++nonNullCount;
			}
		}

		if (nonNullCount == 1 && candidate is not null) {
			nonNullBranch = candidate;
			return true;
		}

		return false;
	}

	private static List<string>? TryReadEnumExtensionNames(IOpenApiSchema schema) {
		if (schema.Extensions is not { Count: > 0 } extensions) {
			return null;
		}

		IOpenApiExtension? ext = null;
		if (!extensions.TryGetValue("x-enumNames", out ext)) {
			extensions.TryGetValue("x-enum-varnames", out ext);
		}

		if (ext is not JsonNodeExtension { Node: JsonArray arr }) {
			return null;
		}

		var result = new List<string>(arr.Count);
		foreach (var item in arr) {
			result.Add(item is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : string.Empty);
		}

		return result;
	}

	private static bool TryReadInt64(JsonNode node, out long value) {
		if (node is JsonValue jv) {
			if (jv.TryGetValue(out value)) {
				return true;
			}

			if (jv.TryGetValue<int>(out var i32)) {
				value = i32;
				return true;
			}

			if (jv.TryGetValue<string>(out var s) && long.TryParse(s, CultureInfo.InvariantCulture, out value)) {
				return true;
			}
		}

		value = 0;
		return false;
	}

	private string FormatTypeFqn(string typeName)
		=> $"global::{_options.Namespace}.{typeName}";

	public ImmutableArray<ObjectModel> BuildObjects()
		=> _objects.Values.OrderBy(static o => o.Name, StringComparer.Ordinal).ToImmutableArray();

	public ImmutableArray<EnumModel> BuildEnums()
		=> _enums.Values.OrderBy(static e => e.Name, StringComparer.Ordinal).ToImmutableArray();

	public ImmutableArray<UnionModel> BuildUnions()
		=> _unions.Values.OrderBy(static u => u.Name, StringComparer.Ordinal).ToImmutableArray();

	public ImmutableArray<string> BuildJsonSerializableTypes()
		=> _jsonSerializableTypes.ToImmutableArray();

	private enum UnionJsonTokenKind: byte {
		Unsupported,
		String,
		Number,
		Boolean,
		Array,
		ConcreteObject,
		Dictionary
	}

	private bool IsPotentialUnionSchema(IOpenApiSchema schema, string componentKey) {
		if (!_options.UseCSharp15Unions || _polymorphicBases.ContainsKey(componentKey)) {
			return false;
		}

		if ((schema.OneOf is { Count: > 1 } || schema.AnyOf is { Count: > 1 })
			&& !TryUnwrapNullableUnion(schema, out _, out _)) {
			return true;
		}

		return BitOperations.PopCount((uint)GetCoreSchemaType(schema)) > 1;
	}

	private bool TryResolveCompositeUnion(
		IOpenApiSchema schema,
		string typeNameHint,
		string location,
		bool isExplicitComponent,
		bool outerNullable,
		out TypeRef? unionRef,
		out string? failureReason) {
		unionRef = null;
		failureReason = null;

		var branches = schema.OneOf is { Count: > 0 } ? schema.OneOf : schema.AnyOf!;
		var hasNullBranch = outerNullable;
		var nonNullBranches = new List<IOpenApiSchema>(branches.Count);
		foreach (var branch in branches) {
			if (branch.Type == JsonSchemaType.Null) {
				hasNullBranch = true;
			} else {
				nonNullBranches.Add(branch);
			}
		}

		if (nonNullBranches.Count < 2) {
			failureReason = "fewer than two non-null branches";
			return false;
		}

		var caseTypes = ImmutableArray.CreateBuilder<TypeRef>(nonNullBranches.Count);
		for (var i = 0; i < nonNullBranches.Count; ++i) {
			var resolved = ResolveSchema(
				nonNullBranches[i],
				$"{typeNameHint}Option{i + 1}",
				$"{location}[{i}]");
			if (resolved.IsNullable) {
				hasNullBranch = true;
			}

			caseTypes.Add(resolved.WithNullable(false));
		}

		return TryCreateUnionFromCases(
			caseTypes.ToImmutable(),
			schema.Description,
			typeNameHint,
			isExplicitComponent,
			hasNullBranch,
			out unionRef,
			out failureReason);
	}

	private bool TryResolveMultiTypeUnion(
		IOpenApiSchema schema,
		JsonSchemaType coreType,
		string typeNameHint,
		string location,
		bool isExplicitComponent,
		bool outerNullable,
		out TypeRef? unionRef,
		out string? failureReason) {
		unionRef = null;
		failureReason = null;

		if ((coreType & JsonSchemaType.Integer) != 0 && (coreType & JsonSchemaType.Number) != 0) {
			failureReason = "integer and number both map to JSON Number token";
			return false;
		}

		var caseTypes = ImmutableArray.CreateBuilder<TypeRef>();
		if ((coreType & JsonSchemaType.String) != 0) {
			caseTypes.Add(ResolvePrimitive(JsonSchemaType.String, schema.Format, isNullable: false, allowStreamBinary: false));
		}

		if ((coreType & JsonSchemaType.Integer) != 0) {
			caseTypes.Add(ResolvePrimitive(JsonSchemaType.Integer, schema.Format, isNullable: false, allowStreamBinary: false));
		}

		if ((coreType & JsonSchemaType.Number) != 0) {
			caseTypes.Add(ResolvePrimitive(JsonSchemaType.Number, schema.Format, isNullable: false, allowStreamBinary: false));
		}

		if ((coreType & JsonSchemaType.Boolean) != 0) {
			caseTypes.Add(ResolvePrimitive(JsonSchemaType.Boolean, format: null, isNullable: false, allowStreamBinary: false));
		}

		if ((coreType & JsonSchemaType.Array) != 0) {
			var elemRef = ResolveSchema(schema.Items, typeNameHint + "Item", location + ".items");
			var elemTypeStr = elemRef.RenderType();
			var elemTypeofStr = elemRef.RenderTypeForTypeof();
			var colType = _options.UseImmutableCollections
				? $"global::System.Collections.Generic.IReadOnlyList<{elemTypeStr}>"
				: $"global::System.Collections.Generic.List<{elemTypeStr}>";
			var typeofColType = _options.UseImmutableCollections
				? $"global::System.Collections.Generic.IReadOnlyList<{elemTypeofStr}>"
				: $"global::System.Collections.Generic.List<{elemTypeofStr}>";
			caseTypes.Add(new TypeRef(TypeRefKind.Array, colType, IsValueType: false, IsNullable: false, ElementType: elemRef, TypeofTypeName: typeofColType));
		}

		if ((coreType & JsonSchemaType.Object) != 0) {
			if (schema.Properties is { Count: > 0 }) {
				var objName = _typeNames.Allocate(IdentifierHelper.MakeSafeTypeName(typeNameHint + "Object", "Model"));
				BuildObjectCore(
					objName: objName,
					description: null,
					properties: schema.Properties,
					requiredSet: schema.Required,
					location: location,
					hasExtensionData: schema.AdditionalProperties is not null,
					isAbstract: false,
					baseTypeFqn: null,
					discriminatorPropertyName: null,
					derivedTypes: default,
					reservedBaseMemberNames: null);
				caseTypes.Add(new TypeRef(TypeRefKind.NamedObject, FormatTypeFqn(objName), IsValueType: false, IsNullable: false));
			} else if (schema.AdditionalProperties is not null) {
				var valRef = ResolveSchema(schema.AdditionalProperties, typeNameHint + "Value", location + ".additionalProperties");
				var dictType = $"global::System.Collections.Generic.Dictionary<string, {valRef.RenderType()}>";
				var typeofDictType = $"global::System.Collections.Generic.Dictionary<string, {valRef.RenderTypeForTypeof()}>";
				caseTypes.Add(new TypeRef(TypeRefKind.Dictionary, dictType, IsValueType: false, IsNullable: false, ElementType: valRef, TypeofTypeName: typeofDictType));
			} else {
				caseTypes.Add(new TypeRef(
					TypeRefKind.Dictionary,
					"global::System.Collections.Generic.Dictionary<string, global::System.Text.Json.Nodes.JsonNode?>",
					IsValueType: false,
					IsNullable: false,
					TypeofTypeName: "global::System.Collections.Generic.Dictionary<string, global::System.Text.Json.Nodes.JsonNode>"));
			}
		}

		return TryCreateUnionFromCases(
			caseTypes.ToImmutable(),
			schema.Description,
			typeNameHint,
			isExplicitComponent,
			outerNullable,
			out unionRef,
			out failureReason);
	}

	private bool TryCreateUnionFromCases(
		ImmutableArray<TypeRef> caseTypes,
		string? description,
		string typeNameHint,
		bool isExplicitComponent,
		bool isNullable,
		out TypeRef? unionRef,
		out string? failureReason) {
		unionRef = null;
		if (!TryValidateUnionCases(caseTypes, out var needsStructuralClassifier, out failureReason)) {
			return false;
		}

		var unionName = isExplicitComponent
			? typeNameHint
			: _typeNames.Allocate(IdentifierHelper.MakeSafeTypeName(typeNameHint, "Union"));

		if (!_unions.ContainsKey(unionName)) {
			_unions[unionName] = new UnionModel(
				Name: unionName,
				Description: description,
				CaseTypes: caseTypes,
				NeedsStructuralClassifier: needsStructuralClassifier);
		}

		var resolvedRef = new TypeRef(
			TypeRefKind.NamedUnion,
			FormatTypeFqn(unionName),
			IsValueType: true,
			IsNullable: isNullable);
		RegisterJsonType(resolvedRef);
		unionRef = resolvedRef;
		return true;
	}

	private bool TryValidateUnionCases(
		ImmutableArray<TypeRef> caseTypes,
		out bool needsStructuralClassifier,
		out string? failureReason) {
		needsStructuralClassifier = false;
		failureReason = null;

		if (caseTypes.Length < 2) {
			failureReason = "fewer than two union cases";
			return false;
		}

		var seenTypes = new HashSet<string>(StringComparer.Ordinal);
		var seenNonObjectTokens = new HashSet<UnionJsonTokenKind>();
		var objectModels = new List<ObjectModel>();
		var dictionaryCount = 0;

		foreach (var caseType in caseTypes) {
			var rendered = caseType.RenderType(overrideNullable: false);
			if (!seenTypes.Add(rendered)) {
				failureReason = $"duplicate C# case type '{rendered}'";
				return false;
			}

			var tokenKind = ClassifyUnionCaseToken(caseType, out var objectModel);
			switch (tokenKind) {
				case UnionJsonTokenKind.Unsupported:
					failureReason = $"case type '{rendered}' cannot be unambiguously classified in a C# 15 union";
					return false;

				case UnionJsonTokenKind.ConcreteObject:
					objectModels.Add(objectModel!);
					break;

				case UnionJsonTokenKind.Dictionary:
					++dictionaryCount;
					break;

				default:
					if (!seenNonObjectTokens.Add(tokenKind)) {
						failureReason = $"multiple cases serialize as JSON {tokenKind} token";
						return false;
					}
					break;
			}
		}

		var totalObjectCases = objectModels.Count + dictionaryCount;
		if (totalObjectCases <= 1) {
			return true;
		}

		if (dictionaryCount > 0) {
			failureReason = "multiple JSON Object cases include an open dictionary type";
			return false;
		}

		if (HasStructuralShadowing(objectModels, out var shadowed, out var shadower)) {
			failureReason = $"object case '{shadowed}' is structurally shadowed by '{shadower}'";
			return false;
		}

		needsStructuralClassifier = true;
		return true;
	}

	private UnionJsonTokenKind ClassifyUnionCaseToken(TypeRef caseType, out ObjectModel? objectModel) {
		objectModel = null;

		switch (caseType.Kind) {
			case TypeRefKind.Primitive:
				return caseType.CSharpTypeName switch {
					"string" or "global::System.Guid" or "global::System.DateTimeOffset"
						or "global::System.DateOnly" or "global::System.TimeOnly" or "global::System.Uri" => UnionJsonTokenKind.String,
					"int" or "long" or "float" or "double" or "decimal" => UnionJsonTokenKind.Number,
					"bool" => UnionJsonTokenKind.Boolean,
					_ => UnionJsonTokenKind.Unsupported
				};

			case TypeRefKind.ByteArray:
				return UnionJsonTokenKind.String;

			case TypeRefKind.Array:
				return UnionJsonTokenKind.Array;

			case TypeRefKind.Dictionary:
				return UnionJsonTokenKind.Dictionary;

			case TypeRefKind.NamedEnum: {
				var shortName = ExtractShortName(caseType.CSharpTypeName);
				if (_enums.TryGetValue(shortName, out var enumModel) && !enumModel.IsStringEnum) {
					return UnionJsonTokenKind.Number;
				}

				// String enums carry [JsonConverter(typeof(JsonStringEnumConverter<T>))], which causes
				// STJ analyzer SYSLIB1227 to treat them as matching any JSON token inside a union.
				return UnionJsonTokenKind.Unsupported;
			}

			case TypeRefKind.NamedObject: {
				var shortName = ExtractShortName(caseType.CSharpTypeName);
				if (_objects.TryGetValue(shortName, out var model) && !model.IsAbstract && !model.HasExtensionData) {
					objectModel = model;
					return UnionJsonTokenKind.ConcreteObject;
				}

				// Single polymorphic/extension-data object case is safe only if it's the sole Object token;
				// modeling it as Dictionary enforces totalObjectCases <= 1.
				if (_objects.TryGetValue(shortName, out _)) {
					return UnionJsonTokenKind.Dictionary;
				}

				return UnionJsonTokenKind.Unsupported;
			}

			default:
				return UnionJsonTokenKind.Unsupported;
		}
	}

	private static bool HasStructuralShadowing(
		List<ObjectModel> models,
		out string shadowedName,
		out string shadowerName) {
		shadowedName = string.Empty;
		shadowerName = string.Empty;

		var propSets = new HashSet<string>[models.Count];
		var requiredSets = new HashSet<string>[models.Count];
		for (var i = 0; i < models.Count; ++i) {
			var props = new HashSet<string>(StringComparer.Ordinal);
			var reqs = new HashSet<string>(StringComparer.Ordinal);
			foreach (var p in models[i].Properties) {
				props.Add(p.JsonName);
				if (p.IsRequired) {
					reqs.Add(p.JsonName);
				}
			}

			propSets[i] = props;
			requiredSets[i] = reqs;
		}

		// Mirrors System.Text.Json JsonUnionTypeStructuralClassifier.ValidatePocoObjectCases:
		// case B shadows case A if Props(A) ⊆ Props(B) and Required(B) ⊆ Props(A).
		for (var i = 0; i < models.Count; ++i) {
			for (var j = 0; j < models.Count; ++j) {
				if (i == j) {
					continue;
				}

				if (propSets[i].IsSubsetOf(propSets[j]) && requiredSets[j].IsSubsetOf(propSets[i])) {
					shadowedName = models[i].Name;
					shadowerName = models[j].Name;
					return true;
				}
			}
		}

		return false;
	}

	private static string ExtractShortName(string fqn) {
		var dot = fqn.LastIndexOf('.');
		return dot >= 0 ? fqn[(dot + 1)..] : fqn;
	}
}
