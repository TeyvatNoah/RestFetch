using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

using Kurukuru;

using RestFetch.OpenApi;

using XenoAtom.CommandLine;
using XenoAtom.Terminal;

namespace RestFetch.OpenApi.Cli;

internal static class Program {
	private const string GeneratedFilePattern = "*.RestFetch.g.cs";
	private const string DefaultConfigFileName = "rfapi.json";
	private static readonly string s_toolVersion = ResolveToolVersion();

	private static string ResolveToolVersion() {
		var info = typeof(Program).Assembly
			.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
		if (!string.IsNullOrWhiteSpace(info)) {
			var plusIdx = info.IndexOf('+');
			return plusIdx > 0 ? info[..plusIdx] : info;
		}

		return typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.3.0";
	}

	public static Task<int> Main(string[] args)
		=> RunAsync(args, runConfig: null);

	internal static async Task<int> RunAsync(string[] args, CommandRunConfig? runConfig = null) {
		var app = CreateCommandApp();
		return await app.RunAsync(args, runConfig).ConfigureAwait(false);
	}

	private static CommandApp CreateCommandApp() {
		return new CommandApp("rfapi", "Generate AOT-friendly RestFetch clients and DTOs from OpenAPI 3.0/3.1 specifications") {
			new CommandUsage(),
			new VersionOption(s_toolVersion),
			new HelpOption(),
			CreateGenerateCommand(),
			CreateInitCommand(),
			new CompletionCommands()
		};
	}

	private static Command CreateInitCommand() {
		var outputPath = DefaultConfigFileName;
		var force = false;

		return new Command("init", "Create a starter rfapi.json configuration file") {
			new CommandUsage(),
			{ "o|output=", "Target config file path (default: ./rfapi.json)", v => outputPath = string.IsNullOrWhiteSpace(v) ? DefaultConfigFileName : v },
			{ "f|force", "Overwrite an existing config file", v => force = v is not null },
			new HelpOption(),
			async (_, _) => {
				var fullPath = Path.GetFullPath(outputPath);
				if (File.Exists(fullPath) && !force) {
					WriteError($"Configuration file already exists at '{fullPath}'. Pass --force to overwrite.");
					return 1;
				}

				var dir = Path.GetDirectoryName(fullPath);
				if (!string.IsNullOrEmpty(dir)) {
					Directory.CreateDirectory(dir);
				}

				var template = new RfapiConfig {
					Clients = [
						new RfapiClientEntry {
							Name = "petstore",
							Input = "./openapi.yaml",
							Output = "./Generated/Petstore",
							Namespace = "MyApp.Clients.Petstore",
							IncludeTags = [],
							ExcludePaths = [],
							IncludeUnusedSchemas = true,
							Clean = true,
							Strict = false,
							Headers = new Dictionary<string, string>(StringComparer.Ordinal) {
								["Authorization"] = "Bearer ${API_TOKEN}"
							}
						}
					]
				};

				var json = JsonSerializer.Serialize(template, RfapiConfigJsonContext.Default.RfapiConfig);
				await File.WriteAllTextAsync(fullPath, json + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).ConfigureAwait(false);

				Terminal.WriteMarkup("[bold green]Created[/] ");
				Terminal.WriteLine(fullPath);
				return 0;
			}
		};
	}

