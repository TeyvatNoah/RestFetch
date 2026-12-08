using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using RestFetch.OpenApi;
using RestFetch.OpenApi.Cli;
using RestFetch.SourceGenerator;

using Xunit;

namespace RestFetch.Tests;

public sealed class OpenApiUnionTests {
	private const string UnionSpecYaml = """
		openapi: 3.1.0
		info:
		  title: Union Showcase
		  version: 1.0.0
		servers:
		  - url: https://api.union.example.com
		paths:
		  /v1/items:
		    post:
		      tags: [Items]
		      operationId: submitUnion
		      requestBody:
		        required: true
		        content:
		          application/json:
		            schema:
		              $ref: "#/components/schemas/ScalarOrPet"
		      responses:
		        "200":
		          description: OK
		          content:
		            application/json:
		              schema:
		                $ref: "#/components/schemas/PetOrError"
		  /v1/multi:
		    get:
		      tags: [Items]
		      operationId: getMultiType
		      responses:
		        "200":
		          description: OK
		          content:
		            application/json:
		              schema:
		                $ref: "#/components/schemas/MultiFieldHost"
		components:
		  schemas:
		    Pet:
		      type: object
		      required: [name]
		      properties:
		        name:
		          type: string
		    ApiError:
		      type: object
		      required: [code, message]
		      properties:
		        code:
		          type: integer
		        message:
		          type: string
		    BaseRecord:
		      type: object
		      required: [id]
		      properties:
		        id:
		          type: integer
		    ExtendedRecord:
		      type: object
		      required: [id, extra]
		      properties:
		        id:
		          type: integer
		        extra:
		          type: string
		    ScalarOrPet:
		      description: Heterogeneous union across scalar and object tokens
		      oneOf:
		        - type: string
		        - type: integer
		        - type: boolean
		        - $ref: "#/components/schemas/Pet"
		    PetOrError:
		      description: Multi-object union disambiguated structurally
		      oneOf:
		        - $ref: "#/components/schemas/Pet"
		        - $ref: "#/components/schemas/ApiError"
		    SubsetWithRequiredUnion:
		      anyOf:
		        - $ref: "#/components/schemas/BaseRecord"
		        - $ref: "#/components/schemas/ExtendedRecord"
		    NullableScalarUnion:
		      oneOf:
		        - type: string
		        - type: integer
		        - type: "null"
		    MultiFieldHost:
		      type: object
		      required: [idOrName]
		      properties:
		        idOrName:
		          type:
		            - string
		            - integer
		        tagsOrSingle:
		          type:
		            - string
		            - array
		            - "null"
		          items:
		            type: string
		        nullableRef:
		          $ref: "#/components/schemas/NullableScalarUnion"
		""";

	private const string AmbiguousUnionSpecYaml = """
		openapi: 3.1.0
		info:
		  title: Ambiguous Unions
		  version: 1.0.0
		servers:
		  - url: https://api.ambiguous.example.com
		paths:
		  /check:
		    get:
		      tags: [Check]
		      operationId: check
		      responses:
		        "200":
		          description: OK
		          content:
		            application/json:
		              schema:
		                $ref: "#/components/schemas/Host"
		components:
		  schemas:
		    SameA:
		      type: object
		      required: [id]
		      properties:
		        id:
		          type: string
		    SameB:
		      type: object
		      required: [id]
		      properties:
		        id:
		          type: string
		    WeakBase:
		      type: object
		      required: [id]
		      properties:
		        id:
		          type: string
		    WeakExt:
		      type: object
		      required: [id]
		      properties:
		        id:
		          type: string
		        optionalExtra:
		          type: string
		    OpenObj:
		      type: object
		      properties:
		        title:
		          type: string
		      additionalProperties:
		        type: string
		    DistinctObj:
		      type: object
		      required: [code]
		      properties:
		        code:
		          type: integer
		    Host:
		      type: object
		      properties:
		        intOrDouble:
		          oneOf:
		            - type: integer
		            - type: number
		        strOrUuid:
		          oneOf:
		            - type: string
		            - type: string
		              format: uuid
		        twoArrays:
		          oneOf:
		            - type: array
		              items:
		                type: string
		            - type: array
		              items:
		                type: integer
		        identicalObjects:
		          oneOf:
		            - $ref: "#/components/schemas/SameA"
		            - $ref: "#/components/schemas/SameB"
		        shadowedSubset:
		          oneOf:
		            - $ref: "#/components/schemas/WeakBase"
		            - $ref: "#/components/schemas/WeakExt"
		        openWithConcrete:
		          oneOf:
		            - $ref: "#/components/schemas/OpenObj"
		            - $ref: "#/components/schemas/DistinctObj"
		        multiIntNumber:
		          type:
		            - integer
		            - number
		""";

