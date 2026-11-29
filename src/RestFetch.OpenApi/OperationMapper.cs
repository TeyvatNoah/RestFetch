using System.Collections.Immutable;

using Cysharp.Text;

using Microsoft.OpenApi;

namespace RestFetch.OpenApi;

internal sealed class OperationMapper {
	private readonly OpenApiDocument _document;
	private readonly OpenApiGeneratorOptions _options;
	private readonly SchemaResolver _schemas;
	private readonly UniqueNameAllocator _typeNames;
	private readonly List<OpenApiDiagnostic> _diagnostics;

	public OperationMapper(
		OpenApiDocument document,
		OpenApiGeneratorOptions options,
		SchemaResolver schemas,
		UniqueNameAllocator typeNames,
		List<OpenApiDiagnostic> diagnostics) {
		_document = document;
		_options = options;
		_schemas = schemas;
		_typeNames = typeNames;
		_diagnostics = diagnostics;
	}

	public ImmutableArray<ApiGroupModel> MapGroups() {
		var (baseAddress, routePrefix) = ResolveServerAddress();

		var tagDescriptions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
		if (_document.Tags is not null) {
			foreach (var tag in _document.Tags) {
				if (!string.IsNullOrWhiteSpace(tag.Name)) {
					tagDescriptions[tag.Name] = tag.Description;
				}
			}
		}

		var groupedRaw = new SortedDictionary<string, List<(string Path, HttpMethod Method, IOpenApiPathItem PathItem, OpenApiOperation Op)>>(StringComparer.Ordinal);

		if (_document.Paths is not null) {
			foreach (var pathKey in _document.Paths.Keys.OrderBy(static p => p, StringComparer.Ordinal)) {
				if (!MatchesPathFilter(pathKey)) {
					continue;
				}

				var pathItem = _document.Paths[pathKey];
				if (pathItem.Operations is not { Count: > 0 }) {
					continue;
				}

				foreach (var (httpMethod, operation) in pathItem.Operations.OrderBy(static kv => kv.Key.Method, StringComparer.OrdinalIgnoreCase)) {
					if (!MatchesTagFilter(operation)) {
						continue;
					}

					if (MapHttpAttributeName(httpMethod) is null) {
						_diagnostics.Add(new(
							OpenApiDiagnosticCodes.UnsupportedOperationSkipped,
							OpenApiDiagnosticSeverity.Warning,
							$"paths.{pathKey}.{httpMethod.Method}",
							$"HTTP method '{httpMethod.Method}' is not supported and was skipped."));
						continue;
					}

					var tagName = ResolveGroupTag(operation);
					if (!groupedRaw.TryGetValue(tagName, out var list)) {
						list = [];
						groupedRaw[tagName] = list;
					}

					list.Add((pathKey, httpMethod, pathItem, operation));
				}
			}
		}

		var groups = ImmutableArray.CreateBuilder<ApiGroupModel>(groupedRaw.Count);
		foreach (var (tagName, items) in groupedRaw) {
			var desiredClassName = IdentifierHelper.MakeSafeTypeName(tagName, _options.DefaultGroupName);
			if (!desiredClassName.EndsWith("Api", StringComparison.Ordinal)) {
				desiredClassName += "Api";
			}

			// Q14: 低于 components.schemas 与 JsonContext 优先级, 撞名自动追加后缀
			var className = _typeNames.Allocate(desiredClassName);
			var methodNames = new UniqueNameAllocator();
			var methods = ImmutableArray.CreateBuilder<ApiMethodModel>(items.Count);

			foreach (var (pathKey, httpMethod, pathItem, operation) in items) {
				var method = MapMethod(pathKey, routePrefix, httpMethod, pathItem, operation, methodNames);
				if (method is not null) {
					methods.Add(method);
				}
			}

			tagDescriptions.TryGetValue(tagName, out var tagDesc);
			groups.Add(new ApiGroupModel(
				ClassName: className,
				Tag: tagName,
				Description: tagDesc,
				BaseAddress: _options.EmitBaseAddress ? baseAddress : null,
				Methods: methods.ToImmutable()));
		}

		return groups.ToImmutable();
	}

