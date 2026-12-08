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

public sealed class OpenApiEndToEndAndCliTests {
	private static readonly Lazy<ImmutableArray<MetadataReference>> s_compilationReferences = new(LoadMetadataReferences);

	private const string AdversarialSpecJson = """
		{
		  "openapi": "3.0.3",
		  "info": { "title": "Adversarial API", "version": "1.0.0" },
		  "servers": [{ "url": "https://api.example.com/v1/" }],
		  "paths": {
		    "/items/{item-id}": {
		      "get": {
		        "tags": ["items"],
		        "operationId": "getItem",
		        "parameters": [
		          { "name": "item-id", "in": "path", "required": true, "schema": { "type": "string", "format": "date" } },
		          { "name": "$filter", "in": "query", "schema": { "type": "string" } },
		          { "name": "since", "in": "query", "schema": { "type": "string", "format": "date-time" } },
		          { "name": "ids", "in": "query", "schema": { "type": "array", "items": { "type": "string", "format": "uuid" } } },
		          { "name": "class", "in": "query", "schema": { "type": "string" } },
		          { "name": "X-Custom", "in": "header", "schema": { "type": "string" } }
		        ],
		        "responses": {
		          "200": {
		            "description": "OK",
		            "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Item" } } }
		          },
		          "204": { "description": "Not Found Empty" }
		        }
		      },
		      "put": {
		        "tags": ["items"],
		        "operationId": "putItem",
		        "parameters": [
		          { "name": "item-id", "in": "path", "required": true, "schema": { "type": "string", "format": "uuid" } }
		        ],
		        "requestBody": {
		          "required": true,
		          "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Item" } } }
		        },
		        "responses": {
		          "200": {
		            "description": "OK",
		            "content": { "application/json": { "schema": { "type": "array", "items": { "$ref": "#/components/schemas/Item" } } } }
		          }
		        }
		      },
		      "head": {
		        "tags": ["items"],
		        "operationId": "headItem",
		        "parameters": [
		          { "name": "item-id", "in": "path", "required": true, "schema": { "type": "string" } }
		        ],
		        "responses": { "204": { "description": "Exists" } }
		      }
		    },
		    "/upload": {
		      "post": {
		        "tags": ["media"],
		        "operationId": "upload",
		        "requestBody": {
		          "required": true,
		          "content": { "application/octet-stream": { "schema": { "type": "string", "format": "binary" } } }
		        },
		        "responses": {
		          "200": {
		            "description": "Binary",
		            "content": { "application/octet-stream": { "schema": { "type": "string", "format": "binary" } } }
		          }
		        }
		      }
		    },
		    "/form": {
		      "post": {
		        "tags": ["media"],
		        "operationId": "submitForm",
		        "requestBody": {
		          "required": false,
		          "content": { "application/x-www-form-urlencoded": { "schema": { "type": "object" } } }
		        },
		        "responses": {
		          "200": {
		            "description": "Plain text",
		            "content": { "text/plain": { "schema": { "type": "string" } } }
		          }
		        }
		      }
		    }
		  },
		  "components": {
		    "schemas": {
		      "Item": {
		        "type": "object",
		        "required": ["name"],
		        "properties": {
		          "name": { "type": "string" },
		          "item": { "type": "string" },
		          "equalityContract": { "type": "string" },
		          "toString": { "type": "string" },
		          "equals": { "type": "string" },
		          "clone": { "type": "boolean" },
		          "status": { "$ref": "#/components/schemas/Status" },
		          "nullableChildren": {
		            "type": "array",
		            "items": { "nullable": true, "allOf": [{ "$ref": "#/components/schemas/Item" }] }
		          },
		          "bag": { "type": "object" }
		        },
		        "additionalProperties": { "type": "string" }
		      },
		      "Status": {
		        "type": "string",
		        "enum": ["+1", "-1", "active", ""]
		      }
		    }
		  }
		}
		""";

