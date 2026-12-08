using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

using Microsoft.Build.Framework;

using RestFetch.OpenApi;
using RestFetch.OpenApi.Cli;
using RestFetch.OpenApi.MSBuild;

using Xunit;

using MsBuildTaskItem = Microsoft.Build.Utilities.TaskItem;

namespace RestFetch.Tests;

public sealed class OpenApiFilteringAndConfigTests {
	private const string MultiDomainSpec = """
		openapi: 3.1.0
		info:
		  title: Multi Domain API
		  version: 1.0.0
		servers:
		  - url: https://api.multi.example.com
		paths:
		  /v1/pets:
		    get:
		      tags: [Pets]
		      operationId: listPets
		      responses:
		        "200":
		          description: OK
		          content:
		            application/json:
		              schema:
		                type: array
		                items:
		                  $ref: "#/components/schemas/Pet"
		  /v1/pets/{id}:
		    get:
		      tags: [Pets]
		      operationId: getPet
		      parameters:
		        - name: id
		          in: path
		          required: true
		          schema:
		            type: integer
		      responses:
		        "200":
		          description: OK
		          content:
		            application/json:
		              schema:
		                $ref: "#/components/schemas/Pet"
		  /v1/orders/{orderId}:
		    get:
		      tags: [Orders]
		      operationId: getOrder
		      parameters:
		        - name: orderId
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
		                $ref: "#/components/schemas/Order"
		  /admin/metrics:
		    get:
		      tags: [Admin]
		      operationId: getMetrics
		      responses:
		        "200":
		          description: OK
		          content:
		            application/json:
		              schema:
		                $ref: "#/components/schemas/Metric"
		  /health:
		    get:
		      operationId: getHealth
		      responses:
		        "200":
		          description: OK
		          content:
		            application/json:
		              schema:
		                $ref: "#/components/schemas/HealthStatus"
		components:
		  schemas:
		    Pet:
		      type: object
		      required: [name]
		      properties:
		        name:
		          type: string
		        tag:
		          $ref: "#/components/schemas/Tag"
		    Tag:
		      type: object
		      properties:
		        label:
		          type: string
		    Order:
		      type: object
		      properties:
		        total:
		          type: number
		    Metric:
		      type: object
		      properties:
		        rps:
		          type: integer
		    HealthStatus:
		      type: object
		      properties:
		        ok:
		          type: boolean
		    OrphanModel:
		      type: object
		      properties:
		        unused:
		          type: string
		""";

	[Fact]
	public void TagFilteringSupportsIncludeExcludePrecedenceAndUntaggedDefaultGroup() {
		// Case-insensitive IncludeTags
		var petsOnly = OpenApiCodeGenerator.Generate(MultiDomainSpec, new OpenApiGeneratorOptions {
			IncludeTags = ["pets"]
		});

		Assert.False(petsOnly.HasErrors);
		Assert.Equal(1, petsOnly.Summary.ApiGroupCount);
		Assert.Equal(2, petsOnly.Summary.EndpointCount);
		Assert.Contains(petsOnly.Files, f => f.RelativePath == "Apis/PetsApi.RestFetch.g.cs");
		Assert.DoesNotContain(petsOnly.Files, f => f.RelativePath == "Apis/OrdersApi.RestFetch.g.cs");

		// ExcludeTags takes precedence over IncludeTags
		var includeMinusExclude = OpenApiCodeGenerator.Generate(MultiDomainSpec, new OpenApiGeneratorOptions {
			IncludeTags = ["Pets", "Orders"],
			ExcludeTags = ["ORDERS"]
		});

		Assert.Equal(1, includeMinusExclude.Summary.ApiGroupCount);
		Assert.Equal(2, includeMinusExclude.Summary.EndpointCount);
		Assert.Contains(includeMinusExclude.Files, f => f.RelativePath == "Apis/PetsApi.RestFetch.g.cs");
		Assert.DoesNotContain(includeMinusExclude.Files, f => f.RelativePath == "Apis/OrdersApi.RestFetch.g.cs");

		// Untagged operations match DefaultGroupName
		var untaggedOnly = OpenApiCodeGenerator.Generate(MultiDomainSpec, new OpenApiGeneratorOptions {
			DefaultGroupName = "System",
			IncludeTags = ["system"]
		});

		Assert.Equal(1, untaggedOnly.Summary.ApiGroupCount);
		Assert.Equal(1, untaggedOnly.Summary.EndpointCount);
		Assert.Contains(untaggedOnly.Files, f => f.RelativePath == "Apis/SystemApi.RestFetch.g.cs");
	}

