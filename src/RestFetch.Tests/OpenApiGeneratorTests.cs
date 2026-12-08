using RestFetch.OpenApi;

using Xunit;

namespace RestFetch.Tests;

public sealed class OpenApiGeneratorTests {
	private const string Petstore30Json = """
		{
		  "openapi": "3.0.3",
		  "info": {
		    "title": "Petstore API",
		    "version": "1.0.0"
		  },
		  "servers": [
		    {
		      "url": "https://{env}.petstore.example.com/v1/",
		      "variables": {
		        "env": {
		          "default": "api"
		        }
		      }
		    }
		  ],
		  "tags": [
		    {
		      "name": "pets",
		      "description": "Pet operations"
		    }
		  ],
		  "paths": {
		    "/pets": {
		      "get": {
		        "tags": ["pets", "admin"],
		        "operationId": "listPets",
		        "summary": "List all pets",
		        "parameters": [
		          {
		            "name": "filter",
		            "in": "query",
		            "required": false,
		            "schema": {
		              "type": "object",
		              "properties": {
		                "limit": { "type": "integer", "format": "int32" },
		                "tag": { "type": "string" }
		              }
		            }
		          },
		          {
		            "name": "X-Request-Id",
		            "in": "header",
		            "required": false,
		            "schema": { "type": "string" }
		          },
		          {
		            "name": "session_id",
		            "in": "cookie",
		            "schema": { "type": "string" }
		          }
		        ],
		        "responses": {
		          "200": {
		            "description": "OK",
		            "content": {
		              "application/json": {
		                "schema": {
		                  "type": "array",
		                  "items": { "$ref": "#/components/schemas/Pet" }
		                }
		              }
		            }
		          }
		        }
		      },
		      "post": {
		        "tags": ["pets"],
		        "operationId": "createPet",
		        "requestBody": {
		          "required": true,
		          "content": {
		            "application/json": {
		              "schema": { "$ref": "#/components/schemas/Pet" }
		            }
		          }
		        },
		        "responses": {
		          "201": {
		            "description": "Created",
		            "content": {
		              "application/json": {
		                "schema": { "$ref": "#/components/schemas/Pet" }
		              }
		            }
		          }
		        }
		      }
		    },
		    "/pets/{pet_id}": {
		      "get": {
		        "tags": ["pets"],
		        "operationId": "getPetById",
		        "parameters": [
		          {
		            "name": "pet_id",
		            "in": "path",
		            "required": true,
		            "schema": { "type": "integer", "format": "int64" }
		          }
		        ],
		        "responses": {
		          "200": {
		            "description": "Found",
		            "content": {
		              "application/json": {
		                "schema": { "$ref": "#/components/schemas/Pet" }
		              }
		            }
		          },
		          "204": {
		            "description": "No Content"
		          }
		        }
		      },
		      "delete": {
		        "tags": ["pets"],
		        "operationId": "deletePet",
		        "parameters": [
		          {
		            "name": "pet_id",
		            "in": "path",
		            "required": true,
		            "schema": { "type": "integer", "format": "int64" }
		          }
		        ],
		        "responses": {
		          "204": {
		            "description": "Deleted"
		          }
		        }
		      }
		    }
		  },
		  "components": {
		    "schemas": {
		      "Pet": {
		        "type": "object",
		        "description": "A pet model",
		        "required": ["id", "name", "nickname", "created_at"],
		        "properties": {
		          "id": { "type": "integer", "format": "int64", "readOnly": true },
		          "name": { "type": "string", "default": "doggo" },
		          "nickname": { "type": "string", "nullable": true },
		          "created_at": { "type": "string", "format": "date-time" },
		          "secret_token": { "type": "string", "writeOnly": true },
		          "status": { "$ref": "#/components/schemas/PetStatus" },
		          "priority": { "$ref": "#/components/schemas/Priority" }
		        },
		        "additionalProperties": { "type": "string" }
		      },
		      "PetStatus": {
		        "type": "string",
		        "enum": ["available", "in-progress", ""]
		      },
		      "Priority": {
		        "type": "integer",
		        "format": "int64",
		        "enum": [-1, 0, 1],
		        "x-enumNames": ["Low", "Normal", "High"]
		      },
		      "UnusedMetadata": {
		        "type": "object",
		        "properties": {
		          "key": { "type": "string" }
		        }
		      }
		    }
		  }
		}
		""";