	private const string OpenApi31CircularYaml = """
		openapi: 3.1.0
		info:
		  title: Graph Nodes
		  version: 1.0.0
		servers:
		  - url: /api/v3
		paths:
		  /nodes/{id}:
		    get:
		      operationId: getNode
		      parameters:
		        - name: id
		          in: path
		          required: true
		          schema:
		            type: string
		            format: uuid
		      responses:
		        "200":
		          description: OK
		          content:
		            application/json:
		              schema:
		                $ref: "#/components/schemas/Node"
		components:
		  schemas:
		    Node:
		      type: object
		      required:
		        - title
		      properties:
		        title:
		          type: string
		        subtitle:
		          type:
		            - string
		            - "null"
		        parent:
		          anyOf:
		            - $ref: "#/components/schemas/Node"
		            - type: "null"
		""";

	[Fact]
	public void GeneratedAdversarialOpenApi30CompilesWithRestFetchSourceGeneratorZeroErrorsZeroWarnings() {
		AssertCompilesCleanlyWithRestFetchSourceGenerator(AdversarialSpecJson, new OpenApiGeneratorOptions {
			Namespace = "E2E.Adversarial"
		});
	}

	[Fact]
	public void GeneratedOpenApi31YamlSingleFileCompilesWithRestFetchSourceGeneratorZeroErrorsZeroWarnings() {
		AssertCompilesCleanlyWithRestFetchSourceGenerator(OpenApi31CircularYaml, new OpenApiGeneratorOptions {
			Namespace = "E2E.GraphYaml",
			SingleFile = true,
			UseImmutableCollections = true
		});
	}