	[Fact]
	public void GenerateMapsUntaggedUnionsAndMultiTypeSchemasToCSharp15Unions() {
		var result = OpenApiCodeGenerator.Generate(UnionSpecYaml, new OpenApiGeneratorOptions {
			Namespace = "UnionDemo"
		});

		Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics));
		Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.SchemaFallbackToJsonNode);
		Assert.True(result.Summary.UnionCount >= 6);

		// 1. Heterogeneous scalar + single object -> plain C# 15 union (no structural classifier needed)
		var scalarOrPet = Assert.Single(result.Files, f => f.RelativePath == "Models/ScalarOrPet.RestFetch.g.cs");
		Assert.DoesNotContain("JsonUnionTypeStructuralClassifier", scalarOrPet.Content);
		Assert.Contains("public union ScalarOrPet(string, int, bool, global::UnionDemo.Pet);", scalarOrPet.Content);

		// 2. Multi-object disjoint union -> [JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]
		var petOrError = Assert.Single(result.Files, f => f.RelativePath == "Models/PetOrError.RestFetch.g.cs");
		Assert.Contains("[global::System.Text.Json.Serialization.JsonUnion(TypeClassifier = typeof(global::System.Text.Json.Serialization.JsonUnionTypeStructuralClassifier))]", petOrError.Content);
		Assert.Contains("public union PetOrError(global::UnionDemo.Pet, global::UnionDemo.ApiError);", petOrError.Content);

		// 3. Subset object with stricter required property -> valid structural classifier union
		var subsetUnion = Assert.Single(result.Files, f => f.RelativePath == "Models/SubsetWithRequiredUnion.RestFetch.g.cs");
		Assert.Contains("JsonUnionTypeStructuralClassifier", subsetUnion.Content);
		Assert.Contains("public union SubsetWithRequiredUnion(global::UnionDemo.BaseRecord, global::UnionDemo.ExtendedRecord);", subsetUnion.Content);

		// 4. OpenAPI 3.1 multi-type property (["string", "integer"] and ["string", "array", "null"])
		var host = Assert.Single(result.Files, f => f.RelativePath == "Models/MultiFieldHost.RestFetch.g.cs");
		Assert.Contains("public required global::UnionDemo.MultiFieldHostIdOrName IdOrName { get; init; }", host.Content);
		Assert.Contains("public global::UnionDemo.MultiFieldHostTagsOrSingle? TagsOrSingle { get; init; }", host.Content);
		Assert.Contains("public global::UnionDemo.NullableScalarUnion? NullableRef { get; init; }", host.Content);

		var multiIdOrName = Assert.Single(result.Files, f => f.RelativePath == "Models/MultiFieldHostIdOrName.RestFetch.g.cs");
		Assert.Contains("public union MultiFieldHostIdOrName(string, int);", multiIdOrName.Content);

		var multiTagsOrSingle = Assert.Single(result.Files, f => f.RelativePath == "Models/MultiFieldHostTagsOrSingle.RestFetch.g.cs");
		Assert.Contains("public union MultiFieldHostTagsOrSingle(string, global::System.Collections.Generic.List<string>);", multiTagsOrSingle.Content);

		// 5. Unions are registered in JsonSerializerContext
		var ctx = Assert.Single(result.Files, f => f.RelativePath.EndsWith("JsonContext.RestFetch.g.cs", StringComparison.Ordinal));
		Assert.Contains("typeof(global::UnionDemo.ScalarOrPet)", ctx.Content);
		Assert.Contains("typeof(global::UnionDemo.PetOrError)", ctx.Content);
	}

	[Fact]
	public void GenerateFallsBackToJsonNodeWithRFOPEN002ForAmbiguousOrShadowedUnions() {
		var result = OpenApiCodeGenerator.Generate(AmbiguousUnionSpecYaml, new OpenApiGeneratorOptions {
			Namespace = "AmbiguousDemo"
		});

		Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics));
		Assert.Equal(0, result.Summary.UnionCount);

		var fallbackDiags = result.Diagnostics
			.Where(d => d.Code == OpenApiDiagnosticCodes.SchemaFallbackToJsonNode)
			.ToList();
		Assert.Equal(7, fallbackDiags.Count);

		var host = Assert.Single(result.Files, f => f.RelativePath == "Models/Host.RestFetch.g.cs");
		Assert.Contains("JsonNode? IntOrDouble", host.Content);
		Assert.Contains("JsonNode? StrOrUuid", host.Content);
		Assert.Contains("JsonNode? TwoArrays", host.Content);
		Assert.Contains("JsonNode? IdenticalObjects", host.Content);
		Assert.Contains("JsonNode? ShadowedSubset", host.Content);
		Assert.Contains("JsonNode? OpenWithConcrete", host.Content);
		Assert.Contains("JsonNode? MultiIntNumber", host.Content);
	}

	[Fact]
	public async Task UseCSharp15UnionsFalseAndCliFlagDisableUnionGeneration() {
		var disabled = OpenApiCodeGenerator.Generate(UnionSpecYaml, new OpenApiGeneratorOptions {
			Namespace = "LegacyDemo",
			UseCSharp15Unions = false
		});

		Assert.False(disabled.HasErrors);
		Assert.Equal(0, disabled.Summary.UnionCount);
		Assert.Contains(disabled.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.SchemaFallbackToJsonNode);

		// Verify CLI --no-csharp15-unions flag
		var tempRoot = Path.Combine(Path.GetTempPath(), "rfapi-nounion-" + Guid.NewGuid().ToString("N"));
		try {
			Directory.CreateDirectory(tempRoot);
			var specPath = Path.Combine(tempRoot, "union.yaml");
			var outDir = Path.Combine(tempRoot, "out");
			await File.WriteAllTextAsync(specPath, UnionSpecYaml, Encoding.UTF8, TestContext.Current.CancellationToken);

			var exit = await Program.RunAsync([
				"generate",
				"-i", specPath,
				"-o", outDir,
				"--no-csharp15-unions",
				"--no-spinner"
			]);

			Assert.Equal(0, exit);
			Assert.False(File.Exists(Path.Combine(outDir, "Models", "ScalarOrPet.RestFetch.g.cs")));
			Assert.False(File.Exists(Path.Combine(outDir, "Models", "PetOrError.RestFetch.g.cs")));
		} finally {
			if (Directory.Exists(tempRoot)) {
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Fact]
	public void GeneratedCSharp15UnionsCompileCleanlyWithRestFetchSourceGenerator() {
		var options = new OpenApiGeneratorOptions {
			Namespace = "E2E.Unions"
		};
		var result = OpenApiCodeGenerator.Generate(UnionSpecYaml, options);
		Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics));

		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var trees = new List<SyntaxTree> {
			// Hand-written partial companion WITHOUT BaseList placed FIRST to verify ModelExtractor
			// still discovers the generated `: IRestFetchApi<ItemsApi>` declaration.
			CSharpSyntaxTree.ParseText("""
				#nullable enable
				namespace E2E.Unions;
				[global::RestFetch.Header("User-Agent", "RestFetch-E2E")]
				public sealed partial class ItemsApi;
				""", parseOptions, path: "ItemsApi.Custom.cs", cancellationToken: TestContext.Current.CancellationToken),
			CSharpSyntaxTree.ParseText("global using System;", parseOptions, path: "GlobalUsings.g.cs", cancellationToken: TestContext.Current.CancellationToken)
		};
		trees.AddRange(result.Files
			.Select(f => CSharpSyntaxTree.ParseText(f.Content, parseOptions, path: f.RelativePath)));

		// Also verify optional nullable value-type union [Body] and abstract JsonNode [Body] compile cleanly.
		const string ExtraBodyApi = """
			#nullable enable
			namespace E2E.Unions;
			[global::RestFetch.BaseAddress("https://api.union.example.com")]
			public sealed partial class ExtraBodyApi: global::RestFetch.IRestFetchApi<global::E2E.Unions.ExtraBodyApi> {
				[global::RestFetch.Post("/v1/optional-union")]
				public partial global::System.Threading.Tasks.Task PostOptionalUnionAsync(
					[global::RestFetch.Body(JsonContext = typeof(global::E2E.Unions.UnionShowcaseJsonContext))] global::E2E.Unions.ScalarOrPet? body = default,
					global::System.Threading.CancellationToken cancellationToken = default);

				[global::RestFetch.Post("/v1/json-node")]
				public partial global::System.Threading.Tasks.Task PostJsonNodeAsync(
					[global::RestFetch.Body(JsonContext = typeof(global::E2E.Unions.UnionShowcaseJsonContext))] global::System.Text.Json.Nodes.JsonNode? body = default,
					global::System.Threading.CancellationToken cancellationToken = default);
			}
			""";
		trees.Add(CSharpSyntaxTree.ParseText(ExtraBodyApi, parseOptions, path: "ExtraBodyApi.RestFetch.g.cs", cancellationToken: TestContext.Current.CancellationToken));

		// Minimal stub for STJ-generated half of UnionShowcaseJsonContext
		const string StjStub = """
			#nullable enable
			namespace E2E.Unions;
			public sealed partial class UnionShowcaseJsonContext {
				public static UnionShowcaseJsonContext Default { get; } = new();
				public UnionShowcaseJsonContext() : base(null) { }
				protected override global::System.Text.Json.JsonSerializerOptions? GeneratedSerializerOptions => null;
				public override global::System.Text.Json.Serialization.Metadata.JsonTypeInfo? GetTypeInfo(global::System.Type type) => null;
			}
			""";
		trees.Add(CSharpSyntaxTree.ParseText(StjStub, parseOptions, path: "UnionShowcaseJsonContext.StjStub.g.cs", cancellationToken: TestContext.Current.CancellationToken));

		var compilation = CSharpCompilation.Create(
			assemblyName: "RestFetch.OpenApi.UnionE2E",
			syntaxTrees: trees,
			references: CollectMetadataReferences(),
			options: new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				nullableContextOptions: NullableContextOptions.Enable));

		GeneratorDriver driver = CSharpGeneratorDriver.Create(
			generators: [new RestFetchSourceGenerator().AsSourceGenerator()],
			parseOptions: parseOptions);
		driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics, TestContext.Current.CancellationToken);

		Assert.Empty(generatorDiagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));

		var diagnostics = outputCompilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
			.ToList();
		Assert.True(
			diagnostics.Count == 0,
			$"Expected 0 warnings/errors compiling C# 15 union OpenAPI output with RestFetchSourceGenerator, got {diagnostics.Count}:{Environment.NewLine}"
			+ string.Join(Environment.NewLine, diagnostics));
	}

	[Fact]
	public void GeneratedUnionPatternRoundTripsViaSourceGeneratedSystemTextJson() {
		// Heterogeneous union round-trip (no classifier needed)
		var sJson = JsonSerializer.Serialize<TestScalarOrPet>("hello", TestUnionJsonContext.Default.TestScalarOrPet);
		var iJson = JsonSerializer.Serialize<TestScalarOrPet>(42, TestUnionJsonContext.Default.TestScalarOrPet);
		var pJson = JsonSerializer.Serialize<TestScalarOrPet>(new TestUnionPet { Name = "Milo" }, TestUnionJsonContext.Default.TestScalarOrPet);

		Assert.Equal("\"hello\"", sJson);
		Assert.Equal("42", iJson);
		Assert.Equal("{\"name\":\"Milo\"}", pJson);

		var sBack = JsonSerializer.Deserialize(sJson, TestUnionJsonContext.Default.TestScalarOrPet);
		var iBack = JsonSerializer.Deserialize(iJson, TestUnionJsonContext.Default.TestScalarOrPet);
		var pBack = JsonSerializer.Deserialize(pJson, TestUnionJsonContext.Default.TestScalarOrPet);

		Assert.Equal("hello", Assert.IsType<string>(sBack.Value));
		Assert.Equal(42, Assert.IsType<int>(iBack.Value));
		Assert.Equal("Milo", Assert.IsType<TestUnionPet>(pBack.Value).Name);

		// Multi-object union disambiguated by JsonUnionTypeStructuralClassifier
		var petBack = JsonSerializer.Deserialize("{\"name\":\"Rex\"}", TestUnionJsonContext.Default.TestPetOrError);
		var errBack = JsonSerializer.Deserialize("{\"code\":404,\"message\":\"Not Found\"}", TestUnionJsonContext.Default.TestPetOrError);

		Assert.Equal("Rex", Assert.IsType<TestUnionPet>(petBack.Value).Name);
		var err = Assert.IsType<TestUnionError>(errBack.Value);
		Assert.Equal(404, err.Code);
		Assert.Equal("Not Found", err.Message);
	}

	[Fact]
	public void GenerateDowngradesNonFatalOpenApiSpecLintErrorsToWarningsWhenDocumentIsUsable() {
		// Mirrors GitHub api.github.com.json where a discriminator property is not listed in `required`.
		const string SpecWithLintError = """
			openapi: 3.0.3
			info:
			  title: Lint Tolerant
			  version: 1.0.0
			servers:
			  - url: https://api.lint.example.com
			paths:
			  /items:
			    get:
			      tags: [Items]
			      operationId: getItem
			      responses:
			        "200":
			          description: OK
			          content:
			            application/json:
			              schema:
			                $ref: "#/components/schemas/Item"
			components:
			  schemas:
			    Item:
			      type: object
			      properties:
			        kind:
			          type: string
			      discriminator:
			        propertyName: kind
			""";

		var result = OpenApiCodeGenerator.Generate(SpecWithLintError, new OpenApiGeneratorOptions {
			Namespace = "LintDemo"
		});

		Assert.False(result.HasErrors);
		Assert.True(result.HasWarnings);
		Assert.Contains(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.ParseError && d.Severity == OpenApiDiagnosticSeverity.Warning);
		Assert.Contains(result.Files, f => f.RelativePath == "Apis/ItemsApi.RestFetch.g.cs");
	}

	[Fact]
	public void GenerateDisambiguatesStjNullableWrapperPropertyCollisionsWithTypeInfoPropertyName() {
		// Mirrors GitHub's repository + nullable-repository enum collision (SYSLIB1031).
		const string CollidingEnumSpec = """
			openapi: 3.1.0
			info:
			  title: Collision Check
			  version: 1.0.0
			servers:
			  - url: https://api.collision.example.com
			paths:
			  /repo:
			    get:
			      tags: [Repos]
			      operationId: getRepo
			      responses:
			        "200":
			          description: OK
			          content:
			            application/json:
			              schema:
			                $ref: "#/components/schemas/Repository"
			components:
			  schemas:
			    Repository:
			      type: object
			      properties:
			        merge_mode:
			          type: string
			          enum: [squash, rebase]
			        parent:
			          $ref: "#/components/schemas/NullableRepository"
			    NullableRepository:
			      type: object
			      properties:
			        merge_mode:
			          type: string
			          enum: [squash, rebase]
			""";

		var result = OpenApiCodeGenerator.Generate(CollidingEnumSpec, new OpenApiGeneratorOptions {
			Namespace = "CollisionDemo",
			IncludeUnusedSchemas = false
		});

		Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics));
		var ctx = Assert.Single(result.Files, f => f.RelativePath.EndsWith("JsonContext.RestFetch.g.cs", StringComparison.Ordinal));
		Assert.Contains(
			"typeof(global::CollisionDemo.NullableRepositoryMergeMode), TypeInfoPropertyName = \"NullableRepositoryMergeModeType\"",
			ctx.Content);
	}

	[Fact]
	public void GenerateFallsBackToJsonNodeForUnionContainingStringEnum() {
		// Mirrors GitHub's GistsCreateRequest.public: oneOf [boolean, string enum("true","false")].
		const string StringEnumUnionSpec = """
			openapi: 3.1.0
			info:
			  title: Gist Flag
			  version: 1.0.0
			servers:
			  - url: https://api.gist.example.com
			paths:
			  /gists:
			    post:
			      tags: [Gists]
			      operationId: createGist
			      requestBody:
			        required: true
			        content:
			          application/json:
			            schema:
			              type: object
			              properties:
			                public:
			                  oneOf:
			                    - type: boolean
			                    - type: string
			                      enum: ["true", "false"]
			      responses:
			        "204":
			          description: No Content
			""";

		var result = OpenApiCodeGenerator.Generate(StringEnumUnionSpec, new OpenApiGeneratorOptions {
			Namespace = "GistDemo"
		});

		Assert.False(result.HasErrors);
		Assert.Equal(0, result.Summary.UnionCount);
		Assert.Contains(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.SchemaFallbackToJsonNode);
	}

	[Fact]
	public void GenerateRejectsDuplicatePolymorphicDiscriminatorValuesAndAvoidsSyslib1242() {
		// Mirrors OpenAI Responses API `Item` where InputMessage and OutputMessage share discriminator "message".
		const string DupDiscriminatorSpec = """
			openapi: 3.1.0
			info:
			  title: Dup Discriminator
			  version: 1.0.0
			servers:
			  - url: https://api.dup.example.com
			paths:
			  /items:
			    get:
			      tags: [Items]
			      operationId: getItem
			      responses:
			        "200":
			          description: OK
			          content:
			            application/json:
			              schema:
			                $ref: "#/components/schemas/Item"
			components:
			  schemas:
			    InputMessage:
			      type: object
			      required: [type, inputText]
			      properties:
			        type:
			          type: string
			          const: message
			        inputText:
			          type: string
			    OutputMessage:
			      type: object
			      required: [type, outputText]
			      properties:
			        type:
			          type: string
			          const: message
			        outputText:
			          type: string
			    Item:
			      oneOf:
			        - $ref: "#/components/schemas/InputMessage"
			        - $ref: "#/components/schemas/OutputMessage"
			      discriminator:
			        propertyName: type
			""";

		var result = OpenApiCodeGenerator.Generate(DupDiscriminatorSpec, new OpenApiGeneratorOptions {
			Namespace = "DupDiscDemo"
		});

		Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics));
		var itemFile = Assert.Single(result.Files, f => f.RelativePath == "Models/Item.RestFetch.g.cs");
		Assert.DoesNotContain("JsonPolymorphic", itemFile.Content);
		Assert.Contains("JsonUnionTypeStructuralClassifier", itemFile.Content);
		Assert.Contains("public union Item(global::DupDiscDemo.InputMessage, global::DupDiscDemo.OutputMessage);", itemFile.Content);
	}

	[Fact]
	public void GenerateSynthesizesMissingPathParamsSkipsOrphanPathParamsAndUnwrapsSingleBranchUnions() {
		// Mirrors OpenAI CertificatesApi (/organization/certificates/{certificate_id} with typo param `cert_id`,
		// omitted `{project_id}` placeholder) and single-branch `oneOf: [X]` (ThreadStreamEvent).
		const string SloppySpec = """
			openapi: 3.1.0
			info:
			  title: Sloppy Paths
			  version: 1.0.0
			servers:
			  - url: https://api.sloppy.example.com
			paths:
			  /orgs/{org_id}/certs/{certificate_id}:
			    get:
			      tags: [Certificates]
			      operationId: getCertificate
			      parameters:
			        - name: cert_id
			          in: path
			          required: true
			          schema:
			            type: string
			      responses:
			        "200":
			          description: OK
			          content:
			            application/json:
			              schema:
			                $ref: "#/components/schemas/SingleBranchWrapper"
			components:
			  schemas:
			    CertInfo:
			      type: object
			      required: [id]
			      properties:
			        id:
			          type: string
			    SingleBranchWrapper:
			      oneOf:
			        - $ref: "#/components/schemas/CertInfo"
			""";

		var result = OpenApiCodeGenerator.Generate(SloppySpec, new OpenApiGeneratorOptions {
			Namespace = "SloppyDemo"
		});

		Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics));
		Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.SchemaFallbackToJsonNode);
		Assert.Contains(result.Diagnostics, d => d.Message.Contains("cert_id", StringComparison.Ordinal));

		var api = Assert.Single(result.Files, f => f.RelativePath == "Apis/CertificatesApi.RestFetch.g.cs");
		Assert.Contains("[global::RestFetch.Param(\"org_id\")] string orgId", api.Content);
		Assert.Contains("[global::RestFetch.Param(\"certificate_id\")] string certificateId", api.Content);
		Assert.DoesNotContain("cert_id", api.Content);
		Assert.Contains("Task<global::SloppyDemo.CertInfo>", api.Content);
	}

	private static List<MetadataReference> CollectMetadataReferences() {
		var refs = new List<MetadataReference>();
		var trusted = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
		if (!string.IsNullOrEmpty(trusted)) {
			foreach (var path in trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
				refs.Add(MetadataReference.CreateFromFile(path));
			}
		}

		return refs;
	}
}

public sealed record TestUnionPet {
	[JsonPropertyName("name")]
	public required string Name { get; init; }
}

public sealed record TestUnionError {
	[JsonPropertyName("code")]
	public required int Code { get; init; }

	[JsonPropertyName("message")]
	public required string Message { get; init; }
}

public union TestScalarOrPet(string, int, bool, TestUnionPet);

[JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]
public union TestPetOrError(TestUnionPet, TestUnionError);

[JsonSerializable(typeof(TestScalarOrPet))]
[JsonSerializable(typeof(TestPetOrError))]
internal sealed partial class TestUnionJsonContext: JsonSerializerContext;
