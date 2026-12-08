using RestFetch.OpenApi;

using Xunit;

namespace RestFetch.Tests;

public sealed class OpenApiEdgeCaseTests {
	[Fact]
	public void GenerateReservedRecordMembersKeywordsAndSpecialCharEnumsAreSanitized() {
		const string spec = """
			{
			  "openapi": "3.0.3",
			  "info": { "title": "Reserved Test", "version": "1.0.0" },
			  "paths": {
			    "/items/{item-id}": {
			      "get": {
			        "operationId": "getItem",
			        "parameters": [
			          { "name": "item-id", "in": "path", "required": true, "schema": { "type": "string", "format": "date" } },
			          { "name": "$filter", "in": "query", "schema": { "type": "string" } },
			          { "name": "$top", "in": "query", "schema": { "type": "integer" } },
			          { "name": "since", "in": "query", "schema": { "type": "string", "format": "date-time" } },
			          { "name": "tenantId", "in": "query", "schema": { "type": "string", "format": "uuid" } },
			          { "name": "ids", "in": "query", "schema": { "type": "array", "items": { "type": "string", "format": "uuid" } } },
			          { "name": "class", "in": "query", "schema": { "type": "string" } }
			        ],
			        "responses": {
			          "200": {
			            "description": "OK",
			            "content": {
			              "application/json": {
			                "schema": { "$ref": "#/components/schemas/Item" }
			              }
			            }
			          }
			        }
			      }
			    }
			  },
			  "components": {
			    "schemas": {
			      "Item": {
			        "type": "object",
			        "properties": {
			          "item": { "type": "string" },
			          "equalityContract": { "type": "string" },
			          "toString": { "type": "string" },
			          "equals": { "type": "string" },
			          "getHashCode": { "type": "integer" },
			          "clone": { "type": "boolean" },
			          "class": { "type": "string" },
			          "foo-bar": { "type": "string" },
			          "foo_bar": { "type": "string" },
			          "123abc": { "type": "string" }
			        }
			      },
			      "WeirdEnum": {
			        "type": "string",
			        "enum": ["+1", "-1", "application/json", "---", "read", "READ"]
			      },
			      "NumericCode": {
			        "type": "integer",
			        "enum": [-2, 0, 5]
			      },
			      "VarNamedCode": {
			        "type": "integer",
			        "enum": [10, 20],
			        "x-enum-varnames": ["Ten", "Twenty"]
			      }
			    }
			  }
			}
			""";

		var result = OpenApiCodeGenerator.Generate(spec, new OpenApiGeneratorOptions {
			Namespace = "Demo.Reserved"
		});

		Assert.False(result.HasErrors);

		var itemCs = result.Files.Single(f => f.RelativePath == "Models/Item.RestFetch.g.cs").Content;
		Assert.Contains("public string? ItemValue { get; init; }", itemCs);
		Assert.Contains("public string? EqualityContractValue { get; init; }", itemCs);
		Assert.Contains("public string? ToStringValue { get; init; }", itemCs);
		Assert.Contains("public string? EqualsValue { get; init; }", itemCs);
		Assert.Contains("public int? GetHashCodeValue { get; init; }", itemCs);
		Assert.Contains("public bool? CloneValue { get; init; }", itemCs);
		Assert.Contains("public string? Class { get; init; }", itemCs);
		Assert.Contains("public string? FooBar { get; init; }", itemCs);
		Assert.Contains("public string? FooBar2 { get; init; }", itemCs);
		Assert.Contains("public string? _123abc { get; init; }", itemCs);

		var weirdEnumCs = result.Files.Single(f => f.RelativePath == "Models/WeirdEnum.RestFetch.g.cs").Content;
		Assert.Contains("[global::System.Text.Json.Serialization.JsonStringEnumMemberName(\"+1\")]", weirdEnumCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonStringEnumMemberName(\"-1\")]", weirdEnumCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonStringEnumMemberName(\"application/json\")]", weirdEnumCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonStringEnumMemberName(\"---\")]", weirdEnumCs);
		Assert.Contains("Read,", weirdEnumCs);
		Assert.Contains("Read2", weirdEnumCs);

		var numEnumCs = result.Files.Single(f => f.RelativePath == "Models/NumericCode.RestFetch.g.cs").Content;
		Assert.Contains("ValueNegative2 = -2,", numEnumCs);
		Assert.Contains("Value0 = 0,", numEnumCs);
		Assert.Contains("Value5 = 5", numEnumCs);

		var varNamedCs = result.Files.Single(f => f.RelativePath == "Models/VarNamedCode.RestFetch.g.cs").Content;
		Assert.Contains("Ten = 10,", varNamedCs);
		Assert.Contains("Twenty = 20", varNamedCs);

		var apiCs = result.Files.Single(f => f.RelativePath == "Apis/DefaultApi.RestFetch.g.cs").Content;
		Assert.Contains("[global::RestFetch.Param(\"item-id\")] string itemId,", apiCs);
		Assert.Contains("[global::RestFetch.Query(\"$filter\")] string? filter = default,", apiCs);
		Assert.Contains("[global::RestFetch.Query(\"$top\")] int? top = default,", apiCs);
		Assert.Contains("[global::RestFetch.Query] string? since = default,", apiCs);
		Assert.Contains("[global::RestFetch.Query] string? tenantId = default,", apiCs);
		Assert.Contains("[global::RestFetch.Query] global::System.Collections.Generic.IEnumerable<string>? ids = default,", apiCs);
		Assert.Contains("[global::RestFetch.Query(\"class\")] string? classParam = default,", apiCs);
	}

	[Fact]
	public void GenerateComponentRefsForParametersRequestBodiesResponsesAndPathParamOverride() {
		const string spec = """
			{
			  "openapi": "3.0.3",
			  "info": { "title": "Components Ref API", "version": "1.0.0" },
			  "paths": {
			    "/widgets/{id}": {
			      "parameters": [
			        { "$ref": "#/components/parameters/WidgetId" },
			        { "name": "expand", "in": "query", "required": false, "schema": { "type": "boolean" } }
			      ],
			      "put": {
			        "operationId": "replaceWidget",
			        "parameters": [
			          { "name": "expand", "in": "query", "required": true, "schema": { "type": "string" } }
			        ],
			        "requestBody": { "$ref": "#/components/requestBodies/WidgetBody" },
			        "responses": {
			          "200": { "$ref": "#/components/responses/WidgetResponse" }
			        }
			      }
			    }
			  },
			  "components": {
			    "parameters": {
			      "WidgetId": {
			        "name": "id",
			        "in": "path",
			        "required": true,
			        "schema": { "type": "string", "format": "uuid" }
			      }
			    },
			    "requestBodies": {
			      "WidgetBody": {
			        "required": true,
			        "content": {
			          "application/json": {
			            "schema": { "$ref": "#/components/schemas/Widget" }
			          }
			        }
			      }
			    },
			    "responses": {
			      "WidgetResponse": {
			        "description": "Widget response",
			        "content": {
			          "application/vnd.acme+json": {
			            "schema": { "$ref": "#/components/schemas/Widget" }
			          }
			        }
			      }
			    },
			    "schemas": {
			      "Widget": {
			        "type": "object",
			        "required": ["name"],
			        "properties": {
			          "name": { "type": "string" }
			        }
			      }
			    }
			  }
			}
			""";

		var result = OpenApiCodeGenerator.Generate(spec, new OpenApiGeneratorOptions {
			Namespace = "Demo.Refs"
		});

		Assert.False(result.HasErrors);
		var apiCs = result.Files.Single(f => f.RelativePath == "Apis/DefaultApi.RestFetch.g.cs").Content;
		Assert.Contains("[global::RestFetch.Put(\"/widgets/{id}\")]", apiCs);
		Assert.Contains("[global::RestFetch.Param] global::System.Guid id,", apiCs);
		// Operation-level query param overrides path-level bool optional with required string
		Assert.Contains("[global::RestFetch.Query] string expand,", apiCs);
		Assert.DoesNotContain("bool? expand", apiCs);
		Assert.Contains("[global::RestFetch.Body(JsonContext = typeof(global::Demo.Refs.ComponentsRefApiJsonContext))] global::Demo.Refs.Widget body,", apiCs);
		Assert.Contains("public partial global::System.Threading.Tasks.Task<global::Demo.Refs.Widget> ReplaceWidgetAsync(", apiCs);
	}

	[Fact]
	public void GenerateNestedCollectionsNullableElementsSingleAllOfAndMediaTypes() {
		const string spec = """
			{
			  "openapi": "3.0.3",
			  "info": { "title": "Complex Types", "version": "1.0.0" },
			  "servers": [
			    { "url": "https://{region}.example.com" }
			  ],
			  "paths": {
			    "/binary": {
			      "post": {
			        "operationId": "uploadBinary",
			        "requestBody": {
			          "required": true,
			          "content": {
			            "application/octet-stream": {
			              "schema": { "type": "string", "format": "binary" }
			            }
			          }
			        },
			        "responses": {
			          "200": {
			            "description": "Image",
			            "content": {
			              "image/png": {
			                "schema": { "type": "string", "format": "binary" }
			              }
			            }
			          }
			        }
			      }
			    },
			    "/count": {
			      "get": {
			        "operationId": "getCount",
			        "responses": {
			          "201": {
			            "description": "Created count",
			            "content": {
			              "application/json; charset=utf-8": {
			                "schema": { "type": "integer", "format": "int32" }
			              }
			            }
			          },
			          "202": {
			            "description": "Accepted",
			            "content": {
			              "text/plain": { "schema": { "type": "string" } }
			            }
			          }
			        }
			      }
			    },
			    "/xml": {
			      "post": {
			        "operationId": "sendXml",
			        "requestBody": {
			          "required": true,
			          "content": {
			            "application/xml": { "schema": { "type": "string" } }
			          }
			        },
			        "responses": {
			          "200": {
			            "description": "XML",
			            "content": {
			              "application/xml": { "schema": { "type": "string" } }
			            }
			          }
			        }
			      }
			    }
			  },
			  "components": {
			    "schemas": {
			      "Tag": {
			        "type": "object",
			        "properties": { "name": { "type": "string" } }
			      },
			      "Container": {
			        "type": "object",
			        "properties": {
			          "wrappedTag": {
			            "nullable": true,
			            "allOf": [{ "$ref": "#/components/schemas/Tag" }]
			          },
			          "nullableTags": {
			            "type": "array",
			            "items": {
			              "type": "object",
			              "nullable": true,
			              "allOf": [{ "$ref": "#/components/schemas/Tag" }]
			            }
			          },
			          "matrix": {
			            "type": "array",
			            "items": {
			              "type": "array",
			              "items": { "$ref": "#/components/schemas/Tag" }
			            }
			          },
			          "scores": {
			            "type": "object",
			            "additionalProperties": { "type": "integer" }
			          },
			          "bag": {
			            "type": "object"
			          }
			        }
			      },
			      "NullableTagList": {
			        "type": "array",
			        "items": {
			          "type": "object",
			          "nullable": true,
			          "allOf": [{ "$ref": "#/components/schemas/Tag" }]
			        }
			      }
			    }
			  }
			}
			""";

		var result = OpenApiCodeGenerator.Generate(spec, new OpenApiGeneratorOptions {
			Namespace = "Demo.Complex"
		});

		Assert.False(result.HasErrors);
		Assert.Contains(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.BaseAddressOmitted && d.Severity == OpenApiDiagnosticSeverity.Info);
		Assert.Contains(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.UnsupportedMediaType);
		// Single allOf wrapping $ref must NOT emit RFOPEN002
		Assert.DoesNotContain(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.SchemaFallbackToJsonNode);

		var containerCs = result.Files.Single(f => f.RelativePath == "Models/Container.RestFetch.g.cs").Content;
		Assert.Contains("public global::Demo.Complex.Tag? WrappedTag { get; init; }", containerCs);
		Assert.Contains("public global::System.Collections.Generic.List<global::Demo.Complex.Tag?>? NullableTags { get; init; }", containerCs);
		Assert.Contains("public global::System.Collections.Generic.List<global::System.Collections.Generic.List<global::Demo.Complex.Tag>>? Matrix { get; init; }", containerCs);
		Assert.Contains("public global::System.Collections.Generic.Dictionary<string, int>? Scores { get; init; }", containerCs);
		Assert.Contains("public global::System.Collections.Generic.Dictionary<string, global::System.Text.Json.Nodes.JsonNode?>? Bag { get; init; }", containerCs);

		// JsonContext typeof(...) must strip NRT '?' on reference type elements (no CS8639) AND include top-level int
		var ctxCs = result.Files.Single(f => f.RelativePath == "ComplexTypesJsonContext.RestFetch.g.cs").Content;
		Assert.Contains("typeof(global::System.Collections.Generic.List<global::Demo.Complex.Tag>)", ctxCs);
		Assert.DoesNotContain("typeof(global::System.Collections.Generic.List<global::Demo.Complex.Tag?>)", ctxCs);
		Assert.Contains("typeof(int)", ctxCs);

		var apiCs = result.Files.Single(f => f.RelativePath == "Apis/DefaultApi.RestFetch.g.cs").Content;
		Assert.DoesNotContain("BaseAddress", apiCs);
		Assert.Contains("[global::RestFetch.Body<global::RestFetch.RequestBodySerializer.OctetStream>] global::System.IO.Stream body,", apiCs);
		Assert.Contains("public partial global::System.Threading.Tasks.Task<global::System.IO.Stream> UploadBinaryAsync(", apiCs);
		Assert.Contains("public partial global::System.Threading.Tasks.Task<int> GetCountAsync(", apiCs);
		Assert.Contains("public partial global::System.Threading.Tasks.Task<string> SendXmlAsync(", apiCs);
	}

	[Fact]
	public void GenerateSwagger20DocumentUpgradesAndGeneratesCleanly() {
		const string swagger20 = """
			{
			  "swagger": "2.0",
			  "info": { "title": "Legacy Store", "version": "1.0" },
			  "host": "legacy.example.com",
			  "basePath": "/v1",
			  "schemes": ["https"],
			  "paths": {
			    "/books/{id}": {
			      "get": {
			        "tags": ["books"],
			        "operationId": "getBook",
			        "produces": ["application/json"],
			        "parameters": [
			          { "name": "id", "in": "path", "required": true, "type": "integer", "format": "int64" }
			        ],
			        "responses": {
			          "200": {
			            "description": "OK",
			            "schema": { "$ref": "#/definitions/Book" }
			          }
			        }
			      }
			    }
			  },
			  "definitions": {
			    "Book": {
			      "type": "object",
			      "required": ["title"],
			      "properties": {
			        "title": { "type": "string" }
			      }
			    }
			  }
			}
			""";

		var result = OpenApiCodeGenerator.Generate(swagger20, new OpenApiGeneratorOptions {
			Namespace = "Demo.Legacy"
		});

		Assert.False(result.HasErrors);
		var apiCs = result.Files.Single(f => f.RelativePath == "Apis/BooksApi.RestFetch.g.cs").Content;
		Assert.Contains("[global::RestFetch.BaseAddress(\"https://legacy.example.com/v1\")]", apiCs);
		Assert.Contains("public partial global::System.Threading.Tasks.Task<global::Demo.Legacy.Book> GetBookAsync(", apiCs);
		var bookCs = result.Files.Single(f => f.RelativePath == "Models/Book.RestFetch.g.cs").Content;
		Assert.Contains("public required string Title { get; init; }", bookCs);
	}

	[Fact]
	public void GenerateOutputIsByteForByteDeterministicAcrossKeyReordering() {
		const string specA = """
			{
			  "openapi": "3.0.3",
			  "info": { "title": "Det API", "version": "1.0" },
			  "paths": {
			    "/a": { "get": { "operationId": "getA", "responses": { "204": { "description": "ok" } } } },
			    "/b": { "post": { "operationId": "postB", "responses": { "204": { "description": "ok" } } } }
			  },
			  "components": {
			    "schemas": {
			      "Alpha": { "type": "object", "properties": { "z": { "type": "string" }, "a": { "type": "integer" } } },
			      "Beta": { "type": "object", "properties": { "m": { "type": "boolean" }, "b": { "type": "string" } } }
			    }
			  }
			}
			""";

		const string specB = """
			{
			  "openapi": "3.0.3",
			  "info": { "title": "Det API", "version": "1.0" },
			  "paths": {
			    "/b": { "post": { "operationId": "postB", "responses": { "204": { "description": "ok" } } } },
			    "/a": { "get": { "operationId": "getA", "responses": { "204": { "description": "ok" } } } }
			  },
			  "components": {
			    "schemas": {
			      "Beta": { "type": "object", "properties": { "b": { "type": "string" }, "m": { "type": "boolean" } } },
			      "Alpha": { "type": "object", "properties": { "a": { "type": "integer" }, "z": { "type": "string" } } }
			    }
			  }
			}
			""";

		var opts = new OpenApiGeneratorOptions { Namespace = "Demo.Det" };
		var resA = OpenApiCodeGenerator.Generate(specA, opts);
		var resB = OpenApiCodeGenerator.Generate(specB, opts);

		Assert.Equal(resA.Files.Length, resB.Files.Length);
		for (var i = 0; i < resA.Files.Length; ++i) {
			Assert.Equal(resA.Files[i].RelativePath, resB.Files[i].RelativePath);
			Assert.Equal(resA.Files[i].Content, resB.Files[i].Content);
		}
	}
}