	private ApiMethodModel? MapMethod(
		string pathKey,
		string? routePrefix,
		HttpMethod httpMethod,
		IOpenApiPathItem pathItem,
		OpenApiOperation operation,
		UniqueNameAllocator methodNames) {
		var attrName = MapHttpAttributeName(httpMethod);
		if (attrName is null) {
			return null;
		}

		var location = $"paths.{pathKey}.{httpMethod.Method}";
		var rawMethodName = !string.IsNullOrWhiteSpace(operation.OperationId)
			? IdentifierHelper.ToPascalCase(operation.OperationId, "Execute")
			: DeriveMethodName(httpMethod.Method, pathKey);
		var methodName = methodNames.AllocateMethodName(rawMethodName);
		var methodStem = methodName.EndsWith("Async", StringComparison.Ordinal) ? methodName[..^5] : methodName;

		var routeTemplate = CombineRoute(routePrefix, pathKey);
		var routePlaceholders = ExtractRoutePlaceholders(routeTemplate);
		var routePlaceholderSet = new HashSet<string>(routePlaceholders, StringComparer.Ordinal);
		var boundPathNames = new HashSet<string>(StringComparer.Ordinal);
		var mergedParams = MergeParameters(pathItem.Parameters, operation.Parameters);

		var paramNameAllocator = new UniqueNameAllocator();
		paramNameAllocator.TryReserveExact("cancellationToken");

		var pathParams = new List<ApiParamModel>();
		var requiredOthers = new List<ApiParamModel>();
		var optionalOthers = new List<ApiParamModel>();

		foreach (var param in mergedParams) {
			if (string.IsNullOrWhiteSpace(param.Name) || param.In is null) {
				continue;
			}

			var paramLocation = $"{location}.parameters.{param.Name}";
			switch (param.In.Value) {
				case ParameterLocation.Path: {
					if (!routePlaceholderSet.Contains(param.Name)) {
						_diagnostics.Add(new(
							OpenApiDiagnosticCodes.ParseError,
							OpenApiDiagnosticSeverity.Warning,
							paramLocation,
							$"Path parameter '{param.Name}' does not match any placeholder in route template '{routeTemplate}' and was skipped."));
						break;
					}

					if (!boundPathNames.Add(param.Name)) {
						break;
					}

					var typeRef = _schemas.ResolveSchema(param.Schema, methodStem + IdentifierHelper.ToPascalCase(param.Name), paramLocation);
					typeRef = NormalizePathParamType(typeRef);
					var csName = paramNameAllocator.Allocate(IdentifierHelper.ToCamelCase(param.Name, "param"));
					pathParams.Add(new ApiParamModel(
						ApiParamRole.Path,
						csName,
						param.Name,
						typeRef.WithNullable(false),
						IsRequired: true,
						IsNullable: false,
						ApiBodyKind.None,
						param.Description));
					break;
				}
				case ParameterLocation.Query: {
					MapQueryParameter(param, methodStem, paramLocation, paramNameAllocator, requiredOthers, optionalOthers);
					break;
				}
				case ParameterLocation.Header: {
					var typeRef = _schemas.ResolveSchema(param.Schema, methodStem + IdentifierHelper.ToPascalCase(param.Name), paramLocation);
					// RestFetch [Header("key")] 参数级仅支持 string / MediaTypeHeaderValue
					var headerType = new TypeRef(TypeRefKind.Primitive, "string", IsValueType: false, !param.Required || typeRef.IsNullable);
					var csName = paramNameAllocator.Allocate(IdentifierHelper.ToCamelCase(param.Name, "header"));
					var model = new ApiParamModel(
						ApiParamRole.Header,
						csName,
						param.Name,
						headerType,
						IsRequired: param.Required,
						IsNullable: !param.Required || typeRef.IsNullable,
						ApiBodyKind.None,
						param.Description);
					if (param.Required) {
						requiredOthers.Add(model);
					} else {
						optionalOthers.Add(model);
					}
					break;
				}
				case ParameterLocation.Cookie: {
					_diagnostics.Add(new(
						OpenApiDiagnosticCodes.CookieParameterSkipped,
						OpenApiDiagnosticSeverity.Warning,
						paramLocation,
						$"Cookie parameter '{param.Name}' is skipped (RestFetch disables implicit cookie containers by default)."));
					break;
				}
				default:
					break;
			}
		}

		// Synthesize missing required string [Param] for any route placeholder omitted from the spec's parameters list.
		foreach (var placeholder in routePlaceholders) {
			if (!boundPathNames.Add(placeholder)) {
				continue;
			}

			var csName = paramNameAllocator.Allocate(IdentifierHelper.ToCamelCase(placeholder, "param"));
			pathParams.Add(new ApiParamModel(
				ApiParamRole.Path,
				csName,
				placeholder,
				new TypeRef(TypeRefKind.Primitive, "string", IsValueType: false, IsNullable: false),
				IsRequired: true,
				IsNullable: false,
				ApiBodyKind.None,
				Description: null));
		}

		// RequestBody (Q8: 严格遵循 requestBody.Required)
		ApiParamModel? bodyParam = null;
		var needsBodyJsonContext = false;
		if (operation.RequestBody is { Content.Count: > 0 } reqBody) {
			var mappedBody = MapRequestBody(reqBody, methodStem, location + ".requestBody", paramNameAllocator);
			if (mappedBody is not null) {
				bodyParam = mappedBody;
				needsBodyJsonContext = mappedBody.BodyKind == ApiBodyKind.Json;
			}
		}

		// 参数顺序: [Param] -> 必填 [Body] -> 必填 [Query]/[Header] -> 可选 [Body] -> 可选 [Query]/[Header]
		var orderedParams = ImmutableArray.CreateBuilder<ApiParamModel>(
			pathParams.Count + requiredOthers.Count + optionalOthers.Count + (bodyParam is not null ? 1 : 0));
		orderedParams.AddRange(pathParams);
		if (bodyParam is { IsRequired: true }) {
			orderedParams.Add(bodyParam);
		}
		orderedParams.AddRange(requiredOthers);
		if (bodyParam is { IsRequired: false }) {
			orderedParams.Add(bodyParam);
		}
		orderedParams.AddRange(optionalOthers);

		// Responses (Q7)
		var (returnKind, returnTypeRef, returnNullable, needsRespJsonContext) = MapResponses(operation.Responses, methodStem, location + ".responses");

		return new ApiMethodModel(
			MethodName: methodName,
			Summary: operation.Summary,
			Description: operation.Description,
			HttpAttributeName: attrName,
			RouteTemplate: routeTemplate,
			Parameters: orderedParams.ToImmutable(),
			ReturnKind: returnKind,
			ReturnTypeRef: returnTypeRef,
			ReturnIsNullable: returnNullable,
			NeedsResponseJsonContext: needsRespJsonContext,
			NeedsBodyJsonContext: needsBodyJsonContext);
	}

