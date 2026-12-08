using System.Collections.Immutable;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using RestFetch.OpenApi;
using RestFetch.OpenApi.Cli;
using RestFetch.SourceGenerator;

using XenoAtom.CommandLine;

using Xunit;

namespace RestFetch.Tests;

public sealed class OpenApiPhase2Tests {
	private static readonly Lazy<ImmutableArray<MetadataReference>> s_references = new(LoadReferences);

	private const string Phase2PolymorphicAndStreamingYaml = """
		openapi: 3.1.0
		info:
		  title: AI Studio API
		  version: 2.0.0
		servers:
		  - url: https://api.aistudio.example.com/v2
		paths:
		  /shapes:
		    post:
		      tags: [shapes]
		      operationId: createShape
		      requestBody:
		        required: true
		        content:
		          application/json:
		            schema:
		              $ref: "#/components/schemas/Shape"
		      responses:
		        "200":
		          description: Created shape
		          content:
		            application/json:
		              schema:
		                $ref: "#/components/schemas/Shape"
		  /animals/{id}:
		    get:
		      tags: [animals]
		      operationId: getAnimal
		      parameters:
		        - name: id
		          in: path
		          required: true
		          schema:
		            type: string
		      responses:
		        "200":
		          description: Animal
		          content:
		            application/json:
		              schema:
		                $ref: "#/components/schemas/Animal"
		  /documents:
		    post:
		      tags: [documents]
		      operationId: createDocument
		      requestBody:
		        required: true
		        content:
		          application/json:
		            schema:
		              $ref: "#/components/schemas/AuditedDocument"
		      responses:
		        "200":
		          description: Created document
		          content:
		            application/json:
		              schema:
		                $ref: "#/components/schemas/AuditedDocument"
		  /chat/stream:
		    post:
		      tags: [chat]
		      operationId: streamChat
		      requestBody:
		        required: true
		        content:
		          application/json:
		            schema:
		              $ref: "#/components/schemas/ChatRequest"
		      responses:
		        "200":
		          description: SSE event stream
		          content:
		            text/event-stream:
		              schema:
		                $ref: "#/components/schemas/ChatEvent"
		  /logs/stream:
		    get:
		      tags: [chat]
		      operationId: streamRawLogs
		      responses:
		        "200":
		          description: Raw SSE text stream
		          content:
		            text/event-stream:
		              schema:
		                type: string
		  /files/upload:
		    post:
		      tags: [files]
		      operationId: uploadFiles
		      requestBody:
		        required: true
		        content:
		          multipart/form-data:
		            schema:
		              type: object
		              properties:
		                file:
		                  type: string
		                  format: binary
		      responses:
		        "200":
		          description: Uploaded summary
		          content:
		            text/plain:
		              schema:
		                type: string
		components:
		  schemas:
		    AuditFields:
		      type: object
		      required: [createdBy]
		      properties:
		        createdBy:
		          type: string
		        updatedAt:
		          type: string
		          format: date-time
		    AuditedDocument:
		      allOf:
		        - $ref: "#/components/schemas/AuditFields"
		        - type: object
		          required: [title]
		          properties:
		            title:
		              type: string
		            versionTag:
		              const: "v2"
		          additionalProperties:
		            type: string
		    Shape:
		      oneOf:
		        - $ref: "#/components/schemas/Circle"
		        - $ref: "#/components/schemas/Rect"
		      discriminator:
		        propertyName: kind
		        mapping:
		          circle: "#/components/schemas/Circle"
		          rect: "#/components/schemas/Rect"
		    Circle:
		      type: object
		      required: [kind, radius]
		      properties:
		        kind:
		          type: string
		        radius:
		          type: number
		          format: double
		    Rect:
		      type: object
		      required: [kind, width, height]
		      properties:
		        kind:
		          type: string
		        width:
		          type: number
		          format: double
		        height:
		          type: number
		          format: double
		    Animal:
		      type: object
		      required: [petType, name]
		      discriminator:
		        propertyName: petType
		      properties:
		        petType:
		          type: string
		        name:
		          type: string
		    Dog:
		      allOf:
		        - $ref: "#/components/schemas/Animal"
		        - type: object
		          required: [breed]
		          properties:
		            breed:
		              type: string
		    Cat:
		      allOf:
		        - $ref: "#/components/schemas/Animal"
		        - type: object
		          properties:
		            lives:
		              type: integer
		    ChatRequest:
		      type: object
		      required: [prompt]
		      properties:
		        prompt:
		          type: string
		    ChatEvent:
		      anyOf:
		        - $ref: "#/components/schemas/TextDeltaEvent"
		        - $ref: "#/components/schemas/DoneEvent"
		      discriminator:
		        propertyName: type
		    TextDeltaEvent:
		      type: object
		      required: [type, delta]
		      properties:
		        type:
		          const: "text_delta"
		        delta:
		          type: string
		    DoneEvent:
		      type: object
		      required: [type]
		      properties:
		        type:
		          const: "done"
		        tokens:
		          type: integer
		""";

