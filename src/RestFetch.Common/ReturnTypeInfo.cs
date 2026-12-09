namespace RestFetch;

public enum ReturnTypeKind {
	Other,
	Void,
	Text,
	Stream,
	RawResponse,
	JsonNode,
	JsonDocument,
	ApiResponse,
	SseEvent,
	SseItem,
	SseData,
	ByteArray
}

public enum ReturnTypeWrapperKind {
	Task,
	TaskT,
	ValueTask,
	ValueTaskT,
	AsyncEnumerable,
	Observable
}

public sealed class ReturnTypeInfo(
	Type returnType,
	bool isNullable,
	bool skipNullableCheck,
	bool isGenericParameter,
	ReturnTypeKind returnTypeKind,
	ReturnTypeWrapperKind wrapperKind) {
	public readonly Type ReturnType = returnType;

	public readonly bool IsNullable = isNullable;

	public readonly bool SkipNullableCheck = skipNullableCheck;

	public readonly bool IsGenericParameter = isGenericParameter;

	public readonly ReturnTypeKind ReturnTypeKind = returnTypeKind;

	public readonly ReturnTypeWrapperKind WrapperKind = wrapperKind;
}
