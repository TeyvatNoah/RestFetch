using System.Diagnostics;
using System.Reflection;
using System.Text;

using Kurukuru;

using RestFetch.OpenApi;

using XenoAtom.CommandLine;
using XenoAtom.Terminal;

namespace RestFetch.OpenApi.Cli;

internal static class Program {
	private const string GeneratedFilePattern = "*.RestFetch.g.cs";
	private static readonly string s_toolVersion = ResolveToolVersion();

	private static string ResolveToolVersion() {
		var info = typeof(Program).Assembly
			.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
		if (!string.IsNullOrWhiteSpace(info)) {
			var plusIdx = info.IndexOf('+');
			return plusIdx > 0 ? info[..plusIdx] : info;
		}

		return typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
	}

	public static Task<int> Main(string[] args)
		=> RunAsync(args, runConfig: null);

	internal static async Task<int> RunAsync(string[] args, CommandRunConfig? runConfig = null) {
		var app = CreateCommandApp();
		return await app.RunAsync(args, runConfig).ConfigureAwait(false);
	}

	private static CommandApp CreateCommandApp() {
		var input = string.Empty;
		var output = "./Generated";
		var ns = "RestFetch.Generated";
		string? contextName = null;
		var defaultGroup = "Default";
		var accessibility = "public";
		var groupByTag = true;
		var singleFile = false;
		var useImmutableCollections = false;
		var returnApiResponse = false;
		var emitBaseAddress = true;
		var emitXmlDocs = true;
		var ignoreNullValues = true;
		var includeUnusedSchemas = true;
		var clean = false;
		var strict = false;
		var noSpinner = false;

		var generateCommand = new Command("generate", "Generate C# DTOs, JsonSerializerContext, and RestFetch API groups from an OpenAPI 3.0/3.1 spec") {
			new CommandUsage(),
			{ "i|input=", "Input OpenAPI specification file path (.json/.yaml/.yml) or HTTP(S) URL", v => input = v ?? string.Empty },
			{ "o|output=", "Output directory for generated *.RestFetch.g.cs files (default: ./Generated)", v => output = string.IsNullOrWhiteSpace(v) ? "./Generated" : v },
			{ "n|namespace=", "C# namespace for generated types (default: RestFetch.Generated)", v => ns = string.IsNullOrWhiteSpace(v) ? "RestFetch.Generated" : v },
			{ "context-name=", "Custom JsonSerializerContext class name", v => contextName = string.IsNullOrWhiteSpace(v) ? null : v },
			{ "default-group=", "Fallback API group name for untagged operations (default: Default)", v => defaultGroup = string.IsNullOrWhiteSpace(v) ? "Default" : v },
			{ "accessibility=", "Type accessibility: public or internal (default: public)", v => accessibility = string.IsNullOrWhiteSpace(v) ? "public" : v },
			{ "no-tag-grouping", "Group all operations into a single default API class", v => groupByTag = v is null },
			{ "single-file", "Emit all generated types into a single .RestFetch.g.cs file", v => singleFile = v is not null },
			{ "immutable-collections", "Emit IReadOnlyList<T> instead of List<T> for array schemas", v => useImmutableCollections = v is not null },
			{ "return-api-response", "Wrap JSON/text responses in Task<ApiResponse<T?>> to expose status code and headers", v => returnApiResponse = v is not null },
			{ "no-base-address", "Do not emit [BaseAddress] from servers[0].url", v => emitBaseAddress = v is null },
			{ "no-xml-docs", "Do not emit XML documentation comments", v => emitXmlDocs = v is null },
			{ "include-nulls", "Do not set DefaultIgnoreCondition = WhenWritingNull on JsonSerializerContext", v => ignoreNullValues = v is null },
			{ "no-unused-schemas", "Only emit components.schemas referenced by operations", v => includeUnusedSchemas = v is null },
			{ "clean", "Remove existing *.RestFetch.g.cs files under the output directory before writing", v => clean = v is not null },
			{ "strict", "Return exit code 2 when any Warning diagnostic is produced", v => strict = v is not null },
			{ "no-spinner", "Disable interactive spinner output", v => noSpinner = v is not null },
			new HelpOption(),
			async (_, _) => {
				if (string.IsNullOrWhiteSpace(input)) {
					WriteError("Missing required option: -i|--input <path-or-url>");
					return 1;
				}

				if (!string.Equals(accessibility, "public", StringComparison.Ordinal)
					&& !string.Equals(accessibility, "internal", StringComparison.Ordinal)) {
					WriteError($"Invalid --accessibility value '{accessibility}'. Expected 'public' or 'internal'.");
					return 1;
				}

				var options = new OpenApiGeneratorOptions {
					Namespace = ns,
					JsonContextName = contextName,
					DefaultGroupName = defaultGroup,
					ClassAccessibility = accessibility,
					GroupByTag = groupByTag,
					SingleFile = singleFile,
					UseImmutableCollections = useImmutableCollections,
					ReturnApiResponse = returnApiResponse,
					EmitBaseAddress = emitBaseAddress,
					EmitXmlDocs = emitXmlDocs,
					IgnoreNullValuesWhenWriting = ignoreNullValues,
					IncludeUnusedSchemas = includeUnusedSchemas
				};

				return await ExecuteGenerateAsync(input, output, options, clean, strict, noSpinner).ConfigureAwait(false);
			}
		};

		return new CommandApp("rfapi", "Generate AOT-friendly RestFetch clients and DTOs from OpenAPI 3.0/3.1 specifications") {
			new CommandUsage(),
			new VersionOption(s_toolVersion),
			new HelpOption(),
			generateCommand,
			new CompletionCommands()
		};
	}