	private void MapQueryParameter(
		IOpenApiParameter param,
		string methodStem,
		string paramLocation,
		UniqueNameAllocator paramNameAllocator,
		List<ApiParamModel> requiredOut,
		List<ApiParamModel> optionalOut) {
		var schema = UnwrapSchemaRef(param.Schema);

		// Q6: 对象型 Query 参数 — 单层 object 自动展平，深层嵌套发 RFOPEN004 警告跳过
		if (schema is not null && SchemaResolver.IsObjectSchema(schema)) {
			if (schema.Properties is not { Count: > 0 } props) {
				_diagnostics.Add(new(
					OpenApiDiagnosticCodes.UnsupportedNestedObjectQuery,
					OpenApiDiagnosticSeverity.Warning,
					paramLocation,
					$"Query parameter '{param.Name}' is an unstructured object and was skipped in Phase 1."));
				return;
			}

			// 检查是否全部为标量或标量数组
			foreach (var propKey in props.Keys.OrderBy(static k => k, StringComparer.Ordinal)) {
				var propSchema = UnwrapSchemaRef(props[propKey]);
				if (!IsFlattenableQueryProperty(propSchema)) {
					_diagnostics.Add(new(
						OpenApiDiagnosticCodes.UnsupportedNestedObjectQuery,
						OpenApiDiagnosticSeverity.Warning,
						$"{paramLocation}.{propKey}",
						$"Query parameter '{param.Name}' contains nested object property '{propKey}' and was skipped in Phase 1."));
					return;
				}
			}

			var reqProps = schema.Required;
			foreach (var propKey in props.Keys.OrderBy(static k => k, StringComparer.Ordinal)) {
				var propSchema = props[propKey];
				var propRequired = param.Required && reqProps is not null && reqProps.Contains(propKey);
				var propTypeRef = NormalizeQueryParamType(
					_schemas.ResolveSchema(propSchema, methodStem + IdentifierHelper.ToPascalCase(propKey), $"{paramLocation}.{propKey}"));
				var isNullable = !propRequired || propTypeRef.IsNullable;
				var csName = paramNameAllocator.Allocate(IdentifierHelper.ToCamelCase(propKey, "query"));
				var flattened = new ApiParamModel(
					ApiParamRole.Query,
					csName,
					propKey,
					propTypeRef.WithNullable(isNullable),
					IsRequired: propRequired,
					IsNullable: isNullable,
					ApiBodyKind.None,
					propSchema.Description);
				if (propRequired) {
					requiredOut.Add(flattened);
				} else {
					optionalOut.Add(flattened);
				}
			}

			return;
		}

		var typeRef = NormalizeQueryParamType(
			_schemas.ResolveSchema(param.Schema, methodStem + IdentifierHelper.ToPascalCase(param.Name!), paramLocation));

		var nullable = !param.Required || typeRef.IsNullable;
		var paramCsName = paramNameAllocator.Allocate(IdentifierHelper.ToCamelCase(param.Name!, "query"));
		var model = new ApiParamModel(
			ApiParamRole.Query,
			paramCsName,
			param.Name!,
			typeRef.WithNullable(nullable),
			IsRequired: param.Required,
			IsNullable: nullable,
			ApiBodyKind.None,
			param.Description);
		if (param.Required) {
			requiredOut.Add(model);
		} else {
			optionalOut.Add(model);
		}
	}