	private const string OpenApi31Yaml = """
		openapi: 3.1.0
		info:
		  title: Tree Service
		  version: 2.0.0
		servers:
		  - url: /api/v2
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
		                $ref: "#/components/schemas/TreeNode"
		    patch:
		      operationId: patchNode
		      parameters:
		        - name: id
		          in: path
		          required: true
		          schema:
		            type: string
		            format: uuid
		      requestBody:
		        required: false
		        content:
		          application/json:
		            schema:
		              $ref: "#/components/schemas/TreeNode"
		      responses:
		        "200":
		          description: OK
		          content:
		            text/plain:
		              schema:
		                type: string
		components:
		  schemas:
		    TreeNode:
		      type: object
		      required:
		        - label
		        - optionalLabel
		      properties:
		        label:
		          type: string
		        optionalLabel:
		          type:
		            - string
		            - "null"
		        parent:
		          anyOf:
		            - $ref: "#/components/schemas/TreeNode"
		            - type: "null"
		        children:
		          type: array
		          items:
		            $ref: "#/components/schemas/TreeNode"
		""";

	[Fact]
	public void GenerateOpenApi30JsonCoversDtoEnumsJsonContextAndApiGroups() {
		var result = OpenApiCodeGenerator.Generate(Petstore30Json, new OpenApiGeneratorOptions {
			Namespace = "Demo.Petstore"
		});

		Assert.False(result.HasErrors);
		Assert.True(result.HasWarnings); // Cookie parameter skipped -> RFOPEN005
		Assert.Contains(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.CookieParameterSkipped);

		// Multi-file layout (Q1) + UnusedMetadata included (Q16) + multi-tag only emits PetsApi (Q10)
		var paths = result.Files.Select(f => f.RelativePath).ToHashSet(StringComparer.Ordinal);
		Assert.Contains("Models/Pet.RestFetch.g.cs", paths);
		Assert.Contains("Models/UnusedMetadata.RestFetch.g.cs", paths);
		Assert.Contains("Models/PetStatus.RestFetch.g.cs", paths);
		Assert.Contains("Models/Priority.RestFetch.g.cs", paths);
		Assert.Contains("PetstoreApiJsonContext.RestFetch.g.cs", paths);
		Assert.Contains("Apis/PetsApi.RestFetch.g.cs", paths);
		Assert.DoesNotContain("Apis/AdminApi.RestFetch.g.cs", paths);

		// DTO rules (Q3, Q4, Q5, Q13)
		var petCs = result.Files.Single(f => f.RelativePath == "Models/Pet.RestFetch.g.cs").Content;
		Assert.Contains("public sealed record Pet {", petCs);
		Assert.Contains("public long? Id { get; init; }", petCs); // readOnly downgraded from required
		Assert.Contains("public required string Name { get; init; }", petCs);
		Assert.DoesNotContain("= \"doggo\"", petCs); // Q4: no C# default initializer
		Assert.Contains("Default: \"doggo\".", petCs); // Q4: in XML doc
		Assert.Contains("public required string? Nickname { get; init; }", petCs); // Q3: required + nullable
		Assert.Contains("public string? SecretToken { get; init; }", petCs); // Q5: writeOnly downgraded
		Assert.Contains("[global::System.Text.Json.Serialization.JsonExtensionData]", petCs); // Q13

		// String enum (Q9)
		var statusCs = result.Files.Single(f => f.RelativePath == "Models/PetStatus.RestFetch.g.cs").Content;
		Assert.Contains("JsonStringEnumConverter<global::Demo.Petstore.PetStatus>", statusCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonStringEnumMemberName(\"in-progress\")]", statusCs);
		Assert.Contains("[global::System.Text.Json.Serialization.JsonStringEnumMemberName(\"\")]\n\tEmpty", statusCs);

		// Int64 enum with x-enumNames (Q9)
		var priorityCs = result.Files.Single(f => f.RelativePath == "Models/Priority.RestFetch.g.cs").Content;
		Assert.Contains("public enum Priority: long {", priorityCs);
		Assert.Contains("Low = -1,", priorityCs);
		Assert.Contains("Normal = 0,", priorityCs);
		Assert.Contains("High = 1", priorityCs);

		// JsonContext (Q11 + Q16)
		var ctxCs = result.Files.Single(f => f.RelativePath == "PetstoreApiJsonContext.RestFetch.g.cs").Content;
		Assert.Contains("DefaultIgnoreCondition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull", ctxCs);
		Assert.Contains("typeof(global::Demo.Petstore.Pet)", ctxCs);
		Assert.Contains("typeof(global::Demo.Petstore.UnusedMetadata)", ctxCs);
		Assert.Contains("typeof(global::System.Collections.Generic.List<global::Demo.Petstore.Pet>)", ctxCs);

		// API group (Q6, Q7, Q8, Q12, Q15)
		var apiCs = result.Files.Single(f => f.RelativePath == "Apis/PetsApi.RestFetch.g.cs").Content;
		Assert.Contains("[global::RestFetch.BaseAddress(\"https://api.petstore.example.com/v1\")]", apiCs); // Q15 expanded & trimmed
		Assert.Contains("public sealed partial class PetsApi: global::RestFetch.IRestFetchApi<global::Demo.Petstore.PetsApi>", apiCs);
		// Q6: flattened query properties
		Assert.Contains("[global::RestFetch.Query] int? limit = default", apiCs);
		Assert.Contains("[global::RestFetch.Query] string? tag = default", apiCs);
		// Q7: 200 + 204 lifts return type to nullable Task<Pet?>
		Assert.Contains("public partial global::System.Threading.Tasks.Task<global::Demo.Petstore.Pet?> GetPetByIdAsync(", apiCs);
		// Q7: 204-only returns non-generic Task
		Assert.Contains("public partial global::System.Threading.Tasks.Task DeletePetAsync(", apiCs);
		// Q8: required body is non-nullable and has no default
		Assert.Contains("[global::RestFetch.Body(JsonContext = typeof(global::Demo.Petstore.PetstoreApiJsonContext))] global::Demo.Petstore.Pet body,", apiCs);
	}

	[Fact]
	public void GenerateOpenApi31YamlHandlesTypeArraysAnyOfNullCircularRefsAndRelativeServer() {
		var result = OpenApiCodeGenerator.Generate(OpenApi31Yaml, new OpenApiGeneratorOptions {
			Namespace = "Demo.Tree"
		});

		Assert.False(result.HasErrors);
		Assert.False(result.HasWarnings);

		var nodeCs = result.Files.Single(f => f.RelativePath == "Models/TreeNode.RestFetch.g.cs").Content;
		Assert.Contains("public required string Label { get; init; }", nodeCs);
		Assert.Contains("public required string? OptionalLabel { get; init; }", nodeCs);
		Assert.Contains("public global::Demo.Tree.TreeNode? Parent { get; init; }", nodeCs);
		Assert.Contains("public global::System.Collections.Generic.List<global::Demo.Tree.TreeNode>? Children { get; init; }", nodeCs);

		// Q15 relative server URL /api/v2 -> prepended to route, no [BaseAddress]
		var apiCs = result.Files.Single(f => f.RelativePath == "Apis/DefaultApi.RestFetch.g.cs").Content;
		Assert.DoesNotContain("BaseAddress", apiCs);
		Assert.Contains("[global::RestFetch.Get(\"/api/v2/nodes/{id}\")]", apiCs);
		// Q8 optional requestBody -> nullable + = default
		Assert.Contains("global::Demo.Tree.TreeNode? body = default", apiCs);
		// text/plain response -> Task<string> without Response JsonContext
		Assert.Contains("public partial global::System.Threading.Tasks.Task<string> PatchNodeAsync(", apiCs);
	}

	[Fact]
	public void GenerateSingleFileAndTypeCollisionsAndMethodCollisionsAreDeterministic() {
		const string spec = """
			{
			  "openapi": "3.0.3",
			  "info": { "title": "Orders", "version": "1.0.0" },
			  "paths": {
			    "/orders": {
			      "get": {
			        "tags": ["Orders"],
			        "operationId": "getOrders",
			        "parameters": [
			          {
			            "name": "nestedFilter",
			            "in": "query",
			            "schema": {
			              "type": "object",
			              "properties": {
			                "inner": {
			                  "type": "object",
			                  "properties": { "x": { "type": "string" } }
			                }
			              }
			            }
			          }
			        ],
			        "responses": {
			          "200": {
			            "description": "OK",
			            "content": {
			              "application/json": {
			                "schema": {
			                  "oneOf": [
			                    { "type": "integer" },
			                    { "type": "number" }
			                  ]
			                }
			              }
			            }
			          }
			        }
			      },
			      "post": {
			        "tags": ["Orders"],
			        "operationId": "getOrders",
			        "requestBody": {
			          "required": false,
			          "content": {
			            "application/x-www-form-urlencoded": {
			              "schema": { "type": "object" }
			            }
			          }
			        },
			        "responses": { "204": { "description": "No Content" } }
			      }
			    }
			  },
			  "components": {
			    "schemas": {
			      "OrdersApi": {
			        "type": "object",
			        "properties": { "code": { "type": "string" } }
			      },
			      "OrdersJsonContext": {
			        "type": "object",
			        "properties": { "name": { "type": "string" } }
			      }
			    }
			  }
			}
			""";

		var result = OpenApiCodeGenerator.Generate(spec, new OpenApiGeneratorOptions {
			Namespace = "Demo.Collisions",
			SingleFile = true,
			IgnoreNullValuesWhenWriting = false
		});

		Assert.False(result.HasErrors);
		Assert.Single(result.Files);
		Assert.Contains(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.UnsupportedNestedObjectQuery);
		Assert.Contains(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.SchemaFallbackToJsonNode);
		Assert.Contains(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.BaseAddressOmitted && d.Severity == OpenApiDiagnosticSeverity.Info);

		var content = result.Files[0].Content;
		// Q14: components.schemas wins exact names "OrdersApi" and "OrdersJsonContext"
		Assert.Contains("public sealed record OrdersApi {", content);
		Assert.Contains("public sealed record OrdersJsonContext {", content);
		// JsonContext & API group get deterministic suffix 2
		Assert.Contains("public sealed partial class OrdersJsonContext2: global::System.Text.Json.Serialization.JsonSerializerContext;", content);
		Assert.Contains("public sealed partial class OrdersApi2: global::RestFetch.IRestFetchApi<global::Demo.Collisions.OrdersApi2>", content);
		// Q12: duplicate operationId disambiguated without overloads
		Assert.Contains("GetOrdersAsync(", content);
		Assert.Contains("GetOrders2Async(", content);
		// Form body serializer
		Assert.Contains("[global::RestFetch.Body<global::RestFetch.RequestBodySerializer.Form>]", content);
		// IgnoreNullValuesWhenWriting = false omits WhenWritingNull
		Assert.DoesNotContain("WhenWritingNull", content);
	}

	[Fact]
	public void GenerateInvalidDocumentReportsRFOPEN001AndEmitsNoFiles() {
		var result = OpenApiCodeGenerator.Generate("{ not valid json", new OpenApiGeneratorOptions());

		Assert.True(result.HasErrors);
		Assert.Empty(result.Files);
		Assert.Contains(result.Diagnostics, d => d.Code == OpenApiDiagnosticCodes.ParseError && d.Severity == OpenApiDiagnosticSeverity.Error);
	}

	[Fact]
	public void GenerateNoUnusedSchemasOmitsUnreferencedComponents() {
		var result = OpenApiCodeGenerator.Generate(Petstore30Json, new OpenApiGeneratorOptions {
			Namespace = "Demo.Trimmed",
			IncludeUnusedSchemas = false
		});

		Assert.False(result.HasErrors);
		Assert.DoesNotContain(result.Files, f => f.RelativePath == "Models/UnusedMetadata.RestFetch.g.cs");
		Assert.Contains(result.Files, f => f.RelativePath == "Models/Pet.RestFetch.g.cs");
	}
}
