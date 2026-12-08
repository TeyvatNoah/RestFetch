using System.Collections;
using System.Text;

using Microsoft.Build.Framework;

using RestFetch.OpenApi.MSBuild;

using Xunit;

using MsBuildTaskItem = Microsoft.Build.Utilities.TaskItem;

namespace RestFetch.Tests;

public sealed class OpenApiMsBuildTaskTests {
	private const string SpecV1 = """
		openapi: 3.1.0
		info:
		  title: Task Store
		  version: 1.0.0
		servers:
		  - url: https://api.taskstore.example.com
		paths:
		  /pets/{id}:
		    get:
		      tags: [pets]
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
		components:
		  schemas:
		    Pet:
		      type: object
		      required: [name]
		      properties:
		        name:
		          type: string
		    LegacyExtra:
		      type: object
		      properties:
		        old:
		          type: string
		""";

	private const string SpecV2WithoutLegacy = """
		openapi: 3.1.0
		info:
		  title: Task Store
		  version: 1.0.0
		servers:
		  - url: https://api.taskstore.example.com
		paths:
		  /pets/{id}:
		    get:
		      tags: [pets]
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
		components:
		  schemas:
		    Pet:
		      type: object
		      required: [name]
		      properties:
		        name:
		          type: string
		""";

	[Fact]
	public async Task ExecuteGeneratesManifestPreservesUnchangedTimestampsAndCleansStaleFiles() {
		var tempRoot = Path.Combine(Path.GetTempPath(), "rf-msbuild-" + Guid.NewGuid().ToString("N"));
		try {
			Directory.CreateDirectory(tempRoot);
			var specPath = Path.Combine(tempRoot, "petstore.yaml");
			var outDir = Path.Combine(tempRoot, "obj", "petstore");
			var manifestPath = Path.Combine(tempRoot, "obj", "petstore.manifest.txt");
			await File.WriteAllTextAsync(specPath, SpecV1, Encoding.UTF8, TestContext.Current.CancellationToken);

			var engine1 = new RecordingBuildEngine();
			var task1 = new RestFetchOpenApiGenerateTask {
				BuildEngine = engine1,
				DefaultNamespace = "MyApp",
				Specs = [CreateSpecItem(specPath, outDir, manifestPath, ns: "TaskDemo.Client")]
			};

			Assert.True(task1.Execute());
			Assert.Empty(engine1.Errors);
			Assert.True(File.Exists(manifestPath));

			var petCs = Path.Combine(outDir, "Models", "Pet.RestFetch.g.cs");
			var legacyCs = Path.Combine(outDir, "Models", "LegacyExtra.RestFetch.g.cs");
			Assert.True(File.Exists(petCs));
			Assert.True(File.Exists(legacyCs));

			var manifestLines1 = await File.ReadAllLinesAsync(manifestPath, TestContext.Current.CancellationToken);
			Assert.Contains(petCs, manifestLines1);
			Assert.Contains(legacyCs, manifestLines1);

			// Pin Pet.RestFetch.g.cs timestamp into the past, then regenerate with LegacyExtra removed:
			// Pet.RestFetch.g.cs content is unchanged -> timestamp preserved; LegacyExtra deleted.
			var oldTimestamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
			File.SetLastWriteTimeUtc(petCs, oldTimestamp);
			await File.WriteAllTextAsync(specPath, SpecV2WithoutLegacy, Encoding.UTF8, TestContext.Current.CancellationToken);

			var engine2 = new RecordingBuildEngine();
			var task2 = new RestFetchOpenApiGenerateTask {
				BuildEngine = engine2,
				DefaultNamespace = "MyApp",
				Specs = [CreateSpecItem(specPath, outDir, manifestPath, ns: "TaskDemo.Client")]
			};

			Assert.True(task2.Execute());
			Assert.Equal(oldTimestamp, File.GetLastWriteTimeUtc(petCs));
			Assert.False(File.Exists(legacyCs));

			var manifestLines2 = await File.ReadAllLinesAsync(manifestPath, TestContext.Current.CancellationToken);
			Assert.DoesNotContain(legacyCs, manifestLines2);
		} finally {
			if (Directory.Exists(tempRoot)) {
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Fact]
	public async Task ExecuteRespectsStrictWarningsAndDuplicateManifestValidation() {
		var tempRoot = Path.Combine(Path.GetTempPath(), "rf-msbuild-err-" + Guid.NewGuid().ToString("N"));
		try {
			Directory.CreateDirectory(tempRoot);
			var warnSpec = Path.Combine(tempRoot, "warn.json");
			var outDir = Path.Combine(tempRoot, "obj", "warn");
			var manifestPath = Path.Combine(tempRoot, "obj", "warn.manifest.txt");

			await File.WriteAllTextAsync(warnSpec, """{"openapi":"3.0.3","info":{"title":"W","version":"1"},"paths":{"/x":{"get":{"parameters":[{"name":"c","in":"cookie","schema":{"type":"string"}}],"responses":{"204":{"description":"ok"}}}}}}""", Encoding.UTF8, TestContext.Current.CancellationToken);

			// Strict=true turns RFOPEN005 Warning into Error and does not write manifest
			var strictEngine = new RecordingBuildEngine();
			var strictTask = new RestFetchOpenApiGenerateTask {
				BuildEngine = strictEngine,
				Specs = [CreateSpecItem(warnSpec, outDir, manifestPath, strict: "true")]
			};

			Assert.False(strictTask.Execute());
			Assert.Contains(strictEngine.Errors, e => e.Code == "RFOPEN005");
			Assert.False(File.Exists(manifestPath));

			// Duplicate manifest path -> RFOPEN101
			var dupEngine = new RecordingBuildEngine();
			var dupTask = new RestFetchOpenApiGenerateTask {
				BuildEngine = dupEngine,
				Specs = [
					CreateSpecItem(warnSpec, outDir, manifestPath),
					CreateSpecItem(warnSpec, outDir, manifestPath)
				]
			};

			Assert.False(dupTask.Execute());
			Assert.Contains(dupEngine.Errors, e => e.Code == "RFOPEN101");
		} finally {
			if (Directory.Exists(tempRoot)) {
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	private static MsBuildTaskItem CreateSpecItem(
		string specPath,
		string outputDir,
		string manifestPath,
		string? ns = null,
		string strict = "false") {
		var item = new MsBuildTaskItem(specPath);
		item.SetMetadata("OutputDir", outputDir);
		item.SetMetadata("ManifestPath", manifestPath);
		if (ns is not null) {
			item.SetMetadata("Namespace", ns);
		}

		item.SetMetadata("Strict", strict);
		return item;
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
