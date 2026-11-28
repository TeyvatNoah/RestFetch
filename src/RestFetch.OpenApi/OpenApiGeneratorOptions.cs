using System.Collections.Immutable;

namespace RestFetch.OpenApi;

public sealed record OpenApiGeneratorOptions {
	public string Namespace { get; init; } = "RestFetch.Generated";

	public string? JsonContextName { get; init; }

	public string DefaultGroupName { get; init; } = "Default";

	public bool GroupByTag { get; init; } = true;

	public bool SingleFile { get; init; }

	public bool EmitBaseAddress { get; init; } = true;

	public bool EmitXmlDocs { get; init; } = true;

	public bool IgnoreNullValuesWhenWriting { get; init; } = true;

	public bool IncludeUnusedSchemas { get; init; } = true;

	public bool UseImmutableCollections { get; init; }

	public bool UseCSharp15Unions { get; init; } = true;

	public bool ReturnApiResponse { get; init; }

	public string ClassAccessibility { get; init; } = "public";

	public ImmutableArray<string> IncludeTags { get; init; } = [];

	public ImmutableArray<string> ExcludeTags { get; init; } = [];

	public ImmutableArray<string> IncludePaths { get; init; } = [];

	public ImmutableArray<string> ExcludePaths { get; init; } = [];
}
