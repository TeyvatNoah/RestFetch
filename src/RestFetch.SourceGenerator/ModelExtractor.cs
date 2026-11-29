using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RestFetch.SourceGenerator;

internal static class ModelExtractor {
	private static readonly SymbolDisplayFormat s_fullyQualifiedFormat = new(
		globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
		miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

	private static readonly SymbolDisplayFormat s_fullyQualifiedNonNullableFormat = new(
		globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
		miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

	private static readonly HashSet<string> s_httpMethodAttributes = new(StringComparer.Ordinal) {
		"RestFetch.GetAttribute",
		"RestFetch.PostAttribute",
		"RestFetch.PutAttribute",
		"RestFetch.PatchAttribute",
		"RestFetch.DeleteAttribute",
		"RestFetch.HeadAttribute",
		"RestFetch.OptionsAttribute",
		"RestFetch.ConnectAttribute",
		"RestFetch.TraceAttribute"
	};

	public static bool IsCandidateType(SyntaxNode node)
		=> node is TypeDeclarationSyntax { BaseList.Types.Count: > 0 } tds
			&& (tds is ClassDeclarationSyntax or InterfaceDeclarationSyntax or StructDeclarationSyntax);

	public static ApiGroupModel? Extract(GeneratorSyntaxContext context, CancellationToken ct) {
		ct.ThrowIfCancellationRequested();
		if (context.Node is not TypeDeclarationSyntax tds) {
			return null;
		}

		if (context.SemanticModel.GetDeclaredSymbol(tds, ct) is not INamedTypeSymbol typeSymbol) {
			return null;
		}

		// 同一 partial 类型跨多个文件声明时, 仅由第一个带基类列表的候选声明触发提取,
		// 避免用户手写无基类列表的 partial 扩展文件排在首位时导致整个 API 组被静默跳过
		SyntaxReference? firstCandidateDecl = null;
		foreach (var declRef in typeSymbol.DeclaringSyntaxReferences) {
			if (declRef.GetSyntax(ct) is TypeDeclarationSyntax { BaseList.Types.Count: > 0 }) {
				firstCandidateDecl = declRef;
				break;
			}
		}

		if (firstCandidateDecl is null || firstCandidateDecl.SyntaxTree != tds.SyntaxTree || firstCandidateDecl.Span != tds.Span) {
			return null;
		}

		if (!TryFindRestFetchApiInterface(typeSymbol, out var responseType)) {
			return null;
		}

		var diagnostics = new List<DiagnosticInfo>();
		var typeLoc = LocationInfo.From(tds.Identifier.GetLocation());

		if (typeSymbol.TypeKind == TypeKind.Struct) {
			diagnostics.Add(new("RF0001", typeLoc, new[] { typeSymbol.ToDisplayString() }.ToImmutableArray().AsEquatableArray()));
			return CreateDiagnosticOnlyModel(typeSymbol, diagnostics);
		}

		if (!AreAllDeclarationsPartial(typeSymbol)) {
			diagnostics.Add(new("RF0002", typeLoc, new[] { typeSymbol.ToDisplayString() }.ToImmutableArray().AsEquatableArray()));
			return CreateDiagnosticOnlyModel(typeSymbol, diagnostics);
		}

		var isInterface = typeSymbol.TypeKind == TypeKind.Interface;
		var responseTypeName = responseType.ToDisplayString(s_fullyQualifiedNonNullableFormat);
		var isDefaultHttpResponse = responseTypeName == "global::System.Net.Http.HttpResponseMessage";

		// 展开继承链并收集类级特性(含多父接口冲突检测)
		var classConfig = ExtractInheritedClassConfig(typeSymbol, responseType, responseTypeName, isDefaultHttpResponse, diagnostics);

		var ns = typeSymbol.ContainingNamespace.IsGlobalNamespace
			? null
			: typeSymbol.ContainingNamespace.ToDisplayString();

		var containingTypes = BuildContainingTypes(typeSymbol);
		var typeParams = FormatTypeParameters(typeSymbol.TypeParameters);
		var typeArgs = FormatTypeArguments(typeSymbol.TypeParameters);
		var constraints = FormatConstraints(typeSymbol.TypeParameters);
		var selfTypeName = isInterface
			? $"{typeSymbol.Name}{typeArgs}.Impl"
			: $"{typeSymbol.Name}{typeArgs}";

		var hintName = BuildHintName(typeSymbol);
		var fullDisplayName = typeSymbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);

		var rawMethods = CollectCandidateMethods(typeSymbol, isInterface, diagnostics);
		var nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
		foreach (var m in rawMethods) {
			nameCounts[m.Name] = nameCounts.TryGetValue(m.Name, out var c) ? c + 1 : 1;
		}

		var methods = new List<MethodModel>(rawMethods.Count);
		var slotIndex = 0;
		foreach (var methodSymbol in rawMethods) {
			ct.ThrowIfCancellationRequested();
			var isOverloaded = nameCounts[methodSymbol.Name] > 1;
			var methodModel = ExtractMethod(
				methodSymbol,
				slotIndex,
				isInterface,
				isOverloaded,
				responseType,
				responseTypeName,
				isDefaultHttpResponse,
				classConfig,
				typeSymbol,
				context.SemanticModel.Compilation,
				diagnostics);
			if (methodModel is not null) {
				methods.Add(methodModel);
				++slotIndex;
			}
		}

		return new ApiGroupModel(
			IsInterface: isInterface,
			Namespace: ns,
			ContainingTypes: containingTypes.ToImmutableArray().AsEquatableArray(),
			Accessibility: FormatAccessibility(typeSymbol.DeclaredAccessibility),
			Name: typeSymbol.Name,
			TypeParameters: typeParams,
			TypeArguments: typeArgs,
			Constraints: constraints,
			SelfTypeName: selfTypeName,
			FullDisplayName: fullDisplayName,
			HintName: hintName,
			ResponseTypeName: responseTypeName,
			IsDefaultHttpResponse: isDefaultHttpResponse,
			ProxyTypeName: classConfig.ProxyTypeName ?? "global::RestFetch.HttpClientProxy",
			ProxyConfigureAwait: classConfig.ProxyConfigureAwait,
			DefaultRetryPredicateTypeName: classConfig.DefaultRetryPredicateTypeName ?? (isDefaultHttpResponse ? "global::RestFetch.DefaultRetryPredicate" : null),
			DefaultTransportBodyTypeName: classConfig.DefaultTransportBodyTypeName ?? "global::System.Net.Http.HttpContent",
			ResponseDeserializerRoot: classConfig.DefaultResponseDeserializerRoot ?? "global::RestFetch.ResponseBodyDeserializer",
			ClassBaseAddress: classConfig.BaseAddress,
			ClassRetry: classConfig.Retry,
			ClassTimeout: classConfig.Timeout,
			Methods: methods.ToImmutableArray().AsEquatableArray(),
			Diagnostics: diagnostics.ToImmutableArray().AsEquatableArray());
	}

	private static ApiGroupModel CreateDiagnosticOnlyModel(INamedTypeSymbol typeSymbol, List<DiagnosticInfo> diagnostics)
		=> new(
			IsInterface: typeSymbol.TypeKind == TypeKind.Interface,
			Namespace: null,
			ContainingTypes: default,
			Accessibility: "public",
			Name: typeSymbol.Name,
			TypeParameters: "",
			TypeArguments: "",
			Constraints: "",
			SelfTypeName: typeSymbol.Name,
			FullDisplayName: typeSymbol.ToDisplayString(),
			HintName: BuildHintName(typeSymbol),
			ResponseTypeName: "global::System.Net.Http.HttpResponseMessage",
			IsDefaultHttpResponse: true,
			ProxyTypeName: "global::RestFetch.HttpClientProxy",
			ProxyConfigureAwait: false,
			DefaultRetryPredicateTypeName: "global::RestFetch.DefaultRetryPredicate",
			DefaultTransportBodyTypeName: "global::System.Net.Http.HttpContent",
			ResponseDeserializerRoot: "global::RestFetch.ResponseBodyDeserializer",
			ClassBaseAddress: null,
			ClassRetry: null,
			ClassTimeout: null,
			Methods: default,
			Diagnostics: diagnostics.ToImmutableArray().AsEquatableArray());

	private static bool TryFindRestFetchApiInterface(INamedTypeSymbol typeSymbol, out INamedTypeSymbol responseType) {
		foreach (var iface in typeSymbol.AllInterfaces) {
			var orig = iface.OriginalDefinition.ToDisplayString();
			if (orig == "RestFetch.IRestFetchApi<TSelf, TResponse>" && iface.TypeArguments.Length == 2
				&& iface.TypeArguments[1] is INamedTypeSymbol resp) {
				responseType = resp;
				return true;
			}
		}

		responseType = null!;
		return false;
	}

	private static bool AreAllDeclarationsPartial(INamedTypeSymbol typeSymbol) {
		for (var current = typeSymbol; current is not null; current = current.ContainingType) {
			var allPartial = false;
			foreach (var decl in current.DeclaringSyntaxReferences) {
				if (decl.GetSyntax() is TypeDeclarationSyntax tds && tds.Modifiers.Any(SyntaxKind.PartialKeyword)) {
					allPartial = true;
					break;
				}
			}

			if (!allPartial) {
				return false;
			}
		}

		return true;
	}

	private static List<ContainingTypeInfo> BuildContainingTypes(INamedTypeSymbol typeSymbol) {
		var stack = new Stack<ContainingTypeInfo>();
		for (var cur = typeSymbol.ContainingType; cur is not null; cur = cur.ContainingType) {
			var keyword = cur.TypeKind switch {
				TypeKind.Interface => "interface",
				TypeKind.Struct => "struct",
				_ => "class"
			};
			stack.Push(new ContainingTypeInfo(
				keyword,
				FormatAccessibility(cur.DeclaredAccessibility),
				cur.Name + FormatTypeParameters(cur.TypeParameters),
				FormatConstraints(cur.TypeParameters)));
		}

		return [.. stack];
	}

	private sealed class ClassConfig {
		public string? BaseAddress;
		public string? ProxyTypeName;
		public bool ProxyConfigureAwait;
		public HookSpec? DefaultExceptionFactory;
		public string? DefaultRetryPredicateTypeName;
		public INamedTypeSymbol? DefaultBodySerializer;
		public string? DefaultTransportBodyTypeName;
		public string? DefaultResponseDeserializerRoot;
		public INamedTypeSymbol? DefaultSimpleResponseDeserializer;
		public INamedTypeSymbol? DefaultSimpleAsyncEnumerableDeserializer;
		public string? IdGeneratorTypeName;
		public BeforeSendSpec? BeforeSend;
		public HookSpec? AfterResponse;
		public HookSpec? ExceptionFactory;
		public bool AllowAnyStatusCode;
		public HookSpec? OnSuccess;
		public HookSpec? OnError;
		public HookSpec? OnSseEventError;
		public RetrySpec? Retry;
		public TimeoutSpec? Timeout;
		public List<HeaderSpec> StaticHeaders = [];
	}

	private static ClassConfig ExtractInheritedClassConfig(
		INamedTypeSymbol typeSymbol,
		INamedTypeSymbol responseType,
		string responseTypeName,
		bool isDefaultHttpResponse,
		List<DiagnosticInfo> diagnostics) {
		var config = new ClassConfig();

		// 收集基类型链(从最远祖先到当前类型)
		var baseTypes = new List<INamedTypeSymbol>();
		if (typeSymbol.TypeKind == TypeKind.Class) {
			var chain = new Stack<INamedTypeSymbol>();
			for (var cur = typeSymbol.BaseType; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType) {
				chain.Push(cur);
			}

			baseTypes.AddRange(chain);
		} else {
			// 接口: 按拓扑顺序(基接口在前)排除 IRestFetchApi* 框架自身接口
			var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
			void VisitInterfaces(INamedTypeSymbol iface) {
				foreach (var b in iface.Interfaces) {
					var ns = b.ContainingNamespace.ToDisplayString();
					if (ns == "RestFetch" && (b.Name.StartsWith("IRestFetchApi", StringComparison.Ordinal) || b.Name == "IDisposable")) {
						continue;
					}
					if (b.SpecialType == SpecialType.System_Object || b.ToDisplayString() == "System.IDisposable") {
						continue;
					}
					VisitInterfaces(b);
					if (visited.Add(b)) {
						baseTypes.Add(b);
					}
				}
			}

			VisitInterfaces(typeSymbol);
		}

		// 检测多直接父接口之间的冲突(仅针对当前类型未显式覆写的类级特性)
		if (typeSymbol.TypeKind == TypeKind.Interface && typeSymbol.Interfaces.Length > 1) {
			CheckMultiInterfaceConflicts(typeSymbol, diagnostics);
		}

		foreach (var bt in baseTypes) {
			ApplyTypeAttributes(bt, config, responseType, responseTypeName, diagnostics, isOwnerType: false);
		}

		ApplyTypeAttributes(typeSymbol, config, responseType, responseTypeName, diagnostics, isOwnerType: true);
		return config;
	}

	private static void CheckMultiInterfaceConflicts(INamedTypeSymbol typeSymbol, List<DiagnosticInfo> diagnostics) {
		var ownAttrs = new HashSet<string>(StringComparer.Ordinal);
		var ownHeaderKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var attr in typeSymbol.GetAttributes()) {
			var fullName = GetAttributeMetadataName(attr);
			ownAttrs.Add(fullName);
			if (fullName == "RestFetch.HeaderAttribute" && attr.ConstructorArguments.Length == 2
				&& attr.ConstructorArguments[0].Value is string hk) {
				ownHeaderKeys.Add(hk);
			}
		}

		var directBases = typeSymbol.Interfaces
			.Where(b => !(b.ContainingNamespace.ToDisplayString() == "RestFetch" && b.Name.StartsWith("IRestFetchApi", StringComparison.Ordinal)))
			.ToList();
		if (directBases.Count < 2) {
			return;
		}

		var singletonAttrs = new[] {
			"RestFetch.BaseAddressAttribute",
			"RestFetch.BeforeSendAttribute`1",
			"RestFetch.AfterResponseAttribute`1",
			"RestFetch.ExceptionFactoryAttribute`1",
			"RestFetch.AllowAnyStatusCodeAttribute",
			"RestFetch.OnSuccessAttribute`1",
			"RestFetch.OnErrorAttribute`1",
			"RestFetch.OnSseEventErrorAttribute`1",
			"RestFetch.IdGeneratorAttribute`1",
			"RestFetch.HttpClientProxyAttribute`1",
			"RestFetch.RetryAttribute",
			"RestFetch.TimeoutAttribute"
		};

		var typeLoc = LocationInfo.From(typeSymbol.Locations.FirstOrDefault());
		foreach (var attrName in singletonAttrs) {
			if (ownAttrs.Contains(attrName)) {
				continue;
			}

			var values = new HashSet<string>(StringComparer.Ordinal);
			foreach (var b in directBases) {
				var found = FindAttributeInHierarchy(b, attrName);
				if (found is not null) {
					values.Add(SerializeAttributeIdentity(found));
				}
			}

			if (values.Count > 1) {
				diagnostics.Add(new("RF0024", typeLoc, new[] { typeSymbol.Name, attrName }.ToImmutableArray().AsEquatableArray()));
			}
		}

		// 若一个父接口声明 [AllowAnyStatusCode] 而另一父接口声明 [ExceptionFactory<T>] 且当前接口未显式覆写, 报冲突 RF0024
		if (!ownAttrs.Contains("RestFetch.AllowAnyStatusCodeAttribute") && !ownAttrs.Contains("RestFetch.ExceptionFactoryAttribute`1")) {
			var hasAllowAny = false;
			var hasExFactory = false;
			foreach (var b in directBases) {
				if (FindAttributeInHierarchy(b, "RestFetch.AllowAnyStatusCodeAttribute") is not null) {
					hasAllowAny = true;
				}
				if (FindAttributeInHierarchy(b, "RestFetch.ExceptionFactoryAttribute`1") is not null) {
					hasExFactory = true;
				}
			}

			if (hasAllowAny && hasExFactory) {
				diagnostics.Add(new("RF0024", typeLoc, new[] { typeSymbol.Name, "RestFetch.AllowAnyStatusCodeAttribute" }.ToImmutableArray().AsEquatableArray()));
			}
		}

		var headersByKey = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
		foreach (var b in directBases) {
			var map = CollectEffectiveHeadersInHierarchy(b);
			foreach (var kv in map) {
				if (ownHeaderKeys.Contains(kv.Key)) {
					continue;
				}
				if (!headersByKey.TryGetValue(kv.Key, out var set)) {
					set = new HashSet<string>(StringComparer.Ordinal);
					headersByKey[kv.Key] = set;
				}
				set.Add(kv.Value ?? "<null>");
			}
		}

		foreach (var kv in headersByKey) {
			if (kv.Value.Count > 1) {
				diagnostics.Add(new("RF0024", typeLoc, new[] { typeSymbol.Name, $"[Header(\"{kv.Key}\")]" }.ToImmutableArray().AsEquatableArray()));
			}
		}
	}

