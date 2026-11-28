using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.OpenApi;

namespace RestFetch.OpenApi;

internal sealed class SchemaResolver {
	private readonly OpenApiDocument _document;
	private readonly OpenApiGeneratorOptions _options;
	private readonly UniqueNameAllocator _typeNames;
	private readonly List<OpenApiDiagnostic> _diagnostics;

	private readonly Dictionary<string, string> _componentSchemaNames = new(StringComparer.Ordinal);
	private readonly Dictionary<string, TypeRef> _componentTypeRefs = new(StringComparer.Ordinal);
	private readonly HashSet<string> _resolvingComponents = new(StringComparer.Ordinal);
	private readonly Dictionary<string, ObjectModel> _objects = new(StringComparer.Ordinal);
	private readonly Dictionary<string, EnumModel> _enums = new(StringComparer.Ordinal);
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

		// 循环引用破环：先返回占位对象/枚举引用
		if (!_resolvingComponents.Add(componentKey)) {
			var isEnum = schema.Enum is { Count: > 0 } && !IsObjectSchema(schema);
			return new TypeRef(
				isEnum ? TypeRefKind.NamedEnum : TypeRefKind.NamedObject,
				fqn,
				IsValueType: isEnum,
				IsNullable: HasNullType(schema));
		}

		try {
			var resolved = ResolveNamedOrInline(schema, typeName, $"components.schemas.{componentKey}", isExplicitComponent: true);
			_componentTypeRefs[componentKey] = resolved;
			return resolved;
		} finally {
			_resolvingComponents.Remove(componentKey);
		}
	}

	private TypeRef ResolveInlineSchema(IOpenApiSchema schema, string suggestedName, string location, bool allowStreamBinary) {
		// 单项 allOf 包装 $ref (OpenAPI 3.0 常见给 $ref 附加 description/nullable 的写法)
		if (schema.AllOf is { Count: 1 } singleAllOf
			&& (schema.Properties is null || schema.Properties.Count == 0)
			&& schema.OneOf is not { Count: > 0 }
			&& schema.AnyOf is not { Count: > 0 }) {
			var inner = ResolveSchema(singleAllOf[0], suggestedName, location, allowStreamBinary);
			return HasNullType(schema) ? inner.WithNullable(true) : inner;
		}

		// 复杂组合 Schema -> Phase 1 降级为 JsonNode + RFOPEN002 警告
		if (schema.AllOf is { Count: > 0 } || schema.OneOf is { Count: > 0 } || schema.AnyOf is { Count: > 0 }) {
			// 特例：OpenAPI 3.1 中用 anyOf/oneOf: [T, { type: null }] 表达可空单类型
			if (TryUnwrapNullableUnion(schema, out var unwrapped, out var isNullUnion)) {
				var inner = ResolveSchema(unwrapped, suggestedName, location, allowStreamBinary);
				return isNullUnion ? inner.WithNullable(true) : inner;
			}

			_diagnostics.Add(new(
				OpenApiDiagnosticCodes.SchemaFallbackToJsonNode,
				OpenApiDiagnosticSeverity.Warning,
				location,
				"Composite schema (allOf/oneOf/anyOf) is not statically mapped in Phase 1; falling back to JsonNode."));
			return CreateJsonNodeRef(isNullable: HasNullType(schema));
		}

		return ResolveNamedOrInline(schema, suggestedName, location, isExplicitComponent: false, allowStreamBinary);
	}

	private TypeRef ResolveNamedOrInline(
		IOpenApiSchema schema,
		string typeNameHint,
		string location,
		bool isExplicitComponent,
		bool allowStreamBinary = false) {
		var isNullable = HasNullType(schema);
		var coreType = GetCoreSchemaType(schema);

		// OpenAPI 3.1 多类型联合 (如 type: ["string", "integer"]) -> 降级为 JsonNode + RFOPEN002
		if (BitOperations.PopCount((uint)coreType) > 1) {
			_diagnostics.Add(new(
				OpenApiDiagnosticCodes.SchemaFallbackToJsonNode,
				OpenApiDiagnosticSeverity.Warning,
				location,
				$"Multi-type schema '{coreType}' is not statically mapped in Phase 1; falling back to JsonNode."));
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
			BuildObject(objName, schema, location, hasExtensionData: hasExplicitAdditionalProps);
			return new TypeRef(TypeRefKind.NamedObject, FormatTypeFqn(objName), IsValueType: false, IsNullable: isNullable);
		}

		// 4. 标量与 format 映射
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

	private void BuildObject(string objName, IOpenApiSchema schema, string location, bool hasExtensionData) {
		if (_objects.ContainsKey(objName)) {
			return;
		}

		var requiredSet = schema.Required;
		var propNameAllocator = new UniqueNameAllocator();
		if (hasExtensionData) {
			propNameAllocator.TryReserveExact("ExtensionData");
		}

		var props = ImmutableArray.CreateBuilder<PropertyModel>();
		if (schema.Properties is { Count: > 0 } schemaProps) {
			foreach (var propKey in schemaProps.Keys.OrderBy(static k => k, StringComparer.Ordinal)) {
				var propSchema = schemaProps[propKey];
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
				var defaultDesc = propSchema.Default?.ToJsonString();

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
			objName,
			schema.Description,
			props.ToImmutable(),
			hasExtensionData);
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
		if (list is null || list.Count != 2) {
			return false;
		}

		IOpenApiSchema? candidate = null;
		foreach (var item in list) {
			if (item.Type == JsonSchemaType.Null) {
				hasNullBranch = true;
			} else {
				candidate = item;
			}
		}

		if (hasNullBranch && candidate is not null) {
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

	public ImmutableArray<string> BuildJsonSerializableTypes()
		=> _jsonSerializableTypes.ToImmutableArray();
}