	private ApiParamModel? MapRequestBody(
		IOpenApiRequestBody reqBody,
		string methodStem,
		string location,
		UniqueNameAllocator paramNameAllocator) {
		var selected = SelectMediaType(reqBody.Content!, preferJson: true);
		if (selected is null) {
			_diagnostics.Add(new(
				OpenApiDiagnosticCodes.UnsupportedMediaType,
				OpenApiDiagnosticSeverity.Warning,
				location,
				$"Unsupported request body media types ({string.Join(", ", reqBody.Content!.Keys)}); body parameter skipped."));
			return null;
		}

		var (mediaType, contentObj, bodyKind) = selected.Value;
		var isRequired = reqBody.Required;
		TypeRef typeRef;

		switch (bodyKind) {
			case ApiBodyKind.Json:
				typeRef = _schemas.ResolveSchema(contentObj.Schema, methodStem + "Request", $"{location}.{mediaType}");
				_schemas.RegisterJsonType(typeRef);
				break;
			case ApiBodyKind.Form:
				typeRef = new TypeRef(
					TypeRefKind.Dictionary,
					"global::System.Collections.Generic.IEnumerable<global::System.Collections.Generic.KeyValuePair<string, string?>>",
					IsValueType: false,
					IsNullable: !isRequired);
				break;
			case ApiBodyKind.Text:
				typeRef = new TypeRef(TypeRefKind.Primitive, "string", IsValueType: false, IsNullable: !isRequired);
				break;
			case ApiBodyKind.Binary:
				typeRef = new TypeRef(TypeRefKind.Stream, "global::System.IO.Stream", IsValueType: false, IsNullable: !isRequired);
				break;
			case ApiBodyKind.Multipart:
				typeRef = new TypeRef(
					TypeRefKind.Array,
					"global::RestFetch.RestFetchFileInfo[]",
					IsValueType: false,
					IsNullable: !isRequired);
				break;
			default:
				return null;
		}

		var isNullable = !isRequired || typeRef.IsNullable;
		var csName = paramNameAllocator.Allocate("body");
		return new ApiParamModel(
			ApiParamRole.Body,
			csName,
			"body",
			typeRef.WithNullable(isNullable),
			IsRequired: isRequired,
			IsNullable: isNullable,
			BodyKind: bodyKind,
			Description: reqBody.Description);
	}