	[Fact]
	public async Task CliGenerateSupportsCleanStrictSingleFileAndAllOptions() {
		var tempRoot = Path.Combine(Path.GetTempPath(), "rfapi-test-" + Guid.NewGuid().ToString("N"));
		try {
			var specPath = Path.Combine(tempRoot, "spec.json");
			var outDir = Path.Combine(tempRoot, "out");
			Directory.CreateDirectory(outDir);
			await File.WriteAllTextAsync(specPath, AdversarialSpecJson, Encoding.UTF8, TestContext.Current.CancellationToken);

			var staleFile = Path.Combine(outDir, "Stale.RestFetch.g.cs");
			var userFile = Path.Combine(outDir, "UserPartial.cs");
			await File.WriteAllTextAsync(staleFile, "// stale", Encoding.UTF8, TestContext.Current.CancellationToken);
			await File.WriteAllTextAsync(userFile, "// user code", Encoding.UTF8, TestContext.Current.CancellationToken);

			var exit = await Program.RunAsync([
				"generate",
				"-i", specPath,
				"-o", outDir,
				"-n", "Cli.Demo",
				"--clean",
				"--no-spinner"
			]);

			Assert.Equal(0, exit);
			Assert.False(File.Exists(staleFile));
			Assert.True(File.Exists(userFile));
			Assert.True(File.Exists(Path.Combine(outDir, "Apis", "ItemsApi.RestFetch.g.cs")));
			Assert.True(File.Exists(Path.Combine(outDir, "Models", "Item.RestFetch.g.cs")));

			// Single-file + internal + immutable + no-tag-grouping + no-base-address + no-xml-docs + include-nulls
			var singleDir = Path.Combine(tempRoot, "single");
			var singleExit = await Program.RunAsync([
				"generate",
				"-i", specPath,
				"-o", singleDir,
				"-n", "Cli.Single",
				"--single-file",
				"--no-tag-grouping",
				"--accessibility", "internal",
				"--immutable-collections",
				"--no-base-address",
				"--no-xml-docs",
				"--include-nulls",
				"--no-spinner"
			]);

			Assert.Equal(0, singleExit);
			var generatedSingle = Directory.GetFiles(singleDir, "*.RestFetch.g.cs", SearchOption.AllDirectories);
			Assert.Single(generatedSingle);
			var singleContent = await File.ReadAllTextAsync(generatedSingle[0], TestContext.Current.CancellationToken);
			Assert.Contains("internal sealed partial class DefaultApi:", singleContent);
			Assert.Contains("IReadOnlyList<", singleContent);
			Assert.DoesNotContain("BaseAddress", singleContent);
			Assert.DoesNotContain("/// <summary>", singleContent);
			Assert.DoesNotContain("WhenWritingNull", singleContent);
		} finally {
			if (Directory.Exists(tempRoot)) {
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Fact]
	public async Task CliExitCodesHandleBrokenSpecStrictWarningsAndInvalidArguments() {
		var tempRoot = Path.Combine(Path.GetTempPath(), "rfapi-exit-" + Guid.NewGuid().ToString("N"));
		try {
			Directory.CreateDirectory(tempRoot);
			var brokenSpec = Path.Combine(tempRoot, "broken.json");
			var warnSpec = Path.Combine(tempRoot, "warn.json");
			var existingGen = Path.Combine(tempRoot, "KeepMe.RestFetch.g.cs");

			await File.WriteAllTextAsync(brokenSpec, "{ broken", Encoding.UTF8, TestContext.Current.CancellationToken);
			await File.WriteAllTextAsync(existingGen, "// must survive failed parse", Encoding.UTF8, TestContext.Current.CancellationToken);
			await File.WriteAllTextAsync(warnSpec, """{"openapi":"3.0.3","info":{"title":"W","version":"1"},"paths":{"/x":{"get":{"parameters":[{"name":"c","in":"cookie","schema":{"type":"string"}}],"responses":{"204":{"description":"ok"}}}}}}""", Encoding.UTF8, TestContext.Current.CancellationToken);

			// Missing -i
			Assert.Equal(1, await Program.RunAsync(["generate", "--no-spinner"]));
			// Invalid --accessibility
			Assert.Equal(1, await Program.RunAsync(["generate", "-i", warnSpec, "--accessibility", "private", "--no-spinner"]));
			// Broken spec with --clean must return 1 and NOT delete existing *.RestFetch.g.cs
			Assert.Equal(1, await Program.RunAsync(["generate", "-i", brokenSpec, "-o", tempRoot, "--clean", "--no-spinner"]));
			Assert.True(File.Exists(existingGen));
			// Warnings without --strict -> 0
			Assert.Equal(0, await Program.RunAsync(["generate", "-i", warnSpec, "-o", Path.Combine(tempRoot, "w0"), "--no-spinner"]));
			// Warnings with --strict -> 2
			Assert.Equal(2, await Program.RunAsync(["generate", "-i", warnSpec, "-o", Path.Combine(tempRoot, "w2"), "--strict", "--no-spinner"]));
		} finally {
			if (Directory.Exists(tempRoot)) {
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Theory]
	[InlineData("bash")]
	[InlineData("zsh")]
	[InlineData("fish")]
	[InlineData("powershell")]
	public async Task CliCompletionCommandsEmitScriptsForAllSupportedShells(string shell) {
		using var stdout = new StringWriter();
		using var stderr = new StringWriter();
		var config = new CommandRunConfig { Out = stdout, Error = stderr };

		var exit = await Program.RunAsync(["completion", shell], config);

		Assert.Equal(0, exit);
		Assert.False(string.IsNullOrWhiteSpace(stdout.ToString()));
		Assert.True(string.IsNullOrWhiteSpace(stderr.ToString()));
	}

	private static void AssertCompilesCleanlyWithRestFetchSourceGenerator(string spec, OpenApiGeneratorOptions options) {
		var result = OpenApiCodeGenerator.Generate(spec, options);
		Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics));
		Assert.NotEmpty(result.Files);

		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var trees = result.Files
			.Select(f => CSharpSyntaxTree.ParseText(f.Content, parseOptions, path: f.RelativePath))
			.ToList();
		trees.Add(CSharpSyntaxTree.ParseText("global using System;", parseOptions, path: "GlobalUsings.g.cs"));

		// Provide a minimal stub for the STJ-generated half of the partial JsonSerializerContext
		// so that RestFetchSourceGenerator's generated code referencing `<Context>.Default` compiles in full.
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
			assemblyName: "RestFetchOpenApiE2ETest",
			syntaxTrees: trees,
			references: s_compilationReferences.Value,
			options: new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				nullableContextOptions: NullableContextOptions.Enable));

		var generator = new RestFetchSourceGenerator();
		var driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);
		driver = (CSharpGeneratorDriver)driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);

		Assert.Empty(generatorDiagnostics.Where(static d => d.Severity >= DiagnosticSeverity.Warning));

		var compilationDiagnostics = outputCompilation.GetDiagnostics()
			.Where(static d => d.Severity >= DiagnosticSeverity.Warning)
			.ToArray();

		Assert.Empty(compilationDiagnostics);
	}

	private static ImmutableArray<MetadataReference> LoadMetadataReferences() {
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
