# RestFetch.SourceGenerator

English | [简体中文](./README-zh.md)

Roslyn incremental source generator (`netstandard2.0`) for [RestFetch](https://github.com/TeyvatNoah/RestFetch).

> You typically do not need to install this package directly — installing **[RestFetch.Core](https://www.nuget.org/packages/RestFetch.Core)** automatically includes `RestFetch.SourceGenerator` as a Roslyn analyzer.

## What It Generates

- **Embedded Declarative Attributes**: Injects all RestFetch attributes via `RegisterPostInitializationOutput` (`[Get]`, `[Post]`, `[Put]`, `[Delete]`, `[Patch]`, `[Head]`, `[Options]`, `[BaseAddress]`, `[Header]`, `[Param]`, `[Query]`, `[Body]`, `[Response]`, `[Retry]`, `[Timeout]`, `[BeforeSend]`, `[AfterResponse]`, `[OnSuccess]`, `[OnError]`, `[ExceptionFactory]`, `[OnSseEventError]`, `[HttpClientProxy]`, `[Metadata]`, etc.).
- **Zero-Reflection Client Code**: Emits statically dispatched request builders, parameter/query encoders, serializer/deserializer calls, Polly v8 resilience pipelines, scoped `ResourceManager` disposal, and streaming / SSE state machines for annotated `partial class` and `partial interface` declarations.
- **Compile-Time Diagnostics**: Reports actionable diagnostics `RF0001`–`RF0031` and `RestFetch0100` (AOT `JsonContext` guidance) at compile time instead of failing at runtime.

## Inspecting Generated Files

To emit generated C# source files to disk during compilation:

```shell
dotnet build -p:EmitCompilerGeneratedFiles=true
```

## Documentation

- [Repository README](https://github.com/TeyvatNoah/RestFetch/blob/main/README.md)
- [API Reference & Diagnostic Codes (`RF0001`–`RF0031`)](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/en-us/API.md)