	private (ApiReturnKind Kind, TypeRef? TypeRef, bool IsNullable, bool NeedsJsonContext) MapResponses(
		OpenApiResponses? responses,
		string methodStem,
		string location) {
		if (responses is null || responses.Count == 0) {
			return (ApiReturnKind.Void, null, false, false);
		}

		var hasEmptySuccess = false;
		foreach (var (code, resp) in responses) {
			if (IsSuccessStatusCode(code) && (code == "204" || resp.Content is null || resp.Content.Count == 0)) {
				hasEmptySuccess = true;
			}
		}

		// Q7: 按 200 -> 201 -> 202 -> 204 -> 其他 2xx 优先级挑选主成功响应
		var orderedKeys = responses.Keys
			.Where(IsSuccessStatusCode)
			.OrderBy(GetSuccessStatusPriority)
			.ThenBy(static k => k, StringComparer.Ordinal)
			.ToList();

		if (orderedKeys.Count == 0) {
			return (ApiReturnKind.Void, null, false, false);
		}

		foreach (var code in orderedKeys) {
			var resp = responses[code];
			if (code == "204" || resp.Content is null || resp.Content.Count == 0) {
				continue;
			}

			var selected = SelectResponseMediaType(resp.Content);
			if (selected is null) {
				_diagnostics.Add(new(
					OpenApiDiagnosticCodes.UnsupportedMediaType,
					OpenApiDiagnosticSeverity.Warning,
					$"{location}.{code}",
					$"Unsupported response media types ({string.Join(", ", resp.Content.Keys)}); falling back to Task<string>."));
				return (ApiReturnKind.Text, new TypeRef(TypeRefKind.Primitive, "string", false, hasEmptySuccess), hasEmptySuccess, false);
			}

			var (mediaType, contentObj, returnKind) = selected.Value;
			switch (returnKind) {
				case ApiReturnKind.Json: {
					var typeRef = _schemas.ResolveSchema(contentObj.Schema, methodStem + "Response", $"{location}.{code}.{mediaType}");
					var needsJsonContext = typeRef.Kind != TypeRefKind.JsonNode;
					if (needsJsonContext) {
						_schemas.RegisterJsonType(typeRef);
					}

					var isNullable = typeRef.IsNullable || hasEmptySuccess;
					return (ApiReturnKind.Json, typeRef.WithNullable(isNullable), isNullable, needsJsonContext);
				}
				case ApiReturnKind.Text: {
					var isNullable = hasEmptySuccess;
					return (ApiReturnKind.Text, new TypeRef(TypeRefKind.Primitive, "string", false, isNullable), isNullable, false);
				}
				case ApiReturnKind.Stream: {
					var isNullable = hasEmptySuccess;
					return (ApiReturnKind.Stream, new TypeRef(TypeRefKind.Stream, "global::System.IO.Stream", false, isNullable), isNullable, false);
				}
				case ApiReturnKind.Sse: {
					var eventSchema = contentObj.ItemSchema ?? contentObj.Schema;
					if (eventSchema is null) {
						return (ApiReturnKind.Sse, new TypeRef(TypeRefKind.Primitive, "string", false, true), true, false);
					}

					var itemTypeRef = _schemas.ResolveSchema(eventSchema, methodStem + "Event", $"{location}.{code}.{mediaType}");
					if (itemTypeRef.Kind == TypeRefKind.Primitive && itemTypeRef.CSharpTypeName == "string") {
						return (ApiReturnKind.Sse, itemTypeRef.WithNullable(true), true, false);
					}

					var needsJsonContext = itemTypeRef.Kind != TypeRefKind.JsonNode;
					if (needsJsonContext) {
						_schemas.RegisterJsonType(itemTypeRef);
					}

					return (ApiReturnKind.Sse, itemTypeRef.WithNullable(!itemTypeRef.IsValueType), !itemTypeRef.IsValueType, needsJsonContext);
				}
			}
		}

		return (ApiReturnKind.Void, null, false, false);
	}

	private (string? BaseAddress, string? RoutePrefix) ResolveServerAddress() {
		if (_document.Servers is not { Count: > 0 }) {
			_diagnostics.Add(new(
				OpenApiDiagnosticCodes.BaseAddressOmitted,
				OpenApiDiagnosticSeverity.Info,
				"servers",
				"No servers defined; static [BaseAddress] omitted. Supply BaseAddress at runtime."));
			return (null, null);
		}

		var server = _document.Servers[0];
		var url = server.Url?.Trim();
		if (string.IsNullOrEmpty(url)) {
			return (null, null);
		}

		// Q15: 展开有 default 的模板变量
		if (url.Contains('{', StringComparison.Ordinal)) {
			var expanded = ExpandServerUrlVariables(url, server.Variables);
			if (expanded is null) {
				_diagnostics.Add(new(
					OpenApiDiagnosticCodes.BaseAddressOmitted,
					OpenApiDiagnosticSeverity.Info,
					"servers[0].url",
					$"Server URL '{url}' contains template variables without defaults; static [BaseAddress] omitted."));
				return (null, null);
			}

			url = expanded;
		}

		if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
			|| url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) {
			return (url.TrimEnd('/'), null);
		}

		if (url.StartsWith('/')) {
			var prefix = url.TrimEnd('/');
			return (null, prefix.Length == 0 ? null : prefix);
		}