	private static AttributeData? FindAttributeInHierarchy(INamedTypeSymbol sym, string attrMetadataName) {
		foreach (var a in sym.GetAttributes()) {
			if (GetAttributeMetadataName(a) == attrMetadataName) {
				return a;
			}
		}

		if (sym.BaseType is { SpecialType: not SpecialType.System_Object } baseType) {
			var foundInBase = FindAttributeInHierarchy(baseType, attrMetadataName);
			if (foundInBase is not null) {
				return foundInBase;
			}
		}

		foreach (var b in sym.Interfaces) {
			var found = FindAttributeInHierarchy(b, attrMetadataName);
			if (found is not null) {
				return found;
			}
		}

		return null;
	}

	private static Dictionary<string, string?> CollectEffectiveHeadersInHierarchy(INamedTypeSymbol sym) {
		var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
		foreach (var b in sym.Interfaces) {
			foreach (var kv in CollectEffectiveHeadersInHierarchy(b)) {
				result[kv.Key] = kv.Value;
			}
		}

		foreach (var a in sym.GetAttributes()) {
			if (GetAttributeMetadataName(a) == "RestFetch.HeaderAttribute" && a.ConstructorArguments.Length == 2
				&& a.ConstructorArguments[0].Value is string key) {
				result[key] = a.ConstructorArguments[1].Value as string;
			}
		}

		return result;
	}

	private static string SerializeAttributeIdentity(AttributeData a) {
		var typeArgs = a.AttributeClass is { TypeArguments.Length: > 0 }
			? string.Join(",", a.AttributeClass.TypeArguments.Select(t => t.ToDisplayString(s_fullyQualifiedNonNullableFormat)))
			: "";
		var ctorArgs = string.Join(",", a.ConstructorArguments.Select(c => c.Value?.ToString() ?? "<null>"));
		var named = string.Join(",", a.NamedArguments.OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key}={n.Value.Value}"));
		return $"{typeArgs}|{ctorArgs}|{named}";
	}

	private static void ApplyTypeAttributes(
		INamedTypeSymbol sym,
		ClassConfig config,
		INamedTypeSymbol responseType,
		string responseTypeName,
		List<DiagnosticInfo> diagnostics,
		bool isOwnerType) {
		var loc = LocationInfo.From(sym.Locations.FirstOrDefault());

		foreach (var attr in sym.GetAttributes()) {
			var metaName = GetAttributeMetadataName(attr);
			switch (metaName) {
				case "RestFetch.BaseAddressAttribute":
					if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is string ba) {
						config.BaseAddress = ba;
					} else if (isOwnerType) {
						diagnostics.Add(new("RF0005", loc, new[] { sym.Name }.ToImmutableArray().AsEquatableArray()));
					}
					break;

				case "RestFetch.HeaderAttribute":
					if (attr.ConstructorArguments.Length != 2 || attr.ConstructorArguments[0].Value is not string hKey) {
						if (isOwnerType) {
							diagnostics.Add(new("RF0003", loc, new[] { sym.Name, "Static [Header] on type must use (string key, string? value)" }.ToImmutableArray().AsEquatableArray()));
						}
					} else {
						MergeHeader(config.StaticHeaders, hKey, attr.ConstructorArguments[1].Value as string);
					}
					break;

				case "RestFetch.HttpClientProxyAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 } proxyAttr && proxyAttr.TypeArguments[0] is INamedTypeSymbol proxySym) {
						if (!ImplementsProxyInterface(proxySym, responseType)) {
							if (isOwnerType) {
								diagnostics.Add(new("RF0023", loc, new[] { proxySym.ToDisplayString(), sym.Name, $"IHttpClientProxy<{proxySym.Name}, {responseType.Name}>" }.ToImmutableArray().AsEquatableArray()));
							}
						} else {
							config.ProxyTypeName = proxySym.ToDisplayString(s_fullyQualifiedNonNullableFormat);
							config.ProxyConfigureAwait = GetNamedBool(attr, "ConfigureAwait") ?? false;
							ExtractTransportDefaults(proxySym, responseType, config);
						}
					}
					break;

				case "RestFetch.IdGeneratorAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 }) {
						config.IdGeneratorTypeName = attr.AttributeClass.TypeArguments[0].ToDisplayString(s_fullyQualifiedNonNullableFormat);
					}
					break;

