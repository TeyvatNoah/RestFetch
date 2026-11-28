using System.Text.Json;
using System.Text.Json.Serialization;

namespace RestFetch.OpenApi.Cli;

internal sealed record RfapiConfig {
	[JsonPropertyName("clients")]
	public List<RfapiClientEntry>? Clients { get; init; }
}

internal sealed record RfapiClientEntry {
	[JsonPropertyName("name")]
	public string? Name { get; init; }

	[JsonPropertyName("input")]
	public string? Input { get; init; }

	[JsonPropertyName("output")]
	public string? Output { get; init; }

	[JsonPropertyName("namespace")]
	public string? Namespace { get; init; }

	[JsonPropertyName("contextName")]
	public string? ContextName { get; init; }

	[JsonPropertyName("defaultGroup")]
	public string? DefaultGroup { get; init; }

	[JsonPropertyName("accessibility")]
	public string? Accessibility { get; init; }

	[JsonPropertyName("groupByTag")]
	public bool? GroupByTag { get; init; }

	[JsonPropertyName("singleFile")]
	public bool? SingleFile { get; init; }

	[JsonPropertyName("immutableCollections")]
	public bool? ImmutableCollections { get; init; }

	[JsonPropertyName("useCSharp15Unions")]
	public bool? UseCSharp15Unions { get; init; }

	[JsonPropertyName("returnApiResponse")]
	public bool? ReturnApiResponse { get; init; }

	[JsonPropertyName("emitBaseAddress")]
	public bool? EmitBaseAddress { get; init; }

	[JsonPropertyName("emitXmlDocs")]
	public bool? EmitXmlDocs { get; init; }

	[JsonPropertyName("ignoreNullValuesWhenWriting")]
	public bool? IgnoreNullValuesWhenWriting { get; init; }

	[JsonPropertyName("includeUnusedSchemas")]
	public bool? IncludeUnusedSchemas { get; init; }

	[JsonPropertyName("includeTags")]
	public List<string>? IncludeTags { get; init; }

	[JsonPropertyName("excludeTags")]
	public List<string>? ExcludeTags { get; init; }

	[JsonPropertyName("includePaths")]
	public List<string>? IncludePaths { get; init; }

	[JsonPropertyName("excludePaths")]
	public List<string>? ExcludePaths { get; init; }

	[JsonPropertyName("headers")]
	public Dictionary<string, string>? Headers { get; init; }

	[JsonPropertyName("clean")]
	public bool? Clean { get; init; }

	[JsonPropertyName("strict")]
	public bool? Strict { get; init; }
}

[JsonSourceGenerationOptions(
	PropertyNameCaseInsensitive = true,
	ReadCommentHandling = JsonCommentHandling.Skip,
	AllowTrailingCommas = true,
	WriteIndented = true,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RfapiConfig))]
internal sealed partial class RfapiConfigJsonContext: JsonSerializerContext;
