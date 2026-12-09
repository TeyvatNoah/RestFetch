using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace RestFetch.SourceGenerator;

internal readonly record struct LocationInfo(string FilePath, TextSpan TextSpan, LinePositionSpan LineSpan) {
	public static LocationInfo? From(Location? location) {
		if (location is null || !location.IsInSource || location.SourceTree is null) {
			return null;
		}

		return new(location.SourceTree.FilePath, location.SourceSpan, location.GetLineSpan().Span);
	}

	public Location ToLocation() => Location.Create(FilePath, TextSpan, LineSpan);
}

internal sealed record DiagnosticInfo(string Id, LocationInfo? Location, EquatableArray<string> Args);

internal sealed record ContainingTypeInfo(
	string Keyword,
	string Accessibility,
	string NameWithTypeParams,
	string Constraints);

internal sealed record HeaderSpec(string Key, string? Value);

internal sealed record MetadataSpec(string Key, string ValueLiteral);

internal sealed record HookSpec(string TypeName, bool ConfigureAwait);

internal sealed record BeforeSendSpec(string TypeName, bool ConfigureAwait, bool IsGenericAny);

internal sealed record RetrySpec(
	int? MaxRetryAttempts,
	double? Delay,
	double? MaxDelay,
	bool? UseJitter,
	string BackoffTypeExpression,
	bool Ignore,
	bool AllowUnsafeHttpMethod,
	bool AllowUnsafeRequestBody,
	string? PredicateTypeName,
	string? OnRetryTypeName);

internal sealed record TimeoutSpec(
	double? AttemptTimeout,
	double? TotalTimeout,
	bool Ignore);

internal sealed record PathSegmentSpec(
	bool IsPlaceholder,
	string Text,
	int ParamIndex,
	string ParamName,
	string? MemberPath,
	bool IsStringType,
	bool UrlEncode,
	string? CustomSerializerType,
	bool UseEncodeMethod,
	string AliasKey);

internal enum QueryDispatchKind {
	Appender,
	AliasString,
	ValueOnlyString,
	ValueOnlyGenericString
}

internal sealed record QueryParamSpec(
	int ParamIndex,
	string ParamName,
	string ParamTypeName,
	bool NeedsNullCheck,
	bool KeepNullableValueType,
	string AliasKey,
	bool ValueOnly,
	string SerializerTypeName,
	QueryDispatchKind DispatchKind);

internal sealed record HeaderParamSpec(
	int ParamIndex,
	string ParamName,
	string? Key,
	bool IsCollection,
	bool IsMediaType,
	bool IsNullable);

internal sealed record MetadataParamSpec(
	int ParamIndex,
	string ParamName,
	string? Key,
	bool IsCollection,
	bool IsNullable);

internal sealed record BodyParamSpec(
	int ParamIndex,
	string ParamName,
	string ParamTypeName,
	string? JsonBodyInnerTypeName,
	bool IsJsonBody,
	bool IsNullable,
	bool IsNullableValueType,
	string SerializerTypeName,
	string TransportBodyTypeName,
	bool UseGenericSerializeMethod,
	bool ConfigureAwait,
	bool TakeOwnershipOfArgument,
	bool TakeOwnershipOfSerializeResult,
	string? JsonContextTypeName);

internal sealed record MethodParamSpec(
	string Name,
	string TypeName,
	string? DefaultValueClause);

internal enum MethodReturnKind {
	Void,
	RawResponse,
	Stream,
	String,
	ByteArray,
	JsonNode,
	JsonDocument,
	Json,
	ApiResponseString,
	ApiResponseByteArray,
	ApiResponseJsonNode,
	ApiResponseJsonDocument,
	ApiResponseJson,
	SseString,
	SseJsonNode,
	SseJsonDocument,
	SseEvent,
	SseEventString,
	SseEventJsonNode,
	SseEventJsonDocument,
	SseEventJson,
	SseItemString,
	SseItemJsonNode,
	SseItemJsonDocument,
	SseItemJson,
	AsyncEnumerableJsonOrSse,
	CustomDeserializer,
	CustomAsyncEnumerableDeserializer
}

internal enum MethodWrapperKind {
	Task,
	TaskT,
	ValueTask,
	ValueTaskT,
	AsyncEnumerable,
	Observable
}

internal sealed record ReturnSpec(
	string FullReturnTypeName,
	string InnerTypeName,
	string PayloadTypeName,
	bool IsPayloadValueType,
	bool IsInnerNullable,
	bool IsInnerGenericParam,
	bool NeedsNullCheck,
	bool SkipNullableCheck,
	bool ConfigureAwait,
	MethodReturnKind Kind,
	MethodWrapperKind Wrapper,
	string ReturnTypeKindEnumName,
	string WrapperKindEnumName,
	string? CustomDeserializerTypeName,
	bool UseGenericParseMethod,
	string? JsonContextTypeName);

internal sealed record MethodModel(
	int SlotIndex,
	string Name,
	string Accessibility,
	string TypeParameters,
	string TypeArguments,
	string Constraints,
	EquatableArray<MethodParamSpec> Parameters,
	string? CancellationTokenParamName,
	string HttpMethodName,
	string PathTemplate,
	bool IsAbsoluteUrl,
	bool PathHasQuery,
	bool PathEndsWithQuerySeparator,
	string? MethodBaseAddress,
	EquatableArray<PathSegmentSpec> PathSegments,
	EquatableArray<QueryParamSpec> QueryParams,
	EquatableArray<HeaderSpec> StaticHeaders,
	EquatableArray<HeaderParamSpec> DynamicHeaders,
	EquatableArray<MetadataSpec> StaticMetadata,
	EquatableArray<MetadataParamSpec> DynamicMetadata,
	BodyParamSpec? Body,
	ReturnSpec Return,
	string IdGeneratorTypeName,
	BeforeSendSpec? BeforeSend,
	HookSpec? AfterResponse,
	HookSpec? ExceptionFactory,
	bool AllowAnyStatusCode,
	HookSpec? OnSuccess,
	HookSpec? OnError,
	HookSpec? OnSseEventError,
	RetrySpec? MethodRetry,
	TimeoutSpec? MethodTimeout,
	bool IsGenericMethod,
	bool IsOverloaded);

internal sealed record ApiGroupModel(
	bool IsInterface,
	string? Namespace,
	EquatableArray<ContainingTypeInfo> ContainingTypes,
	string Accessibility,
	string Name,
	string TypeParameters,
	string TypeArguments,
	string Constraints,
	string SelfTypeName,
	string FullDisplayName,
	string HintName,
	string ResponseTypeName,
	bool IsDefaultHttpResponse,
	string ProxyTypeName,
	bool ProxyConfigureAwait,
	string? DefaultRetryPredicateTypeName,
	string DefaultTransportBodyTypeName,
	string ResponseDeserializerRoot,
	string? ClassBaseAddress,
	RetrySpec? ClassRetry,
	TimeoutSpec? ClassTimeout,
	EquatableArray<MethodModel> Methods,
	EquatableArray<DiagnosticInfo> Diagnostics);