	[Fact]
	public void GeneratePhase2AllOfFlatteningDiscriminatorPolymorphismConstSseAndMultipart() {
		var result = OpenApiCodeGenerator.Generate(Phase2PolymorphicAndStreamingYaml, new OpenApiGeneratorOptions {
			Namespace = "Demo.Phase2"
		});

		Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics));
		Assert.False(result.HasWarnings, string.Join(Environment.NewLine, result.Diagnostics));

		// 1. allOf flattening + OpenAPI 3.1 const inference + JsonExtensionData
		var docCs = result.Files.Single(f => f.RelativePath == "Models/AuditedDocument.RestFetch.g.cs").Content;
		Assert.Contains("public sealed record AuditedDocument {", docCs);
		Assert.Contains("public required string CreatedBy { get; init; }", docCs);
		Assert.Contains("public global::System.DateTimeOffset? UpdatedAt { get; init; }", docCs);
		Assert.Contains("public required string Title { get; init; }", docCs);
		Assert.Contains("public string? VersionTag { get; init; }", docCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonExtensionData]", docCs);

		// 2. oneOf + explicit discriminator.mapping -> abstract record + JsonPolymorphic/JsonDerivedType
		var shapeCs = result.Files.Single(f => f.RelativePath == "Models/Shape.RestFetch.g.cs").Content;
		Assert.Contains("[global::System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = \"kind\")]", shapeCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(global::Demo.Phase2.Circle), \"circle\")]", shapeCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(global::Demo.Phase2.Rect), \"rect\")]", shapeCs);
		Assert.Contains("public abstract record Shape;", shapeCs);

		var circleCs = result.Files.Single(f => f.RelativePath == "Models/Circle.RestFetch.g.cs").Content;
		Assert.Contains("public sealed record Circle: global::Demo.Phase2.Shape {", circleCs);
		Assert.Contains("public required double Radius { get; init; }", circleCs);
		// Discriminator property "kind" must be omitted from subtype to avoid STJ runtime conflict
		Assert.DoesNotContain("JsonPropertyName(\"kind\")", circleCs);

		// 3. allOf inheritance + discriminator -> Animal base keeps Name (without petType), Dog inherits without duplicating Name
		var animalCs = result.Files.Single(f => f.RelativePath == "Models/Animal.RestFetch.g.cs").Content;
		Assert.Contains("[global::System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = \"petType\")]", animalCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(global::Demo.Phase2.Cat), \"Cat\")]", animalCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(global::Demo.Phase2.Dog), \"Dog\")]", animalCs);
		Assert.Contains("public abstract record Animal {", animalCs);
		Assert.Contains("public required string Name { get; init; }", animalCs);
		Assert.DoesNotContain("JsonPropertyName(\"petType\")", animalCs);

		var dogCs = result.Files.Single(f => f.RelativePath == "Models/Dog.RestFetch.g.cs").Content;
		Assert.Contains("public sealed record Dog: global::Demo.Phase2.Animal {", dogCs);
		Assert.Contains("public required string Breed { get; init; }", dogCs);
		Assert.DoesNotContain("JsonPropertyName(\"name\")", dogCs);
		Assert.DoesNotContain("JsonPropertyName(\"petType\")", dogCs);

		// 4. OpenAPI 3.1 anyOf + discriminator with implicit const wire values ("text_delta", "done")
		var chatEventCs = result.Files.Single(f => f.RelativePath == "Models/ChatEvent.RestFetch.g.cs").Content;
		Assert.Contains("[global::System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = \"type\")]", chatEventCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(global::Demo.Phase2.TextDeltaEvent), \"text_delta\")]", chatEventCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(global::Demo.Phase2.DoneEvent), \"done\")]", chatEventCs);

		// 5. SSE streaming (structured JSON polymorphic event + plain string SSE)
		var chatApiCs = result.Files.Single(f => f.RelativePath == "Apis/ChatApi.RestFetch.g.cs").Content;
		Assert.Contains("[global::RestFetch.Response(JsonContext = typeof(global::Demo.Phase2.AiStudioApiJsonContext))]", chatApiCs);
		Assert.Contains("public partial global::System.Collections.Generic.IAsyncEnumerable<global::RestFetch.WebUtilities.SseEvent<global::Demo.Phase2.ChatEvent?>> StreamChatAsync(", chatApiCs);
		Assert.Contains("public partial global::System.Collections.Generic.IAsyncEnumerable<global::RestFetch.WebUtilities.SseEvent<string?>> StreamRawLogsAsync(", chatApiCs);

		// 6. multipart/form-data -> RequestBodySerializer.MultipartFormData + RestFetchFileInfo[]
		var filesApiCs = result.Files.Single(f => f.RelativePath == "Apis/FilesApi.RestFetch.g.cs").Content;
		Assert.Contains("[global::RestFetch.Body<global::RestFetch.RequestBodySerializer.MultipartFormData>] global::RestFetch.RestFetchFileInfo[] body,", filesApiCs);
	}

	[Fact]
	public void GeneratePhase2ReturnApiResponseWrapsJsonAndTextButNotSse() {
		var result = OpenApiCodeGenerator.Generate(Phase2PolymorphicAndStreamingYaml, new OpenApiGeneratorOptions {
			Namespace = "Demo.Phase2ApiResp",
			ReturnApiResponse = true
		});

		Assert.False(result.HasErrors);
		var shapesApiCs = result.Files.Single(f => f.RelativePath == "Apis/ShapesApi.RestFetch.g.cs").Content;
		Assert.Contains("public partial global::System.Threading.Tasks.Task<global::RestFetch.ApiResponse<global::Demo.Phase2ApiResp.Shape?>> CreateShapeAsync(", shapesApiCs);

		var filesApiCs = result.Files.Single(f => f.RelativePath == "Apis/FilesApi.RestFetch.g.cs").Content;
		Assert.Contains("public partial global::System.Threading.Tasks.Task<global::RestFetch.ApiResponse<string?>> UploadFilesAsync(", filesApiCs);

		// SSE stays IAsyncEnumerable<SseEvent<...>> even when ReturnApiResponse = true
		var chatApiCs = result.Files.Single(f => f.RelativePath == "Apis/ChatApi.RestFetch.g.cs").Content;
		Assert.Contains("IAsyncEnumerable<global::RestFetch.WebUtilities.SseEvent<global::Demo.Phase2ApiResp.ChatEvent?>> StreamChatAsync(", chatApiCs);
	}

	[Fact]
	public void GeneratedPhase2ArtifactsCompileCleanlyWithRestFetchSourceGenerator() {
		AssertCompilesCleanly(Phase2PolymorphicAndStreamingYaml, new OpenApiGeneratorOptions {
			Namespace = "E2E.Phase2Default"
		});

		AssertCompilesCleanly(Phase2PolymorphicAndStreamingYaml, new OpenApiGeneratorOptions {
			Namespace = "E2E.Phase2ApiResponse",
			ReturnApiResponse = true,
			SingleFile = true
		});
	}

	[Fact]
	public async Task CliVersionAndReturnApiResponseFlagWorkCleanly() {
		using var stdout = new StringWriter();
		using var stderr = new StringWriter();
		var versionExit = await Program.RunAsync(["--version"], new CommandRunConfig { Out = stdout, Error = stderr });
		Assert.Equal(0, versionExit);
		Assert.False(string.IsNullOrWhiteSpace(stdout.ToString()));

		var tempRoot = Path.Combine(Path.GetTempPath(), "rfapi-p2-" + Guid.NewGuid().ToString("N"));
		try {
			Directory.CreateDirectory(tempRoot);
			var specPath = Path.Combine(tempRoot, "p2.yaml");
			var outDir = Path.Combine(tempRoot, "out");
			await File.WriteAllTextAsync(specPath, Phase2PolymorphicAndStreamingYaml, Encoding.UTF8, TestContext.Current.CancellationToken);

			var exit = await Program.RunAsync([
				"generate",
				"-i", specPath,
				"-o", outDir,
				"-n", "Cli.Phase2",
				"--return-api-response",
				"--no-spinner"
			]);

			Assert.Equal(0, exit);
			var shapesApi = await File.ReadAllTextAsync(Path.Combine(outDir, "Apis", "ShapesApi.RestFetch.g.cs"), TestContext.Current.CancellationToken);
			Assert.Contains("ApiResponse<global::Cli.Phase2.Shape?>", shapesApi);
		} finally {
			if (Directory.Exists(tempRoot)) {
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	private static void AssertCompilesCleanly(string spec, OpenApiGeneratorOptions options) {
		var result = OpenApiCodeGenerator.Generate(spec, options);
		Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics));

		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var trees = result.Files
			.Select(f => CSharpSyntaxTree.ParseText(f.Content, parseOptions, path: f.RelativePath))
			.ToList();
		trees.Add(CSharpSyntaxTree.ParseText("global using System;", parseOptions, path: "GlobalUsings.g.cs"));

		foreach (var file in result.Files) {
			var marker = "sealed partial class ";
			var idx = file.Content.IndexOf(marker, StringComparison.Ordinal);
			while (idx >= 0) {
				var nameStart = idx + marker.Length;
				var colon = file.Content.IndexOf(':', nameStart);
				var lineEnd = file.Content.IndexOf('\n', nameStart);
				if (colon > nameStart && (lineEnd < 0 || colon < lineEnd)) {
					var basePart = file.Content[(colon + 1)..(lineEnd < 0 ? file.Content.Length : lineEnd)];
					if (basePart.Contains("JsonSerializerContext", StringComparison.Ordinal)) {
						var ctxName = file.Content[nameStart..colon].Trim();
						var stub = $$"""
							#nullable enable
							namespace {{options.Namespace}};
							public sealed partial class {{ctxName}} {
								public static {{ctxName}} Default { get; } = new();
								public {{ctxName}}() : base(null) { }
								protected override global::System.Text.Json.JsonSerializerOptions? GeneratedSerializerOptions => null;
								public override global::System.Text.Json.Serialization.Metadata.JsonTypeInfo? GetTypeInfo(global::System.Type type) => null;
							}
							""";
						trees.Add(CSharpSyntaxTree.ParseText(stub, parseOptions, path: $"{ctxName}.StjStub.g.cs"));
					}
				}

				idx = file.Content.IndexOf(marker, nameStart, StringComparison.Ordinal);
			}
		}

		var compilation = CSharpCompilation.Create(
			assemblyName: "RestFetchOpenApiPhase2E2E",
			syntaxTrees: trees,
			references: s_references.Value,
			options: new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				nullableContextOptions: NullableContextOptions.Enable));

		var generator = new RestFetchSourceGenerator();
		var driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);
		driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);

		Assert.Empty(generatorDiagnostics.Where(static d => d.Severity >= DiagnosticSeverity.Warning));
		Assert.Empty(outputCompilation.GetDiagnostics().Where(static d => d.Severity >= DiagnosticSeverity.Warning));
	}

	private static ImmutableArray<MetadataReference> LoadReferences() {
		var refs = ImmutableArray.CreateBuilder<MetadataReference>();
		var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa) {
			foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
				if (seenPaths.Add(path) && File.Exists(path)) {
					refs.Add(MetadataReference.CreateFromFile(path));
				}
			}
		}

		foreach (var asm in new[] {
			typeof(IRestFetchApi<>).Assembly,
			typeof(RestFetchService).Assembly,
			typeof(RestFetch.WebUtilities.QueryString).Assembly,
			typeof(Cysharp.Text.ZString).Assembly
		}) {
			if (!string.IsNullOrEmpty(asm.Location) && seenPaths.Add(asm.Location)) {
				refs.Add(MetadataReference.CreateFromFile(asm.Location));
			}
		}

		return refs.ToImmutable();
	}
}