	private static async Task<int> ExecuteGenerateAsync(
		string input,
		string outputDir,
		OpenApiGeneratorOptions options,
		bool clean,
		bool strict,
		bool noSpinner) {
		var sw = Stopwatch.StartNew();
		var useSpinner = !noSpinner && !Console.IsOutputRedirected;

		Spinner? spinner = null;
		if (useSpinner) {
			spinner = new Spinner("Reading OpenAPI specification...", Patterns.Dots, fallbackPattern: Patterns.Dots);
			spinner.Start();
		}

		try {
			byte[] specBytes;
			try {
				specBytes = await ReadInputBytesAsync(input).ConfigureAwait(false);
			} catch (Exception ex) {
				spinner?.Fail("Failed to read OpenAPI specification");
				WriteError($"Failed to read '{input}': {ex.Message}");
				return 1;
			}

			if (spinner is not null) {
				spinner.Text = "Generating RestFetch C# code...";
			}

			OpenApiGenerationResult result;
			using (var ms = new MemoryStream(specBytes, writable: false)) {
				result = OpenApiCodeGenerator.Generate(ms, options);
			}

			if (result.HasErrors) {
				spinner?.Fail("OpenAPI parsing failed");
				PrintDiagnostics(result);
				return 1;
			}

			var fullOutputDir = Path.GetFullPath(outputDir);
			var cleanedCount = 0;

			if (spinner is not null) {
				spinner.Text = $"Writing {result.Files.Length} file(s)...";
			}

			if (clean && Directory.Exists(fullOutputDir)) {
				cleanedCount = CleanGeneratedFiles(fullOutputDir);
			}

			Directory.CreateDirectory(fullOutputDir);
			var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
			foreach (var file in result.Files) {
				var targetPath = Path.Combine(fullOutputDir, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
				var targetDir = Path.GetDirectoryName(targetPath);
				if (!string.IsNullOrEmpty(targetDir)) {
					Directory.CreateDirectory(targetDir);
				}

				await File.WriteAllTextAsync(targetPath, file.Content, utf8NoBom).ConfigureAwait(false);
			}

			sw.Stop();
			if (spinner is not null) {
				if (result.HasWarnings) {
					spinner.Warn($"Generated {result.Files.Length} file(s) with warnings in {sw.ElapsedMilliseconds} ms");
				} else {
					spinner.Succeed($"Generated {result.Files.Length} file(s) in {sw.ElapsedMilliseconds} ms");
				}
			}

			PrintSummary(fullOutputDir, result, cleanedCount, sw.ElapsedMilliseconds);
			PrintDiagnostics(result);

			if (strict && result.HasWarnings) {
				WriteError("Strict mode enabled: failing with exit code 2 due to warnings.");
				return 2;
			}

			return 0;
		} catch (Exception ex) {
			spinner?.Fail("Generation failed");
			WriteError($"Unexpected error: {ex.Message}");
			return 1;
		} finally {
			spinner?.Dispose();
		}
	}

	private static async Task<byte[]> ReadInputBytesAsync(string input) {
		if (input.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
			|| input.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) {
			using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
			return await http.GetByteArrayAsync(input).ConfigureAwait(false);
		}

		return await File.ReadAllBytesAsync(input).ConfigureAwait(false);
	}

	private static int CleanGeneratedFiles(string fullOutputDir) {
		var removed = 0;
		foreach (var file in Directory.EnumerateFiles(fullOutputDir, GeneratedFilePattern, SearchOption.AllDirectories)) {
			File.Delete(file);
			++removed;
		}

		return removed;
	}

	private static void PrintSummary(string outputDir, OpenApiGenerationResult result, int cleanedCount, long elapsedMs) {
		var s = result.Summary;
		Terminal.WriteMarkup("[bold green]Done[/] ");
		Terminal.WriteLine(
			$"{result.Files.Length} file(s) -> {outputDir} ({elapsedMs} ms) | "
			+ $"Models: {s.ObjectCount}, Enums: {s.EnumCount}, APIs: {s.ApiGroupCount}, Endpoints: {s.EndpointCount}, JsonContextTypes: {s.JsonSerializableTypeCount}"
			+ (cleanedCount > 0 ? $", Cleaned: {cleanedCount}" : string.Empty));
	}

	private static void PrintDiagnostics(OpenApiGenerationResult result) {
		if (result.Diagnostics.Length == 0) {
			return;
		}

		var errorCount = 0;
		var warningCount = 0;
		var infoCount = 0;

		foreach (var diag in result.Diagnostics) {
			switch (diag.Severity) {
				case OpenApiDiagnosticSeverity.Error:
					++errorCount;
					Terminal.WriteMarkup("[bold red]ERROR[/] ");
					break;
				case OpenApiDiagnosticSeverity.Warning:
					++warningCount;
					Terminal.WriteMarkup("[bold yellow]WARN [/] ");
					break;
				default:
					++infoCount;
					Terminal.WriteMarkup("[cyan]INFO [/] ");
					break;
			}

			Terminal.WriteLine($"[{diag.Code}] ({diag.Location}): {diag.Message}");
		}

		Terminal.WriteLine($"Diagnostics: {errorCount} error(s), {warningCount} warning(s), {infoCount} info(s).");
	}

	private static void WriteError(string message) {
		Terminal.WriteMarkup("[bold red]ERROR[/] ");
		Terminal.WriteLine(message);
	}
}