	[Fact]
	public void PathFilteringSupportsExactWildcardStarAndQuestionMarkGlobs() {
		// Star prefix/suffix glob with exclusion override
		var v1Pets = OpenApiCodeGenerator.Generate(MultiDomainSpec, new OpenApiGeneratorOptions {
			IncludePaths = ["/v1/*"],
			ExcludePaths = ["/v1/orders/*"]
		});

		Assert.Equal(1, v1Pets.Summary.ApiGroupCount);
		Assert.Equal(2, v1Pets.Summary.EndpointCount);
		Assert.Contains(v1Pets.Files, f => f.RelativePath == "Apis/PetsApi.RestFetch.g.cs");

		// Question mark single-char wildcard matches /v1/pets but not /v1/pets/{id}
		var singleVersion = OpenApiCodeGenerator.Generate(MultiDomainSpec, new OpenApiGeneratorOptions {
			IncludePaths = ["/v?/pets"]
		});

		Assert.Equal(1, singleVersion.Summary.EndpointCount);
		var petsApi = Assert.Single(singleVersion.Files, f => f.RelativePath == "Apis/PetsApi.RestFetch.g.cs");
		Assert.Contains("ListPetsAsync", petsApi.Content);
		Assert.DoesNotContain("GetPetAsync", petsApi.Content);

		// ExcludePaths only
		var withoutAdminOrHealth = OpenApiCodeGenerator.Generate(MultiDomainSpec, new OpenApiGeneratorOptions {
			ExcludePaths = ["/admin/*", "/health"]
		});

		Assert.Equal(2, withoutAdminOrHealth.Summary.ApiGroupCount);
		Assert.Equal(3, withoutAdminOrHealth.Summary.EndpointCount);
	}

	[Fact]
	public void FilteringWithIncludeUnusedSchemasFalseTreeShakesDtoAndJsonContext() {
		var result = OpenApiCodeGenerator.Generate(MultiDomainSpec, new OpenApiGeneratorOptions {
			IncludeTags = ["Pets"],
			IncludeUnusedSchemas = false
		});

		Assert.False(result.HasErrors);
		Assert.Contains(result.Files, f => f.RelativePath == "Models/Pet.RestFetch.g.cs");
		Assert.Contains(result.Files, f => f.RelativePath == "Models/Tag.RestFetch.g.cs");
		Assert.DoesNotContain(result.Files, f => f.RelativePath == "Models/Order.RestFetch.g.cs");
		Assert.DoesNotContain(result.Files, f => f.RelativePath == "Models/Metric.RestFetch.g.cs");
		Assert.DoesNotContain(result.Files, f => f.RelativePath == "Models/HealthStatus.RestFetch.g.cs");
		Assert.DoesNotContain(result.Files, f => f.RelativePath == "Models/OrphanModel.RestFetch.g.cs");

		var ctx = Assert.Single(result.Files, f => f.RelativePath.EndsWith("JsonContext.RestFetch.g.cs", StringComparison.Ordinal));
		Assert.Contains("global::RestFetch.Generated.Pet)", ctx.Content);
		Assert.Contains("List<global::RestFetch.Generated.Pet>)", ctx.Content);
		Assert.DoesNotContain("Order", ctx.Content);
		Assert.DoesNotContain("Metric", ctx.Content);
		Assert.DoesNotContain("OrphanModel", ctx.Content);
	}