		_diagnostics.Add(new(
			OpenApiDiagnosticCodes.BaseAddressOmitted,
			OpenApiDiagnosticSeverity.Info,
			"servers[0].url",
			$"Server URL '{url}' is not an HTTP(S) URL or rooted path; static [BaseAddress] omitted."));
		return (null, null);
	}

	private static string? ExpandServerUrlVariables(string template, IDictionary<string, OpenApiServerVariable>? variables) {
		using var sb = ZString.CreateStringBuilder();
		var i = 0;
		while (i < template.Length) {
			var open = template.IndexOf('{', i);
			if (open < 0) {
				sb.Append(template.AsSpan(i));
				break;
			}

			sb.Append(template.AsSpan(i, open - i));
			var close = template.IndexOf('}', open + 1);
			if (close < 0) {
				return null;
			}

			var varName = template[(open + 1)..close];
			if (variables is null || !variables.TryGetValue(varName, out var varDef) || string.IsNullOrEmpty(varDef.Default)) {
				return null;
			}

			sb.Append(varDef.Default);
			i = close + 1;
		}

		return sb.ToString();
	}

	private bool MatchesPathFilter(string pathKey) {
		var includes = _options.IncludePaths;
		if (!includes.IsDefaultOrEmpty) {
			var matched = false;
			foreach (var pattern in includes) {
				if (!string.IsNullOrWhiteSpace(pattern) && GlobMatch(pattern.AsSpan().Trim(), pathKey.AsSpan())) {
					matched = true;
					break;
				}
			}

			if (!matched) {
				return false;
			}
		}

		var excludes = _options.ExcludePaths;
		if (!excludes.IsDefaultOrEmpty) {
			foreach (var pattern in excludes) {
				if (!string.IsNullOrWhiteSpace(pattern) && GlobMatch(pattern.AsSpan().Trim(), pathKey.AsSpan())) {
					return false;
				}
			}
		}

		return true;
	}

	private bool MatchesTagFilter(OpenApiOperation operation) {
		var includes = _options.IncludeTags;
		var excludes = _options.ExcludeTags;
		if (includes.IsDefaultOrEmpty && excludes.IsDefaultOrEmpty) {
			return true;
		}

		var hasTags = operation.Tags is { Count: > 0 };

		if (!includes.IsDefaultOrEmpty) {
			var matched = false;
			if (hasTags) {
				foreach (var tag in operation.Tags!) {
					if (!string.IsNullOrWhiteSpace(tag.Name) && ContainsIgnoreCase(includes, tag.Name)) {
						matched = true;
						break;
					}
				}
			} else if (ContainsIgnoreCase(includes, _options.DefaultGroupName)) {
				matched = true;
			}

			if (!matched) {
				return false;
			}
		}

		if (!excludes.IsDefaultOrEmpty) {
			if (hasTags) {
				foreach (var tag in operation.Tags!) {
					if (!string.IsNullOrWhiteSpace(tag.Name) && ContainsIgnoreCase(excludes, tag.Name)) {
						return false;
					}
				}
			} else if (ContainsIgnoreCase(excludes, _options.DefaultGroupName)) {
				return false;
			}
		}

		return true;
	}

	private static bool ContainsIgnoreCase(ImmutableArray<string> list, string value) {
		foreach (var item in list) {
			if (string.Equals(item.Trim(), value, StringComparison.OrdinalIgnoreCase)) {
				return true;
			}
		}

		return false;
	}

	internal static bool GlobMatch(ReadOnlySpan<char> pattern, ReadOnlySpan<char> text) {
		var p = 0;
		var t = 0;
		var starP = -1;
		var starT = 0;

		while (t < text.Length) {
			if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == text[t])) {
				++p;
				++t;
			} else if (p < pattern.Length && pattern[p] == '*') {
				starP = p;
				starT = t;
				++p;
			} else if (starP >= 0) {
				p = starP + 1;
				++starT;
				t = starT;
			} else {
				return false;
			}
		}

		while (p < pattern.Length && pattern[p] == '*') {
			++p;
		}

		return p == pattern.Length;
	}

	private string ResolveGroupTag(OpenApiOperation operation) {
		if (!_options.GroupByTag) {
			return _options.DefaultGroupName;
		}

		if (operation.Tags is { Count: > 0 }) {
			foreach (var tag in operation.Tags) {
				if (!string.IsNullOrWhiteSpace(tag.Name)) {
					return tag.Name;
				}
			}
		}

		return _options.DefaultGroupName;
	}

	private static List<IOpenApiParameter> MergeParameters(
		IList<IOpenApiParameter>? pathLevel,
		IList<IOpenApiParameter>? opLevel) {
		var result = new List<IOpenApiParameter>();
		var indexByKey = new Dictionary<(string Name, ParameterLocation? In), int>();

		if (pathLevel is not null) {
			foreach (var p in pathLevel) {
				if (string.IsNullOrWhiteSpace(p.Name)) continue;
				indexByKey[(p.Name, p.In)] = result.Count;
				result.Add(p);
			}
		}

		if (opLevel is not null) {
			foreach (var p in opLevel) {
				if (string.IsNullOrWhiteSpace(p.Name)) continue;
				var key = (p.Name, p.In);
				if (indexByKey.TryGetValue(key, out var idx)) {
					result[idx] = p;
				} else {
					indexByKey[key] = result.Count;
					result.Add(p);
				}
			}
		}

		return result;
	}

	private static IOpenApiSchema? UnwrapSchemaRef(IOpenApiSchema? schema)
		=> schema is OpenApiSchemaReference r ? r.Target : schema;

	private static TypeRef NormalizePathParamType(TypeRef typeRef) {
		if (typeRef.Kind == TypeRefKind.Primitive && typeRef.CSharpTypeName is "string" or "int" or "long" or "float" or "double" or "decimal" or "bool" or "global::System.Guid") {
			return typeRef;
		}

		return new TypeRef(TypeRefKind.Primitive, "string", IsValueType: false, IsNullable: false);
	}

	private static TypeRef NormalizeQueryParamType(TypeRef typeRef) {
		if (IsSupportedQueryScalar(typeRef)) {
			return typeRef;
		}

		if (typeRef.Kind == TypeRefKind.Array) {
			if (typeRef.ElementType is not null && IsSupportedQueryScalar(typeRef.ElementType)) {
				return typeRef;
			}

			return new TypeRef(
				TypeRefKind.Array,
				"global::System.Collections.Generic.IEnumerable<string>",
				IsValueType: false,
				typeRef.IsNullable);
		}

		return new TypeRef(TypeRefKind.Primitive, "string", IsValueType: false, typeRef.IsNullable);
	}

	private static bool IsSupportedQueryScalar(TypeRef typeRef)
		=> typeRef.Kind == TypeRefKind.Primitive
			&& typeRef.CSharpTypeName is "string" or "int" or "long" or "float" or "double" or "decimal" or "bool";

	private static bool IsFlattenableQueryProperty(IOpenApiSchema? schema) {
		if (schema is null) {
			return true;
		}

		if (SchemaResolver.IsObjectSchema(schema)) {
			return false;
		}

		if (SchemaResolver.GetCoreSchemaType(schema) == JsonSchemaType.Array || schema.Items is not null) {
			var itemSchema = UnwrapSchemaRef(schema.Items);
			return itemSchema is null || !SchemaResolver.IsObjectSchema(itemSchema);
		}

		return true;
	}

	private static (string MediaType, IOpenApiMediaType Content, ApiBodyKind Kind)? SelectMediaType(
		IDictionary<string, IOpenApiMediaType> content,
		bool preferJson) {
		if (preferJson) {
			foreach (var (k, v) in content) {
				if (IsJsonMediaType(k)) return (k, v, ApiBodyKind.Json);
			}
		}

		foreach (var (k, v) in content) {
			if (IsMediaType(k, "multipart/form-data")) {
				return (k, v, ApiBodyKind.Multipart);
			}
		}

		foreach (var (k, v) in content) {
			if (IsMediaType(k, "application/x-www-form-urlencoded")) {
				return (k, v, ApiBodyKind.Form);
			}
		}

		foreach (var (k, v) in content) {
			if (StripMediaTypeParams(k).StartsWith("text/", StringComparison.OrdinalIgnoreCase)) {
				return (k, v, ApiBodyKind.Text);
			}
		}

		foreach (var (k, v) in content) {
			if (IsMediaType(k, "application/octet-stream")) {
				return (k, v, ApiBodyKind.Binary);
			}
		}

		return null;
	}

	private static (string MediaType, IOpenApiMediaType Content, ApiReturnKind Kind)? SelectResponseMediaType(
		IDictionary<string, IOpenApiMediaType> content) {
		foreach (var (k, v) in content) {
			if (IsMediaType(k, "text/event-stream")) {
				return (k, v, ApiReturnKind.Sse);
			}
		}

		foreach (var (k, v) in content) {
			if (IsJsonMediaType(k)) return (k, v, ApiReturnKind.Json);
		}

		foreach (var (k, v) in content) {
			if (StripMediaTypeParams(k).StartsWith("text/", StringComparison.OrdinalIgnoreCase)) {
				return (k, v, ApiReturnKind.Text);
			}
		}

		foreach (var (k, v) in content) {
			var bare = StripMediaTypeParams(k);
			if (string.Equals(bare, "application/octet-stream", StringComparison.OrdinalIgnoreCase)
				|| bare.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(bare, "application/pdf", StringComparison.OrdinalIgnoreCase)) {
				return (k, v, ApiReturnKind.Stream);
			}
		}

		return null;
	}

	private static string StripMediaTypeParams(string mediaType) {
		var semi = mediaType.IndexOf(';');
		return semi >= 0 ? mediaType[..semi].Trim() : mediaType.Trim();
	}

	private static bool IsMediaType(string mediaType, string expected)
		=> string.Equals(StripMediaTypeParams(mediaType), expected, StringComparison.OrdinalIgnoreCase);

	private static bool IsJsonMediaType(string mediaType) {
		var bare = StripMediaTypeParams(mediaType);
		return string.Equals(bare, "application/json", StringComparison.OrdinalIgnoreCase)
			|| bare.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsSuccessStatusCode(string code)
		=> code.Length == 3 && code[0] == '2' && char.IsDigit(code[1]) && char.IsDigit(code[2]);

	private static int GetSuccessStatusPriority(string code) => code switch {
		"200" => 0,
		"201" => 1,
		"202" => 2,
		"204" => 3,
		_ => 4
	};

	private static List<string> ExtractRoutePlaceholders(string routeTemplate) {
		var result = new List<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var i = 0;
		while (i < routeTemplate.Length) {
			var open = routeTemplate.IndexOf('{', i);
			if (open < 0) {
				break;
			}

			var close = routeTemplate.IndexOf('}', open + 1);
			if (close < 0) {
				break;
			}

			var raw = routeTemplate[(open + 1)..close].Trim();
			var colon = raw.IndexOf(':');
			var name = colon > 0 ? raw[..colon].Trim() : raw;
			if (name.Length > 0 && seen.Add(name)) {
				result.Add(name);
			}

			i = close + 1;
		}

		return result;
	}

	private static string CombineRoute(string? prefix, string path) {
		var normalizedPath = path.StartsWith('/') ? path : "/" + path;
		if (string.IsNullOrEmpty(prefix)) {
			return normalizedPath;
		}

		return prefix + normalizedPath;
	}

	private static string DeriveMethodName(string httpMethod, string pathKey) {
		using var sb = ZString.CreateStringBuilder();
		sb.Append(IdentifierHelper.ToPascalCase(httpMethod.ToLowerInvariant(), "Send"));

		var segments = pathKey.Split('/', StringSplitOptions.RemoveEmptyEntries);
		foreach (var seg in segments) {
			if (seg.StartsWith('{') && seg.EndsWith('}') && seg.Length > 2) {
				sb.Append("By");
				sb.Append(IdentifierHelper.ToPascalCase(seg[1..^1], "Id"));
			} else {
				sb.Append(IdentifierHelper.ToPascalCase(seg, "Item"));
			}
		}

		return sb.ToString();
	}

	private static string? MapHttpAttributeName(HttpMethod method) {
		var m = method.Method;
		if (string.Equals(m, "GET", StringComparison.OrdinalIgnoreCase)) return "Get";
		if (string.Equals(m, "POST", StringComparison.OrdinalIgnoreCase)) return "Post";
		if (string.Equals(m, "PUT", StringComparison.OrdinalIgnoreCase)) return "Put";
		if (string.Equals(m, "PATCH", StringComparison.OrdinalIgnoreCase)) return "Patch";
		if (string.Equals(m, "DELETE", StringComparison.OrdinalIgnoreCase)) return "Delete";
		if (string.Equals(m, "HEAD", StringComparison.OrdinalIgnoreCase)) return "Head";
		if (string.Equals(m, "OPTIONS", StringComparison.OrdinalIgnoreCase)) return "Options";
		if (string.Equals(m, "TRACE", StringComparison.OrdinalIgnoreCase)) return "Trace";
		return null;
	}
}
