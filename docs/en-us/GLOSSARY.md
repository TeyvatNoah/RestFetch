# RestFetch

RestFetch is a C# Roslyn source-generated declarative HTTP client library built for Native AOT and IL-trimming environments. It decouples from the underlying transport implementation and provides full method-level and type-level lifecycle control.

## Language

### Core Abstractions

**API Group**:
A collection of declarative HTTP endpoints declared as a `partial class` or `partial interface` implementing `IRestFetchApi<TSelf, TResponse>`, sharing a single transport proxy instance and class-level configuration (`struct` is forbidden).
_Avoid_: Client, Service, Controller

**Transport Proxy**:
The `IHttpClientProxyService<TResponse>` abstraction that encapsulates the underlying HTTP implementation (defaulting to `SocketsHttpHandler`, replaceable with FFI or other custom transports) and executes a single request.
_Avoid_: HttpClient, Handler

**Configuration Freeze**:
The process of calling `Build()` to compile and immutably publish all compile-time and runtime policies on an API group in a single step; configuration mutations are forbidden after freezing, and issuing requests is forbidden before freezing.
_Avoid_: Initialization, Compile

### Request & Response Bodies

**Request Body Converter**:
A side-effect-free pure conversion unit that transforms the `[Body]` parameter declared on a request method into a transport request body (the public interface name is provisionally kept as `IRequestBodySerializer`).
_Avoid_: Request Body Serializer

**Transport Request Body**:
The low-level payload produced by a request body converter and accepted at the method level by the transport proxy's `SendAsync<TRequestBodyContent>` (`HttpContent` under the default transport); `null` for endpoints without a request body.
_Avoid_: Serialization Result, Request Body

**Buffered Body**:
A request body form whose payload is fully materialized in memory (e.g., `JsonBody<T>`, `JsonBuffered`, `byte[]`), allowing safe replay across retry attempts and allowing `BeforeSend` to read bytes for signing.
_Avoid_: Cached Body

**Streaming Body**:
A request body form whose payload is not fully materialized in memory and is read on demand as a stream; a raw `Stream` is non-replayable, whereas retrying uses `IStreamFactory` to produce a fresh stream per attempt.
_Avoid_: Unbuffered Body

**Raw Response**:
The underlying response object `TResponse` returned directly by the transport proxy (`HttpResponseMessage` in the default implementation); when a method returns it directly, the exception factory is bypassed and disposal ownership is transferred to the caller.
_Avoid_: Response, HttpResponse

### Lifetimes & Scopes

**Request Scope**:
The resource and context lifetime spanning from request method entry until the return-value holder takes ownership (or the method exits with an exception), surviving across all retry attempts.
_Avoid_: Global Scope

**Attempt Scope**:
The resource and mutable request state lifetime of a single retry attempt (request body conversion -> `BeforeSend` -> `SendAsync` -> `AfterResponse`); before each retry, `Url` and `Headers` are automatically restored to the request's initial baseline, resources that must outlive the attempt are promoted (`Promote`) to the request scope on success, and attempt resources are disposed and reset before backoff on failure.
_Avoid_: Retry Scope, Single Request Lifetime

### OpenAPI Code Generation

**OpenAPI Codegen Engine**:
A side-effect-free, pure in-memory transformation pipeline (`RestFetch.OpenApi`) running before `CoreCompile` that translates OpenAPI contract documents into deterministic DTOs, `JsonSerializerContext`, and RestFetch API group source files, driven by a pre-compilation CLI (`rfapi`) or MSBuild target.
_Avoid_: OpenAPI Source Generator, Swagger Plugin

**Fallback Schema Type**:
A controlled compatibility type emitted when an OpenAPI schema cannot be unambiguously statically mapped to a strongly typed C# structure at the current stage, degrading to `JsonNode` while emitting a structured diagnostic code.
_Avoid_: Dynamic Type, Skipped Type, object Fallback