	[Fact]
	public async Task MsBuildTaskAppliesIncludeTagsAndExcludePathsMetadata() {
		var tempRoot = Path.Combine(Path.GetTempPath(), "rf-msbuild-filter-" + Guid.NewGuid().ToString("N"));
		try {
			Directory.CreateDirectory(tempRoot);
			var specPath = Path.Combine(tempRoot, "multi.yaml");
			var outDir = Path.Combine(tempRoot, "obj", "multi");
			var manifestPath = Path.Combine(tempRoot, "obj", "multi.manifest.txt");
			await File.WriteAllTextAsync(specPath, MultiDomainSpec, Encoding.UTF8, TestContext.Current.CancellationToken);

			var item = new MsBuildTaskItem(specPath);
			item.SetMetadata("OutputDir", outDir);
			item.SetMetadata("ManifestPath", manifestPath);
			item.SetMetadata("Namespace", "Filtered.Client");
			item.SetMetadata("IncludeTags", "Pets;Orders");
			item.SetMetadata("ExcludePaths", "/v1/orders/*");
			item.SetMetadata("IncludeUnusedSchemas", "false");

			var engine = new RecordingBuildEngine();
			var task = new RestFetchOpenApiGenerateTask {
				BuildEngine = engine,
				Specs = [item]
			};

			Assert.True(task.Execute());
			Assert.Empty(engine.Errors);
			Assert.True(File.Exists(Path.Combine(outDir, "Apis", "PetsApi.RestFetch.g.cs")));
			Assert.True(File.Exists(Path.Combine(outDir, "Models", "Pet.RestFetch.g.cs")));
			Assert.True(File.Exists(Path.Combine(outDir, "Models", "Tag.RestFetch.g.cs")));
			Assert.False(File.Exists(Path.Combine(outDir, "Apis", "OrdersApi.RestFetch.g.cs")));
			Assert.False(File.Exists(Path.Combine(outDir, "Models", "Order.RestFetch.g.cs")));
			Assert.False(File.Exists(Path.Combine(outDir, "Models", "OrphanModel.RestFetch.g.cs")));
		} finally {
			if (Directory.Exists(tempRoot)) {
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Fact]
	public async Task CliInitCreatesConfigAndRespectsForceFlag() {
		var tempRoot = Path.Combine(Path.GetTempPath(), "rfapi-init-" + Guid.NewGuid().ToString("N"));
		try {
			var cfgPath = Path.Combine(tempRoot, "rfapi.json");

			var first = await Program.RunAsync(["init", "-o", cfgPath]);
			Assert.Equal(0, first);
			Assert.True(File.Exists(cfgPath));

			var content = await File.ReadAllTextAsync(cfgPath, Encoding.UTF8, TestContext.Current.CancellationToken);
			var parsed = JsonSerializer.Deserialize(content, RfapiConfigJsonContext.Default.RfapiConfig);
			Assert.NotNull(parsed);
			Assert.NotNull(parsed.Clients);
			Assert.Single(parsed.Clients);
			Assert.Equal("petstore", parsed.Clients[0].Name);

			// Existing file without --force -> exit 1
			var second = await Program.RunAsync(["init", "-o", cfgPath]);
			Assert.Equal(1, second);

			// Existing file with --force -> exit 0
			var forced = await Program.RunAsync(["init", "-o", cfgPath, "--force"]);
			Assert.Equal(0, forced);
		} finally {
			if (Directory.Exists(tempRoot)) {
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Fact]
	public async Task CliGenerateFromJsoncConfigResolvesRelativePathsAndSupportsClientFilter() {
		var tempRoot = Path.Combine(Path.GetTempPath(), "rfapi-cfg-" + Guid.NewGuid().ToString("N"));
		try {
			var subDir = Path.Combine(tempRoot, "config");
			Directory.CreateDirectory(subDir);
			var specPath = Path.Combine(tempRoot, "multi.yaml");
			await File.WriteAllTextAsync(specPath, MultiDomainSpec, Encoding.UTF8, TestContext.Current.CancellationToken);

			var cfgPath = Path.Combine(subDir, "rfapi.json");
			const string JsoncConfig = """
				{
				  // Multi-client config with JSONC comments and trailing commas
				  "clients": [
				    {
				      "name": "pets",
				      "input": "../multi.yaml",
				      "output": "./out-pets",
				      "namespace": "Cfg.Pets",
				      "includeTags": ["Pets"],
				      "includeUnusedSchemas": false,
				      "clean": true,
				    },
				    {
				      "name": "admin",
				      "input": "../multi.yaml",
				      "output": "./out-admin",
				      "namespace": "Cfg.Admin",
				      "includePaths": ["/admin/*"],
				      "includeUnusedSchemas": false,
				    },
				  ]
				}
				""";
			await File.WriteAllTextAsync(cfgPath, JsoncConfig, Encoding.UTF8, TestContext.Current.CancellationToken);

			// Filter to only --client pets
			var petsExit = await Program.RunAsync(["generate", "-c", cfgPath, "--client", "pets", "--no-spinner"]);
			Assert.Equal(0, petsExit);
			Assert.True(File.Exists(Path.Combine(subDir, "out-pets", "Apis", "PetsApi.RestFetch.g.cs")));
			Assert.True(File.Exists(Path.Combine(subDir, "out-pets", "Models", "Pet.RestFetch.g.cs")));
			Assert.False(File.Exists(Path.Combine(subDir, "out-pets", "Models", "Order.RestFetch.g.cs")));
			Assert.False(Directory.Exists(Path.Combine(subDir, "out-admin")));

			// Generate all clients from config
			var allExit = await Program.RunAsync(["generate", "-c", cfgPath, "--no-spinner"]);
			Assert.Equal(0, allExit);
			Assert.True(File.Exists(Path.Combine(subDir, "out-admin", "Apis", "AdminApi.RestFetch.g.cs")));
			Assert.True(File.Exists(Path.Combine(subDir, "out-admin", "Models", "Metric.RestFetch.g.cs")));

			// Non-existent --client -> exit 1
			var missExit = await Program.RunAsync(["generate", "-c", cfgPath, "--client", "unknown", "--no-spinner"]);
			Assert.Equal(1, missExit);

			// Invalid JSON config -> exit 1
			var badCfg = Path.Combine(subDir, "bad.json");
			await File.WriteAllTextAsync(badCfg, "{ not valid json", Encoding.UTF8, TestContext.Current.CancellationToken);
			Assert.Equal(1, await Program.RunAsync(["generate", "-c", badCfg, "--no-spinner"]));
		} finally {
			if (Directory.Exists(tempRoot)) {
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Fact]
	public async Task CliGenerateSupportsTagAndPathFilterFlags() {
		var tempRoot = Path.Combine(Path.GetTempPath(), "rfapi-filter-" + Guid.NewGuid().ToString("N"));
		try {
			Directory.CreateDirectory(tempRoot);
			var specPath = Path.Combine(tempRoot, "multi.yaml");
			var outDir = Path.Combine(tempRoot, "out");
			await File.WriteAllTextAsync(specPath, MultiDomainSpec, Encoding.UTF8, TestContext.Current.CancellationToken);

			var exit = await Program.RunAsync([
				"generate",
				"-i", specPath,
				"-o", outDir,
				"--include-tag", "Pets",
				"--exclude-path", "/v1/pets/{id}",
				"--no-unused-schemas",
				"--no-spinner"
			]);

			Assert.Equal(0, exit);
			var petsApiPath = Path.Combine(outDir, "Apis", "PetsApi.RestFetch.g.cs");
			Assert.True(File.Exists(petsApiPath));
			var apiContent = await File.ReadAllTextAsync(petsApiPath, TestContext.Current.CancellationToken);
			Assert.Contains("ListPetsAsync", apiContent);
			Assert.DoesNotContain("GetPetAsync", apiContent);
			Assert.True(File.Exists(Path.Combine(outDir, "Models", "Pet.RestFetch.g.cs")));
			Assert.True(File.Exists(Path.Combine(outDir, "Models", "Tag.RestFetch.g.cs")));
			Assert.False(File.Exists(Path.Combine(outDir, "Models", "Order.RestFetch.g.cs")));
		} finally {
			if (Directory.Exists(tempRoot)) {
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Fact]
	public void CliExpandEnvironmentVariablesHandlesPresentMissingAndLiteralValues() {
		const string VarName = "RFAPI_UNIT_TEST_SECRET_VAR";
		var previous = Environment.GetEnvironmentVariable(VarName);
		try {
			Environment.SetEnvironmentVariable(VarName, "s3cr3t-token");
			Assert.Equal("Bearer s3cr3t-token", Program.ExpandEnvironmentVariables($"Bearer ${{{VarName}}}"));
			Assert.Equal("x--y", Program.ExpandEnvironmentVariables("x-${RFAPI_DEFINITELY_MISSING_XYZ_999}-y"));
			Assert.Equal("plain-value", Program.ExpandEnvironmentVariables("plain-value"));
			Assert.Equal("prefix-${UNCLOSED", Program.ExpandEnvironmentVariables("prefix-${UNCLOSED"));
		} finally {
			Environment.SetEnvironmentVariable(VarName, previous);
		}
	}

	[Fact]
	public async Task CliGenerateFetchesRemoteSpecWithExpandedHeadersOverLoopbackHttp() {
		const string TokenVar = "RFAPI_LOOPBACK_TEST_TOKEN";
		var previous = Environment.GetEnvironmentVariable(TokenVar);
		var tempRoot = Path.Combine(Path.GetTempPath(), "rfapi-http-" + Guid.NewGuid().ToString("N"));
		using var listener = new TcpListener(IPAddress.Loopback, 0);

		try {
			Environment.SetEnvironmentVariable(TokenVar, "tok-98765");
			Directory.CreateDirectory(tempRoot);
			var outDir = Path.Combine(tempRoot, "out");

			listener.Start();
			var port = ((IPEndPoint)listener.LocalEndpoint).Port;

			var capturedRequest = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
			var serverTask = Task.Run(async () => {
				using var client = await listener.AcceptTcpClientAsync();
				using var stream = client.GetStream();
				var buffer = new byte[4096];
				var total = 0;
				var headerText = string.Empty;
				while (total < buffer.Length) {
					var read = await stream.ReadAsync(buffer.AsMemory(total));
					if (read == 0) {
						break;
					}

					total += read;
					headerText = Encoding.ASCII.GetString(buffer, 0, total);
					if (headerText.Contains("\r\n\r\n", StringComparison.Ordinal)) {
						break;
					}
				}

				capturedRequest.TrySetResult(headerText);

				var bodyBytes = Encoding.UTF8.GetBytes(MultiDomainSpec);
				var responseHeader =
					$"HTTP/1.1 200 OK\r\nContent-Type: application/yaml; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
				var responseHeaderBytes = Encoding.ASCII.GetBytes(responseHeader);
				await stream.WriteAsync(responseHeaderBytes);
				await stream.WriteAsync(bodyBytes);
				await stream.FlushAsync();
			}, TestContext.Current.CancellationToken);

			// Invalid header format returns 1 before making any network request
			Assert.Equal(1, await Program.RunAsync([
				"generate",
				"-i", $"http://127.0.0.1:{port}/openapi.yaml",
				"-o", outDir,
				"-H", "MalformedHeaderWithoutSeparator",
				"--no-spinner"
			]));

			var exit = await Program.RunAsync([
				"generate",
				"-i", $"http://127.0.0.1:{port}/openapi.yaml",
				"-o", outDir,
				"-H", $"Authorization: Bearer ${{{TokenVar}}}",
				"-H", "X-Api-Key=k-42",
				"--include-tag", "Pets",
				"--no-unused-schemas",
				"--no-spinner"
			]);

			await serverTask;
			var rawRequest = await capturedRequest.Task;

			Assert.Equal(0, exit);
			Assert.Contains("Authorization: Bearer tok-98765", rawRequest, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("X-Api-Key: k-42", rawRequest, StringComparison.OrdinalIgnoreCase);
			Assert.True(File.Exists(Path.Combine(outDir, "Apis", "PetsApi.RestFetch.g.cs")));
			Assert.False(File.Exists(Path.Combine(outDir, "Apis", "AdminApi.RestFetch.g.cs")));
		} finally {
			listener.Stop();
			Environment.SetEnvironmentVariable(TokenVar, previous);
			if (Directory.Exists(tempRoot)) {
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	private sealed class RecordingBuildEngine: IBuildEngine {
		public List<BuildErrorEventArgs> Errors { get; } = [];
		public List<BuildWarningEventArgs> Warnings { get; } = [];

		public bool ContinueOnError => false;
		public int LineNumberOfTaskNode => 0;
		public int ColumnNumberOfTaskNode => 0;
		public string ProjectFileOfTaskNode => "Test.csproj";

		public bool BuildProjectFile(string projectFileName, string[] targetNames, IDictionary globalProperties, IDictionary targetOutputs)
			=> true;

		public void LogCustomEvent(CustomBuildEventArgs e) { }
		public void LogErrorEvent(BuildErrorEventArgs e) => Errors.Add(e);
		public void LogMessageEvent(BuildMessageEventArgs e) { }
		public void LogWarningEvent(BuildWarningEventArgs e) => Warnings.Add(e);
	}
}
