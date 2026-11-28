using System.Collections.Immutable;
using System.Text;

using Microsoft.Build.Framework;

namespace RestFetch.OpenApi.MSBuild;

public sealed class RestFetchOpenApiGenerateTask: Microsoft.Build.Utilities.Task {
	private const string GeneratedFilePattern = "*.RestFetch.g.cs";

	[Required]
	public ITaskItem[] Specs { get; set; } = [];

	public string? DefaultNamespace { get; set; }

	public override bool Execute() {
		var allSucceeded = true;
		var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
		var seenManifests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		foreach (var item in Specs) {
			var specPath = item.GetMetadata("FullPath");
			if (string.IsNullOrWhiteSpace(specPath)) {
				specPath = item.ItemSpec;
			}

			var outputDir = item.GetMetadata("OutputDir");
			var manifestPath = item.GetMetadata("ManifestPath");
			if (string.IsNullOrWhiteSpace(outputDir) || string.IsNullOrWhiteSpace(manifestPath)) {
				Log.LogError("RestFetch.OpenApi", "RFOPEN100", null, specPath, 0, 0, 0, 0,
					"Internal MSBuild metadata 'OutputDir' or 'ManifestPath' is missing for RestFetchOpenApi item '{0}'.", item.ItemSpec);
				allSucceeded = false;
				continue;
			}

			var fullManifestPath = Path.GetFullPath(manifestPath);
			if (!seenManifests.Add(fullManifestPath)) {
				Log.LogError("RestFetch.OpenApi", "RFOPEN101", null, specPath, 0, 0, 0, 0,
					"Duplicate RestFetchOpenApi output manifest '{0}'. Set distinct 'OutputSubDir' metadata on items that share the same filename.", fullManifestPath);
				allSucceeded = false;
				continue;
			}

			if (!File.Exists(specPath)) {
				Log.LogError("RestFetch.OpenApi", OpenApiDiagnosticCodes.ParseError, null, specPath, 0, 0, 0, 0,
					"OpenAPI specification file '{0}' does not exist.", specPath);
				allSucceeded = false;
				continue;
			}

			var strict = ParseBool(item.GetMetadata("Strict"), defaultValue: false);
			var options = BuildOptions(item);

			OpenApiGenerationResult result;
			try {
				using var stream = File.OpenRead(specPath);
				result = OpenApiCodeGenerator.Generate(stream, options);
			} catch (Exception ex) {
				Log.LogError("RestFetch.OpenApi", OpenApiDiagnosticCodes.ParseError, null, specPath, 0, 0, 0, 0,
					"Failed to generate RestFetch OpenAPI client from '{0}': {1}", specPath, ex.Message);
				allSucceeded = false;
				continue;
			}

			foreach (var diag in result.Diagnostics) {
				var msg = $"({diag.Location}) {diag.Message}";
				switch (diag.Severity) {
					case OpenApiDiagnosticSeverity.Error:
						Log.LogError("RestFetch.OpenApi", diag.Code, null, specPath, 0, 0, 0, 0, msg);
						break;
					case OpenApiDiagnosticSeverity.Warning:
						if (strict) {
							Log.LogError("RestFetch.OpenApi", diag.Code, null, specPath, 0, 0, 0, 0, msg);
						} else {
							Log.LogWarning("RestFetch.OpenApi", diag.Code, null, specPath, 0, 0, 0, 0, msg);
						}
						break;
					default:
						Log.LogMessage(MessageImportance.Normal, "[{0}] {1}: {2}", diag.Code, specPath, msg);
						break;
				}
			}

			if (result.HasErrors || (strict && result.HasWarnings)) {
				allSucceeded = false;
				continue;
			}

			var fullOutputDir = Path.GetFullPath(outputDir);
			Directory.CreateDirectory(fullOutputDir);

			var writtenPaths = new List<string>(result.Files.Length);
			var writtenSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			foreach (var file in result.Files) {
				var targetPath = Path.GetFullPath(Path.Combine(fullOutputDir, file.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
				var targetDir = Path.GetDirectoryName(targetPath);
				if (!string.IsNullOrEmpty(targetDir)) {
					Directory.CreateDirectory(targetDir);
				}

				WriteIfChanged(targetPath, file.Content, utf8NoBom);
				writtenPaths.Add(targetPath);
				writtenSet.Add(targetPath);
			}

			// Remove stale generated files from previous runs for this spec only.
			foreach (var existing in Directory.EnumerateFiles(fullOutputDir, GeneratedFilePattern, SearchOption.AllDirectories)) {
				var fullExisting = Path.GetFullPath(existing);
				if (!writtenSet.Contains(fullExisting)) {
					File.Delete(fullExisting);
				}
			}

			writtenPaths.Sort(StringComparer.Ordinal);
			var manifestDir = Path.GetDirectoryName(fullManifestPath);
			if (!string.IsNullOrEmpty(manifestDir)) {
				Directory.CreateDirectory(manifestDir);
			}

			// Always write the manifest so its timestamp advances past all Inputs for MSBuild incremental up-to-date checks.
			File.WriteAllLines(fullManifestPath, writtenPaths, utf8NoBom);

			Log.LogMessage(
				MessageImportance.Normal,
				"RestFetch.OpenApi generated {0} file(s) from '{1}' -> '{2}' (Models: {3}, Enums: {4}, APIs: {5}, Endpoints: {6}).",
				result.Files.Length,
				item.ItemSpec,
				fullOutputDir,
				result.Summary.ObjectCount,
				result.Summary.EnumCount,
				result.Summary.ApiGroupCount,
				result.Summary.EndpointCount);
		}

		return allSucceeded && !Log.HasLoggedErrors;
	}

	private OpenApiGeneratorOptions BuildOptions(ITaskItem item) {
		var ns = item.GetMetadata("Namespace");
		if (string.IsNullOrWhiteSpace(ns)) {
			ns = !string.IsNullOrWhiteSpace(DefaultNamespace)
				? DefaultNamespace.Trim() + ".Generated"
				: "RestFetch.Generated";
		}

		var contextName = item.GetMetadata("JsonContextName");
		var defaultGroup = item.GetMetadata("DefaultGroupName");
		var accessibility = item.GetMetadata("ClassAccessibility");

		return new OpenApiGeneratorOptions {
			Namespace = ns,
			JsonContextName = string.IsNullOrWhiteSpace(contextName) ? null : contextName,
			DefaultGroupName = string.IsNullOrWhiteSpace(defaultGroup) ? "Default" : defaultGroup,
			GroupByTag = ParseBool(item.GetMetadata("GroupByTag"), defaultValue: true),
			SingleFile = ParseBool(item.GetMetadata("SingleFile"), defaultValue: false),
			EmitBaseAddress = ParseBool(item.GetMetadata("EmitBaseAddress"), defaultValue: true),
			EmitXmlDocs = ParseBool(item.GetMetadata("EmitXmlDocs"), defaultValue: true),
			IgnoreNullValuesWhenWriting = ParseBool(item.GetMetadata("IgnoreNullValuesWhenWriting"), defaultValue: true),
			IncludeUnusedSchemas = ParseBool(item.GetMetadata("IncludeUnusedSchemas"), defaultValue: true),
			UseImmutableCollections = ParseBool(item.GetMetadata("UseImmutableCollections"), defaultValue: false),
			UseCSharp15Unions = ParseBool(item.GetMetadata("UseCSharp15Unions"), defaultValue: true),
			ReturnApiResponse = ParseBool(item.GetMetadata("ReturnApiResponse"), defaultValue: false),
			ClassAccessibility = string.IsNullOrWhiteSpace(accessibility) ? "public" : accessibility,
			IncludeTags = ParseList(item.GetMetadata("IncludeTags")),
			ExcludeTags = ParseList(item.GetMetadata("ExcludeTags")),
			IncludePaths = ParseList(item.GetMetadata("IncludePaths")),
			ExcludePaths = ParseList(item.GetMetadata("ExcludePaths"))
		};
	}

	private static ImmutableArray<string> ParseList(string? raw) {
		if (string.IsNullOrWhiteSpace(raw)) {
			return [];
		}

		var builder = ImmutableArray.CreateBuilder<string>();
		foreach (var part in raw.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
			if (part.Length > 0) {
				builder.Add(part);
			}
		}

		return builder.ToImmutable();
	}

	private static void WriteIfChanged(string path, string content, Encoding encoding) {
		if (File.Exists(path)) {
			var existing = File.ReadAllText(path, encoding);
			if (string.Equals(existing, content, StringComparison.Ordinal)) {
				return;
			}
		}

		File.WriteAllText(path, content, encoding);
	}

	private static bool ParseBool(string? value, bool defaultValue)
		=> string.IsNullOrWhiteSpace(value)
			? defaultValue
			: bool.TryParse(value, out var parsed)
				? parsed
				: defaultValue;
}