	private static Command CreateGenerateCommand() {
		var input = string.Empty;
		var configPath = string.Empty;
		var output = "./Generated";
		var ns = "RestFetch.Generated";
		string? contextName = null;
		var defaultGroup = "Default";
		var accessibility = "public";
		var groupByTag = true;
		var singleFile = false;
		var useImmutableCollections = false;
		var useCSharp15Unions = true;
		var returnApiResponse = false;
		var emitBaseAddress = true;
		var emitXmlDocs = true;
		var ignoreNullValues = true;
		var includeUnusedSchemas = true;
		var clean = false;
		var strict = false;
		var noSpinner = false;

		var selectedClients = new List<string>();
		var rawHeaders = new List<string>();
		var includeTags = new List<string>();
		var excludeTags = new List<string>();
		var includePaths = new List<string>();
		var excludePaths = new List<string>();

		return new Command("generate", "Generate C# DTOs, JsonSerializerContext, and RestFetch API groups from an OpenAPI 3.0/3.1 spec or rfapi.json") {
			new CommandUsage(),
			{ "i|input=", "Input OpenAPI specification file path (.json/.yaml/.yml) or HTTP(S) URL", v => input = v ?? string.Empty },
			{ "c|config=", "Path to rfapi.json configuration file (auto-detected in current directory when -i is omitted)", v => configPath = v ?? string.Empty },
			{ "client=", "Filter specific client name(s) when generating from rfapi.json (repeatable)", v => AddSplitValues(selectedClients, v) },
			{ "o|output=", "Output directory for generated *.RestFetch.g.cs files (default: ./Generated)", v => output = string.IsNullOrWhiteSpace(v) ? "./Generated" : v },
			{ "n|namespace=", "C# namespace for generated types (default: RestFetch.Generated)", v => ns = string.IsNullOrWhiteSpace(v) ? "RestFetch.Generated" : v },
			{ "context-name=", "Custom JsonSerializerContext class name", v => contextName = string.IsNullOrWhiteSpace(v) ? null : v },
			{ "default-group=", "Fallback API group name for untagged operations (default: Default)", v => defaultGroup = string.IsNullOrWhiteSpace(v) ? "Default" : v },
			{ "accessibility=", "Type accessibility: public or internal (default: public)", v => accessibility = string.IsNullOrWhiteSpace(v) ? "public" : v },
			{ "H|header=", "HTTP request header for remote URL specs ('Key: Value' or 'Key=Value', supports ${ENV_VAR}; repeatable)", v => { if (!string.IsNullOrWhiteSpace(v)) rawHeaders.Add(v); } },
			{ "include-tag=", "Only generate operations matching these OpenAPI tag(s) (repeatable or comma-separated)", v => AddSplitValues(includeTags, v) },
			{ "exclude-tag=", "Exclude operations matching these OpenAPI tag(s) (repeatable or comma-separated)", v => AddSplitValues(excludeTags, v) },
			{ "include-path=", "Only generate paths matching these glob pattern(s), e.g. /v1/pets* (repeatable or comma-separated)", v => AddSplitValues(includePaths, v) },
			{ "exclude-path=", "Exclude paths matching these glob pattern(s), e.g. /internal/* (repeatable or comma-separated)", v => AddSplitValues(excludePaths, v) },
			{ "no-tag-grouping", "Group all operations into a single default API class", v => groupByTag = v is null },
			{ "single-file", "Emit all generated types into a single .RestFetch.g.cs file", v => singleFile = v is not null },
			{ "immutable-collections", "Emit IReadOnlyList<T> instead of List<T> for array schemas", v => useImmutableCollections = v is not null },
			{ "no-csharp15-unions", "Disable C# 15 union generation for untagged oneOf/anyOf and multi-type schemas (fall back to JsonNode)", v => useCSharp15Unions = v is null },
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
				if (!TryParseHeaders(rawHeaders, out var parsedHeaders, out var headerError)) {
					WriteError(headerError!);
					return 1;
				}

				if (string.IsNullOrWhiteSpace(input)) {
					var effectiveConfigPath = !string.IsNullOrWhiteSpace(configPath)
						? configPath
						: (File.Exists(DefaultConfigFileName) ? DefaultConfigFileName : string.Empty);

					if (string.IsNullOrWhiteSpace(effectiveConfigPath)) {
						WriteError("Missing required option: -i|--input <path-or-url> (or create a ./rfapi.json with 'rfapi init' / pass -c|--config <path>).");
						return 1;
					}

					return await ExecuteFromConfigAsync(
						effectiveConfigPath,
						selectedClients,
						parsedHeaders,
						overrideClean: clean,
						overrideStrict: strict,
						noSpinner: noSpinner).ConfigureAwait(false);
				}

				if (!IsValidAccessibility(accessibility)) {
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
					UseCSharp15Unions = useCSharp15Unions,
					ReturnApiResponse = returnApiResponse,
					EmitBaseAddress = emitBaseAddress,
					EmitXmlDocs = emitXmlDocs,
					IgnoreNullValuesWhenWriting = ignoreNullValues,
					IncludeUnusedSchemas = includeUnusedSchemas,
					IncludeTags = [.. includeTags],
					ExcludeTags = [.. excludeTags],
					IncludePaths = [.. includePaths],
					ExcludePaths = [.. excludePaths]
				};

				return await ExecuteGenerateAsync(input, output, options, parsedHeaders, clean, strict, noSpinner).ConfigureAwait(false);
			}
		};
	}

	private static async Task<int> ExecuteFromConfigAsync(
		string configPath,
		List<string> selectedClients,
		Dictionary<string, string> cliHeaders,
		bool overrideClean,
		bool overrideStrict,
		bool noSpinner) {
		var fullConfigPath = Path.GetFullPath(configPath);
		if (!File.Exists(fullConfigPath)) {
			WriteError($"Configuration file not found: '{fullConfigPath}'.");
			return 1;
		}

		RfapiConfig? config;
		try {
			var json = await File.ReadAllTextAsync(fullConfigPath, Encoding.UTF8).ConfigureAwait(false);
			config = JsonSerializer.Deserialize(json, RfapiConfigJsonContext.Default.RfapiConfig);
		} catch (Exception ex) {
			WriteError($"Failed to parse '{fullConfigPath}': {ex.Message}");
			return 1;
		}

		if (config?.Clients is not { Count: > 0 } clients) {
			WriteError($"Configuration file '{fullConfigPath}' defines no entries in 'clients'.");
			return 1;
		}

		var baseDir = Path.GetDirectoryName(fullConfigPath) ?? Environment.CurrentDirectory;
		var filterSet = selectedClients.Count > 0
			? new HashSet<string>(selectedClients, StringComparer.OrdinalIgnoreCase)
			: null;

		var targets = filterSet is null
			? clients
			: clients.Where(c => !string.IsNullOrWhiteSpace(c.Name) && filterSet.Contains(c.Name)).ToList();

		if (targets.Count == 0) {
			WriteError($"No client in '{fullConfigPath}' matched --client ({string.Join(", ", selectedClients)}).");
			return 1;
		}

		var finalExit = 0;
		for (var i = 0; i < targets.Count; ++i) {
			var entry = targets[i];
			var label = string.IsNullOrWhiteSpace(entry.Name) ? $"client[{i}]" : entry.Name;

			if (string.IsNullOrWhiteSpace(entry.Input)) {
				WriteError($"Config '{label}' is missing required property 'input'.");
				return 1;
			}

			var acc = string.IsNullOrWhiteSpace(entry.Accessibility) ? "public" : entry.Accessibility;
			if (!IsValidAccessibility(acc)) {
				WriteError($"Config '{label}' has invalid 'accessibility' value '{acc}'. Expected 'public' or 'internal'.");
				return 1;
			}

			var resolvedInput = IsHttpUrl(entry.Input)
				? entry.Input
				: Path.GetFullPath(entry.Input, baseDir);
			var resolvedOutput = Path.GetFullPath(
				string.IsNullOrWhiteSpace(entry.Output) ? "./Generated" : entry.Output,
				baseDir);

			var mergedHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (entry.Headers is not null) {
				foreach (var (k, v) in entry.Headers) {
					if (!string.IsNullOrWhiteSpace(k)) {
						mergedHeaders[k.Trim()] = ExpandEnvironmentVariables(v ?? string.Empty);
					}
				}
			}

			foreach (var (k, v) in cliHeaders) {
				mergedHeaders[k] = v;
			}

			var options = new OpenApiGeneratorOptions {
				Namespace = string.IsNullOrWhiteSpace(entry.Namespace) ? "RestFetch.Generated" : entry.Namespace,
				JsonContextName = string.IsNullOrWhiteSpace(entry.ContextName) ? null : entry.ContextName,
				DefaultGroupName = string.IsNullOrWhiteSpace(entry.DefaultGroup) ? "Default" : entry.DefaultGroup,
				ClassAccessibility = acc,
				GroupByTag = entry.GroupByTag ?? true,
				SingleFile = entry.SingleFile ?? false,
				UseImmutableCollections = entry.ImmutableCollections ?? false,
				UseCSharp15Unions = entry.UseCSharp15Unions ?? true,
				ReturnApiResponse = entry.ReturnApiResponse ?? false,
				EmitBaseAddress = entry.EmitBaseAddress ?? true,
				EmitXmlDocs = entry.EmitXmlDocs ?? true,
				IgnoreNullValuesWhenWriting = entry.IgnoreNullValuesWhenWriting ?? true,
				IncludeUnusedSchemas = entry.IncludeUnusedSchemas ?? true,
				IncludeTags = entry.IncludeTags is { Count: > 0 } it ? [.. it] : [],
				ExcludeTags = entry.ExcludeTags is { Count: > 0 } et ? [.. et] : [],
				IncludePaths = entry.IncludePaths is { Count: > 0 } ip ? [.. ip] : [],
				ExcludePaths = entry.ExcludePaths is { Count: > 0 } ep ? [.. ep] : []
			};

			var code = await ExecuteGenerateAsync(
				resolvedInput,
				resolvedOutput,
				options,
				mergedHeaders,
				clean: overrideClean || (entry.Clean ?? false),
				strict: overrideStrict || (entry.Strict ?? false),
				noSpinner: noSpinner).ConfigureAwait(false);

			if (code == 1) {
				return 1;
			}

			if (code == 2 && finalExit == 0) {
				finalExit = 2;
			}
		}

		return finalExit;
	}

	private static async Task<int> ExecuteGenerateAsync(
		string input,
		string outputDir,
		OpenApiGeneratorOptions options,
		Dictionary<string, string> headers,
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
				specBytes = await ReadInputBytesAsync(input, headers).ConfigureAwait(false);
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

	private static async Task<byte[]> ReadInputBytesAsync(string input, Dictionary<string, string> headers) {
		if (IsHttpUrl(input)) {
			using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
			using var req = new HttpRequestMessage(HttpMethod.Get, input);
			foreach (var (key, value) in headers) {
				req.Headers.TryAddWithoutValidation(key, value);
			}

			using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
			resp.EnsureSuccessStatusCode();
			return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
		}

		return await File.ReadAllBytesAsync(input).ConfigureAwait(false);
	}

	private static bool TryParseHeaders(
		List<string> rawHeaders,
		out Dictionary<string, string> parsed,
		out string? error) {
		parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		error = null;

		foreach (var raw in rawHeaders) {
			var colon = raw.IndexOf(':');
			var equals = raw.IndexOf('=');
			int sep;
			if (colon > 0 && (equals < 0 || colon < equals)) {
				sep = colon;
			} else if (equals > 0) {
				sep = equals;
			} else {
				error = $"Invalid --header format '{raw}'. Expected 'Name: Value' or 'Name=Value'.";
				return false;
			}

			var key = raw[..sep].Trim();
			var val = ExpandEnvironmentVariables(raw[(sep + 1)..].Trim());
			if (key.Length == 0) {
				error = $"Invalid --header format '{raw}': header name cannot be empty.";
				return false;
			}

			parsed[key] = val;
		}

		return true;
	}

	internal static string ExpandEnvironmentVariables(string input) {
		if (!input.Contains("${", StringComparison.Ordinal)) {
			return input;
		}

		using var sb = Cysharp.Text.ZString.CreateStringBuilder();
		var i = 0;
		while (i < input.Length) {
			var open = input.IndexOf("${", i, StringComparison.Ordinal);
			if (open < 0) {
				sb.Append(input.AsSpan(i));
				break;
			}

			sb.Append(input.AsSpan(i, open - i));
			var close = input.IndexOf('}', open + 2);
			if (close < 0) {
				sb.Append(input.AsSpan(open));
				break;
			}

			var varName = input[(open + 2)..close];
			var envValue = Environment.GetEnvironmentVariable(varName);
			if (envValue is not null) {
				sb.Append(envValue);
			}

			i = close + 1;
		}

		return sb.ToString();
	}

	private static void AddSplitValues(List<string> target, string? raw) {
		if (string.IsNullOrWhiteSpace(raw)) {
			return;
		}

		foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
			if (part.Length > 0) {
				target.Add(part);
			}
		}
	}

	private static bool IsHttpUrl(string value)
		=> value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
			|| value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

	private static bool IsValidAccessibility(string value)
		=> string.Equals(value, "public", StringComparison.Ordinal)
			|| string.Equals(value, "internal", StringComparison.Ordinal);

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
			+ $"Models: {s.ObjectCount}, Enums: {s.EnumCount}"
			+ (s.UnionCount > 0 ? $", Unions: {s.UnionCount}" : string.Empty)
			+ $", APIs: {s.ApiGroupCount}, Endpoints: {s.EndpointCount}, JsonContextTypes: {s.JsonSerializableTypeCount}"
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