				case "RestFetch.BeforeSendAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 } bsAttr && bsAttr.TypeArguments[0] is INamedTypeSymbol bsSym) {
						var isAny = ImplementsInterfaceByMetadataName(bsSym, "RestFetch.IBeforeSendHookAny");
						var isTyped = ImplementsInterfaceByMetadataName(bsSym, "RestFetch.IBeforeSendHook`1");
						if (!isAny && !isTyped) {
							if (isOwnerType) {
								diagnostics.Add(new("RF0023", loc, new[] { bsSym.ToDisplayString(), sym.Name, "IBeforeSendHook, IBeforeSendHook<T>, or IBeforeSendHookAny" }.ToImmutableArray().AsEquatableArray()));
							}
						} else {
							config.BeforeSend = new BeforeSendSpec(
								bsSym.ToDisplayString(s_fullyQualifiedNonNullableFormat),
								GetNamedBool(attr, "ConfigureAwait") ?? false,
								isAny);
						}
					}
					break;

				case "RestFetch.AfterResponseAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 } arAttr && arAttr.TypeArguments[0] is INamedTypeSymbol arSym) {
						if (!ImplementsGenericInterfaceWithArg(arSym, "RestFetch.IAfterResponseHook`1", responseType)) {
							if (isOwnerType) {
								diagnostics.Add(new("RF0023", loc, new[] { arSym.ToDisplayString(), sym.Name, $"IAfterResponseHook<{responseType.Name}>" }.ToImmutableArray().AsEquatableArray()));
							}
						} else {
							config.AfterResponse = new HookSpec(
								arSym.ToDisplayString(s_fullyQualifiedNonNullableFormat),
								GetNamedBool(attr, "ConfigureAwait") ?? false);
						}
					}
					break;

				case "RestFetch.ExceptionFactoryAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 } efAttr && efAttr.TypeArguments[0] is INamedTypeSymbol efSym) {
						if (!ImplementsGenericInterfaceWithArg(efSym, "RestFetch.IExceptionFactory`1", responseType)) {
							if (isOwnerType) {
								diagnostics.Add(new("RF0023", loc, new[] { efSym.ToDisplayString(), sym.Name, $"IExceptionFactory<{responseType.Name}>" }.ToImmutableArray().AsEquatableArray()));
							}
						} else {
							config.ExceptionFactory = new HookSpec(
								efSym.ToDisplayString(s_fullyQualifiedNonNullableFormat),
								GetNamedBool(attr, "ConfigureAwait") ?? false);
						}
					}
					break;

				case "RestFetch.AllowAnyStatusCodeAttribute":
					config.AllowAnyStatusCode = true;
					break;

				case "RestFetch.OnSuccessAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 }) {
						config.OnSuccess = new HookSpec(
							attr.AttributeClass.TypeArguments[0].ToDisplayString(s_fullyQualifiedNonNullableFormat),
							GetNamedBool(attr, "ConfigureAwait") ?? false);
					}
					break;

				case "RestFetch.OnErrorAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 }) {
						config.OnError = new HookSpec(
							attr.AttributeClass.TypeArguments[0].ToDisplayString(s_fullyQualifiedNonNullableFormat),
							GetNamedBool(attr, "ConfigureAwait") ?? false);
					}
					break;

				case "RestFetch.OnSseEventErrorAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 }) {
						config.OnSseEventError = new HookSpec(
							attr.AttributeClass.TypeArguments[0].ToDisplayString(s_fullyQualifiedNonNullableFormat),
							GetNamedBool(attr, "ConfigureAwait") ?? false);
					}
					break;

				case "RestFetch.RetryAttribute":
					config.Retry = ParseRetryAttribute(attr, sym.Name, responseType, responseTypeName, loc, isOwnerType ? diagnostics : null);
					break;

				case "RestFetch.TimeoutAttribute":
					config.Timeout = ParseTimeoutAttribute(attr, sym.Name, loc, isOwnerType ? diagnostics : null);
					break;
			}
		}
	}

	private static void ExtractTransportDefaults(INamedTypeSymbol proxySym, INamedTypeSymbol responseType, ClassConfig config) {
		config.DefaultExceptionFactory = null;
		config.DefaultRetryPredicateTypeName = null;
		config.DefaultBodySerializer = null;
		config.DefaultTransportBodyTypeName = null;
		config.DefaultResponseDeserializerRoot = null;
		config.DefaultSimpleResponseDeserializer = null;
		config.DefaultSimpleAsyncEnumerableDeserializer = null;

		AttributeData? defaultsAttr = null;
		for (var cur = proxySym; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType) {
			foreach (var a in cur.GetAttributes()) {
				if (GetAttributeMetadataName(a) == "RestFetch.TransportDefaultsAttribute") {
					defaultsAttr = a;
					break;
				}
			}

			if (defaultsAttr is not null) {
				break;
			}
		}

		if (defaultsAttr is null) {
			return;
		}

		foreach (var named in defaultsAttr.NamedArguments) {
			if (named.Value.Value is not INamedTypeSymbol targetSym) {
				continue;
			}

			switch (named.Key) {
				case "ExceptionFactory":
					if (ImplementsGenericInterfaceWithArg(targetSym, "RestFetch.IExceptionFactory`1", responseType)) {
						config.DefaultExceptionFactory = new HookSpec(
							targetSym.ToDisplayString(s_fullyQualifiedNonNullableFormat),
							ConfigureAwait: false);
					}
					break;

				case "RetryPredicate":
					if (ImplementsGenericInterfaceWithArg(targetSym, "RestFetch.IRetryPredicate`1", responseType)) {
						config.DefaultRetryPredicateTypeName = targetSym.ToDisplayString(s_fullyQualifiedNonNullableFormat);
					}
					break;

				case "BodySerializer":
					foreach (var iface in targetSym.AllInterfaces) {
						if (iface.OriginalDefinition.ToDisplayString() == "RestFetch.IRequestBodySerializer<TRequestBodyContent>"
							&& iface.TypeArguments.Length == 1) {
							config.DefaultBodySerializer = targetSym;
							config.DefaultTransportBodyTypeName = iface.TypeArguments[0].ToDisplayString(s_fullyQualifiedNonNullableFormat);
							break;
						}
					}
					break;

				case "ResponseDeserializer":
					if (IsFullResponseDeserializerSuite(targetSym)) {
						config.DefaultResponseDeserializerRoot = targetSym.ToDisplayString(s_fullyQualifiedNonNullableFormat);
					} else if (ImplementsInterfaceByMetadataName(targetSym, "RestFetch.IResponseBodyDeserializer`1")
						|| ImplementsInterfaceByMetadataName(targetSym, "RestFetch.IResponseBodyDeserializer`2")) {
						config.DefaultSimpleResponseDeserializer = targetSym;
					}
					break;

				case "AsyncEnumerableDeserializer":
					if (ImplementsInterfaceByMetadataName(targetSym, "RestFetch.IResponseAsyncEnumerableDeserializer`1")
						|| ImplementsInterfaceByMetadataName(targetSym, "RestFetch.IResponseAsyncEnumerableDeserializer`2")) {
						config.DefaultSimpleAsyncEnumerableDeserializer = targetSym;
					}
					break;
			}
		}
	}

	private static bool IsFullResponseDeserializerSuite(INamedTypeSymbol type) {
		var required = new[] { "Stream", "PlainText", "JsonNode", "JsonDocument", "Json", "ApiResponse", "AsyncEnumerable" };
		foreach (var name in required) {
			var found = false;
			foreach (var nested in type.GetTypeMembers(name)) {
				if (nested.DeclaredAccessibility == Accessibility.Public) {
					found = true;
					break;
				}
			}

			if (!found) {
				return false;
			}
		}

		return true;
	}

	private static List<IMethodSymbol> CollectCandidateMethods(
		INamedTypeSymbol typeSymbol,
		bool isInterface,
		List<DiagnosticInfo> diagnostics) {
		var result = new List<IMethodSymbol>();

		if (!isInterface) {
			foreach (var member in typeSymbol.GetMembers().OfType<IMethodSymbol>()) {
				if (member.MethodKind != MethodKind.Ordinary) {
					continue;
				}
				if (member.IsPartialDefinition && FindHttpMethodAttribute(member) is not null) {
					result.Add(member);
				}
			}

			return result;
		}

		// partial interface: 包含自身与所有父接口的抽象方法
		var allInterfaces = new List<INamedTypeSymbol> { typeSymbol };
		foreach (var iface in typeSymbol.AllInterfaces) {
			var ns = iface.ContainingNamespace.ToDisplayString();
			if (ns == "RestFetch" && iface.Name.StartsWith("IRestFetchApi", StringComparison.Ordinal)) {
				continue;
			}
			if (iface.ToDisplayString() == "System.IDisposable") {
				continue;
			}
			allInterfaces.Add(iface);
		}

		foreach (var iface in allInterfaces) {
			foreach (var member in iface.GetMembers().OfType<IMethodSymbol>()) {
				if (member.MethodKind != MethodKind.Ordinary || member.IsStatic) {
					continue;
				}

				if (FindHttpMethodAttribute(member) is not null) {
					result.Add(member);
				} else if (member.IsAbstract) {
					// 无默认接口实现(DIM)且无 HttpMethodAttribute 的抽象方法报专用诊断 RF0025
					var loc = LocationInfo.From(member.Locations.FirstOrDefault());
					diagnostics.Add(new("RF0025", loc, new[] { typeSymbol.Name, member.Name }.ToImmutableArray().AsEquatableArray()));
				}
			}
		}

		return result;
	}

	private static MethodModel? ExtractMethod(
		IMethodSymbol method,
		int slotIndex,
		bool isInterface,
		bool isOverloaded,
		INamedTypeSymbol responseType,
		string responseTypeName,
		bool isDefaultHttpResponse,
		ClassConfig classConfig,
		INamedTypeSymbol ownerType,
		Compilation compilation,
		List<DiagnosticInfo> diagnostics) {
		var methodLoc = LocationInfo.From(method.Locations.FirstOrDefault());
		AttributeData? httpAttr = null;
		var httpAttrCount = 0;
		foreach (var attr in method.GetAttributes()) {
			if (s_httpMethodAttributes.Contains(GetAttributeMetadataName(attr))) {
				httpAttr ??= attr;
				++httpAttrCount;
			}
		}
		if (httpAttr is null) {
			return null;
		}
		if (httpAttrCount > 1) {
			diagnostics.Add(new("RF0028", methodLoc, new[] { "HttpMethod", method.Name }.ToImmutableArray().AsEquatableArray()));
		}

		var httpMethodName = GetHttpMethodEnumName(httpAttr);
		var pathTemplate = httpAttr.ConstructorArguments.Length > 0 && httpAttr.ConstructorArguments[0].Value is string pathArg
			? pathArg
			: "/";

		var isAbsoluteUrl = IsAbsoluteUrlTemplate(pathTemplate);
		var pathHasQuery = pathTemplate.IndexOf('?') >= 0;
		var pathEndsWithQuerySep = pathTemplate.EndsWith("?", StringComparison.Ordinal) || pathTemplate.EndsWith("&", StringComparison.Ordinal);

		string? methodBaseAddress = null;
		var staticHeaders = new List<HeaderSpec>(classConfig.StaticHeaders);
		var staticMetadata = new List<MetadataSpec>();
		var idGeneratorTypeName = classConfig.IdGeneratorTypeName ?? "global::RestFetch.RequestIdGenerator";
		var beforeSend = classConfig.BeforeSend;
		var afterResponse = classConfig.AfterResponse;
		var exceptionFactory = classConfig.ExceptionFactory ?? classConfig.DefaultExceptionFactory;
		var allowAnyStatusCode = classConfig.AllowAnyStatusCode;
		var onSuccess = classConfig.OnSuccess;
		var onError = classConfig.OnError;
		var onSseEventError = classConfig.OnSseEventError;
		RetrySpec? methodRetry = null;
		TimeoutSpec? methodTimeout = null;
		AttributeData? responseAttr = null;

		foreach (var attr in method.GetAttributes()) {
			var metaName = GetAttributeMetadataName(attr);
			switch (metaName) {
				case "RestFetch.BaseAddressAttribute":
					if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is string ba) {
						methodBaseAddress = ba;
					} else {
						diagnostics.Add(new("RF0005", methodLoc, new[] { method.Name }.ToImmutableArray().AsEquatableArray()));
					}
					break;

				case "RestFetch.HeaderAttribute":
					if (attr.ConstructorArguments.Length != 2 || attr.ConstructorArguments[0].Value is not string hKey) {
						diagnostics.Add(new("RF0003", methodLoc, new[] { method.Name, "Static [Header] on method must use (string key, string? value)" }.ToImmutableArray().AsEquatableArray()));
					} else {
						MergeHeader(staticHeaders, hKey, attr.ConstructorArguments[1].Value as string);
					}
					break;

				case "RestFetch.MetadataAttribute":
					if (attr.ConstructorArguments.Length != 2 || attr.ConstructorArguments[0].Value is not string mKey) {
						diagnostics.Add(new("RF0004", methodLoc, new[] { method.Name, "Static [Metadata] on method must use (string key, object? value)" }.ToImmutableArray().AsEquatableArray()));
					} else {
						MergeMetadata(staticMetadata, mKey, FormatTypedConstant(attr.ConstructorArguments[1]));
					}
					break;

				case "RestFetch.IdGeneratorAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 }) {
						idGeneratorTypeName = attr.AttributeClass.TypeArguments[0].ToDisplayString(s_fullyQualifiedNonNullableFormat);
					}
					break;

				case "RestFetch.BeforeSendAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 } bsAttr && bsAttr.TypeArguments[0] is INamedTypeSymbol bsSym) {
						var isAny = ImplementsInterfaceByMetadataName(bsSym, "RestFetch.IBeforeSendHookAny");
						var isTyped = ImplementsInterfaceByMetadataName(bsSym, "RestFetch.IBeforeSendHook`1");
						if (!isAny && !isTyped) {
							diagnostics.Add(new("RF0023", methodLoc, new[] { bsSym.ToDisplayString(), method.Name, "IBeforeSendHook, IBeforeSendHook<T>, or IBeforeSendHookAny" }.ToImmutableArray().AsEquatableArray()));
						} else {
							beforeSend = new BeforeSendSpec(
								bsSym.ToDisplayString(s_fullyQualifiedNonNullableFormat),
								GetNamedBool(attr, "ConfigureAwait") ?? false,
								isAny);
						}
					}
					break;

				case "RestFetch.AfterResponseAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 } arAttr && arAttr.TypeArguments[0] is INamedTypeSymbol arSym) {
						if (!ImplementsGenericInterfaceWithArg(arSym, "RestFetch.IAfterResponseHook`1", responseType)) {
							diagnostics.Add(new("RF0023", methodLoc, new[] { arSym.ToDisplayString(), method.Name, $"IAfterResponseHook<{responseType.Name}>" }.ToImmutableArray().AsEquatableArray()));
						} else {
							afterResponse = new HookSpec(
								arSym.ToDisplayString(s_fullyQualifiedNonNullableFormat),
								GetNamedBool(attr, "ConfigureAwait") ?? false);
						}
					}
					break;

				case "RestFetch.ExceptionFactoryAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 } efAttr && efAttr.TypeArguments[0] is INamedTypeSymbol efSym) {
						if (!ImplementsGenericInterfaceWithArg(efSym, "RestFetch.IExceptionFactory`1", responseType)) {
							diagnostics.Add(new("RF0023", methodLoc, new[] { efSym.ToDisplayString(), method.Name, $"IExceptionFactory<{responseType.Name}>" }.ToImmutableArray().AsEquatableArray()));
						} else {
							exceptionFactory = new HookSpec(
								efSym.ToDisplayString(s_fullyQualifiedNonNullableFormat),
								GetNamedBool(attr, "ConfigureAwait") ?? false);
						}
					}
					break;

				case "RestFetch.AllowAnyStatusCodeAttribute":
					allowAnyStatusCode = true;
					break;

				case "RestFetch.OnSuccessAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 }) {
						onSuccess = new HookSpec(
							attr.AttributeClass.TypeArguments[0].ToDisplayString(s_fullyQualifiedNonNullableFormat),
							GetNamedBool(attr, "ConfigureAwait") ?? false);
					}
					break;

				case "RestFetch.OnErrorAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 }) {
						onError = new HookSpec(
							attr.AttributeClass.TypeArguments[0].ToDisplayString(s_fullyQualifiedNonNullableFormat),
							GetNamedBool(attr, "ConfigureAwait") ?? false);
					}
					break;

				case "RestFetch.OnSseEventErrorAttribute`1":
					if (attr.AttributeClass is { TypeArguments.Length: 1 }) {
						onSseEventError = new HookSpec(
							attr.AttributeClass.TypeArguments[0].ToDisplayString(s_fullyQualifiedNonNullableFormat),
							GetNamedBool(attr, "ConfigureAwait") ?? false);
					}
					break;

				case "RestFetch.RetryAttribute":
					methodRetry = ParseRetryAttribute(attr, method.Name, responseType, responseTypeName, methodLoc, diagnostics);
					break;

				case "RestFetch.TimeoutAttribute":
					methodTimeout = ParseTimeoutAttribute(attr, method.Name, methodLoc, diagnostics);
					break;

				case "RestFetch.ResponseAttribute":
				case "RestFetch.ResponseAttribute`1":
					if (responseAttr is not null) {
						diagnostics.Add(new("RF0028", methodLoc, new[] { "[Response]", method.Name }.ToImmutableArray().AsEquatableArray()));
					} else {
						responseAttr = attr;
					}
					break;
			}
		}

		// 参数提取(允许角色叠加, 仅 CancellationToken 免注解)
		var paramSpecs = new List<MethodParamSpec>(method.Parameters.Length);
		var paramRoles = new Dictionary<string, (int Index, IParameterSymbol Sym, AttributeData Attr, string Alias, bool UrlEncode, INamedTypeSymbol? CustomSerializer)>(StringComparer.Ordinal);
		var queryParams = new List<QueryParamSpec>();
		var dynamicHeaders = new List<HeaderParamSpec>();
		var dynamicMetadata = new List<MetadataParamSpec>();
		BodyParamSpec? bodySpec = null;
		string? ctParamName = null;

		for (var i = 0; i < method.Parameters.Length; ++i) {
			var p = method.Parameters[i];
			var pLoc = LocationInfo.From(p.Locations.FirstOrDefault()) ?? methodLoc;

			if (p.RefKind != RefKind.None) {
				diagnostics.Add(new("RF0008", pLoc, new[] { p.Name, method.Name }.ToImmutableArray().AsEquatableArray()));
			}

			paramSpecs.Add(new MethodParamSpec(
				p.Name,
				p.Type.ToDisplayString(s_fullyQualifiedFormat),
				FormatParameterDefault(p)));

			var isCt = p.Type.ToDisplayString(s_fullyQualifiedNonNullableFormat) == "global::System.Threading.CancellationToken";
			var hasRole = false;
			var hasParamRole = false;
			var hasQueryRole = false;
			var hasHeaderRole = false;
			var hasMetadataRole = false;

			foreach (var attr in p.GetAttributes()) {
				var metaName = GetAttributeMetadataName(attr);
				switch (metaName) {
					case "RestFetch.ParamAttribute":
					case "RestFetch.ParamAttribute`1":
						hasRole = true;
						if (hasParamRole) {
							diagnostics.Add(new("RF0028", pLoc, new[] { "[Param]", $"{p.Name} in {method.Name}" }.ToImmutableArray().AsEquatableArray()));
						} else {
							hasParamRole = true;
							ExtractParamRole(p, i, attr, method.Name, pLoc, paramRoles, diagnostics);
						}
						break;

					case "RestFetch.QueryAttribute":
					case "RestFetch.QueryAttribute`1":
						hasRole = true;
						if (hasQueryRole) {
							diagnostics.Add(new("RF0028", pLoc, new[] { "[Query]", $"{p.Name} in {method.Name}" }.ToImmutableArray().AsEquatableArray()));
						} else {
							hasQueryRole = true;
							ExtractQueryRole(p, i, attr, method.Name, pLoc, queryParams, compilation, diagnostics);
						}
						break;

					case "RestFetch.HeaderAttribute":
						hasRole = true;
						if (hasHeaderRole) {
							diagnostics.Add(new("RF0028", pLoc, new[] { "[Header]", $"{p.Name} in {method.Name}" }.ToImmutableArray().AsEquatableArray()));
						} else {
							hasHeaderRole = true;
							ExtractHeaderRole(p, i, attr, method.Name, pLoc, dynamicHeaders, diagnostics);
						}
						break;

					case "RestFetch.MetadataAttribute":
						hasRole = true;
						if (hasMetadataRole) {
							diagnostics.Add(new("RF0028", pLoc, new[] { "[Metadata]", $"{p.Name} in {method.Name}" }.ToImmutableArray().AsEquatableArray()));
						} else {
							hasMetadataRole = true;
							ExtractMetadataRole(p, i, attr, method.Name, pLoc, dynamicMetadata, diagnostics);
						}
						break;

					case "RestFetch.BodyAttribute":
					case "RestFetch.BodyAttribute`1":
						hasRole = true;
						if (bodySpec is not null) {
							diagnostics.Add(new("RF0009", pLoc, new[] { method.Name }.ToImmutableArray().AsEquatableArray()));
						} else {
							bodySpec = ExtractBodyRole(p, i, attr, method.Name, pLoc, classConfig, compilation, diagnostics);
						}
						break;
				}
			}

			if (!hasRole) {
				if (isCt) {
					if (ctParamName is not null) {
						diagnostics.Add(new("RF0007", pLoc, new[] { method.Name }.ToImmutableArray().AsEquatableArray()));
					} else {
						ctParamName = p.Name;
					}
				} else {
					diagnostics.Add(new("RF0006", pLoc, new[] { p.Name, method.Name }.ToImmutableArray().AsEquatableArray()));
				}
			}
		}

		// 校验 [BeforeSend] 与端点传输请求体类型兼容性(含无 [Body] 方法, ADR-0010 / Q15)
		if (beforeSend is not null && !beforeSend.IsGenericAny) {
			var bsAttr = FindEffectiveBeforeSendAttribute(method, ownerType);
			if (bsAttr?.AttributeClass is { TypeArguments.Length: 1 } && bsAttr.AttributeClass.TypeArguments[0] is INamedTypeSymbol bsHookSym) {
				var acceptedBodyType = GetBeforeSendAcceptedBodyType(bsHookSym);
				var expectedTransportBodyTypeName = bodySpec?.TransportBodyTypeName
					?? classConfig.DefaultTransportBodyTypeName
					?? "global::System.Net.Http.HttpContent";
				var transportType = ResolveTransportBodyTypeSymbol(expectedTransportBodyTypeName, compilation);
				if (acceptedBodyType is not null && transportType is not null) {
					var conv = compilation.ClassifyConversion(transportType, acceptedBodyType);
					if (!conv.IsImplicit) {
						diagnostics.Add(new("RF0023", methodLoc, new[] { bsHookSym.ToDisplayString(), method.Name, $"IBeforeSendHook<{expectedTransportBodyTypeName}> or IBeforeSendHookAny" }.ToImmutableArray().AsEquatableArray()));
					}
				}
			}
		}

		// 解析路径模板与 [Param] 占位符匹配(含嵌套可空段校验 RF0011)
		var pathSegments = ParsePathTemplate(pathTemplate, method.Name, methodLoc, paramRoles, diagnostics);

		// 解析返回类型
		var returnSpec = ExtractReturnSpec(method, responseAttr, responseType, responseTypeName, isDefaultHttpResponse, classConfig, methodLoc, compilation, diagnostics);
		if (returnSpec is null) {
			return null;
		}

		var effectiveRetry = methodRetry ?? classConfig.Retry;
		var effectiveTimeout = methodTimeout ?? classConfig.Timeout;

		// 自定义 TResponse 强校验(Q26 / RF0026)
		if (!isDefaultHttpResponse) {
			if (returnSpec.Kind != MethodReturnKind.RawResponse && !allowAnyStatusCode && exceptionFactory is null) {
				diagnostics.Add(new("RF0026", methodLoc, new[] { ownerType.Name, responseType.Name, method.Name, $"[ExceptionFactory<T>] implementing IExceptionFactory<{responseType.Name}> or [AllowAnyStatusCode]" }.ToImmutableArray().AsEquatableArray()));
			}

			if (effectiveRetry is { Ignore: false, PredicateTypeName: null } && classConfig.DefaultRetryPredicateTypeName is null) {
				diagnostics.Add(new("RF0026", methodLoc, new[] { ownerType.Name, responseType.Name, method.Name, $"[Retry(Predicate = typeof(...))] implementing IRetryPredicate<{responseType.Name}>" }.ToImmutableArray().AsEquatableArray()));
			}
		}

		// 编译期 AttemptTimeout * (MaxRetryAttempts + 1) > TotalTimeout 警告(RF0030)
		if (effectiveTimeout is { Ignore: false, AttemptTimeout: > 0 and var effAtt, TotalTimeout: > 0 and var effTot }
			&& effAtt <= effTot
			&& effectiveRetry is { Ignore: false, MaxRetryAttempts: > 0 and var effMaxRetries }
			&& effAtt * (effMaxRetries + 1) > effTot) {
			diagnostics.Add(new("RF0030", methodLoc, new[] {
				method.Name,
				effAtt.ToString(CultureInfo.InvariantCulture),
				(effMaxRetries + 1).ToString(CultureInfo.InvariantCulture),
				effTot.ToString(CultureInfo.InvariantCulture)
			}.ToImmutableArray().AsEquatableArray()));
		}

		// 重载配置了(或从类级继承了) Retry/Timeout 时发警告级诊断(RF0027)
		if (isOverloaded && ((effectiveRetry is { Ignore: false }) || (effectiveTimeout is { Ignore: false }))) {
			diagnostics.Add(new("RF0027", methodLoc, new[] { method.Name, ownerType.Name }.ToImmutableArray().AsEquatableArray()));
		}

		// 缺少 JsonContext 的信息提示(RestFetch0100)
		var needsJsonResponse = returnSpec.Kind is MethodReturnKind.Json or MethodReturnKind.ApiResponseJson
			or MethodReturnKind.SseEventJson or MethodReturnKind.SseItemJson or MethodReturnKind.AsyncEnumerableJsonOrSse;
		if (needsJsonResponse && returnSpec.JsonContextTypeName is null) {
			diagnostics.Add(new("RestFetch0100", methodLoc, new[] { method.Name }.ToImmutableArray().AsEquatableArray()));
		}

		return new MethodModel(
			SlotIndex: slotIndex,
			Name: method.Name,
			Accessibility: isInterface ? "public" : FormatAccessibility(method.DeclaredAccessibility),
			TypeParameters: FormatTypeParameters(method.TypeParameters),
			TypeArguments: FormatTypeArguments(method.TypeParameters),
			Constraints: FormatConstraints(method.TypeParameters),
			Parameters: paramSpecs.ToImmutableArray().AsEquatableArray(),
			CancellationTokenParamName: ctParamName,
			HttpMethodName: httpMethodName,
			PathTemplate: pathTemplate,
			IsAbsoluteUrl: isAbsoluteUrl,
			PathHasQuery: pathHasQuery,
			PathEndsWithQuerySeparator: pathEndsWithQuerySep,
			MethodBaseAddress: methodBaseAddress,
			PathSegments: pathSegments.ToImmutableArray().AsEquatableArray(),
			QueryParams: queryParams.ToImmutableArray().AsEquatableArray(),
			StaticHeaders: staticHeaders.ToImmutableArray().AsEquatableArray(),
			DynamicHeaders: dynamicHeaders.ToImmutableArray().AsEquatableArray(),
			StaticMetadata: staticMetadata.ToImmutableArray().AsEquatableArray(),
			DynamicMetadata: dynamicMetadata.ToImmutableArray().AsEquatableArray(),
			Body: bodySpec,
			Return: returnSpec,
			IdGeneratorTypeName: idGeneratorTypeName,
			BeforeSend: beforeSend,
			AfterResponse: afterResponse,
			ExceptionFactory: exceptionFactory,
			AllowAnyStatusCode: allowAnyStatusCode,
			OnSuccess: onSuccess,
			OnError: onError,
			OnSseEventError: onSseEventError,
			MethodRetry: methodRetry,
			MethodTimeout: methodTimeout,
			IsGenericMethod: method.TypeParameters.Length > 0,
			IsOverloaded: isOverloaded);
	}

	private static void ExtractParamRole(
		IParameterSymbol p,
		int index,
		AttributeData attr,
		string methodName,
		LocationInfo? pLoc,
		Dictionary<string, (int Index, IParameterSymbol Sym, AttributeData Attr, string Alias, bool UrlEncode, INamedTypeSymbol? CustomSerializer)> paramRoles,
		List<DiagnosticInfo> diagnostics) {
		if (IsNullableType(p.Type)) {
			diagnostics.Add(new("RF0011", pLoc, new[] { p.Name, methodName, "[Param] does not allow nullable types" }.ToImmutableArray().AsEquatableArray()));
			return;
		}

		var alias = p.Name;
		if (attr.ConstructorArguments.Length == 1) {
			if (attr.ConstructorArguments[0].Value is not string explicitAlias || string.IsNullOrEmpty(explicitAlias)) {
				diagnostics.Add(new("RF0011", pLoc, new[] { p.Name, methodName, "[Param] alias cannot be null or empty" }.ToImmutableArray().AsEquatableArray()));
				return;
			}
			alias = explicitAlias;
		}

		if (paramRoles.ContainsKey(alias)) {
			diagnostics.Add(new("RF0014", pLoc, new[] { alias, methodName }.ToImmutableArray().AsEquatableArray()));
			return;
		}

		var urlEncode = GetNamedBool(attr, "UrlEncode") ?? true;
		INamedTypeSymbol? customSerializer = null;
		if (attr.AttributeClass is { IsGenericType: true, TypeArguments.Length: 1 } && attr.AttributeClass.TypeArguments[0] is INamedTypeSymbol serSym) {
			customSerializer = serSym;
		}

		paramRoles[alias] = (index, p, attr, alias, urlEncode, customSerializer);
	}

	private static List<PathSegmentSpec> ParsePathTemplate(
		string template,
		string methodName,
		LocationInfo? methodLoc,
		Dictionary<string, (int Index, IParameterSymbol Sym, AttributeData Attr, string Alias, bool UrlEncode, INamedTypeSymbol? CustomSerializer)> paramRoles,
		List<DiagnosticInfo> diagnostics) {
		var segments = new List<PathSegmentSpec>();
		var matchedAliases = new HashSet<string>(StringComparer.Ordinal);
		var pos = 0;

		while (pos < template.Length) {
			var open = template.IndexOf('{', pos);
			if (open < 0) {
				segments.Add(new PathSegmentSpec(false, template.Substring(pos), -1, "", null, false, false, null, false, ""));
				break;
			}

			if (open > pos) {
				segments.Add(new PathSegmentSpec(false, template.Substring(pos, open - pos), -1, "", null, false, false, null, false, ""));
			}

			var close = template.IndexOf('}', open + 1);
			if (close < 0) {
				segments.Add(new PathSegmentSpec(false, template.Substring(open), -1, "", null, false, false, null, false, ""));
				break;
			}

			var expr = template.Substring(open + 1, close - open - 1);
			var dotIndex = expr.IndexOf('.');
			var rootName = dotIndex >= 0 ? expr.Substring(0, dotIndex) : expr;
			var memberChain = dotIndex >= 0 ? expr.Substring(dotIndex + 1) : null;

			if (!paramRoles.TryGetValue(rootName, out var entry)) {
				// 成员访问允许用参数名匹配(设计文档 L774: 字段访问时 Alias 被忽略)
				var byParamName = paramRoles.Values.FirstOrDefault(v => v.Sym.Name == rootName);
				if (byParamName.Sym is null) {
					diagnostics.Add(new("RF0012", methodLoc, new[] { template, methodName, expr }.ToImmutableArray().AsEquatableArray()));
					pos = close + 1;
					continue;
				}
				entry = byParamName;
			}

			matchedAliases.Add(entry.Alias);

			var targetType = entry.Sym.Type;
			if (memberChain is not null) {
				targetType = ResolveMemberChain(entry.Sym.Type, memberChain, entry.Sym.Name, methodName, methodLoc, diagnostics) ?? entry.Sym.Type;
			}

			string? validatedCustomSerializerType = null;
			if (entry.CustomSerializer is { } serSym) {
				var expectedIface = entry.UrlEncode ? "RestFetch.IParamEncodeSerializer`2" : "RestFetch.IParamSerializer`2";
				if (!ImplementsParamSerializerFor(serSym, expectedIface, targetType)) {
					var pLoc = LocationInfo.From(entry.Sym.Locations.FirstOrDefault()) ?? methodLoc;
					var ifaceLabel = entry.UrlEncode ? $"IParamEncodeSerializer<{targetType.Name}, TReturn>" : $"IParamSerializer<{targetType.Name}, TReturn>";
					diagnostics.Add(new("RF0022", pLoc, new[] { serSym.ToDisplayString(), entry.Sym.Name, ifaceLabel }.ToImmutableArray().AsEquatableArray()));
				} else {
					validatedCustomSerializerType = serSym.ToDisplayString(s_fullyQualifiedNonNullableFormat);
				}
			}

			var isString = targetType.SpecialType == SpecialType.System_String;
			segments.Add(new PathSegmentSpec(
				IsPlaceholder: true,
				Text: expr,
				ParamIndex: entry.Index,
				ParamName: entry.Sym.Name,
				MemberPath: memberChain,
				IsStringType: isString,
				UrlEncode: entry.UrlEncode,
				CustomSerializerType: validatedCustomSerializerType,
				UseEncodeMethod: entry.UrlEncode,
				AliasKey: entry.Alias));

			pos = close + 1;
		}

		// 校验每个 [Param] 参数都在路径中匹配到至少一次
		foreach (var kv in paramRoles) {
			if (!matchedAliases.Contains(kv.Key)) {
				var pLoc = LocationInfo.From(kv.Value.Sym.Locations.FirstOrDefault()) ?? methodLoc;
				diagnostics.Add(new("RF0012", pLoc, new[] { template, methodName, kv.Key }.ToImmutableArray().AsEquatableArray()));
			}
		}

		return segments;
	}

	private static ITypeSymbol? ResolveMemberChain(
		ITypeSymbol rootType,
		string memberChain,
		string paramName,
		string methodName,
		LocationInfo? loc,
		List<DiagnosticInfo> diagnostics) {
		var current = rootType;
		var parts = memberChain.Split('.');
		foreach (var part in parts) {
			var member = FindReadableMember(current, part);
			if (member is null) {
				diagnostics.Add(new("RF0011", loc, new[] { paramName, methodName, $"Member '{part}' not found on type '{current.ToDisplayString()}'" }.ToImmutableArray().AsEquatableArray()));
				return null;
			}

			var memberType = member switch {
				IPropertySymbol prop => prop.Type,
				IFieldSymbol fld => fld.Type,
				_ => null
			};
			if (memberType is null) {
				return null;
			}

			// Q28: 嵌套成员路径任一段为可空类型即编译报错
			if (IsNullableType(memberType)) {
				diagnostics.Add(new("RF0011", loc, new[] { paramName, methodName, $"Member '{part}' in path '{paramName}.{memberChain}' cannot be nullable" }.ToImmutableArray().AsEquatableArray()));
				return null;
			}

			current = memberType;
		}

		return current;
	}

	private static ISymbol? FindReadableMember(ITypeSymbol type, string memberName) {
		if (type is ITypeParameterSymbol tp) {
			foreach (var constraint in tp.ConstraintTypes) {
				var found = FindReadableMember(constraint, memberName);
				if (found is not null) {
					return found;
				}
			}
			return null;
		}

		for (var cur = type; cur is not null; cur = cur.BaseType) {
			foreach (var m in cur.GetMembers(memberName)) {
				if (m is IPropertySymbol { GetMethod: not null } or IFieldSymbol) {
					return m;
				}
			}
		}

		foreach (var iface in type.AllInterfaces) {
			foreach (var m in iface.GetMembers(memberName)) {
				if (m is IPropertySymbol { GetMethod: not null }) {
					return m;
				}
			}
		}

		return null;
	}

	private static void ExtractQueryRole(
		IParameterSymbol p,
		int index,
		AttributeData attr,
		string methodName,
		LocationInfo? pLoc,
		List<QueryParamSpec> queryParams,
		Compilation compilation,
		List<DiagnosticInfo> diagnostics) {
		var valueOnly = GetNamedBool(attr, "ValueOnly") ?? false;
		var alias = p.Name;
		if (attr.ConstructorArguments.Length == 1) {
			if (attr.ConstructorArguments[0].Value is not string explicitAlias || string.IsNullOrEmpty(explicitAlias)) {
				diagnostics.Add(new("RF0013", pLoc, new[] { p.Name, methodName }.ToImmutableArray().AsEquatableArray()));
				return;
			}
			alias = explicitAlias;
		}

		INamedTypeSymbol? serializerSym = null;
		if (attr.AttributeClass is { IsGenericType: true, TypeArguments.Length: 1 } && attr.AttributeClass.TypeArguments[0] is INamedTypeSymbol customSer) {
			serializerSym = customSer;
		} else {
			serializerSym = compilation.GetTypeByMetadataName("RestFetch.WebUtilities.QueryString");
		}

		if (serializerSym is null) {
			return;
		}

		var nonNullParamType = StripNullable(p.Type);
		QueryDispatchKind? dispatchKind = null;
		ITypeSymbol? matchedType = null;

		if (TryMatchQueryInterface(serializerSym, "RestFetch.WebUtilities.IQueryStringAppender`1", p.Type, nonNullParamType, compilation, out matchedType)) {
			dispatchKind = QueryDispatchKind.Appender;
		} else if (!valueOnly) {
			if (TryMatchQueryInterface(serializerSym, "RestFetch.WebUtilities.IAliasQueryStringSerializer`1", p.Type, nonNullParamType, compilation, out matchedType)) {
				dispatchKind = QueryDispatchKind.AliasString;
			}
		} else {
			if (TryMatchQueryInterface(serializerSym, "RestFetch.WebUtilities.IQueryStringSerializer`1", p.Type, nonNullParamType, compilation, out matchedType)) {
				dispatchKind = QueryDispatchKind.ValueOnlyString;
			} else if (ImplementsInterfaceByMetadataName(serializerSym, "RestFetch.WebUtilities.IQueryStringSerializer")) {
				dispatchKind = QueryDispatchKind.ValueOnlyGenericString;
				matchedType = nonNullParamType;
			}
		}

		if (dispatchKind is null || matchedType is null) {
			diagnostics.Add(new("RF0015", pLoc, new[] { serializerSym.ToDisplayString(), p.Name, p.Type.ToDisplayString(), valueOnly.ToString() }.ToImmutableArray().AsEquatableArray()));
			return;
		}

		var isMatchedNullableValueType = matchedType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
		var needsNullCheck = isMatchedNullableValueType
			? dispatchKind == QueryDispatchKind.Appender
			: (p.Type.IsReferenceType
				|| p.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
				|| p.Type.TypeKind == TypeKind.TypeParameter);

		queryParams.Add(new QueryParamSpec(
			ParamIndex: index,
			ParamName: p.Name,
			ParamTypeName: matchedType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(s_fullyQualifiedFormat),
			NeedsNullCheck: needsNullCheck,
			KeepNullableValueType: isMatchedNullableValueType,
			AliasKey: valueOnly ? "" : alias,
			ValueOnly: valueOnly,
			SerializerTypeName: serializerSym.ToDisplayString(s_fullyQualifiedNonNullableFormat),
			DispatchKind: dispatchKind.Value));
	}

	private static void ExtractHeaderRole(
		IParameterSymbol p,
		int index,
		AttributeData attr,
		string methodName,
		LocationInfo? pLoc,
		List<HeaderParamSpec> dynamicHeaders,
		List<DiagnosticInfo> diagnostics) {
		if (attr.ConstructorArguments.Length == 2) {
			diagnostics.Add(new("RF0003", pLoc, new[] { p.Name, "Parameter [Header] cannot use two-argument constructor" }.ToImmutableArray().AsEquatableArray()));
			return;
		}

		if (attr.ConstructorArguments.Length == 0) {
			if (!IsKeyValuePairStringCollection(p.Type)) {
				diagnostics.Add(new("RF0003", pLoc, new[] { p.Name, "Parameterless [Header] requires IEnumerable<KeyValuePair<string, string>>" }.ToImmutableArray().AsEquatableArray()));
				return;
			}

			dynamicHeaders.Add(new HeaderParamSpec(index, p.Name, null, IsCollection: true, IsMediaType: false, IsNullable: IsNullableType(p.Type) || p.Type.IsReferenceType));
			return;
		}

		if (attr.ConstructorArguments[0].Value is not string key || string.IsNullOrEmpty(key)) {
			diagnostics.Add(new("RF0003", pLoc, new[] { p.Name, "Parameter [Header(key)] key cannot be null or empty" }.ToImmutableArray().AsEquatableArray()));
			return;
		}

		var typeName = p.Type.ToDisplayString(s_fullyQualifiedNonNullableFormat);
		var isString = p.Type.SpecialType == SpecialType.System_String;
		var isMediaType = typeName is "global::System.Net.Http.Headers.MediaTypeHeaderValue"
			or "global::System.Net.Http.Headers.MediaTypeWithQualityHeaderValue";

		if (!isString && !isMediaType) {
			diagnostics.Add(new("RF0003", pLoc, new[] { p.Name, $"[Header(\"{key}\")] only supports string, MediaTypeHeaderValue, or MediaTypeWithQualityHeaderValue" }.ToImmutableArray().AsEquatableArray()));
			return;
		}

		dynamicHeaders.Add(new HeaderParamSpec(index, p.Name, key, IsCollection: false, IsMediaType: isMediaType, IsNullable: true));
	}

	private static void ExtractMetadataRole(
		IParameterSymbol p,
		int index,
		AttributeData attr,
		string methodName,
		LocationInfo? pLoc,
		List<MetadataParamSpec> dynamicMetadata,
		List<DiagnosticInfo> diagnostics) {
		if (attr.ConstructorArguments.Length == 2) {
			diagnostics.Add(new("RF0004", pLoc, new[] { p.Name, "Parameter [Metadata] cannot use two-argument constructor" }.ToImmutableArray().AsEquatableArray()));
			return;
		}

		if (attr.ConstructorArguments.Length == 0) {
			if (!IsKeyValuePairObjectCollection(p.Type)) {
				diagnostics.Add(new("RF0004", pLoc, new[] { p.Name, "Parameterless [Metadata] requires IEnumerable<KeyValuePair<string, object?>>" }.ToImmutableArray().AsEquatableArray()));
				return;
			}

			dynamicMetadata.Add(new MetadataParamSpec(index, p.Name, null, IsCollection: true, IsNullable: true));
			return;
		}

		if (attr.ConstructorArguments[0].Value is not string key || string.IsNullOrEmpty(key)) {
			diagnostics.Add(new("RF0004", pLoc, new[] { p.Name, "Parameter [Metadata(key)] key cannot be null or empty" }.ToImmutableArray().AsEquatableArray()));
			return;
		}

		dynamicMetadata.Add(new MetadataParamSpec(index, p.Name, key, IsCollection: false, IsNullable: false));
	}

	private static BodyParamSpec? ExtractBodyRole(
		IParameterSymbol p,
		int index,
		AttributeData attr,
		string methodName,
		LocationInfo? pLoc,
		ClassConfig classConfig,
		Compilation compilation,
		List<DiagnosticInfo> diagnostics) {
		var paramType = p.Type;
		var nonNullParamType = StripNullable(paramType);
		var isExplicitGenericAttr = attr.AttributeClass is { IsGenericType: true };
		var configureAwait = GetNamedBool(attr, "ConfigureAwait") ?? false;

		string? jsonContextTypeName = null;
		ITypeSymbol? jsonCtxSym = null;
		if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is ITypeSymbol ctorCtx) {
			jsonCtxSym = ctorCtx;
		}
		foreach (var named in attr.NamedArguments) {
			if (named.Key == "JsonContext" && named.Value.Value is ITypeSymbol namedCtx) {
				jsonCtxSym = namedCtx;
			}
		}

		if (jsonCtxSym is not null) {
			if (jsonCtxSym is not INamedTypeSymbol namedJsonCtx || !DerivesFrom(namedJsonCtx, "System.Text.Json.Serialization.JsonSerializerContext")) {
				diagnostics.Add(new("RF0019", pLoc, new[] { jsonCtxSym.ToDisplayString(), methodName }.ToImmutableArray().AsEquatableArray()));
			} else {
				jsonContextTypeName = namedJsonCtx.ToDisplayString(s_fullyQualifiedNonNullableFormat);
			}
		}

		var isJsonBody = nonNullParamType is INamedTypeSymbol { OriginalDefinition: { Name: "JsonBody", Arity: 1 } } jbs
			&& jbs.ContainingNamespace.ToDisplayString() == "RestFetch";
		var jsonBodyInnerTypeName = isJsonBody && nonNullParamType is INamedTypeSymbol jbn
			? jbn.TypeArguments[0].ToDisplayString(s_fullyQualifiedNonNullableFormat)
			: null;

		var explicitTakeArg = GetNamedBool(attr, "TakeOwnershipOfArgument");
		var explicitTakeResult = GetNamedBool(attr, "TakeOwnershipOfSerializeResult");

		if (isJsonBody && explicitTakeArg == false) {
			diagnostics.Add(new("RF0010", pLoc, new[] { p.Name, methodName, "JsonBody<T> requires TakeOwnershipOfArgument = true to guarantee ArrayPool buffer return" }.ToImmutableArray().AsEquatableArray()));
		}

		if (explicitTakeArg == true && nonNullParamType.IsValueType) {
			diagnostics.Add(new("RF0010", pLoc, new[] { p.Name, methodName, "TakeOwnershipOfArgument = true requires a reference type implementing IDisposable" }.ToImmutableArray().AsEquatableArray()));
		}

		var isStream = DerivesFrom(nonNullParamType, "System.IO.Stream");
		var isHttpContent = DerivesFrom(nonNullParamType, "System.Net.Http.HttpContent");
		var isStreamFactory = ImplementsInterfaceByMetadataName(nonNullParamType, "RestFetch.IStreamFactory")
			|| nonNullParamType.ToDisplayString(s_fullyQualifiedNonNullableFormat) == "global::RestFetch.IStreamFactory";

		// ADR-0008 所有权三档真值表
		var takeArg = isJsonBody
			? true
			: (explicitTakeArg ?? false);
		var takeResult = explicitTakeResult ?? !(isStream || isHttpContent);

		string serializerTypeName;
		string transportBodyTypeName = "global::System.Net.Http.HttpContent";
		bool useGenericSerialize = false;

		if (isExplicitGenericAttr && attr.AttributeClass is { TypeArguments.Length: 1 } && attr.AttributeClass.TypeArguments[0] is INamedTypeSymbol customSer) {
			serializerTypeName = customSer.ToDisplayString(s_fullyQualifiedNonNullableFormat);
			if (TryMatchBodySerializer(customSer, nonNullParamType, compilation, out var matchedTransport, out var isGenericMethod)) {
				transportBodyTypeName = matchedTransport.ToDisplayString(s_fullyQualifiedNonNullableFormat);
				useGenericSerialize = isGenericMethod;
			} else if (serializerTypeName == "global::RestFetch.RequestBodySerializer.JsonBody" && isJsonBody) {
				useGenericSerialize = true;
			} else {
				diagnostics.Add(new("RF0016", pLoc, new[] { customSer.ToDisplayString(), p.Name, paramType.ToDisplayString() }.ToImmutableArray().AsEquatableArray()));
				return null;
			}
		} else if (classConfig.DefaultBodySerializer is { } defaultBodySer) {
			var isDirectTransportBody = classConfig.DefaultTransportBodyTypeName is not null
				&& nonNullParamType.ToDisplayString(s_fullyQualifiedNonNullableFormat) == classConfig.DefaultTransportBodyTypeName;
			var isKnownNonJsonBody = isDirectTransportBody
				|| isJsonBody
				|| isStreamFactory
				|| isStream
				|| nonNullParamType.SpecialType == SpecialType.System_String
				|| nonNullParamType is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte }
				|| nonNullParamType.ToDisplayString(s_fullyQualifiedNonNullableFormat) == "global::System.ReadOnlyMemory<byte>"
				|| IsFileUploadType(nonNullParamType);

			if (!isKnownNonJsonBody
				&& (nonNullParamType.SpecialType == SpecialType.System_Object
					|| (nonNullParamType.TypeKind == TypeKind.Class
						&& nonNullParamType.IsAbstract
						&& !HasJsonPolymorphicOrConverterAttribute(nonNullParamType)))) {
				diagnostics.Add(new("RF0010", pLoc, new[] { p.Name, methodName, "[Body] parameter cannot be System.Object or an abstract class without a custom converter" }.ToImmutableArray().AsEquatableArray()));
				return null;
			}

			serializerTypeName = defaultBodySer.ToDisplayString(s_fullyQualifiedNonNullableFormat);
			if (TryMatchBodySerializer(defaultBodySer, nonNullParamType, compilation, out var matchedTransport, out var isGenericMethod)) {
				transportBodyTypeName = matchedTransport.ToDisplayString(s_fullyQualifiedNonNullableFormat);
				useGenericSerialize = isGenericMethod;
			} else {
				diagnostics.Add(new("RF0016", pLoc, new[] { defaultBodySer.ToDisplayString(), p.Name, paramType.ToDisplayString() }.ToImmutableArray().AsEquatableArray()));
				return null;
			}

			if (isDirectTransportBody && explicitTakeResult is null) {
				takeResult = false;
			}

			if (!isKnownNonJsonBody && jsonContextTypeName is null) {
				diagnostics.Add(new("RestFetch0100", pLoc, new[] { methodName }.ToImmutableArray().AsEquatableArray()));
			}
			// 自定义传输默认序列化器接收完整 JsonBody<T>, 避免按 RestFetch.RequestBodySerializer.JsonBody 解包泛型参数
			jsonBodyInnerTypeName = null;
		} else {
			// 自动选择内置转换器(先拦截 object / 抽象类, ADR-0008)
			if (isJsonBody) {
				serializerTypeName = "global::RestFetch.RequestBodySerializer.JsonBody";
				useGenericSerialize = true;
			} else if (isHttpContent) {
				serializerTypeName = "global::RestFetch.RequestBodySerializer.Raw";
			} else if (isStreamFactory) {
				serializerTypeName = "global::RestFetch.RequestBodySerializer.StreamFactory";
			} else if (isStream) {
				serializerTypeName = "global::RestFetch.RequestBodySerializer.Stream";
			} else if (nonNullParamType.SpecialType == SpecialType.System_String) {
				serializerTypeName = "global::RestFetch.RequestBodySerializer.SystemString";
			} else if (nonNullParamType is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte }) {
				serializerTypeName = "global::RestFetch.RequestBodySerializer.ByteArray";
			} else if (nonNullParamType.ToDisplayString(s_fullyQualifiedNonNullableFormat) == "global::System.ReadOnlyMemory<byte>") {
				serializerTypeName = "global::RestFetch.RequestBodySerializer.ByteMemory";
			} else if (IsFileUploadType(nonNullParamType)) {
				serializerTypeName = "global::RestFetch.RequestBodySerializer.MultipartFormData";
			} else {
				if (nonNullParamType.SpecialType == SpecialType.System_Object
					|| (nonNullParamType.TypeKind == TypeKind.Class
						&& nonNullParamType.IsAbstract
						&& !HasJsonPolymorphicOrConverterAttribute(nonNullParamType))) {
					diagnostics.Add(new("RF0010", pLoc, new[] { p.Name, methodName, "[Body] parameter cannot be System.Object or an abstract class without a custom converter" }.ToImmutableArray().AsEquatableArray()));
					return null;
				}
				serializerTypeName = "global::RestFetch.RequestBodySerializer.Json";
				useGenericSerialize = true;

				if (jsonContextTypeName is null) {
					diagnostics.Add(new("RestFetch0100", pLoc, new[] { methodName }.ToImmutableArray().AsEquatableArray()));
				}
			}
		}

		var isNullableValueType = paramType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

		return new BodyParamSpec(
			ParamIndex: index,
			ParamName: p.Name,
			ParamTypeName: nonNullParamType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(s_fullyQualifiedFormat),
			JsonBodyInnerTypeName: jsonBodyInnerTypeName,
			IsJsonBody: isJsonBody,
			IsNullable: paramType.IsReferenceType || isNullableValueType,
			IsNullableValueType: isNullableValueType,
			SerializerTypeName: serializerTypeName,
			TransportBodyTypeName: transportBodyTypeName,
			UseGenericSerializeMethod: useGenericSerialize,
			ConfigureAwait: configureAwait,
			TakeOwnershipOfArgument: takeArg,
			TakeOwnershipOfSerializeResult: takeResult,
			JsonContextTypeName: jsonContextTypeName);
	}

	private static ReturnSpec? ExtractReturnSpec(
		IMethodSymbol method,
		AttributeData? responseAttr,
		INamedTypeSymbol responseType,
		string responseTypeName,
		bool isDefaultHttpResponse,
		ClassConfig classConfig,
		LocationInfo? methodLoc,
		Compilation compilation,
		List<DiagnosticInfo> diagnostics) {
		var retType = method.ReturnType;
		var fullRetName = retType.ToDisplayString(s_fullyQualifiedFormat);

		var skipNullableCheck = responseAttr is not null && (GetNamedBool(responseAttr, "SkipNullableCheck") ?? false);
		var configureAwait = responseAttr is not null && (GetNamedBool(responseAttr, "ConfigureAwait") ?? false);

		string? jsonContextTypeName = null;
		ITypeSymbol? jsonCtxSym = null;
		if (responseAttr is not null) {
			if (responseAttr.ConstructorArguments.Length == 1 && responseAttr.ConstructorArguments[0].Value is ITypeSymbol ctorCtx) {
				jsonCtxSym = ctorCtx;
			}
			foreach (var named in responseAttr.NamedArguments) {
				if (named.Key == "JsonContext" && named.Value.Value is ITypeSymbol namedCtx) {
					jsonCtxSym = namedCtx;
				}
			}
		}

		if (jsonCtxSym is not null) {
			if (jsonCtxSym is not INamedTypeSymbol namedJsonCtx || !DerivesFrom(namedJsonCtx, "System.Text.Json.Serialization.JsonSerializerContext")) {
				diagnostics.Add(new("RF0019", methodLoc, new[] { jsonCtxSym.ToDisplayString(), method.Name }.ToImmutableArray().AsEquatableArray()));
			} else {
				jsonContextTypeName = namedJsonCtx.ToDisplayString(s_fullyQualifiedNonNullableFormat);
			}
		}

		INamedTypeSymbol? customDeserializer = null;
		if (responseAttr?.AttributeClass is { IsGenericType: true, TypeArguments.Length: 1 }
			&& responseAttr.AttributeClass.TypeArguments[0] is INamedTypeSymbol cdSym) {
			customDeserializer = cdSym;
		}

		if (retType is not INamedTypeSymbol namedRet) {
			diagnostics.Add(new("RF0017", methodLoc, new[] { method.Name, retType.ToDisplayString() }.ToImmutableArray().AsEquatableArray()));
			return null;
		}

		var origName = namedRet.OriginalDefinition.ToDisplayString();
		MethodWrapperKind wrapper;
		ITypeSymbol? innerType = null;

		switch (origName) {
			case "System.Threading.Tasks.Task":
				wrapper = MethodWrapperKind.Task;
				break;
			case "System.Threading.Tasks.ValueTask":
				wrapper = MethodWrapperKind.ValueTask;
				break;
			case "System.Threading.Tasks.Task<TResult>":
				wrapper = MethodWrapperKind.TaskT;
				innerType = namedRet.TypeArguments[0];
				break;
			case "System.Threading.Tasks.ValueTask<TResult>":
				wrapper = MethodWrapperKind.ValueTaskT;
				innerType = namedRet.TypeArguments[0];
				break;
			case "System.Collections.Generic.IAsyncEnumerable<T>":
				wrapper = MethodWrapperKind.AsyncEnumerable;
				innerType = namedRet.TypeArguments[0];
				break;
			case "System.IObservable<T>":
				wrapper = MethodWrapperKind.Observable;
				innerType = namedRet.TypeArguments[0];
				break;
			default:
				diagnostics.Add(new("RF0017", methodLoc, new[] { method.Name, retType.ToDisplayString() }.ToImmutableArray().AsEquatableArray()));
				return null;
		}

		if (innerType is null) {
			return new ReturnSpec(
				FullReturnTypeName: fullRetName,
				InnerTypeName: "void",
				PayloadTypeName: "void",
				IsPayloadValueType: false,
				IsInnerNullable: false,
				IsInnerGenericParam: false,
				NeedsNullCheck: false,
				SkipNullableCheck: true,
				ConfigureAwait: configureAwait,
				Kind: MethodReturnKind.Void,
				Wrapper: wrapper,
				ReturnTypeKindEnumName: "Void",
				WrapperKindEnumName: wrapper == MethodWrapperKind.Task ? "Task" : "ValueTask",
				CustomDeserializerTypeName: null,
				UseGenericParseMethod: false,
				JsonContextTypeName: null);
		}

		var isInnerNullable = IsNullableType(innerType);
		var nonNullInner = StripNullable(innerType);
		var innerTypeName = innerType.ToDisplayString(s_fullyQualifiedFormat);
		var nonNullInnerName = nonNullInner.ToDisplayString(s_fullyQualifiedNonNullableFormat);
		var isInnerValueType = nonNullInner.IsValueType;
		var isInnerGenericParam = nonNullInner.TypeKind == TypeKind.TypeParameter;
		var isStreaming = wrapper is MethodWrapperKind.AsyncEnumerable or MethodWrapperKind.Observable;
		var wrapperEnumName = wrapper switch {
			MethodWrapperKind.TaskT => "TaskT",
			MethodWrapperKind.ValueTaskT => "ValueTaskT",
			MethodWrapperKind.AsyncEnumerable => "AsyncEnumerable",
			MethodWrapperKind.Observable => "Observable",
			_ => "Task"
		};

		// 自定义反序列化器路径
		if (customDeserializer is not null) {
			if (isStreaming) {
				if (TryMatchAsyncEnumDeserializer(customDeserializer, responseType, nonNullInner, compilation, out var useGeneric)) {
					return new ReturnSpec(
						fullRetName, innerTypeName, nonNullInnerName, isInnerValueType, isInnerNullable, isInnerGenericParam,
						NeedsNullCheck: false, skipNullableCheck, configureAwait,
						MethodReturnKind.CustomAsyncEnumerableDeserializer, wrapper, "SseData", wrapperEnumName,
						customDeserializer.ToDisplayString(s_fullyQualifiedNonNullableFormat), useGeneric, jsonContextTypeName);
				}

				diagnostics.Add(new("RF0018", methodLoc, new[] { customDeserializer.ToDisplayString(), method.Name, $"IResponseAsyncEnumerableDeserializer<{responseType.Name}>" }.ToImmutableArray().AsEquatableArray()));
				return null;
			} else {
				if (TryMatchBodyDeserializer(customDeserializer, responseType, nonNullInner, compilation, out var useGeneric)) {
					var needsNullCheck = !skipNullableCheck && !isInnerNullable && !nonNullInner.IsValueType;
					return new ReturnSpec(
						fullRetName, innerTypeName, nonNullInnerName, isInnerValueType, isInnerNullable, isInnerGenericParam,
						needsNullCheck, skipNullableCheck, configureAwait,
						MethodReturnKind.CustomDeserializer, wrapper, "Other", wrapperEnumName,
						customDeserializer.ToDisplayString(s_fullyQualifiedNonNullableFormat), useGeneric, jsonContextTypeName);
				}

				diagnostics.Add(new("RF0018", methodLoc, new[] { customDeserializer.ToDisplayString(), method.Name, $"IResponseBodyDeserializer<{responseType.Name}, {nonNullInner.Name}> or IResponseBodyDeserializer<{responseType.Name}>" }.ToImmutableArray().AsEquatableArray()));
				return null;
			}
		}

		// 原始响应 TResponse
		if (!isStreaming && SymbolEqualityComparer.Default.Equals(nonNullInner, responseType)) {
			return new ReturnSpec(
				fullRetName, innerTypeName, nonNullInnerName, isInnerValueType, isInnerNullable, isInnerGenericParam,
				NeedsNullCheck: false, skipNullableCheck, configureAwait,
				MethodReturnKind.RawResponse, wrapper, "RawResponse", wrapperEnumName,
				null, false, null);
		}

		// 自定义 TResponse 必须指定 [Response<T>] 或由传输代理声明 [TransportDefaults]
		if (!isDefaultHttpResponse && classConfig.DefaultResponseDeserializerRoot is null) {
			if (isStreaming && classConfig.DefaultSimpleAsyncEnumerableDeserializer is { } defaultAsyncDeser) {
				if (TryMatchAsyncEnumDeserializer(defaultAsyncDeser, responseType, nonNullInner, compilation, out var useGeneric)) {
					return new ReturnSpec(
						fullRetName, innerTypeName, nonNullInnerName, isInnerValueType, isInnerNullable, isInnerGenericParam,
						NeedsNullCheck: false, skipNullableCheck, configureAwait,
						MethodReturnKind.CustomAsyncEnumerableDeserializer, wrapper, "SseData", wrapperEnumName,
						defaultAsyncDeser.ToDisplayString(s_fullyQualifiedNonNullableFormat), useGeneric, jsonContextTypeName);
				}
			} else if (!isStreaming && classConfig.DefaultSimpleResponseDeserializer is { } defaultRespDeser) {
				if (TryMatchBodyDeserializer(defaultRespDeser, responseType, nonNullInner, compilation, out var useGeneric)) {
					var needsNullCheck = !skipNullableCheck && !isInnerNullable && !nonNullInner.IsValueType;
					return new ReturnSpec(
						fullRetName, innerTypeName, nonNullInnerName, isInnerValueType, isInnerNullable, isInnerGenericParam,
						needsNullCheck, skipNullableCheck, configureAwait,
						MethodReturnKind.CustomDeserializer, wrapper, "Other", wrapperEnumName,
						defaultRespDeser.ToDisplayString(s_fullyQualifiedNonNullableFormat), useGeneric, jsonContextTypeName);
				}
			}

			diagnostics.Add(new("RF0026", methodLoc, new[] { method.ContainingType.Name, responseType.Name, method.Name, $"[Response<T>] implementing {(isStreaming ? "IResponseAsyncEnumerableDeserializer" : "IResponseBodyDeserializer")}<{responseType.Name}>" }.ToImmutableArray().AsEquatableArray()));
			return null;
		}

		if (isStreaming) {
			return ClassifyStreamingReturn(fullRetName, innerTypeName, nonNullInner, nonNullInnerName, isInnerNullable, isInnerGenericParam, skipNullableCheck, configureAwait, wrapper, wrapperEnumName, jsonContextTypeName);
		}

		// 常规 Task<T> / ValueTask<T> 内置返回类型
		if (nonNullInnerName is "global::System.IO.Stream" or "global::RestFetch.ResponseStream") {
			return new ReturnSpec(fullRetName, innerTypeName, nonNullInnerName, isInnerValueType, isInnerNullable, isInnerGenericParam, false, skipNullableCheck, configureAwait, MethodReturnKind.Stream, wrapper, "Stream", wrapperEnumName, null, false, null);
		}

		var needsNull = !skipNullableCheck && !isInnerNullable && !nonNullInner.IsValueType;

		if (nonNullInner.SpecialType == SpecialType.System_String) {
			return new ReturnSpec(fullRetName, innerTypeName, nonNullInnerName, isInnerValueType, isInnerNullable, isInnerGenericParam, needsNull, skipNullableCheck, configureAwait, MethodReturnKind.String, wrapper, "Text", wrapperEnumName, null, false, null);
		}

		if (nonNullInnerName == "global::System.Text.Json.Nodes.JsonNode") {
			return new ReturnSpec(fullRetName, innerTypeName, nonNullInnerName, isInnerValueType, isInnerNullable, isInnerGenericParam, needsNull, skipNullableCheck, configureAwait, MethodReturnKind.JsonNode, wrapper, "JsonNode", wrapperEnumName, null, false, null);
		}

		if (nonNullInnerName == "global::System.Text.Json.JsonDocument") {
			return new ReturnSpec(fullRetName, innerTypeName, nonNullInnerName, isInnerValueType, isInnerNullable, isInnerGenericParam, needsNull, skipNullableCheck, configureAwait, MethodReturnKind.JsonDocument, wrapper, "JsonDocument", wrapperEnumName, null, false, null);
		}

		if (nonNullInner is INamedTypeSymbol { OriginalDefinition: { Name: "ApiResponse", Arity: 1 } } apiRespSym
			&& apiRespSym.ContainingNamespace.ToDisplayString() == "RestFetch") {
			var payloadSym = StripNullable(apiRespSym.TypeArguments[0]);
			var payloadName = payloadSym.ToDisplayString(s_fullyQualifiedNonNullableFormat);
			if (payloadName is "global::System.IO.Stream" or "global::RestFetch.ResponseStream") {
				diagnostics.Add(new("RF0017", methodLoc, new[] { method.Name, "ApiResponse<Stream> is not supported; return Task<Stream> directly" }.ToImmutableArray().AsEquatableArray()));
				return null;
			}

			var kind = payloadSym.SpecialType == SpecialType.System_String
				? MethodReturnKind.ApiResponseString
				: payloadName == "global::System.Text.Json.Nodes.JsonNode"
					? MethodReturnKind.ApiResponseJsonNode
					: payloadName == "global::System.Text.Json.JsonDocument"
						? MethodReturnKind.ApiResponseJsonDocument
						: MethodReturnKind.ApiResponseJson;

			return new ReturnSpec(fullRetName, innerTypeName, payloadName, payloadSym.IsValueType, isInnerNullable, payloadSym.TypeKind == TypeKind.TypeParameter, false, skipNullableCheck, configureAwait, kind, wrapper, "ApiResponse", wrapperEnumName, null, false, jsonContextTypeName);
		}

		return new ReturnSpec(fullRetName, innerTypeName, nonNullInnerName, isInnerValueType, isInnerNullable, isInnerGenericParam, needsNull, skipNullableCheck, configureAwait, MethodReturnKind.Json, wrapper, "Other", wrapperEnumName, null, true, jsonContextTypeName);
	}

	private static ReturnSpec ClassifyStreamingReturn(
		string fullRetName,
		string innerTypeName,
		ITypeSymbol nonNullInner,
		string nonNullInnerName,
		bool isInnerNullable,
		bool isInnerGenericParam,
		bool skipNullableCheck,
		bool configureAwait,
		MethodWrapperKind wrapper,
		string wrapperEnumName,
		string? jsonContextTypeName) {
		if (nonNullInner.SpecialType == SpecialType.System_String) {
			return new ReturnSpec(fullRetName, innerTypeName, nonNullInnerName, false, isInnerNullable, isInnerGenericParam, false, skipNullableCheck, configureAwait, MethodReturnKind.SseString, wrapper, "SseData", wrapperEnumName, null, false, null);
		}

		if (nonNullInnerName == "global::System.Text.Json.Nodes.JsonNode") {
			return new ReturnSpec(fullRetName, innerTypeName, nonNullInnerName, false, isInnerNullable, isInnerGenericParam, false, skipNullableCheck, configureAwait, MethodReturnKind.SseJsonNode, wrapper, "SseData", wrapperEnumName, null, false, null);
		}

		if (nonNullInnerName == "global::System.Text.Json.JsonDocument") {
			return new ReturnSpec(fullRetName, innerTypeName, nonNullInnerName, false, isInnerNullable, isInnerGenericParam, false, skipNullableCheck, configureAwait, MethodReturnKind.SseJsonDocument, wrapper, "SseData", wrapperEnumName, null, false, null);
		}

		if (nonNullInnerName == "global::RestFetch.WebUtilities.SseEvent") {
			return new ReturnSpec(fullRetName, innerTypeName, "string", false, isInnerNullable, false, false, skipNullableCheck, configureAwait, MethodReturnKind.SseEvent, wrapper, "SseEvent", wrapperEnumName, null, false, null);
		}

		if (nonNullInner is INamedTypeSymbol { OriginalDefinition: { Name: "SseEvent", Arity: 1 } } sseEv
			&& sseEv.ContainingNamespace.ToDisplayString() == "RestFetch.WebUtilities") {
			var payloadSym = StripNullable(sseEv.TypeArguments[0]);
			var payloadName = payloadSym.ToDisplayString(s_fullyQualifiedNonNullableFormat);
			var kind = payloadSym.SpecialType == SpecialType.System_String
				? MethodReturnKind.SseEventString
				: payloadName == "global::System.Text.Json.Nodes.JsonNode"
					? MethodReturnKind.SseEventJsonNode
					: payloadName == "global::System.Text.Json.JsonDocument"
						? MethodReturnKind.SseEventJsonDocument
						: MethodReturnKind.SseEventJson;
			return new ReturnSpec(fullRetName, innerTypeName, payloadName, payloadSym.IsValueType, isInnerNullable, payloadSym.TypeKind == TypeKind.TypeParameter, false, skipNullableCheck, configureAwait, kind, wrapper, "SseEvent", wrapperEnumName, null, false, jsonContextTypeName);
		}

		if (nonNullInner is INamedTypeSymbol { OriginalDefinition: { Name: "SseItem", Arity: 1 } } sseItem
			&& sseItem.ContainingNamespace.ToDisplayString() == "System.Net.ServerSentEvents") {
			var payloadSym = StripNullable(sseItem.TypeArguments[0]);
			var payloadName = payloadSym.ToDisplayString(s_fullyQualifiedNonNullableFormat);
			var kind = payloadSym.SpecialType == SpecialType.System_String
				? MethodReturnKind.SseItemString
				: payloadName == "global::System.Text.Json.Nodes.JsonNode"
					? MethodReturnKind.SseItemJsonNode
					: payloadName == "global::System.Text.Json.JsonDocument"
						? MethodReturnKind.SseItemJsonDocument
						: MethodReturnKind.SseItemJson;
			return new ReturnSpec(fullRetName, innerTypeName, payloadName, payloadSym.IsValueType, isInnerNullable, payloadSym.TypeKind == TypeKind.TypeParameter, false, skipNullableCheck, configureAwait, kind, wrapper, "SseItem", wrapperEnumName, null, false, jsonContextTypeName);
		}

		return new ReturnSpec(fullRetName, innerTypeName, nonNullInnerName, nonNullInner.IsValueType, isInnerNullable, isInnerGenericParam, false, skipNullableCheck, configureAwait, MethodReturnKind.AsyncEnumerableJsonOrSse, wrapper, "SseData", wrapperEnumName, null, true, jsonContextTypeName);
	}

	private static RetrySpec ParseRetryAttribute(
		AttributeData attr,
		string targetName,
		INamedTypeSymbol responseType,
		string responseTypeName,
		LocationInfo? loc,
		List<DiagnosticInfo>? diagnostics) {
		int? maxAttempts = null;
		var ignore = false;
		if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is int ctorMax) {
			if (ctorMax < 0) {
				diagnostics?.Add(new("RF0031", loc, new[] { targetName, "MaxRetryAttempts cannot be negative" }.ToImmutableArray().AsEquatableArray()));
			} else if (ctorMax == 0) {
				ignore = true;
			} else {
				maxAttempts = ctorMax;
			}
		}

		double? delay = null;
		double? maxDelay = null;
		bool? useJitter = null;
		var backoffExpr = "global::Polly.DelayBackoffType.Constant";
		var allowUnsafeMethod = false;
		var allowUnsafeBody = false;
		string? predicateTypeName = null;
		string? onRetryTypeName = null;

		foreach (var named in attr.NamedArguments) {
			switch (named.Key) {
				case "MaxRetryAttempts":
					if (named.Value.Value is int ma) {
						if (ma < 0) {
							diagnostics?.Add(new("RF0031", loc, new[] { targetName, "MaxRetryAttempts cannot be negative" }.ToImmutableArray().AsEquatableArray()));
						} else if (ma == 0) {
							ignore = true;
							maxAttempts = null;
						} else {
							maxAttempts = ma;
						}
					}
					break;
				case "Delay":
					if (named.Value.Value is double d) {
						if (double.IsNaN(d) || double.IsInfinity(d) || d < 0) {
							diagnostics?.Add(new("RF0031", loc, new[] { targetName, "Delay must be a finite non-negative number" }.ToImmutableArray().AsEquatableArray()));
						} else {
							delay = d;
						}
					}
					break;
				case "MaxDelay":
					if (named.Value.Value is double md) {
						if (double.IsNaN(md) || double.IsInfinity(md) || md < 0) {
							diagnostics?.Add(new("RF0031", loc, new[] { targetName, "MaxDelay must be a finite non-negative number" }.ToImmutableArray().AsEquatableArray()));
						} else {
							maxDelay = md;
						}
					}
					break;
				case "UseJitter":
					if (named.Value.Value is bool uj) useJitter = uj;
					break;
				case "BackoffType":
					if (named.Value.Value is int bt) {
						backoffExpr = bt switch {
							1 => "global::Polly.DelayBackoffType.Linear",
							2 => "global::Polly.DelayBackoffType.Exponential",
							_ => "global::Polly.DelayBackoffType.Constant"
						};
					}
					break;
				case "Ignore":
					if (named.Value.Value is bool ig) ignore = ig;
					break;
				case "AllowUnsafeHttpMethod":
					if (named.Value.Value is bool aum) allowUnsafeMethod = aum;
					break;
				case "AllowUnsafeRequestBody":
					if (named.Value.Value is bool aub) allowUnsafeBody = aub;
					break;
				case "Predicate":
					if (named.Value.Value is INamedTypeSymbol predSym) {
						if (!ImplementsGenericInterfaceWithArg(predSym, "RestFetch.IRetryPredicate`1", responseType)) {
							diagnostics?.Add(new("RF0020", loc, new[] { predSym.ToDisplayString(), targetName, responseType.Name }.ToImmutableArray().AsEquatableArray()));
						} else {
							predicateTypeName = predSym.ToDisplayString(s_fullyQualifiedNonNullableFormat);
						}
					}
					break;
				case "OnRetry":
					if (named.Value.Value is INamedTypeSymbol onRetrySym) {
						if (!ImplementsGenericInterfaceWithArg(onRetrySym, "RestFetch.IOnRetry`1", responseType)) {
							diagnostics?.Add(new("RF0021", loc, new[] { onRetrySym.ToDisplayString(), targetName, responseType.Name }.ToImmutableArray().AsEquatableArray()));
						} else {
							onRetryTypeName = onRetrySym.ToDisplayString(s_fullyQualifiedNonNullableFormat);
						}
					}
					break;
			}
		}

		if (!ignore && maxDelay is { } mdVal && mdVal < (delay ?? 2.0)) {
			diagnostics?.Add(new("RF0031", loc, new[] { targetName, $"MaxDelay ({mdVal.ToString(CultureInfo.InvariantCulture)}s) cannot be less than Delay ({(delay ?? 2.0).ToString(CultureInfo.InvariantCulture)}s)" }.ToImmutableArray().AsEquatableArray()));
		}

		return new RetrySpec(
			maxAttempts, delay, maxDelay, useJitter, backoffExpr, ignore,
			allowUnsafeMethod, allowUnsafeBody, predicateTypeName, onRetryTypeName);
	}

	private static bool HasJsonPolymorphicOrConverterAttribute(ITypeSymbol type) {
		// System.Text.Json.Nodes.JsonNode 及其派生类是 STJ 原生支持的抽象 JSON 节点类型
		if (DerivesFrom(type, "System.Text.Json.Nodes.JsonNode")) {
			return true;
		}

		foreach (var attr in type.GetAttributes()) {
			var fullName = attr.AttributeClass?.ToDisplayString();
			if (fullName is "System.Text.Json.Serialization.JsonPolymorphicAttribute"
				or "System.Text.Json.Serialization.JsonDerivedTypeAttribute"
				or "System.Text.Json.Serialization.JsonConverterAttribute") {
				return true;
			}
		}

		return false;
	}

	private static TimeoutSpec ParseTimeoutAttribute(
		AttributeData attr,
		string targetName,
		LocationInfo? loc,
		List<DiagnosticInfo>? diagnostics) {
		double? totalTimeout = null;
		double? attemptTimeout = null;
		var ignore = false;

		if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is double ctorTotal) {
			if (double.IsNaN(ctorTotal) || double.IsInfinity(ctorTotal) || ctorTotal < 0) {
				diagnostics?.Add(new("RF0029", loc, new[] { targetName, "TotalTimeout must be a finite non-negative number" }.ToImmutableArray().AsEquatableArray()));
			} else {
				totalTimeout = ctorTotal;
			}
		}

		foreach (var named in attr.NamedArguments) {
			switch (named.Key) {
				case "AttemptTimeout":
					if (named.Value.Value is double at) {
						if (double.IsNaN(at) || double.IsInfinity(at) || at < 0) {
							diagnostics?.Add(new("RF0029", loc, new[] { targetName, "AttemptTimeout must be a finite non-negative number" }.ToImmutableArray().AsEquatableArray()));
						} else {
							attemptTimeout = at;
						}
					}
					break;
				case "TotalTimeout":
					if (named.Value.Value is double tt) {
						if (double.IsNaN(tt) || double.IsInfinity(tt) || tt < 0) {
							diagnostics?.Add(new("RF0029", loc, new[] { targetName, "TotalTimeout must be a finite non-negative number" }.ToImmutableArray().AsEquatableArray()));
						} else {
							totalTimeout = tt;
						}
					}
					break;
				case "Ignore":
					if (named.Value.Value is bool ig) ignore = ig;
					break;
			}
		}

		if (!ignore && attemptTimeout is > 0 and var aVal && totalTimeout is > 0 and var tVal && aVal > tVal) {
			diagnostics?.Add(new("RF0029", loc, new[] { targetName, $"AttemptTimeout ({aVal.ToString(CultureInfo.InvariantCulture)}s) cannot exceed TotalTimeout ({tVal.ToString(CultureInfo.InvariantCulture)}s)" }.ToImmutableArray().AsEquatableArray()));
		}

		return new TimeoutSpec(attemptTimeout, totalTimeout, ignore);
	}

	private static AttributeData? FindHttpMethodAttribute(IMethodSymbol method) {
		foreach (var attr in method.GetAttributes()) {
			var full = GetAttributeMetadataName(attr);
			if (s_httpMethodAttributes.Contains(full)) {
				return attr;
			}
		}

		return null;
	}

	private static string GetHttpMethodEnumName(AttributeData attr) {
		var name = attr.AttributeClass?.Name ?? "GetAttribute";
		return name.EndsWith("Attribute", StringComparison.Ordinal)
			? name.Substring(0, name.Length - "Attribute".Length)
			: name;
	}

	private static bool IsAbsoluteUrlTemplate(string template) {
		var idx = template.IndexOf("://", StringComparison.Ordinal);
		if (idx <= 0) {
			return false;
		}

		if (!char.IsLetter(template[0])) {
			return false;
		}

		for (var i = 1; i < idx; ++i) {
			var c = template[i];
			if (!char.IsLetterOrDigit(c) && c != '+' && c != '-' && c != '.') {
				return false;
			}
		}

		return true;
	}

	private static void MergeHeader(List<HeaderSpec> list, string key, string? value) {
		for (var i = list.Count - 1; i >= 0; --i) {
			if (string.Equals(list[i].Key, key, StringComparison.OrdinalIgnoreCase)) {
				list.RemoveAt(i);
			}
		}

		if (value is not null) {
			list.Add(new HeaderSpec(key, value));
		}
	}

	private static void MergeMetadata(List<MetadataSpec> list, string key, string valueLiteral) {
		for (var i = list.Count - 1; i >= 0; --i) {
			if (string.Equals(list[i].Key, key, StringComparison.OrdinalIgnoreCase)) {
				list.RemoveAt(i);
			}
		}

		list.Add(new MetadataSpec(key, valueLiteral));
	}

	private static string GetAttributeMetadataName(AttributeData attr) {
		var cls = attr.AttributeClass;
		if (cls is null) {
			return "";
		}

		var orig = cls.OriginalDefinition;
		var ns = orig.ContainingNamespace.IsGlobalNamespace ? "" : orig.ContainingNamespace.ToDisplayString() + ".";
		return orig.Arity > 0 ? $"{ns}{orig.Name}`{orig.Arity}" : $"{ns}{orig.Name}";
	}

	private static bool? GetNamedBool(AttributeData attr, string name) {
		foreach (var named in attr.NamedArguments) {
			if (named.Key == name && named.Value.Value is bool b) {
				return b;
			}
		}

		return null;
	}

	private static bool IsNullableType(ITypeSymbol type)
		=> type.NullableAnnotation == NullableAnnotation.Annotated
			|| type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

	private static ITypeSymbol StripNullable(ITypeSymbol type) {
		if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } nullableVal) {
			return nullableVal.TypeArguments[0];
		}

		return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
	}

	private static bool DerivesFrom(ITypeSymbol type, string fullMetadataName) {
		for (var cur = type; cur is not null; cur = cur.BaseType) {
			if (cur.ToDisplayString() == fullMetadataName) {
				return true;
			}
		}

		return false;
	}

	private static bool ImplementsInterfaceByMetadataName(ITypeSymbol type, string metadataName) {
		foreach (var iface in type.AllInterfaces) {
			var orig = iface.OriginalDefinition;
			var ns = orig.ContainingNamespace.IsGlobalNamespace ? "" : orig.ContainingNamespace.ToDisplayString() + ".";
			var name = orig.Arity > 0 ? $"{ns}{orig.Name}`{orig.Arity}" : $"{ns}{orig.Name}";
			if (name == metadataName) {
				return true;
			}
		}

		return false;
	}

	private static bool ImplementsGenericInterfaceWithArg(ITypeSymbol type, string metadataName, ITypeSymbol expectedArg) {
		foreach (var iface in type.AllInterfaces) {
			var orig = iface.OriginalDefinition;
			var ns = orig.ContainingNamespace.IsGlobalNamespace ? "" : orig.ContainingNamespace.ToDisplayString() + ".";
			var name = orig.Arity > 0 ? $"{ns}{orig.Name}`{orig.Arity}" : $"{ns}{orig.Name}";
			if (name == metadataName && iface.TypeArguments.Length == 1
				&& SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], expectedArg)) {
				return true;
			}
		}

		return false;
	}

	private static bool ImplementsProxyInterface(INamedTypeSymbol proxySym, INamedTypeSymbol responseType) {
		foreach (var iface in proxySym.AllInterfaces) {
			if (iface.OriginalDefinition.ToDisplayString() == "RestFetch.IHttpClientProxy<TSelf, TResponse>"
				&& iface.TypeArguments.Length == 2
				&& SymbolEqualityComparer.Default.Equals(iface.TypeArguments[1], responseType)) {
				return true;
			}
		}

		return false;
	}

	private static bool ImplementsParamSerializerFor(INamedTypeSymbol serSym, string metadataName, ITypeSymbol paramType) {
		foreach (var iface in serSym.AllInterfaces) {
			var orig = iface.OriginalDefinition;
			var ns = orig.ContainingNamespace.IsGlobalNamespace ? "" : orig.ContainingNamespace.ToDisplayString() + ".";
			var name = $"{ns}{orig.Name}`{orig.Arity}";
			if (name == metadataName && iface.TypeArguments.Length == 2
				&& SymbolEqualityComparer.Default.Equals(StripNullable(iface.TypeArguments[0]), StripNullable(paramType))) {
				return true;
			}
		}

		return false;
	}

	private static bool TryMatchQueryInterface(
		INamedTypeSymbol serSym,
		string metadataName,
		ITypeSymbol paramType,
		ITypeSymbol nonNullParamType,
		Compilation compilation,
		out ITypeSymbol? matchedType) {
		// 第一轮: 优先匹配非可空目标类型(对值类型要求精确匹配, 避免 int -> int? 隐式转换破坏泛型约束 CS0311)
		ITypeSymbol? fallbackRefMatch = null;
		foreach (var iface in serSym.AllInterfaces) {
			var orig = iface.OriginalDefinition;
			var ns = orig.ContainingNamespace.IsGlobalNamespace ? "" : orig.ContainingNamespace.ToDisplayString() + ".";
			var name = $"{ns}{orig.Name}`{orig.Arity}";
			if (name == metadataName && iface.TypeArguments.Length == 1) {
				var target = iface.TypeArguments[0];
				if (SymbolEqualityComparer.Default.Equals(target, nonNullParamType)) {
					matchedType = target;
					return true;
				}
				if (fallbackRefMatch is null && !nonNullParamType.IsValueType) {
					var conv = compilation.ClassifyConversion(nonNullParamType, target);
					if (conv.IsImplicit && !conv.IsBoxing) {
						fallbackRefMatch = target;
					}
				}
			}
		}

		if (fallbackRefMatch is not null) {
			matchedType = fallbackRefMatch;
			return true;
		}

		// 第二轮: 若参数为可空值类型(如 int?), 检查序列化器是否仅实现了 Nullable<T> 变体
		if (!SymbolEqualityComparer.Default.Equals(paramType, nonNullParamType)) {
			foreach (var iface in serSym.AllInterfaces) {
				var orig = iface.OriginalDefinition;
				var ns = orig.ContainingNamespace.IsGlobalNamespace ? "" : orig.ContainingNamespace.ToDisplayString() + ".";
				var name = $"{ns}{orig.Name}`{orig.Arity}";
				if (name == metadataName && iface.TypeArguments.Length == 1
					&& SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], paramType)) {
					matchedType = iface.TypeArguments[0];
					return true;
				}
			}
		}

		matchedType = null;
		return false;
	}

	private static bool TryMatchBodySerializer(
		INamedTypeSymbol serSym,
		ITypeSymbol paramType,
		Compilation compilation,
		out ITypeSymbol transportBodyType,
		out bool useGenericMethod) {
		// 先找具体双参 IRequestBodySerializer<TRequestBody, TRequestBodyContent>
		foreach (var iface in serSym.AllInterfaces) {
			if (iface.OriginalDefinition.ToDisplayString() == "RestFetch.IRequestBodySerializer<TRequestBody, TRequestBodyContent>"
				&& iface.TypeArguments.Length == 2) {
				var accepted = iface.TypeArguments[0];
				if (SymbolEqualityComparer.Default.Equals(StripNullable(accepted), paramType)
					|| compilation.ClassifyConversion(paramType, accepted).IsImplicit) {
					transportBodyType = iface.TypeArguments[1];
					useGenericMethod = false;
					return true;
				}
			}
		}

		// 再找方法泛型单参 IRequestBodySerializer<TRequestBodyContent>
		foreach (var iface in serSym.AllInterfaces) {
			if (iface.OriginalDefinition.ToDisplayString() == "RestFetch.IRequestBodySerializer<TRequestBodyContent>"
				&& iface.TypeArguments.Length == 1) {
				transportBodyType = iface.TypeArguments[0];
				useGenericMethod = true;
				return true;
			}
		}

		transportBodyType = null!;
		useGenericMethod = false;
		return false;
	}

	private static bool TryMatchBodyDeserializer(
		INamedTypeSymbol desSym,
		INamedTypeSymbol responseType,
		ITypeSymbol returnType,
		Compilation compilation,
		out bool useGenericMethod) {
		foreach (var iface in desSym.AllInterfaces) {
			if (iface.OriginalDefinition.ToDisplayString() == "RestFetch.IResponseBodyDeserializer<TResponse, TReturn>"
				&& iface.TypeArguments.Length == 2
				&& SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], responseType)
				&& (SymbolEqualityComparer.Default.Equals(StripNullable(iface.TypeArguments[1]), returnType)
					|| compilation.ClassifyConversion(iface.TypeArguments[1], returnType).IsImplicit)) {
				useGenericMethod = false;
				return true;
			}
		}

		foreach (var iface in desSym.AllInterfaces) {
			if (iface.OriginalDefinition.ToDisplayString() == "RestFetch.IResponseBodyDeserializer<TResponse>"
				&& iface.TypeArguments.Length == 1
				&& SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], responseType)) {
				useGenericMethod = true;
				return true;
			}
		}

		useGenericMethod = false;
		return false;
	}

	private static bool TryMatchAsyncEnumDeserializer(
		INamedTypeSymbol desSym,
		INamedTypeSymbol responseType,
		ITypeSymbol elementType,
		Compilation compilation,
		out bool useGenericMethod) {
		foreach (var iface in desSym.AllInterfaces) {
			if (iface.OriginalDefinition.ToDisplayString() == "RestFetch.IResponseAsyncEnumerableDeserializer<TResponse, TReturn>"
				&& iface.TypeArguments.Length == 2
				&& SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], responseType)
				&& (SymbolEqualityComparer.Default.Equals(StripNullable(iface.TypeArguments[1]), elementType)
					|| compilation.ClassifyConversion(iface.TypeArguments[1], elementType).IsImplicit)) {
				useGenericMethod = false;
				return true;
			}
		}

		foreach (var iface in desSym.AllInterfaces) {
			if (iface.OriginalDefinition.ToDisplayString() == "RestFetch.IResponseAsyncEnumerableDeserializer<TResponse>"
				&& iface.TypeArguments.Length == 1
				&& SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], responseType)) {
				useGenericMethod = true;
				return true;
			}
		}

		useGenericMethod = false;
		return false;
	}

	private static AttributeData? FindEffectiveBeforeSendAttribute(IMethodSymbol method, INamedTypeSymbol ownerType) {
		foreach (var a in method.GetAttributes()) {
			if (GetAttributeMetadataName(a) == "RestFetch.BeforeSendAttribute`1") {
				return a;
			}
		}

		return FindAttributeInHierarchy(ownerType, "RestFetch.BeforeSendAttribute`1");
	}

	private static ITypeSymbol? GetBeforeSendAcceptedBodyType(INamedTypeSymbol hookSym) {
		foreach (var iface in hookSym.AllInterfaces) {
			if (iface.OriginalDefinition.ToDisplayString() == "RestFetch.IBeforeSendHook<TRequestBodyContent>"
				&& iface.TypeArguments.Length == 1) {
				return iface.TypeArguments[0];
			}
		}

		return null;
	}

	private static ITypeSymbol? ResolveTransportBodyTypeSymbol(string fqn, Compilation compilation) {
		var trimmed = fqn.StartsWith("global::", StringComparison.Ordinal) ? fqn.Substring("global::".Length) : fqn;
		return compilation.GetTypeByMetadataName(trimmed);
	}

	private static bool IsFileUploadType(ITypeSymbol type) {
		var fqn = type.ToDisplayString(s_fullyQualifiedNonNullableFormat);
		if (fqn is "global::System.IO.FileInfo" or "global::RestFetch.RestFetchFileInfo") {
			return true;
		}

		if (type is IArrayTypeSymbol arr) {
			var elem = arr.ElementType.ToDisplayString(s_fullyQualifiedNonNullableFormat);
			return elem is "global::System.IO.FileInfo" or "global::RestFetch.RestFetchFileInfo";
		}

		foreach (var iface in type.AllInterfaces.Prepend(type as INamedTypeSymbol)) {
			if (iface is { OriginalDefinition.SpecialType: SpecialType.System_Collections_Generic_IEnumerable_T, TypeArguments.Length: 1 }) {
				var elem = iface.TypeArguments[0].ToDisplayString(s_fullyQualifiedNonNullableFormat);
				if (elem is "global::System.IO.FileInfo" or "global::RestFetch.RestFetchFileInfo") {
					return true;
				}
			}
		}

		return false;
	}

	private static bool IsFormCollectionType(ITypeSymbol type) {
		foreach (var iface in type.AllInterfaces.Prepend(type as INamedTypeSymbol)) {
			if (iface is { OriginalDefinition.SpecialType: SpecialType.System_Collections_Generic_IEnumerable_T, TypeArguments.Length: 1 }
				&& iface.TypeArguments[0] is INamedTypeSymbol { OriginalDefinition.Name: "KeyValuePair", TypeArguments.Length: 2 } kvp
				&& kvp.TypeArguments[0].SpecialType == SpecialType.System_String
				&& kvp.TypeArguments[1].SpecialType == SpecialType.System_String) {
				return true;
			}
		}

		return false;
	}

	private static bool IsKeyValuePairStringCollection(ITypeSymbol type) => IsFormCollectionType(StripNullable(type));

	private static bool IsKeyValuePairObjectCollection(ITypeSymbol type) {
		var nonNull = StripNullable(type);
		foreach (var iface in nonNull.AllInterfaces.Prepend(nonNull as INamedTypeSymbol)) {
			if (iface is { OriginalDefinition.SpecialType: SpecialType.System_Collections_Generic_IEnumerable_T, TypeArguments.Length: 1 }
				&& iface.TypeArguments[0] is INamedTypeSymbol { OriginalDefinition.Name: "KeyValuePair", TypeArguments.Length: 2 } kvp
				&& kvp.TypeArguments[0].SpecialType == SpecialType.System_String
				&& kvp.TypeArguments[1].SpecialType == SpecialType.System_Object) {
				return true;
			}
		}

		return false;
	}

	private static string FormatAccessibility(Accessibility acc) => acc switch {
		Accessibility.Public => "public",
		Accessibility.Internal => "internal",
		Accessibility.Protected => "protected",
		Accessibility.ProtectedOrInternal => "protected internal",
		Accessibility.ProtectedAndInternal => "private protected",
		Accessibility.Private => "private",
		_ => "internal"
	};

	private static string FormatTypeParameters(ImmutableArray<ITypeParameterSymbol> typeParams)
		=> typeParams.Length == 0 ? "" : "<" + string.Join(", ", typeParams.Select(t => t.Name)) + ">";

	private static string FormatTypeArguments(ImmutableArray<ITypeParameterSymbol> typeParams)
		=> FormatTypeParameters(typeParams);

	private static string FormatConstraints(ImmutableArray<ITypeParameterSymbol> typeParams) {
		if (typeParams.Length == 0) {
			return "";
		}

		var parts = new List<string>();
		foreach (var tp in typeParams) {
			var clauses = new List<string>();
			if (tp.HasReferenceTypeConstraint) {
				clauses.Add(tp.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "class?" : "class");
			} else if (tp.HasUnmanagedTypeConstraint) {
				clauses.Add("unmanaged");
			} else if (tp.HasValueTypeConstraint) {
				clauses.Add("struct");
			} else if (tp.HasNotNullConstraint) {
				clauses.Add("notnull");
			}

			foreach (var ct in tp.ConstraintTypes) {
				clauses.Add(ct.ToDisplayString(s_fullyQualifiedFormat));
			}

			if (tp.HasConstructorConstraint) {
				clauses.Add("new()");
			}

			if (clauses.Count > 0) {
				parts.Add($"where {tp.Name} : {string.Join(", ", clauses)}");
			}
		}

		return parts.Count == 0 ? "" : " " + string.Join(" ", parts);
	}

	private static string? FormatParameterDefault(IParameterSymbol p) {
		if (!p.HasExplicitDefaultValue) {
			return null;
		}

		var val = p.ExplicitDefaultValue;
		if (val is null) {
			return p.Type.IsValueType ? "default" : "null";
		}

		var nonNullType = StripNullable(p.Type);
		if (nonNullType.TypeKind == TypeKind.Enum) {
			var enumTypeName = nonNullType.ToDisplayString(s_fullyQualifiedNonNullableFormat);
			return $"({enumTypeName})({FormatPrimitiveLiteral(val)})";
		}

		return FormatPrimitiveLiteral(val);
	}

	private static string FormatTypedConstant(TypedConstant tc) {
		if (tc.IsNull) {
			return "null";
		}

		if (tc.Kind == TypedConstantKind.Array) {
			var elemType = tc.Type is IArrayTypeSymbol arrSym
				? arrSym.ElementType.ToDisplayString(s_fullyQualifiedFormat)
				: "object?";
			var items = string.Join(", ", tc.Values.Select(FormatTypedConstant));
			return $"new {elemType}[] {{ {items} }}";
		}

		if (tc.Kind == TypedConstantKind.Enum && tc.Type is not null) {
			var enumTypeName = tc.Type.ToDisplayString(s_fullyQualifiedNonNullableFormat);
			return $"({enumTypeName})({FormatPrimitiveLiteral(tc.Value)})";
		}

		if (tc.Value is ITypeSymbol ts) {
			return $"typeof({ts.ToDisplayString(s_fullyQualifiedNonNullableFormat)})";
		}

		return FormatPrimitiveLiteral(tc.Value);
	}

	private static string FormatPrimitiveLiteral(object? val) => val switch {
		null => "null",
		string s => SymbolDisplay.FormatLiteral(s, true),
		char c => SymbolDisplay.FormatLiteral(c, true),
		bool b => b ? "true" : "false",
		sbyte sb => $"(sbyte){sb.ToString(CultureInfo.InvariantCulture)}",
		byte b => $"(byte){b.ToString(CultureInfo.InvariantCulture)}",
		short s => $"(short){s.ToString(CultureInfo.InvariantCulture)}",
		ushort us => $"(ushort){us.ToString(CultureInfo.InvariantCulture)}",
		int i => i.ToString(CultureInfo.InvariantCulture),
		uint ui => ui.ToString(CultureInfo.InvariantCulture) + "U",
		long l => l.ToString(CultureInfo.InvariantCulture) + "L",
		ulong ul => ul.ToString(CultureInfo.InvariantCulture) + "UL",
		float f when float.IsNaN(f) => "float.NaN",
		float f when float.IsPositiveInfinity(f) => "float.PositiveInfinity",
		float f when float.IsNegativeInfinity(f) => "float.NegativeInfinity",
		float f => f.ToString("R", CultureInfo.InvariantCulture) + "F",
		double d when double.IsNaN(d) => "double.NaN",
		double d when double.IsPositiveInfinity(d) => "double.PositiveInfinity",
		double d when double.IsNegativeInfinity(d) => "double.NegativeInfinity",
		double d => d.ToString("R", CultureInfo.InvariantCulture) + "D",
		decimal m => m.ToString(CultureInfo.InvariantCulture) + "M",
		_ => "default"
	};

	private static string BuildHintName(INamedTypeSymbol sym) {
		var raw = sym.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
		return raw.Replace('<', '_').Replace('>', '_').Replace(',', '_').Replace(" ", "") + ".g.cs";
	}
}
