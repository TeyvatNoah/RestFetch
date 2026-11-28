using System.Collections.Immutable;

namespace RestFetch.OpenApi;

public enum OpenApiDiagnosticSeverity: byte {
	Info,
	Warning,
	Error
}

public static class OpenApiDiagnosticCodes {
	public const string ParseError = "RFOPEN001";
	public const string SchemaFallbackToJsonNode = "RFOPEN002";
	public const string UnsupportedMediaType = "RFOPEN003";
	public const string UnsupportedNestedObjectQuery = "RFOPEN004";
	public const string CookieParameterSkipped = "RFOPEN005";
	public const string BaseAddressOmitted = "RFOPEN006";
	public const string UnsupportedOperationSkipped = "RFOPEN007";
}

public sealed record OpenApiDiagnostic(
	string Code,
	OpenApiDiagnosticSeverity Severity,
	string Location,
	string Message);

public sealed record GeneratedSourceFile(
	string RelativePath,
	string Content);

public sealed record OpenApiGenerationResult(
	ImmutableArray<GeneratedSourceFile> Files,
	ImmutableArray<OpenApiDiagnostic> Diagnostics,
	OpenApiSpecSummary Summary) {
	public bool HasErrors {
		get {
			foreach (var d in Diagnostics) {
				if (d.Severity == OpenApiDiagnosticSeverity.Error) {
					return true;
				}
			}

			return false;
		}
	}

	public bool HasWarnings {
		get {
			foreach (var d in Diagnostics) {
				if (d.Severity == OpenApiDiagnosticSeverity.Warning) {
					return true;
				}
			}

			return false;
		}
	}
}

public sealed record OpenApiSpecSummary(
	int ObjectCount,
	int EnumCount,
	int ApiGroupCount,
	int EndpointCount,
	int JsonSerializableTypeCount,
	int UnionCount = 0);

internal enum TypeRefKind: byte {
	Primitive,
	NamedObject,
	NamedEnum,
	NamedUnion,
	Array,
	Dictionary,
	Stream,
	ByteArray,
	JsonNode
}

internal sealed record TypeRef(
	TypeRefKind Kind,
	string CSharpTypeName,
	bool IsValueType,
	bool IsNullable,
	TypeRef? ElementType = null,
	string? TypeofTypeName = null) {
	public string RenderType(bool? overrideNullable = null) {
		var nullable = overrideNullable ?? IsNullable;
		return nullable ? CSharpTypeName + "?" : CSharpTypeName;
	}

	public string RenderTypeForTypeof(bool? overrideNullable = null) {
		var nullable = overrideNullable ?? IsNullable;
		var baseName = TypeofTypeName ?? CSharpTypeName;
		return nullable && IsValueType ? baseName + "?" : baseName;
	}

	public string GetRootTypeofName()
		=> TypeofTypeName ?? CSharpTypeName;

	public TypeRef WithNullable(bool nullable)
		=> IsNullable == nullable ? this : this with { IsNullable = nullable };
}

internal sealed record EnumMemberModel(
	string CSharpName,
	string RawValue,
	long? NumericValue,
	string? Description);

internal sealed record EnumModel(
	string Name,
	string? Description,
	bool IsStringEnum,
	string UnderlyingType,
	ImmutableArray<EnumMemberModel> Members);

internal sealed record PropertyModel(
	string CSharpName,
	string JsonName,
	TypeRef TypeRef,
	bool IsRequired,
	bool IsNullable,
	bool IsReadOnly,
	bool IsWriteOnly,
	string? DefaultDescription,
	string? Description);

internal sealed record PolymorphicSubtype(
	string CSharpTypeFqn,
	string DiscriminatorValue);

internal sealed record ObjectModel(
	string Name,
	string? Description,
	ImmutableArray<PropertyModel> Properties,
	bool HasExtensionData,
	bool IsAbstract = false,
	string? BaseTypeFqn = null,
	string? DiscriminatorPropertyName = null,
	ImmutableArray<PolymorphicSubtype> DerivedTypes = default);

internal sealed record UnionModel(
	string Name,
	string? Description,
	ImmutableArray<TypeRef> CaseTypes,
	bool NeedsStructuralClassifier);

internal enum ApiParamRole: byte {
	Path,
	Query,
	Header,
	Body
}

internal enum ApiBodyKind: byte {
	None,
	Json,
	Text,
	Form,
	Binary,
	Multipart
}

internal enum ApiReturnKind: byte {
	Void,
	Json,
	Text,
	Stream,
	Sse
}

internal sealed record ApiParamModel(
	ApiParamRole Role,
	string CSharpName,
	string WireName,
	TypeRef TypeRef,
	bool IsRequired,
	bool IsNullable,
	ApiBodyKind BodyKind,
	string? Description);

internal sealed record ApiMethodModel(
	string MethodName,
	string? Summary,
	string? Description,
	string HttpAttributeName,
	string RouteTemplate,
	ImmutableArray<ApiParamModel> Parameters,
	ApiReturnKind ReturnKind,
	TypeRef? ReturnTypeRef,
	bool ReturnIsNullable,
	bool NeedsResponseJsonContext,
	bool NeedsBodyJsonContext);

internal sealed record ApiGroupModel(
	string ClassName,
	string Tag,
	string? Description,
	string? BaseAddress,
	ImmutableArray<ApiMethodModel> Methods);

internal sealed record JsonSerializableEntry(
	string TypeofTypeName,
	string? TypeInfoPropertyName = null);

internal sealed record OpenApiSpecModel(
	string Namespace,
	string Accessibility,
	string JsonContextName,
	bool IgnoreNullValuesWhenWriting,
	bool EmitXmlDocs,
	bool ReturnApiResponse,
	ImmutableArray<EnumModel> Enums,
	ImmutableArray<ObjectModel> Objects,
	ImmutableArray<UnionModel> Unions,
	ImmutableArray<JsonSerializableEntry> JsonSerializableTypes,
	ImmutableArray<ApiGroupModel> ApiGroups);
