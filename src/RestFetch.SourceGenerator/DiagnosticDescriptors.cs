using Microsoft.CodeAnalysis;

namespace RestFetch.SourceGenerator;

internal static class DiagnosticDescriptors {
	private const string Category = "RestFetch";

	public static readonly DiagnosticDescriptor StructApiGroupNotAllowed = new(
		"RF0001",
		"Struct API group is not supported",
		"API group '{0}' cannot be a struct; only partial class and partial interface are supported",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor MissingPartialModifier = new(
		"RF0002",
		"Missing partial modifier",
		"Type '{0}' and all its containing types must be declared partial",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidHeaderUsage = new(
		"RF0003",
		"Invalid [Header] attribute usage",
		"Invalid [Header] usage on '{0}': {1}",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidMetadataUsage = new(
		"RF0004",
		"Invalid [Metadata] attribute usage",
		"Invalid [Metadata] usage on '{0}': {1}",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidBaseAddress = new(
		"RF0005",
		"Invalid [BaseAddress] attribute",
		"[BaseAddress] on '{0}' cannot be null",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor UnannotatedParameter = new(
		"RF0006",
		"Unannotated request method parameter",
		"Parameter '{0}' on method '{1}' must be annotated with [Param], [Query], [Header], [Metadata], or [Body] (only CancellationToken may be unannotated)",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor MultipleCancellationTokens = new(
		"RF0007",
		"Multiple CancellationToken parameters",
		"Method '{0}' may declare at most one CancellationToken parameter",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor RefLikeOrByRefParameterNotSupported = new(
		"RF0008",
		"Unsupported parameter modifier",
		"Parameter '{0}' on method '{1}' cannot use ref, in, or out modifiers",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor MultipleBodyParameters = new(
		"RF0009",
		"Multiple [Body] parameters",
		"Method '{0}' may declare at most one [Body] parameter",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidBodyParameter = new(
		"RF0010",
		"Invalid [Body] parameter",
		"Invalid [Body] parameter '{0}' on '{1}': {2}",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidParamUsage = new(
		"RF0011",
		"Invalid [Param] usage",
		"Invalid [Param] on '{0}' in method '{1}': {2}",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor PathPlaceholderNotFound = new(
		"RF0012",
		"Path placeholder not matched",
		"Path template '{0}' on method '{1}' does not match [Param] '{2}'",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidQueryAlias = new(
		"RF0013",
		"Invalid [Query] alias",
		"[Query] alias on parameter '{0}' of method '{1}' cannot be null or empty",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor DuplicateParamAlias = new(
		"RF0014",
		"Duplicate [Param] alias",
		"Duplicate [Param] alias '{0}' on method '{1}'",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidQuerySerializer = new(
		"RF0015",
		"Incompatible [Query] serializer",
		"Serializer '{0}' does not implement a compatible query string interface for parameter '{1}' of type '{2}' (ValueOnly={3})",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidBodySerializer = new(
		"RF0016",
		"Incompatible [Body] converter",
		"Converter '{0}' does not implement IRequestBodySerializer for parameter '{1}' of type '{2}'",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor UnsupportedReturnType = new(
		"RF0017",
		"Unsupported return type",
		"Method '{0}' has unsupported return type '{1}'",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidResponseDeserializer = new(
		"RF0018",
		"Incompatible [Response] deserializer",
		"Deserializer '{0}' on method '{1}' does not implement {2}",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidJsonContext = new(
		"RF0019",
		"Invalid JsonContext type",
		"JsonContext '{0}' on '{1}' must derive from System.Text.Json.Serialization.JsonSerializerContext",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidRetryPredicate = new(
		"RF0020",
		"Invalid Retry Predicate type",
		"Retry Predicate '{0}' on '{1}' must implement IRetryPredicate<{2}>",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidOnRetry = new(
		"RF0021",
		"Invalid Retry OnRetry type",
		"Retry OnRetry '{0}' on '{1}' must implement IOnRetry<{2}>",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidParamSerializer = new(
		"RF0022",
		"Incompatible [Param] serializer",
		"Param serializer '{0}' on parameter '{1}' must implement {2}",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidHookContract = new(
		"RF0023",
		"Invalid Hook type",
		"Hook '{0}' on '{1}' does not implement {2}",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InheritedAttributeConflict = new(
		"RF0024",
		"Ambiguous inherited attribute",
		"API group '{0}' inherits conflicting '{1}' declarations from multiple base interfaces; override explicitly on '{0}'",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor UnimplementedInterfaceMethod = new(
		"RF0025",
		"Unimplemented non-HTTP interface method",
		"Interface API group '{0}' contains abstract method '{1}' without an HttpMethod attribute or default implementation",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor CustomResponseRequiresExplicitHandler = new(
		"RF0026",
		"Custom TResponse requires explicit handler",
		"API group '{0}' uses custom TResponse '{1}'; method '{2}' must explicitly specify {3}",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor OverloadResilienceWarning = new(
		"RF0027",
		"Overloaded methods share runtime resilience configuration name",
		"Overloaded method '{0}' on '{1}' shares runtime Add*For(nameof({0})) configuration across all overloads (compile-time attributes remain isolated per overload)",
		Category,
		DiagnosticSeverity.Warning,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor DuplicateAttributeUsage = new(
		"RF0028",
		"Duplicate attribute usage",
		"Duplicate {0} attribute on '{1}'",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidTimeoutConfiguration = new(
		"RF0029",
		"Invalid [Timeout] configuration",
		"Invalid [Timeout] configuration on '{0}': {1}",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor TimeoutRetryBudgetWarning = new(
		"RF0030",
		"AttemptTimeout * (MaxRetryAttempts + 1) exceeds TotalTimeout",
		"On '{0}', AttemptTimeout ({1}s) * (MaxRetryAttempts + 1) ({2}) exceeds TotalTimeout ({3}s); later retry attempts may be cut short by TotalTimeout",
		Category,
		DiagnosticSeverity.Warning,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor InvalidRetryConfiguration = new(
		"RF0031",
		"Invalid [Retry] configuration",
		"Invalid [Retry] configuration on '{0}': {1}",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor MissingJsonContextInfo = new(
		"RestFetch0100",
		"Missing JsonSerializerContext for AOT JSON serialization",
		"Method '{0}' performs JSON serialization/deserialization without specifying JsonContext; reflection fallback will fail under Native AOT",
		Category,
		DiagnosticSeverity.Info,
		isEnabledByDefault: true);

	public static readonly DiagnosticDescriptor UnregisteredDiagnostic = new(
		"RF9999",
		"Unregistered diagnostic",
		"RestFetch encountered an unregistered diagnostic '{0}': {1}",
		Category,
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);
}
