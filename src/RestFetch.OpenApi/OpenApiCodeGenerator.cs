using System.Collections.Immutable;
using System.Text;

using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;

namespace RestFetch.OpenApi;

public static class OpenApiCodeGenerator {
	public static OpenApiGenerationResult Generate(string content, OpenApiGeneratorOptions? options = null) {
		var bytes = Encoding.UTF8.GetBytes(content);
		using var ms = new MemoryStream(bytes, writable: false);
		return Generate(ms, options);
	}

	public static OpenApiGenerationResult Generate(Stream stream, OpenApiGeneratorOptions? options = null) {
		var opts = NormalizeOptions(options ?? new OpenApiGeneratorOptions());
		var diagnostics = new List<OpenApiDiagnostic>();

		using var buffered = new MemoryStream();
		stream.CopyTo(buffered);
		buffered.Position = 0;

		var format = DetectFormat(buffered);
		buffered.Position = 0;

		var readerSettings = new OpenApiReaderSettings {
			LeaveStreamOpen = true
		};
		readerSettings.AddYamlReader();

		ReadResult readResult;
		try {
			readResult = OpenApiDocument.Load(buffered, format, readerSettings);
		} catch (Exception ex) {
			diagnostics.Add(new(
				OpenApiDiagnosticCodes.ParseError,
				OpenApiDiagnosticSeverity.Error,
				"document",
				$"Failed to parse OpenAPI document ({format}): {ex.Message}"));
			return CreateEmptyResult(diagnostics);
		}

		if (readResult.Diagnostic is not null) {
			foreach (var err in readResult.Diagnostic.Errors) {
				diagnostics.Add(new(
					OpenApiDiagnosticCodes.ParseError,
					OpenApiDiagnosticSeverity.Error,
					string.IsNullOrEmpty(err.Pointer) ? "document" : err.Pointer,
					err.Message));
			}

			foreach (var warn in readResult.Diagnostic.Warnings) {
				diagnostics.Add(new(
					OpenApiDiagnosticCodes.ParseError,
					OpenApiDiagnosticSeverity.Warning,
					string.IsNullOrEmpty(warn.Pointer) ? "document" : warn.Pointer,
					warn.Message));
			}
		}

		if (readResult.Document is null || diagnostics.Any(static d => d.Severity == OpenApiDiagnosticSeverity.Error)) {
			if (readResult.Document is null && !diagnostics.Any(static d => d.Severity == OpenApiDiagnosticSeverity.Error)) {
				diagnostics.Add(new(
					OpenApiDiagnosticCodes.ParseError,
					OpenApiDiagnosticSeverity.Error,
					"document",
					"OpenAPI document could not be loaded."));
			}

			return CreateEmptyResult(diagnostics);
		}

		return Generate(readResult.Document, opts, diagnostics);
	}

	private static OpenApiGenerationResult Generate(
		OpenApiDocument document,
		OpenApiGeneratorOptions options,
		List<OpenApiDiagnostic> diagnostics) {
		var typeNames = new UniqueNameAllocator();
		var schemaResolver = new SchemaResolver(document, options, typeNames, diagnostics);

		// Q14 优先级 1: components.schemas 命名优先保留 + 多态层级预扫描
		schemaResolver.ReserveComponentSchemaNames();
		schemaResolver.DiscoverPolymorphicHierarchies();

		// Q14 优先级 2 + Q11: JsonSerializerContext 命名
		var desiredContextName = ResolveDesiredJsonContextName(document, options);
		var jsonContextName = typeNames.Allocate(desiredContextName);

		// Q16: 默认输出全部 components.schemas 并注册到 JsonSerializerContext
		schemaResolver.ResolveAllComponentSchemas();

		// Q14 优先级 3 & 4: API 分组类与匿名内联 Schema
		var opMapper = new OperationMapper(document, options, schemaResolver, typeNames, diagnostics);
		var apiGroups = opMapper.MapGroups();

		var enums = schemaResolver.BuildEnums();
		var objects = schemaResolver.BuildObjects();
		var unions = schemaResolver.BuildUnions();
		var jsonTypes = schemaResolver.BuildJsonSerializableTypes();

		var specModel = new OpenApiSpecModel(
			Namespace: options.Namespace,
			Accessibility: options.ClassAccessibility,
			JsonContextName: jsonContextName,
			IgnoreNullValuesWhenWriting: options.IgnoreNullValuesWhenWriting,
			EmitXmlDocs: options.EmitXmlDocs,
			ReturnApiResponse: options.ReturnApiResponse,
			Enums: enums,
			Objects: objects,
			Unions: unions,
			JsonSerializableTypes: jsonTypes,
			ApiGroups: apiGroups);

		var files = OpenApiCodeEmitter.Emit(specModel, options);

		var endpointCount = 0;
		foreach (var group in apiGroups) {
			endpointCount += group.Methods.Length;
		}

		var summary = new OpenApiSpecSummary(
			ObjectCount: objects.Length,
			EnumCount: enums.Length,
			ApiGroupCount: apiGroups.Length,
			EndpointCount: endpointCount,
			JsonSerializableTypeCount: jsonTypes.Length,
			UnionCount: unions.Length);

		return new OpenApiGenerationResult(
			Files: files,
			Diagnostics: diagnostics.ToImmutableArray(),
			Summary: summary);
	}

	private static OpenApiGeneratorOptions NormalizeOptions(OpenApiGeneratorOptions options) {
		var accessibility = string.Equals(options.ClassAccessibility, "internal", StringComparison.Ordinal)
			? "internal"
			: "public";
		var ns = string.IsNullOrWhiteSpace(options.Namespace)
			? "RestFetch.Generated"
			: options.Namespace.Trim();
		var defaultGroup = string.IsNullOrWhiteSpace(options.DefaultGroupName)
			? "Default"
			: options.DefaultGroupName.Trim();

		return options with {
			ClassAccessibility = accessibility,
			Namespace = ns,
			DefaultGroupName = defaultGroup
		};
	}

	private static string ResolveDesiredJsonContextName(OpenApiDocument document, OpenApiGeneratorOptions options) {
		if (!string.IsNullOrWhiteSpace(options.JsonContextName)) {
			return IdentifierHelper.MakeSafeTypeName(options.JsonContextName, "OpenApiJsonContext");
		}

		var title = document.Info?.Title;
		if (!string.IsNullOrWhiteSpace(title)) {
			var stem = IdentifierHelper.MakeSafeTypeName(title, "OpenApi");
			return stem.EndsWith("JsonContext", StringComparison.Ordinal)
				? stem
				: stem + "JsonContext";
		}

		return "OpenApiJsonContext";
	}

	private static string DetectFormat(MemoryStream stream) {
		var buffer = stream.GetBuffer();
		var len = (int)stream.Length;
		var i = 0;

		// Skip UTF-8 BOM if present
		if (len >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF) {
			i = 3;
		}

		while (i < len) {
			var b = buffer[i];
			if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') {
				++i;
				continue;
			}

			return b == (byte)'{' ? "json" : "yaml";
		}

		return "yaml";
	}

	private static OpenApiGenerationResult CreateEmptyResult(List<OpenApiDiagnostic> diagnostics)
		=> new(
			Files: [],
			Diagnostics: diagnostics.ToImmutableArray(),
			Summary: new OpenApiSpecSummary(0, 0, 0, 0, 0));
}
