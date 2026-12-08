# RestFetch Documentation Semantics and Code Implementation Audit Report

> **Audit Date**: 2026-11-29  
> **Audit Scope**: All design documents under `/docs`, ADRs `0001`–`0012`, `GLOSSARY.md`, `API.md`, and the entire implementation codebase under `src/` and `native/`.  
> **Repro Tests**: All issues reproducible via unit tests have been codified in [`src/RestFetch.Tests/AuditReproTests.cs`](../../src/RestFetch.Tests/AuditReproTests.cs) (**38** standalone regression test cases in total).  
> **Current Resolution Status (Both Rounds Closed)**:
> - **Round 1 Resolution (Closed 2026-11-29)**:
>   - **Category 1 (Stale Documentation)**: `DOC-01`–`DOC-04` and `DOC-06`–`DOC-14` were all marked as **out-of-sync documentation** and aligned across docs (commit `6b4e278`);
>   - **Category 2 (Design Trade-off Decisions)**: `ISSUE-04` finalized as **Form 1** (`JsonContext` serves purely as an AOT metadata `IJsonTypeInfoResolver`, and the `#if DEBUG WriteIndented = true` divergence was removed; commits `d147a6b` / `c05f48b`); `DOC-05` + `ISSUE-11` removed automatic `Form` routing while retaining automatic `MultipartFormData` routing for `FileInfo`/`RestFetchFileInfo` (commits `6b4e278` / `1844f72`); `ISSUE-20` exempted the request message and content from disposal when returning a raw `HttpResponseMessage` (commit `1844f72`);
>   - **Category 3 (All P0/P1/P2 Code Defects)**: Fixed in batches (commits `c7ac76b`, `564f03f`, `d147a6b`, `1844f72`, `47158fe`), with Round 1 regression tests passing **150 / 150** (commit `ace5abf`), and Release/Debug builds clean with **0 Warnings / 0 Errors**.
> - **Round 2 Re-Audit and Resolution (Closed 2026-11-30)**: A line-by-line review of the Round 1 fix commits raised `ISSUE-27`–`ISSUE-32`; upon joint verification, **2 items were confirmed as audit false positives and withdrawn** (`ISSUE-28` and the second half of `ISSUE-32.3`), while all remaining substantive issues (`ISSUE-27`, `29`, `30`, `31`, `32.1`, `32.2`, and the first half of `32.3`) were fixed and closed (commits `272986d`, `1c50998`, `1bbe9dc`, `9d87546`), with the full regression suite passing **156 / 156** (leaving only 1 minor compile-time/runtime boundary note regarding `[Retry(..., MaxDelay = 0)]`).

---

## Overview

| Category | Count | Description |
|---|---:|---|
| Internal Documentation & Specification Contradictions | **14** | Conflicting contract, semantic, or naming descriptions across documents or within the same document, requiring a unified single source of truth |
| **P0** Critical Defects (Correctness / Concurrency Safety / Crashes / Compilation Failures) | **9** | Broken cancellation propagation, overwriting STJ source-generated options, `[Retry(0)]` crash, undisposed resources during backoff, compilation failure without implicit usings, FFI UAF/race conditions, etc. |
| **P1** Core Functional Defects & Spec Deviations | **15** | `JsonBody` ignoring encoder/indentation, override headers not removed, attempt timeout not covering hooks, DI dropping options, Hyper/Impersonate missing retry isolation and `Retry-After`, etc. |
| **P2** Source Generator Diagnostic Gaps & Edge Cases | **10** | Duplicate attributes not intercepted, missing timeout range diagnostics, interface default parameter syntax errors, nullability/generic edge cases, minor resource leaks, and trimming overhead |

### Reproduction Commands

```bash
# Confirm all 118 original tests remain green (unaffected)
dotnet test src/RestFetch.Tests/RestFetch.Tests.csproj -c Release --filter "FullyQualifiedName!~AuditReproTests"

# Run all 38 audit regression tests (all now green)
dotnet test src/RestFetch.Tests/RestFetch.Tests.csproj -c Release --filter "FullyQualifiedName~AuditReproTests"
```

---

## Part 1: Internal Contradictions Between Documentation and Specifications

The following contradictions existed across the repository's documentation and required finalizing the authoritative semantic standard before fixing code or synchronizing docs.

### DOC-01: Complete Divergence in Registration Semantics and API Shape for `RestFetch.Extensions` DI Extensions
- **Resolution**: **Out-of-sync documentation** (legacy docs synchronized in commit `6b4e278`; residual misuse of `KeyedService.AnyKey` in `TryAddDefaultHttpClientProxyService` also fixed in `d147a6b`). The early design doc and `IMPLEMENTATION-CHECKLIST.md` stayed on the older `TryAdd*` / 3-method draft without reflecting the subsequent refactor to Last-Write-Wins and Keyed DI APIs (`API.md` and the current implementation are authoritative).
- **Conflicting Locations**:
  - `docs/en-us/HTTP-Client-Design.md:2040-2078`, `docs/en-us/IMPLEMENTATION-CHECKLIST.md:427-440`:
    - Mandated `TryAdd*` everywhere (first registration wins);
    - Defined only 3 methods: `AddRestFetchApi<TApiImpl>`, `AddRestFetchApi<TApi, TApiImpl>`, and `AddRestFetchApiService<TApiImpl>`;
    - Fixed the service key to `typeof(TApiImpl)`; defaulted the named client name to `typeof(TApiImpl).FullName`; explicitly removed the `KeyedService.AnyKey` fallback.
  - `docs/en-us/Native-Transports-Decisions-and-Pitfalls.md:52-58`, `API.md:521-602`:
    - Mandated **Last-Write-Wins (overwrite semantics)** for all `Add*` methods and forbade hidden `TryAdd*`;
    - Removed `AddRestFetchApiService`, added `AddKeyedRestFetchApi`, `AddRestFetchApiWithProxy`, `AddKeyedHttpClientProxyService`, and `TryAddDefaultHttpClientProxyService`, and added an `options` parameter to `AddRestFetchApi`.
- **Code State at Audit Time**: [`src/RestFetch.Extensions/RestFetchServiceCollectionExtensions.cs`](../../src/RestFetch.Extensions/RestFetchServiceCollectionExtensions.cs) implemented the latter (Last-Write-Wins), but `TryAddDefaultHttpClientProxyService` (`:197-203`) reintroduced a `KeyedService.AnyKey` fallback, and default named clients used an auto-incrementing `"RestFetch.HttpClient.N"` instead of `typeof(TApiImpl).FullName`.

### DOC-02: Type of the Two Ownership Switches on `[Body]` (Tri-State Enum vs. `bool`)
- **Resolution**: **Out-of-sync documentation** (legacy docs synchronized in commit `6b4e278`). The early design doc and `IMPLEMENTATION-CHECKLIST.md` retained the original `TakeOwnershipOfBody` tri-state enum design instead of reflecting the actual `bool` + Roslyn `NamedArguments` presence-check approach (`API.md` and `BodyAttribute.cs` are authoritative).
- **Conflicting Locations**:
  - `docs/en-us/HTTP-Client-Design.md:1834`, `docs/en-us/IMPLEMENTATION-CHECKLIST.md:32, 196`: Explicitly stated that because attribute parameters do not support `bool?`, `TakeOwnershipOfArgument` / `TakeOwnershipOfSerializeResult` must use the tri-state enum `TakeOwnershipOfBody { Default, Take, Leave }`.
  - `API.md:152-153`: Documented as `bool` (default `false`).
- **Code State at Audit Time**: [`src/RestFetch.SourceGenerator/BodyAttribute.cs:22, 25`](../../src/RestFetch.SourceGenerator/BodyAttribute.cs#L22-L25) actually used `bool` (simulating tri-state via whether Roslyn's `AttributeData.NamedArguments` contains the key, which works but contradicted the design doc/Checklist).

### DOC-03: Nullability of the `Exception` Parameter in `IOnError.OnError`
- **Resolution**: **Out-of-sync documentation** (`IMPLEMENTATION-CHECKLIST.md` synchronized in commit `6b4e278`). The checklist acceptance criterion had not been updated to match the `Exception? e` signature in `HookContracts.cs`, the design doc, and `API.md`.
- **Conflicting Locations**:
  - `docs/en-us/IMPLEMENTATION-CHECKLIST.md:76`: Acceptance criterion explicitly required `IOnError.OnError(Exception e, ...)` to be **non-nullable** so that "`IOnError` implementations do not need null checks."
  - `docs/en-us/HTTP-Client-Design.md:1265, 1285`, `API.md:448`: Signature is `Exception? e`.
- **Code State at Audit Time**: [`src/RestFetch.Common/HookContracts.cs:122`](../../src/RestFetch.Common/HookContracts.cs#L122) uses `Exception? e`.

### DOC-04: Whether `[Query]` Is Allowed at the Class Level
- **Resolution**: **Out-of-sync documentation** (`IMPLEMENTATION-CHECKLIST.md` synchronized in commit `6b4e278`). The checklist retained a legacy description of deprecated "type-level `[Query]`" rather than the final parameter-only decision in the design doc and implementation.
- **Conflicting Locations**:
  - `docs/en-us/HTTP-Client-Design.md:412, 502`, `API.md:112`: Explicitly specified that `[Query]` **may only target method parameters** (`AttributeTargets.Parameter`), forbidding type-level placement to eliminate implicit binding magic.
  - `docs/en-us/IMPLEMENTATION-CHECKLIST.md:342-347`: Claimed "type-level `[Query]` completed" and listed tests for it.
- **Code State at Audit Time**: [`src/RestFetch.SourceGenerator/QueryAttribute.cs:10`](../../src/RestFetch.SourceGenerator/QueryAttribute.cs#L10) only permits `AttributeTargets.Parameter` (type-level is not supported).

### DOC-05: Whether `RequestBodySerializer.Form` and `MultipartFormData` Participate in Default `[Body]` Auto-Routing
- **Resolution**: **Out-of-sync documentation + unified rule** (docs and implementation aligned in commits `6b4e278` / `1844f72`). Final contract confirmed: **disable auto-routing for `Form`** (must be explicitly annotated via `[Body<RequestBodySerializer.Form>]`) while **retaining auto-routing to `MultipartFormData` for `FileInfo` / `RestFetchFileInfo` and their collections**; `API.md`, `HTTP-Client-Design.md`, and `ModelExtractor.cs` were updated accordingly.
- **Conflicting Locations**:
  - `docs/en-us/HTTP-Client-Design.md:654, 681`: `FileInfo`/`RestFetchFileInfo` and their `IEnumerable` auto-route to `MultipartFormData`; the `Form` section (`:535`) implied explicit specification, yet `:681` listed it among built-in supported types.
  - `API.md:405, 412`: The table explicitly stated that both `Form` and `MultipartFormData` "require explicit specification."
- **Code State at Audit Time**: [`src/RestFetch.SourceGenerator/ModelExtractor.cs:1486-1490`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1486-L1490) auto-routed **both** (causing the critical bug where `Dictionary<string, string>` was misrouted to `Form` and triggered `CS8620`; see `ISSUE-11`).

### DOC-06: Inconsistent Exception Type Names for Retry Safety Validation
- **Resolution**: **Out-of-sync documentation** (design doc and `IMPLEMENTATION-CHECKLIST.md` synchronized in commit `6b4e278`). Older docs still referenced the two originally split exception names instead of the consolidated `RestFetchRetryException` (`API.md` and `Exceptions.cs` are authoritative).
- **Conflicting Locations**:
  - `docs/en-us/IMPLEMENTATION-CHECKLIST.md:24`, `docs/en-us/HTTP-Client-Design.md:1996, 2005`: Split into two concrete types: `UnsafeRetryHTTPMethodException` and `UnsafeRetryHTTPRequestBodyException`.
  - `API.md:516`: Consolidated into a single type `RestFetchRetryException`.
- **Code State at Audit Time**: [`src/RestFetch.Common/Exceptions.cs:70, 124-129`](../../src/RestFetch.Common/Exceptions.cs#L70) only defines `RestFetchRetryException`.

### DOC-07: Whether `DefaultExceptionFactory` Reads the Response Body
- **Resolution**: **Out-of-sync documentation** (`IMPLEMENTATION-CHECKLIST.md` synchronized in commit `6b4e278`). The checklist remained on the early "do not read body" draft instead of reflecting the later change to asynchronously read error response bodies into `RestFetchApiException.ResponseBody` for diagnostic clarity (`API.md` and the implementation are authoritative).
- **Conflicting Locations**:
  - `docs/en-us/IMPLEMENTATION-CHECKLIST.md:148`: Explicitly specified "`DefaultExceptionFactory`: synchronous, does not read the response body."
  - `API.md:446`: "Reads the error body on non-2xx responses and produces `RestFetchApiException`."
- **Code State at Audit Time**: [`src/RestFetch.Core/DefaultExceptionFactory.cs:14-35`](../../src/RestFetch.Core/DefaultExceptionFactory.cs#L14-L35) asynchronously reads the full response body into `ResponseBody`.

### DOC-08: Conflicting Code Generation Rules for the `ConfigureAwait` Switch
- **Resolution**: **Out-of-sync documentation** (`Style-Conventions.md` and `IMPLEMENTATION-CHECKLIST.md` synchronized in commit `6b4e278`). Confirmed that `ConfigureAwait = true` emits a bare `await x` (without a redundant `.ConfigureAwait(true)` suffix), matching the design doc and `MethodEmitter.cs`.
- **Conflicting Locations**:
  - `docs/en-us/Style-Conventions.md:23`, `docs/en-us/IMPLEMENTATION-CHECKLIST.md:458`: Specified verbatim pass-through, i.e., `true` emits `.ConfigureAwait(true)` ("no more inverted semantics where `true` omits the suffix").
  - `docs/en-us/HTTP-Client-Design.md:607-620`: Stated that `true` **omits** the `.ConfigureAwait(false)` suffix.
- **Code State at Audit Time**: [`src/RestFetch.SourceGenerator/MethodEmitter.cs:270, 582, 625, 692, 747, 768, 788, 1015, 1033`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L582) evaluates `flag ? "" : ".ConfigureAwait(false)"` (never emitting `.ConfigureAwait(true)`).

### DOC-09: `[Retry]` Backoff Property Name (`DelayBackoffType` vs. `BackoffType`)
- **Resolution**: **Out-of-sync documentation** (design doc corrected in commit `6b4e278`). The design doc retained the old property name `DelayBackoffType` instead of the actual name `BackoffType`.
- **Conflicting Locations**:
  - `docs/en-us/HTTP-Client-Design.md:1818`: Written as `DelayBackoffType`.
  - `API.md:200` and [`src/RestFetch.SourceGenerator/RetryAttribute.cs:18`](../../src/RestFetch.SourceGenerator/RetryAttribute.cs#L18): Actual member name is `BackoffType`.

### DOC-10: `[Body]` Abstract Class Parameter Restriction (`ADR-0008` vs. OpenAPI Practice)
- **Resolution**: **Out-of-sync documentation** (`ADR-0008` revised in commit `6b4e278`). `ADR-0008` had not been updated to reflect the subsequent change allowing `JsonNode` and abstract base classes annotated with `[JsonPolymorphic]`/`[JsonDerivedType]`/`[JsonConverter]` for polymorphic JSON support.
- **Conflicting Locations**:
  - `docs/en-us/adr/0008-body-serializer-contract.md:13`: Uniformly forbade abstract base classes as `[Body]`.
  - `docs/en-us/OpenApi-Edge-Cases-and-Pitfalls.md:120-122`: Already allowed `JsonNode` as well as abstract base classes annotated with `[JsonPolymorphic]`/`[JsonDerivedType]`/`[JsonConverter]`, without updating ADR-0008.

### DOC-11: `IStreamFactory` and `RestFetchFileInfo` Contract Mismatch Between Design Doc and Checklist
- **Resolution**: **Out-of-sync documentation** (`IMPLEMENTATION-CHECKLIST.md` synchronized in commit `6b4e278`). The checklist retained early draft notes about synchronous `CreateStream()` and multiple constructor overloads instead of the asynchronous `CreateAsync(CancellationToken)` contract in the design doc and code.
- **Conflicting Locations**:
  - `docs/en-us/HTTP-Client-Design.md:559-565, 632-652`, `docs/en-us/adr/0008-body-serializer-contract.md:12`: `IStreamFactory` defines an async method `ValueTask<Stream> CreateAsync(CancellationToken)`; `RestFetchFileInfo` wraps only `FileInfo`.
  - `docs/en-us/IMPLEMENTATION-CHECKLIST.md:80, 105, 294, 418`: Multiple entries still documented synchronous `CreateStream()`, and `RestFetchFileInfo` having `Func<Stream>`/`byte[]`/`Stream` overloads.
- **Code State at Audit Time**: Matches the design doc (`CreateAsync` + wrapping `FileInfo` only).

### DOC-12: Severe Misalignment of Compile-Time Diagnostic Codes Across Documents
- **Resolution**: **Out-of-sync documentation** (`IMPLEMENTATION-CHECKLIST.md` and `OpenApi-Edge-Cases-and-Pitfalls.md` synchronized in commit `6b4e278`). Both process documents carried over pre-renumbering diagnostic IDs instead of matching the official table in `DiagnosticDescriptors.cs` and `API.md`.
- **Conflicting Locations**:
  - `docs/en-us/OpenApi-Edge-Cases-and-Pitfalls.md:55`: Recorded the overloaded resilience pipeline warning as `RF0024`;
  - `docs/en-us/IMPLEMENTATION-CHECKLIST.md`: Meanings of `RF0006`/`RF0008`/`RF0009`/`RF0010`/`RF0017`/`RF0023`/`RF0024` diverged substantially from [`src/RestFetch.SourceGenerator/DiagnosticDescriptors.cs`](../../src/RestFetch.SourceGenerator/DiagnosticDescriptors.cs) and `API.md:631-662` (e.g., `RF0024` is actually multi-parent-interface conflict, whereas `RF0027` is the overload warning).

### DOC-13: Stale Descriptions and Leftover TODOs Across Multiple Design Documents
- **Resolution**: **Out-of-sync documentation** (stale descriptions and TODOs cleaned up in commit `6b4e278`). All 5 locations were leftovers from completed features or underlying implementation changes (`DashMap` → `Mutex<HashMap>`, worker thread clamping to `2..=4`, completed OpenAPI/SSE) that had not been written back to the docs.
- `docs/en-us/HTTP-Client-Design.md:18, 488, 2081` still marked the already-implemented OpenAPI module and SSE streaming parser as `TODO`;
- `docs/en-us/HTTP-Client-Design.md:1460` still contained outdated wording stating "the source generator passes `SkipNullableCheck` to the deserializer" (contradicting `:1369` of the same document);
- `docs/en-us/HTTP-Client-Design.md:1686` still stated "`Url` is the only mutable field" (contradicting `:1638, 1674` of the same document, which permit modifying `Headers`);
- `docs/en-us/Native-Transports-Decisions-and-Pitfalls.md:49` described the Rust in-flight cancellation map as `DashMap<u64, oneshot::Sender<()>>`, whereas the actual implementation uses `Mutex<HashMap<u64, oneshot::Sender<()>>>` (`native/restfetch-hyper/src/client.rs:40`);
- `API.md:695` stated `WorkerThreads = 0` means "match logical core count," whereas the actual Rust implementation clamps it to `2..=4` (`available_parallelism().clamp(2, 4)`, `native/restfetch-hyper/src/client.rs:201`).

### DOC-14: Requirement That All Built-in Response Deserializers Check `Content-Type` vs. `PlainText` 204 Semantics
- **Resolution**: **Out-of-sync documentation** (design doc synchronized in commit `6b4e278`). `PlainText` is designed for arbitrary text or headerless responses, intentionally skips strict `Content-Type` validation, and returns `string.Empty` on 204/304/empty bodies; this exception was previously missing from the design doc and has now been added.
- `docs/en-us/HTTP-Client-Design.md:1511` required that "all built-in deserializers must check the `Content-Type` header," whereas `ResponseBodyDeserializer.PlainText` does not validate `Content-Type` and returns `string.Empty` rather than `null` on `204/304/ContentLength==0` (unlike `Json`/`JsonNode`/`JsonDocument`, which return `null`).

---

## Part 2: Code Implementation Defects and Semantic Deviations

---

### P0 — Critical Defects (Correctness / Concurrent Memory Safety / Crashes / Compilation Failures)

#### ISSUE-01: `Task<Stream>` / `Task<TResponse>` Fails to Reset `__effectiveCt` After Disposing `__totalCts`, Completely Breaking Caller Cancellation Propagation
- **Location**: [`src/RestFetch.SourceGenerator/MethodEmitter.cs:90-112`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L90-L112)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:1844`, `docs/en-us/adr/0006-total-timeout-at-entry.md:23` (once connection/headers succeed, dispose the total-timeout timer so subsequent phases are controlled solely by the caller's `CancellationToken`).
- **Root Cause**:
  At method entry (`:363`), `__effectiveCt` is assigned `__totalCts.Token`. For `Task<Stream>` and `Task<TResponse>`, once response headers arrive, line 92 executes `__totalCts.Dispose(); __totalCts = null; __hasTotalTimeout = false;`, **without resetting `__effectiveCt` back to `callerCt`**.  
  `__totalCts.Dispose()` unregisters the link with `callerCt`, meaning the subsequent `ExceptionFactory` (`:97`), `ResponseBodyDeserializer.Stream.Parse` (`:109`), and `OnSuccess` (`:105, :110`) receive an `__effectiveCt` that **can never observe caller cancellation** (and accessing `token.WaitHandle` throws `ObjectDisposedException`).
- **Repro Test**: `AuditReproTests.Issue01TaskStreamWithTotalTimeoutPreservesCallerCancellationAfterHeaders` (observed `ObservedCancelled == false`).
- **Recommended Fix**: At line 92, when disposing `__totalCts`, also assign `__effectiveCt = <callerCt>;`.

#### ISSUE-04: `RequestBodySerializer` and `ResponseBodyDeserializer` Overwrite User `[JsonSourceGenerationOptions]` with `DefaultAotOptions` When No Global Options Are Configured
- **Resolution**: **Out-of-sync documentation (finalized as Form 1) + removed `#if DEBUG` indentation divergence + added `MakeReadOnly()` in native transports** (commits `c7ac76b` / `564f03f` / `d147a6b` / `c05f48b` / `ace5abf`). Review confirmed the "bare `JsonSerializerContext` as pure metadata provider (`IJsonTypeInfoResolver`)" model, where all naming/encoding/converter options are controlled uniformly by runtime `SerializerOptions`/`DeserializerOptions` or built-in `DefaultAotOptions`; the design doc, `API.md`, and `[Body]`/`[Response]` XML comments were updated, `#if DEBUG WriteIndented = true` was removed from `RequestBodySerializer.DefaultAotOptions`, and read-only freezing plus cache reuse were added to `HyperHandlers`/`ImpersonateHandlers`.
- **Locations**:
  - [`src/RestFetch.Core/RequestBodySerializer.cs:60-66`](../../src/RestFetch.Core/RequestBodySerializer.cs#L60-L66)
  - [`src/RestFetch.Core/ResponseBodyDeserializer.cs:77-83`](../../src/RestFetch.Core/ResponseBodyDeserializer.cs#L77-L83)
  - [`src/RestFetch.Core/JsonOptionsCache.cs:13-28, 49-58`](../../src/RestFetch.Core/JsonOptionsCache.cs#L13-L58)
  - [`src/RestFetch.Transport.Hyper/HyperHandlers.cs:68-114`](../../src/RestFetch.Transport.Hyper/HyperHandlers.cs#L68-L114) (deserialization side affected identically, and `Combine` lacked `MakeReadOnly()`)
  - [`src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs:66-112`](../../src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs#L66-L112)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:600, 1439-1444` explicitly required: "**When no global `SerializerOptions`/`DeserializerOptions` are configured, directly reuse `jsonContext.Options` (zero allocation, respecting `[JsonSourceGenerationOptions]`)**."
- **Root Cause**:
  When `jsonContext is not null` and `userOptions is null`, the code did not return `jsonContext.Options`; instead, it called `JsonOptionsCache.GetForDefaultSerializer/Deserializer(jsonContext)`, which cloned `DefaultAotOptions` (hardcoding `CamelCase`, `WhenWritingNull`, `IncludeFields = true`, 12 `EmptyString*Converter` instances, and `#if DEBUG WriteIndented = true`), completely overwriting the `[JsonSourceGenerationOptions]` on the user's `JsonSerializerContext` (such as `SnakeCaseLower` or `DefaultIgnoreCondition.Never`).  
  Moreover, `#if DEBUG WriteIndented = true` (`RequestBodySerializer.cs:26-28`) caused request JSON byte streams to differ between Debug and Release builds, posing a hazard for callers signing raw request body bytes.
- **Repro Test**: `AuditReproTests.Issue04JsonContextSourceGenerationOptionsPreservedWhenNoGlobalOptions` (observed `JsonException: missing required properties including: 'firstName', 'optionalTag'`, failing to deserialize with `SnakeCaseLower`).
- **Recommended Fix**: When `userOptions is null` and `jsonContext is not null`, directly return `jsonContext.Options` (or if reconciling default options with `jsonContext`, explicitly define whether user `JsonSourceGenerationOptions` are preserved and align documentation).

#### ISSUE-07: `[Retry(0)]` Is Not Translated to `Ignore = true`, Crashing with Polly `ValidationException` During `Build()`
- **Locations**:
  - [`src/RestFetch.SourceGenerator/ModelExtractor.cs:1814-1816, 1830-1832`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1814-L1832)
  - [`src/RestFetch.Core/ResilienceHelper.cs:103-146`](../../src/RestFetch.Core/ResilienceHelper.cs#L103-L146)
- **Specification Reference**: `docs/en-us/IMPLEMENTATION-CHECKLIST.md:238, 318` (Polly 8.x rejects `MaxRetryAttempts = 0`, so `[Retry(0)]` should be translated to `Ignore = true`; at runtime, `MaxRetryAttempts < 1`, `Delay < 0`, and `MaxDelay < Delay` should be validated in `Build()` by throwing `ArgumentOutOfRangeException`).
- **Root Cause**: `ParseRetryAttribute` preserved `ctorMax == 0` as `MaxRetryAttempts = 0, Ignore = false` and passed it straight to Polly's `AddRetry`, causing `Build()` to throw `ValidationException: The field MaxRetryAttempts must be between 1 and 2147483647`. In addition, `ResilienceHelper` did not validate negative `Delay`/`MaxDelay` (negative `MaxDelay` was silently treated as unbounded).
- **Repro Test**: `AuditReproTests.Issue07RetryZeroAttributeDisablesRetryWithoutValidationException` (observed `ValidationException`).

#### ISSUE-08: Method-Level `[Retry]` and Runtime `AddRetry`/`AddRetryFor` Incorrectly Merge Inherited Class-Level `Predicate` and `OnRetry`
- **Locations**:
  - [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:300-305`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L300-L305)
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:444-446`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L444-L446)
  - [`src/RestFetch.Core/ResilienceHelper.cs:115-117`](../../src/RestFetch.Core/ResilienceHelper.cs#L115-L117)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:1874-1875` ("override rather than merge"); `docs/en-us/IMPLEMENTATION-CHECKLIST.md:248-249` (when method-level `[Retry]` exists, do not inherit class-level `Predicate`/`OnRetry`; when runtime configuration wins, do not fall back to compile-time `Predicate`/`OnRetry`).
- **Root Cause**:
  `effPred = m.MethodRetry?.PredicateTypeName ?? group.ClassRetry?.PredicateTypeName ?? ...` unconditionally fell back to class-level `Predicate`/`OnRetry`. Even when a method declared `[Retry(1, Delay = 0)]` or runtime code called `AddRetryFor("X", new RetryOptions<...>(MaxRetryAttempts: 1))`, the generated generic type arguments still passed the class-level `Predicate`/`OnRetry` into `BuildMethodPipeline` and the pre-flight `ValidateHttpMethod`/`ValidateRequestBody`.
- **Repro Test**: `AuditReproTests.Issue08MethodAndRuntimeRetryOverridesClassPredicateInsteadOfMerging` (observed 400 BadRequest still retried by class-level `AuditAlwaysRetryPredicate`, `Actual: 2, Expected: 1`).

#### ISSUE-09: Intermediate Resources from Failed Attempts Are Not Disposed Before Backoff Delay (Violates ADR-0002)
- **Locations**:
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:531-558`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L531-L558)
  - [`src/RestFetch.Core/ResilienceHelper.cs:144`](../../src/RestFetch.Core/ResilienceHelper.cs#L144)
- **Specification Reference**: `docs/en-us/adr/0002-resource-ownership-split-by-lifetime.md`, `docs/en-us/HTTP-Client-Design.md:566, 2029-2030` (intermediate resources from a failed attempt—such as `Stream`/`HttpContent` created by `IStreamFactory` or `FileInfo`—must be disposed and `Reset()` **after `IOnRetry` and before the backoff delay**, preventing locked file handles during backoff).
- **Root Cause**:
  When an attempt returned a retryable HTTP response (e.g., `503` / `429` + `Retry-After: 30`), the lambda exited normally via `return __attemptResp;` without entering `catch`, and the `OnRetry` wrapper did not call `__attemptRm.Reset()`. As a result, `__attemptRm.Reset()` only ran after the backoff completed and the next attempt entered `if (__attemptNum++ > 0)`, leaving all attempt-scoped handles undisposed throughout the entire backoff window.
- **Repro Test**: `AuditReproTests.Issue09AttemptScopeResourcesDisposedBeforeBackoffDelay` (observed that 50 ms into a 200 ms backoff window, the `Stream` from attempt #1 was still not disposed).

#### ISSUE-11: `IsFormCollectionType` Misroutes `Dictionary<string, string>` / `Dictionary<string, string?>` to `Form`, Sending Form Data for JSON Requests and Triggering `CS8620` Compilation Failure
- **Location**: [`src/RestFetch.SourceGenerator/ModelExtractor.cs:1488-1490, 2250-2261`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1488-L1490)
- **Specification Reference**: `API.md:405` (`RequestBodySerializer.Form` requires explicit specification); moreover, OpenAPI `additionalProperties: { type: string }` generates JSON body signatures of `[Body(JsonContext = ...)] Dictionary<string, string>`.
- **Root Cause**:
  1. `IsFormCollectionType` matched every type implementing `IEnumerable<KeyValuePair<string, string>>` (including `Dictionary<string, string>`, `Dictionary<string, string?>`, `IReadOnlyDictionary<string, string>`, etc.), forcing requests to be sent as `application/x-www-form-urlencoded` even when `JsonContext` was explicitly specified;
  2. Worse still, `RequestBodySerializer.Form.Serialize` accepts `IEnumerable<KeyValuePair<string, string?>>?`, and `KeyValuePair<string, string>` is not covariant with `KeyValuePair<string, string?>`, causing generated code for `Dictionary<string, string>` to emit `CS8620` (which fails compilation directly under `TreatWarningsAsErrors`).
- **Repro Tests**:
  - `AuditReproTests.Issue11aBodyNullableDictionaryWithJsonContextSerializesAsJsonNotForm` (observed `Actual: "application/x-www-form-urlencoded"`);
  - `AuditReproTests.Issue11bBodyNonNullableDictionaryStringStringCompilesWithoutCS8620` (observed two `CS8620` diagnostics in generated code).

#### ISSUE-18g: Generated Code Fails to Compile with `CS1061` on the `[Query]` Appender Path in Projects Without `<ImplicitUsings>`
- **Location**: [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:624`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L624)
- **Specification Reference**: `AGENTS.md` & `docs/en-us/HTTP-Client-Design.md:2087` (generated files contain no `using` directives; all non-primitive types and extension calls must be fully qualified or `using`-free).
- **Root Cause**: Generated code emitted `"id".AsSpan()`, where `MemoryExtensions.AsSpan` is an extension method in the `System` namespace. When a user project disables `ImplicitUsings`, the generated `.g.cs` has no `using System;`, causing the compiler to fail with `CS1061: 'string' does not contain a definition for 'AsSpan'`.
- **Repro Test**: `AuditReproTests.Issue18gQueryAppenderWithoutImplicitUsingsCompilesWithoutCS1061` (observed `CS1061`).
- **Recommended Fix**: Change to `global::System.MemoryExtensions.AsSpan(...)` or pass the string literal directly (C# 11+ implicitly converts `string` to `ReadOnlySpan<char>`).

#### ISSUE-24 (Code Review — High-Risk Concurrency / Memory Safety): 4 FFI Lifetime and Exception-Boundary Hazards in Native `Hyper` and `Impersonate` Transports
- **Locations**:
  - [`src/RestFetch.Transport.Hyper/InflightOperationTable.cs:40-77, 97-138, 200-263`](../../src/RestFetch.Transport.Hyper/InflightOperationTable.cs#L40-L77)
  - [`src/RestFetch.Transport.Hyper/HyperProxy.cs:71-75, 206-220, 270-275`](../../src/RestFetch.Transport.Hyper/HyperProxy.cs#L206-L220)
  - [`src/RestFetch.Transport.Hyper/HyperResponse.cs:182-216`](../../src/RestFetch.Transport.Hyper/HyperResponse.cs#L182-L216)
  - [`native/restfetch-hyper/src/lib.rs:68-77`](../../native/restfetch-hyper/src/lib.rs#L68-L77)
  - (The isomorphic counterparts in `src/RestFetch.Transport.Impersonate/` and `native/restfetch-impersonate/` had the exact same defects)
- **Root Cause** (4 concrete defects):
  1. **Generation race between `AttachOpId` and `OnSendComplete` / `OnBodyReadComplete`**: Before `NativeMethods.Send` returns to C# and calls `slot.AttachOpId(opId)`, a Tokio worker thread could already execute `OnSendComplete` → `slot.ResetAndRecycle()` (`Generation++` and push to free stack) → reused by another concurrent request via `RentSendSlot`. Because `AttachOpId(opId)` **did not verify `Generation`**, it could write the old request's `opId` into the new request's slot, causing subsequent cancellations to kill the wrong request or drop cancellation.
  2. **Raw `nint _client` without reference counting causes Native Use-After-Free**: `HyperProxy.Dispose()` directly called `NativeMethods.ClientDestroy(h)` to `Box::from_raw` and free the Rust heap memory; if a concurrent thread had already obtained the handle via `GetNativeHandleOrThrow()` to invoke `NativeMethods.Send`/`BodyRead`, or a `CancellationToken` callback was reading `slot.ClientHandle` in `SendSlot.RequestCancel()` to call `NativeMethods.Cancel(client, opId)`, it would dereference freed Rust memory, causing UB / process crash. A `SafeHandle` (`DangerousAddRef`/`DangerousRelease`) must guard every native call.
  3. **Missing `try/catch` inside `[UnmanagedCallersOnly]` callbacks**: Line 252 of `OnSendComplete` called `new HyperResponse(ownerProxy, respPtr)`, whose constructor (`HyperResponse.cs:28`) throws `HyperTransportException` when `ResponseView != RfOk`. A managed exception escaping `[UnmanagedCallersOnly]` across a native stack frame triggers a fatal CLR crash (process abort).
  4. **`MemoryHandle` leak on exception path in `HyperResponse.ReadStreamChunkAsync`**: If `_owner.GetNativeHandleOrThrow()` (line 194) or `RentReadSlot` (line 195) threw an exception, the `MemoryHandle pinned` obtained from `buffer.Pin()` by the caller was not disposed in a `catch` block, permanently pinning managed memory.

---

### P1 — Core Functional Defects and Specification Deviations

#### ISSUE-02: Dynamic Header Collection `[Header] IEnumerable<KeyValuePair<string, string>>` Drops Duplicate Multi-Value Headers
- **Location**: [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:746-755`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L746-L755)
- **Root Cause**: Generated code called `__headers.Set(__hk, __hv)` for each item in the collection. When the collection itself contained multiple entries with the same header name (e.g., `[("X-Tag","a"), ("X-Tag","b")]`), later entries overwrote earlier ones instead of preserving multiple values from the collection while overriding static headers.
- **Repro Test**: `AuditReproTests.Issue02DynamicHeaderCollectionPreservesMultiValueHeaders` (observed only 1 value received instead of 2).

#### ISSUE-03: `[BaseAddress("")]` Crashes on Construction and Static Routes Bypass `EnsureBaseAddress` Validation
- **Locations**:
  - [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:419-421, 445-451, 516-535`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L516-L535)
  - [`src/RestFetch.Common/HttpClientProxy.cs:17-28`](../../src/RestFetch.Common/HttpClientProxy.cs#L17-L28)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:202-207` explicitly permits `[BaseAddress("")]` (for runtime override).
- **Root Cause**:
  1. The parameterless `Create()` generated `HttpClientProxy.Create(CompileTimeBaseAddress)`, passing `""` into `new Uri("", ...)`, which immediately threw `UriFormatException`;
  2. The static-route fast path (`ApiGroupScaffoldingEmitter.cs:516-535`) directly concatenated and returned a relative path `"/ping"` when `m.MethodBaseAddress == ""`, `group.ClassBaseAddress == ""`, or `Client.BaseAddress == ""`, completely skipping `ThrowHelper.EnsureBaseAddress` validation (whereas the placeholder/query path at line 546 validated it).
- **Repro Tests**: `AuditReproTests.Issue03aEmptyBaseAddressAttributeCreateDoesNotThrowUriFormatException` (threw `UriFormatException`) and `AuditReproTests.Issue03bEmptyBaseAddressWithStaticRouteEnforcesEnsureBaseAddress` (did not throw `InvalidOperationException`).

#### ISSUE-05: `JsonBody<T>` and Native Transport JSON Serialization Ignore `JsonWriterOptions` Such as `Encoder` and `WriteIndented`
- **Locations**:
  - [`src/RestFetch.Core/JsonBody.cs:92, 108`](../../src/RestFetch.Core/JsonBody.cs#L92)
  - [`src/RestFetch.Transport.Hyper/HyperHandlers.cs:289, 302`](../../src/RestFetch.Transport.Hyper/HyperHandlers.cs#L289)
  - [`src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs:286, 299`](../../src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs#L286)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:596-600`, `docs/en-us/OpenApi-Edge-Cases-and-Pitfalls.md:107`.
- **Root Cause**: `new Utf8JsonWriter(BufferWriter)` always used default `JsonWriterOptions`, failing to forward `options.Encoder`, `options.WriteIndented`, `options.MaxDepth`, `options.IndentCharacter`, `options.IndentSize`, and `options.NewLine`. This escaped CJK characters as `\uXXXX` and broke `WriteIndented = true`.  
  Additionally, after `JsonBody<T>.Dispose()`, `_buffer` was set to `null` while `_serialized` remained `true` and `_written > 0`; a mistaken second call to `Create()` threw `ArgumentOutOfRangeException` instead of `ObjectDisposedException`.
- **Repro Test**: `AuditReproTests.Issue05JsonBodyRespectsEncoderAndWriteIndentedOptions` (observed `"\u4E2D\u6587\u54..."` with no indentation/newlines).

#### ISSUE-06: `HttpClientProxy.SendAsync` Omits `msg.Headers.Remove(header.Key)` Before Writing Request Headers
- **Location**: [`src/RestFetch.Common/HttpClientProxy.cs:75-93`](../../src/RestFetch.Common/HttpClientProxy.cs#L75-L93)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:867-875`.
- **Root Cause**: The code checked `header.IsOverride` and called `Remove` only when falling back to `msg.Content.Headers` (`:82-84`), omitting `if (header.IsOverride) msg.Headers.Remove(header.Key);` for `msg.Headers` at line 77. Consequently, if `HeaderCollection` already contained an earlier entry with the same key (e.g., via `Add`), a subsequent `IsOverride = true` entry appended a multi-value header instead of overriding it.
- **Repro Test**: `AuditReproTests.Issue06HttpClientProxyOverrideHeaderReplacesExistingRequestHeader` (observed `Actual: ["first", "second"]`, `Expected: ["second"]`).

#### ISSUE-10: `AttemptTimeout` Exception Wrapping Does Not Cover Body Conversion, `BeforeSend`, or `AfterResponse`
- **Location**: [`src/RestFetch.SourceGenerator/MethodEmitter.cs:624-756`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L624-L756)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:1843` (`AttemptTimeout` covers a single retry attempt unit: body conversion → `BeforeSend` → `SendAsync` → `AfterResponse`).
- **Root Cause**: Although `__attemptCt` was passed to all four stages, `catch (OperationCanceledException) when (__attemptCts.IsCancellationRequested && !ctVar.IsCancellationRequested)` wrapped only `Client.SendAsync` at lines 718–736. If `AttemptTimeout` fired during `BeforeSend`, `IStreamFactory.CreateAsync`, `Serialize`, or `AfterResponse`, the caller received a misleading `TaskCanceledException` instead of `RestFetchTimeoutException { IsAttemptTimeout: true }`.
- **Repro Test**: `AuditReproTests.Issue10AttemptTimeoutDuringBeforeSendThrowsRestFetchTimeoutException` (observed `TaskCanceledException`).

#### ISSUE-12: `EmptyStringTo*Converter` Silently Swallows Arbitrary Invalid Tokens and Fails to Advance `Utf8JsonReader` on Objects/Arrays
- **Location**: [`src/RestFetch.Core/EmptyStringConverters.cs:6-152`](../../src/RestFetch.Core/EmptyStringConverters.cs#L6-L152)
- **Specification Reference**: `API.md:432-433` (leniently deserializes only empty strings `""` as `null`).
- **Root Cause**: `Read` was implemented as `reader.TokenType is JsonTokenType.Number ? reader.GetInt32() : null` (and `True/False => ...; _ => null` for booleans). Non-empty invalid strings such as `"not-a-number"` silently returned `null` instead of throwing `JsonException`; when encountering `{...}` or `[...]`, it did not call `reader.Skip()`, corrupting subsequent reader state.
- **Repro Test**: `AuditReproTests.Issue12EmptyStringToIntConverterThrowsOnInvalidNonEmptyStringAndObject` (observed `"not-a-number"` returning `null` without throwing).

#### ISSUE-13: `SseEventParser` Throws `ArgumentOutOfRangeException` on Oversized `retry:` Millisecond Values, Aborting the SSE Stream
- **Location**: [`src/RestFetch.WebUtilities/SseEventParser.cs:421-423, 484-486, 598-650`](../../src/RestFetch.WebUtilities/SseEventParser.cs#L421-L423)
- **Root Cause**: `TryParseAsciiMilliseconds*` allowed values up to `long.MaxValue` ($\approx 9.22 \times 10^{18}$), whereas `TimeSpan.FromMilliseconds(long)` only accepts values up to roughly `long.MaxValue / 10_000` ($\approx 9.22 \times 10^{14}$). A server sending a 16–19 digit `retry:` field directly threw `ArgumentOutOfRangeException`, bypassing `OnSseEventError` and tearing down the stream.
- **Repro Test**: `AuditReproTests.Issue13SseEventParserOversizedRetryFieldDoesNotThrowOverflowException` (observed `ArgumentOutOfRangeException: TimeSpan overflowed`).

#### ISSUE-14: `SseEvent` / `SseEvent<T>` Equality Omits `Retry`, `default(SseEvent).ToString()` Throws `NullReferenceException`, and Implicit Conversion Is Missing
- **Location**: [`src/RestFetch.WebUtilities/SseEvent.cs:37, 40, 71, 78, 81`](../../src/RestFetch.WebUtilities/SseEvent.cs#L37-L81)
- **Root Cause**:
  1. `GetHashCode()` and `operator ==` only compared `(Data, Id, Event)`, omitting the public `Retry` field;
  2. Non-generic `SseEvent.ToString()` was written as `Data.ToString()`, throwing `NullReferenceException` when called on `default(SseEvent)` (`Data == null`);
  3. The `SseEvent<string>` → `SseEvent` implicit conversion documented in `docs/en-us/IMPLEMENTATION-CHECKLIST.md:302, 473` did not exist in the source code.
- **Repro Test**: `AuditReproTests.Issue14SseEventEqualityIncludesRetryAndDefaultToStringDoesNotThrow`.

#### ISSUE-15: Synchronous Throw in `ParseSseEventJson<T>` Executes Outside Generated `try/catch`, Bypassing `IOnError` Hook
- **Locations**:
  - [`src/RestFetch.Core/ResponseBodyDeserializer.cs:403-433`](../../src/RestFetch.Core/ResponseBodyDeserializer.cs#L403-L433) (and `HyperResponseDeserializer.cs:356-382`, `ImpersonateResponseDeserializer.cs`)
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:244-247`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L244-L247)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:1255, 1576` (all exceptions during a request must route through `IOnError`).
- **Root Cause**: `ParseSseEventJson<T>` is a non-`async` method that synchronously calls `EnsureEventStream(resp)` and `ReadAsStreamAsync` upon invocation; however, generated code at lines 244–246 invoked `EmitStreamingDeserializerCall(...).GetAsyncEnumerator(__streamCt)` outside the `try/catch` block. On a non-`text/event-stream` response (or a custom streaming deserializer throwing synchronously), the exception completely bypassed `IOnError` while `__failed` remained `false` (furthermore, in the `streamTask.IsCompletedSuccessfully` branch, an opened `Stream` would leak if the caller never iterated).
- **Repro Test**: `AuditReproTests.Issue15SseEventJsonWrongContentTypeInvokesOnErrorHook` (observed `OnError` was not invoked).

#### ISSUE-16: `IObservable<T>` Drops Method-Level `CancellationToken`, and `AsyncEnumerableObservable<T>` Has CTS Leaks and Concurrent `Dispose` Races
- **Locations**:
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:138-146`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L138-L146)
  - [`src/RestFetch.Common/ResponseStream.cs:133-182`](../../src/RestFetch.Common/ResponseStream.cs#L133-L182)
- **Root Cause**:
  1. When emitting `AsyncEnumerableObservable<T>`, `MethodEmitter` did not pass or link the method signature's `callerCt` (unlike `SingleUseAsyncEnumerable<T>`), so cancelling the caller's `ct` could never cancel the underlying request;
  2. `AsyncEnumerableObservable<T>.PumpAsync` lacked a `finally` block to dispose `cts` (leaking `cts` permanently on normal/faulted completion if the subscriber never called `Dispose`); meanwhile `Subscription.Dispose()` immediately called `_cts.Dispose()` right after `_cts.Cancel()`, racing with `PumpAsync` using `token` and risking `ObjectDisposedException`.
- **Repro Test**: `AuditReproTests.Issue16ObservableMethodRespectsMethodCancellationToken` (observed the underlying request was not cancelled within 300 ms after cancelling `ct`, timing out).

#### ISSUE-17: `RestFetch.Extensions` Drops `CompletionOption`, `HttpClientProxyCommonOptions` Cannot Be Instantiated Externally, and `AnyKey` Was Reintroduced
- **Locations**:
  - [`src/RestFetch.Extensions/RestFetchServiceCollectionExtensions.cs:24-37, 197-203`](../../src/RestFetch.Extensions/RestFetchServiceCollectionExtensions.cs#L24-L37)
  - [`src/RestFetch.Common/HttpClientProxyOptions.cs:8-12`](../../src/RestFetch.Common/HttpClientProxyOptions.cs#L8-L12)
- **Root Cause**:
  1. `CreateHttpClientProxy` forwarded only `SerializerOptions` and `DeserializerOptions`, omitting `CompletionOption`;
  2. `HttpClientProxyOptions.HttpClientProxyCommonOptions` was a closed/non-constructible class externally, making it impossible for callers of `AddRestFetchApi(..., HttpClientProxyCommonOptions? options)` to construct an argument cleanly without faking a meaningless `HttpClientProxyFactoryOptions(() => null!)`;
  3. `TryAddDefaultHttpClientProxyService` used `KeyedService.AnyKey`, causing `AddRestFetchApiWithProxy` with a misspelled `proxyKey` to silently fall back instead of throwing.
- **Repro Test**: `AuditReproTests.Issue17DiCompletionOptionIsForwardedToHttpClientProxy` (observed `Expected: ResponseContentRead, Actual: ResponseHeadersRead`).

#### ISSUE-19: `Hyper` and `Impersonate` Default Transport Handlers Lack Hook Exception Isolation, `Retry-After` Wiring, and `JsonBody<T>`/`FileInfo` Support
- **Locations**:
  - [`src/RestFetch.Transport.Hyper/HyperHandlers.cs:164-284`](../../src/RestFetch.Transport.Hyper/HyperHandlers.cs#L164-L284)
  - [`src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs:162-282`](../../src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs#L162-L282)
  - [`src/RestFetch.Core/ResilienceHelper.cs:118-121`](../../src/RestFetch.Core/ResilienceHelper.cs#L118-L121)
- **Root Cause**:
  1. `CreateShouldHandle` in `HyperRetryPredicate` and `ImpersonateRetryPredicate` did not check `state.InTransport` via `ResilienceHelper.AttemptStateKey`, causing `HttpRequestException`/`TimeoutException` thrown from `BeforeSend`/`AfterResponse`/serializers to be erroneously retried;
  2. `ResilienceHelper.cs:118-121` hardcoded `ExtractHttpRetryAfter` only for `HttpResponseMessage` and never wired `ExtractRetryAfter` for `HyperResponse`/`ImpersonateResponse` (leaving both as dead code), violating ADR-0005 and `API.md:674`;
  3. `HyperRequestBodySerializer` / `ImpersonateRequestBodySerializer` did not handle `JsonBody<T>` or `FileInfo`/`RestFetchFileInfo` (falling through to POCO JSON serialization and sending invalid payloads such as `{}`).
- **Repro Tests**:
  - `AuditReproTests.Issue19aHyperRetryPredicateIsolatesNonTransportHookException` (observed returning `true` even when `InTransport == false`);
  - `AuditReproTests.Issue19bHyperTransportRetryAfterExceedingMaxDelayAbortsRetry` (observed `503 + Retry-After: 10` with `MaxDelay = 1` still issuing 3 requests instead of 1).

#### ISSUE-20: When Returning a Raw `HttpResponseMessage`, `HttpRequestMessage` and `HttpContent` Are Prematurely Disposed Before Method Return
- **Locations**:
  - [`src/RestFetch.Common/HttpClientProxy.cs:67`](../../src/RestFetch.Common/HttpClientProxy.cs#L67)
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:104-107, 517, 672-677`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L104-L107)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:1629` ("When the return type is `HttpResponseMessage`, the request's `HttpContent` and `HttpRequestMessage` must not be disposed within the request lifecycle, because the caller may access the associated `HttpRequestMessage` and `HttpContent` through `HttpResponseMessage`").
- **Root Cause**: `HttpClientProxy` unconditionally registered `HttpRequestMessage` with `resourceManager`, and generated code also registered `HttpContent` with `resourceManager`, while `RawResponse` only called `__resourceManager.Absolve(__resp);` before returning without absolving the associated request and request body, causing `finally` to dispose them.
- **Repro Test**: `AuditReproTests.Issue20RawResponseRequestMessageContentRemainsAccessibleAfterReturn` (observed `ObjectDisposedException: 'System.Net.Http.StringContent'`).

#### ISSUE-21: Calling `Add*` and `Build()` After `Dispose()` Can Resurrect `_config`
- **Location**: [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:173-179, 242-247, 423-428`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L173-L179)
- **Root Cause**: `Dispose()` sets `_disposed = 1` and nulls out `_config`. However, both `EnsureMutable()` and `Build()` checked only `_config is not null` **without checking `_disposed != 0`**, allowing a disposed instance to accept further `AddRetry(...)` calls or even re-run `Build()` to repopulate `_config`.
- **Repro Test**: `AuditReproTests.Issue21DisposedApiGroupRejectsAddRetryAndBuild` (observed no `ObjectDisposedException`).

#### ISSUE-23: Unconstrained Generic Return Type `Task<T>` Skips Non-Null Validation on `204/null`
- **Location**: [`src/RestFetch.SourceGenerator/ModelExtractor.cs:1654, 1688, 1710`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1710)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:1366-1369`.
- **Root Cause**: In Roslyn's symbol model, an unconstrained generic type parameter `T` has `IsReferenceType == false` (and `IsValueType == false`). `NeedsNullCheck` checked only `nonNullInner.IsReferenceType`, so `Task<T> Get<T>()` omitted the non-null check; when instantiated with a reference type (e.g., `Get<TestUser>()`) and receiving `204`, it returned `null`, violating non-null type safety.
- **Repro Test**: `AuditReproTests.Issue23UnconstrainedGenericNonNullReturnThrowsReturnTypeExceptionOn204` (observed no `ReturnTypeException`).

#### ISSUE-25 (Code Review): Runtime Policy Configurations and Validations Are Silently Dropped for Custom `TResponse` Without a Compile-Time `Predicate`
- **Locations**:
  - [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:342-347`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L342-L347)
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:456-481`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L456-L481)
- **Root Cause**: When using a custom `TResponse` (without `[TransportDefaults(RetryPredicate = ...)]` and without compile-time `[Retry(Predicate = ...)]`), `effPred` is `null`:
  1. The `else` branch in `EmitBuildMethod` simply wrote `__pipelines[idx] = __mPipe;`, silently dropping runtime `AddRetry(RetryStrategyOptions<TResponse>)`, `AddTimeout(TimeoutStrategyOptions)`, and `AddRetry(new RetryOptions<TResponse>(CreateShouldHandle: ...))`, while completely skipping the mutual-exclusion check between custom pipelines and Timeout;
  2. `MethodEmitter` wrapped runtime `ValidateHttpMethod`/`ValidateRequestBody` delegate calls inside `if (effPred is not null)`, preventing runtime custom validation delegates from executing as well.

---

### P2 — Source Generator Diagnostic Gaps, Edge-Case Code Generation, and Minor Issues

#### ISSUE-18a: Duplicate Same-Kind Attributes on the Same Parameter Emit Invalid C# Code Instead of a Generator Diagnostic
- **Location**: [`src/RestFetch.SourceGenerator/ModelExtractor.cs:894-929`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L894-L929)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:248, 290, 318, 398, 493, 689`.
- **Root Cause**: The extractor did not detect multiple `[Header]` or `[Metadata]` attributes on the same parameter, nor combinations like `[Query]`+`[Query<T>]` or `[Param]`+`[Param<T>]`. Duplicate `[Header]`/`[Metadata]` generated duplicate helper parameter names triggering `CS0100`, while duplicate `[Query]` generated duplicate local variables `__qv_i`/`__qs_i` triggering `CS0128`.
- **Repro Test**: `AuditReproTests.Issue18aDuplicateHeaderAttributeOnSameParameterReportsGeneratorErrorInsteadOfCS0100` (observed 0 generator diagnostics and downstream `CS0100`).

#### ISSUE-18b: Multiple `HttpMethodAttribute` or Both `[Response]`+`[Response<T>]` on the Same Method Are Silently Accepted
- **Location**: [`src/RestFetch.SourceGenerator/ModelExtractor.cs:862-865, 1930-1939`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1930-L1939)
- **Specification Reference**: `docs/en-us/HTTP-Client-Design.md:235, 1528`.
- **Root Cause**: `FindHttpMethodAttribute` returned the first match and silently ignored subsequent ones (e.g., `[Get("/a")][Post("/b")]`); `[Response]` and `[Response<T>]` are base/derived classes (`AllowMultiple = false` does not make them mutually exclusive), and line 864 (`responseAttr = attr;`) silently overwrote the earlier attribute.
- **Repro Test**: `AuditReproTests.Issue18bMultipleHttpMethodAttributesOnSameMethodReportsGeneratorError` (observed 0 generator diagnostics).

#### ISSUE-18c: Missing Compile-Time Timeout Range Diagnostics and Missing `RF0027` for Overloads Under Class-Level `[Retry]`/`[Timeout]`
- **Location**: [`src/RestFetch.SourceGenerator/ModelExtractor.cs:980-983, 1904-1928`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L980-L983)
- **Specification Reference**: `docs/en-us/IMPLEMENTATION-CHECKLIST.md:48-49` (`AttemptTimeout > TotalTimeout` reports a compile Error; `AttemptTimeout * (MaxRetryAttempts + 1) > TotalTimeout` reports a Warning).
- **Root Cause**: Neither timeout diagnostic was implemented; furthermore, `RF0027` checked only `methodRetry`/`methodTimeout`, ignoring class-level `classConfig.Retry`/`classConfig.Timeout`.
- **Repro Test**: `AuditReproTests.Issue18cAttemptTimeoutGreaterThanTotalTimeoutReportsCompileError` (observed 0 generator diagnostics).

#### ISSUE-18d: Formatting Defects in `partial interface` Parameter Defaults and Static `[Metadata]` Constants
- **Location**: [`src/RestFetch.SourceGenerator/ModelExtractor.cs:2329-2364`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L2329-L2364)
- **Root Cause**:
  1. `FormatParameterDefault` omitted `f`/`m` literal suffixes for `float`/`decimal` (generating `float ratio = 1.5` → `CS1750`) and omitted enum casts for `enum` defaults (generating `MyEnum e = 1` → `CS0266`);
  2. `FormatTypedConstant` fell into `_ => "null"` for enums, `byte`/`sbyte`/`short`/`ushort`/`uint`/`ulong`, and array values in static `[Metadata("k", val)]`, silently losing metadata values.
- **Repro Test**: `AuditReproTests.Issue18dPartialInterfaceDefaultEnumAndFloatParameterCompilesCleanly` (observed `CS1750` in generated code).

#### ISSUE-18e: Case Mismatch Between Default `[Param] bool` and `[Param<ParamSerializer>] bool`, Plus Inconsistent URL Encoders
- **Locations**:
  - [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:563-590`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L563-L590)
  - [`src/RestFetch.WebUtilities/IQueryStringAppender.cs:38-61`](../../src/RestFetch.WebUtilities/IQueryStringAppender.cs#L38-L61)
  - [`src/RestFetch.Core/ParamSerializer.cs:109-112`](../../src/RestFetch.Core/ParamSerializer.cs#L109-L112)
- **Root Cause**:
  1. Default `[Param] bool` went through `QueryStringBuilderWriter.AppendFormatted` → `Convert.ToString(true)`, producing `"True"`, whereas `[Param<ParamSerializer>] bool` produced `"true"`;
  2. `[Param] string` used `Uri.EscapeDataString`, whereas non-string `[Param]` went through `AppendFormatted` → `UrlEncoder.Default.Encode`, which have slightly different encoding tables;
  3. When a custom `[Param<T>]` was combined with a member path `{user.Id}`, `ExtractParamRole` validated against `p.Type` (`User`) while generated code passed `user.Id` (`int`), causing a type mismatch (`CS1503`).
- **Repro Test**: `AuditReproTests.Issue18eParamBoolDefaultMatchesParamSerializerCase` (observed `Actual: ".../True"`, `Expected: ".../true"`).

#### ISSUE-18f: `[Query<T>]` Implementing Only a Nullable Value Type (e.g., `IAliasQueryStringSerializer<int?>`) Produces `CS0311`
- **Location**: [`src/RestFetch.SourceGenerator/ModelExtractor.cs:1245-1282`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1245-L1282)
- **Root Cause**: During validation, `ExtractQueryRole` accepted both `p.Type` (`int?`) and `nonNullParamType` (`int`), but when constructing `QueryParamSpec` it unconditionally set `ParamTypeName` to `nonNullParamType` (`int`). If a custom serializer only implemented `IAliasQueryStringSerializer<int?>`, validation succeeded yet emitted `Alias<MySer, int>(...)`, failing with `CS0311`.
- **Repro Test**: `AuditReproTests.Issue18fQuerySerializerImplementingOnlyNullableValueTypeCompilesCleanly` (observed `CS0311`).

#### ISSUE-22: Bodyless Method with Strongly-Typed `IBeforeSendHook<TCustom>` Fails to Report `RF0023` (and Base Class Hooks Are Missed)
- **Location**: [`src/RestFetch.SourceGenerator/ModelExtractor.cs:945-957, 2201-2209`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L945-L957)
- **Root Cause**: Line 945 (`&& bodySpec is not null`) skipped compatibility validation on methods without `[Body]`, yet generated code passed `HttpContent? __body = default;` to `BeforeSend`, triggering downstream `CS1503`; additionally, `FindAttributeInHierarchy` called by `FindEffectiveBeforeSendAttribute` traversed only `sym.Interfaces` and not `sym.BaseType`, missing inherited class hooks.
- **Repro Test**: `AuditReproTests.Issue22BeforeSendTypedHookOnBodylessMethodReportsRF0023InsteadOfCS1503` (observed no `RF0023` and downstream `CS1503`).

#### ISSUE-26 (Code Review Summary): Additional Edge-Case Defects, Resource Leaks, and Trimming/Performance Details
1. **Stream leak on exception in `RequestBodySerializer.StreamFactory`** ([`src/RestFetch.Core/RequestBodySerializer.cs:259-265`](../../src/RestFetch.Core/RequestBodySerializer.cs#L259-L265)): If `factory.ContentType` is malformed and `MediaTypeHeaderValue.Parse` throws `FormatException`, the newly created `stream` and `StreamContent` were not disposed in a `catch` block.
2. **`linkedCts` leak on synchronous exception in `SingleUseAsyncEnumerable<T>`** ([`src/RestFetch.Common/ResponseStream.cs:110-111`](../../src/RestFetch.Common/ResponseStream.cs#L110-L111)): If `_factory(linkedCts.Token)` or `.GetAsyncEnumerator(...)` threw synchronously, `linkedCts` was leaked.
3. **Unencoded `+` in scientific-notation floats in `QueryString.Appender`** ([`src/RestFetch.WebUtilities/QueryString.Appender.cs:48-58`](../../src/RestFetch.WebUtilities/QueryString.Appender.cs#L48-L58)): `double`/`float` values (e.g., `1e+20`) formatted via `TryFormat` as `"1E+20"` were passed directly to `AppendRaw`, leaving `+` unencoded instead of `%2B`, which most server-side query parsers decode as a space.
4. **Overly broad trimming preservation on `ResilienceHelper.BuildMethodPipeline`** ([`src/RestFetch.Core/ResilienceHelper.cs:59`](../../src/RestFetch.Core/ResilienceHelper.cs#L59)): The generic parameter `TResponse` carried `[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]`, forcing Native AOT/Trimming to preserve all reflection metadata on `HttpResponseMessage`/`HyperResponse`.
5. **Several edge-case validation omissions in `ModelExtractor`**:
   - Non-nullable value type with `[Body(TakeOwnershipOfArgument = true)]` emitted `__resourceManager.TakeOwnership(val)`, triggering downstream `CS0452` instead of `RF0010` (`MethodEmitter.cs:80`);
   - Non-`INamedTypeSymbol` types such as `[Body(JsonContext = typeof(int[]))]` or `[Response(JsonContext = typeof(int[]))]` were silently skipped without reporting `RF0019` (`ModelExtractor.cs:1373, 1545`);
   - `CheckMultiInterfaceConflicts` omitted `AllowAnyStatusCodeAttribute` (`ModelExtractor.cs:332-344`);
   - On `Task<Stream>`, if `OnSuccess` threw an exception, only `__resp` was disposed by `ResourceManager`; if `Stream.Parse` wrapped an independent stream resource, it was not automatically disposed (`MethodEmitter.cs:108-112`);
   - `HeaderSnapshot.SavedEntries` was an unused dead field, and storing `_savedBaseline` on the instance prevented nested snapshots (`HeaderCollection.cs:16, 171-198`);
   - `TryAddDefaultHyperTransport` / `TryAddDefaultImpersonateTransport` registered only `IHttpClientProxyService<T>` without also registering the concrete `HyperProxy`/`ImpersonateProxy` (inconsistent with `AddHyperTransport`).

---

## Revision and Verification Closure Log (2026-11-29)

| Batch | Commit(s) | Coverage |
|---|---|---|
| Documentation Sync | `6b4e278` | Aligned all out-of-sync documentation items (`DOC-01`–`DOC-14`) |
| Native Transport FFI & Handlers | `c7ac76b`, `564f03f` | `ISSUE-19a/b`, `ISSUE-24`, `ISSUE-26.5` (Hyper/Impersonate `SafeHandle`, slot locking & generation checks, FFI exception boundaries, `InTransport` isolation, `Retry-After`, DI registration alignment) |
| Core Runtime & WebUtilities | `d147a6b` | `ISSUE-03a`, `04` (removed `#if DEBUG` indentation), `05`, `06`, `12`–`17`, `26.1`–`26.3`, `26.5` (`HeaderSnapshot`) |
| Source Generator P0/P1 | `1844f72` | `ISSUE-01`, `02`, `03b`, `07`–`11`, `18g`, `20`, `21`, `23`, `25`, `26.5` (stream disposal on `OnSuccess` throw) |
| Source Generator P2 Diagnostics & Edge Cases | `47158fe` | `ISSUE-18a`–`18f`, `22`, `26.5` (added `RF0028`–`RF0030`, fixed `RetryExample.cs`) |
| Form 1 Docs & Regression Tests | `c05f48b`, `ace5abf` | Form 1 `JsonContext` contract docs/XML comments, `RF0028`–`RF0030` diagnostic docs, 32 `AuditReproTests` regression cases (Release/Debug **0 Warnings / 0 Errors**, full suite **150/150 Passed**) |

> Note: `ISSUE-26.4` (`[DynamicallyAccessedMembers(All)]` on `ResilienceHelper.BuildMethodPipeline<TResponse>`) was verified via builds to be strictly required by Polly v8's `AddRetry<TResult>` (`IL2091`), and was therefore retained as an upstream dependency constraint.

---

## Part 3: Round 2 Re-Audit Findings and Closure Log (2026-11-30)

A line-by-line review of the `6b4e278`–`7653fa1` fix commits confirmed that all 150/150 Round 1 regression tests passed, and raised the following 6 findings. Upon verification, **2 were confirmed as audit false positives (withdrawn)**, and the remaining **5 substantive defects and edge-case items were fixed and closed** (commits `272986d`, `1c50998`, `1bbe9dc`, `9d87546`).

### P0 — Critical Defects (Memory Leaks / FFI Concurrency Safety)

#### ISSUE-27: `TResponse` Returned by Failed Retry Attempts Is Never Disposed, and `__attemptResp` Leaks When `AfterResponse` Throws
- **Resolution**: **Fixed and verified** (commits `1bbe9dc`, `9d87546`; regression test `AuditReproTests.Issue27RetryDisposesFailedAttemptResponseAndAfterResponseThrowDisposesResponse`).
- **Locations**:
  - [`src/RestFetch.Core/ResilienceHelper.cs:137-148`](../../src/RestFetch.Core/ResilienceHelper.cs#L137-L148)
  - [`src/RestFetch.SourceGenerator/MethodEmitter.cs:611-642, 798-824`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L611-L642)
- **Root Cause**:
  1. `SendAsync` on `HttpClientProxy` / `HyperProxy` / `ImpersonateProxy` never registered the returned `TResponse` in `__attemptRm`; `MethodEmitter` only called `__resourceManager.TakeOwnership(__resp)` (`:641`) after `__pipeline.ExecuteAsync(...)` returned the final winning response.
  2. The `OnRetry` wrapper in `ResilienceHelper.cs:137-148` only called `state.AttemptResourceManager?.Reset(swallowExceptions: true)` in `finally`, **without calling `args.Outcome.Result?.Dispose()`**.
  3. On every status-code-triggered retry (e.g., `503` / `429` / `502`), the response from the failed attempt was never disposed: for `HttpResponseMessage`, this leaked the response stream and connection slot until GC; for `HyperResponse` / `ImpersonateResponse`—which have **no finalizer**—`Dispose()` is the only path calling `rf_*_response_free`, causing a **permanent native Rust heap memory leak** on every retry.
  4. Similarly, in `MethodEmitter.cs:798-824` (including the non-retry fast path), if the `AfterResponse` hook threw an exception, `__attemptResp` had not yet been handed off to `__resourceManager` and also leaked undisposed.

#### ISSUE-28 (Verified Audit False Positive — Withdrawn): `AttemptExecutionState.InTransport` Not Reset After `SendAsync` Throws
- **Verification Conclusion**: **Audit false positive, withdrawn (ID and regression test retained for traceability)**.  
  Inspecting [`src/RestFetch.SourceGenerator/MethodEmitter.cs:696-701`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L696-L701) confirmed that `EmitSingleAttemptBody` already resets `attemptStateVar.InTransport = false;` at entry prior to body serialization and `BeforeSend`; the Round 2 audit only inspected lines 790–811 and missed lines 696–701 at the start of the same method. `AuditReproTests.Issue28InTransportResetOnRetryPreventsBeforeSendExceptionRetry` added in commit `9d87546` passed without modifying production code.

#### ISSUE-29: `HyperResponse._handle` / `ImpersonateResponse._handle` Still Raw `nint`, Exposing Native UAF Under Concurrent Stream Reads and `Dispose()` (Plus FFI Callback Hardening)
- **Resolution**: **Fixed and verified** (commits `272986d`, `1c50998`). Introduced `HyperResponseHandle` / `ImpersonateResponseHandle` (`SafeHandle`) to guard `TryGetHeaderValue`, `SnapshotHeaders`, and `ReadStreamChunkAsync`; callbacks in both `InflightOperationTable.cs` files were updated to use non-blocking `ctReg.Unregister()` inside `try/finally` to guarantee `MemoryHandle` and slot reclamation.
- **Locations**:
  - [`src/RestFetch.Transport.Hyper/HyperResponse.cs:16, 189-215, 250-255`](../../src/RestFetch.Transport.Hyper/HyperResponse.cs#L189-L215)
  - [`src/RestFetch.Transport.Impersonate/ImpersonateResponse.cs:185-251`](../../src/RestFetch.Transport.Impersonate/ImpersonateResponse.cs#L185-L251)
  - [`src/RestFetch.Transport.Hyper/InflightOperationTable.cs:420-485`](../../src/RestFetch.Transport.Hyper/InflightOperationTable.cs#L420-L485) (and corresponding locations in `RestFetch.Transport.Impersonate/InflightOperationTable.cs`)
- **Root Cause**:
  1. While `HyperProxy._client` and `ImpersonateProxy._client` had been protected with `SafeHandle`, `HyperResponse._handle` and `ImpersonateResponse._handle` remained raw `nint`. `ReadStreamChunkAsync` read `handle` and passed it to `NativeMethods.BodyRead(rawClient, handle, ...)` (which dereferences `&*(resp_ptr as *const RfHyperResponse)` in Rust `lib.rs:218`); if another thread concurrently called `Dispose()` and ran `rf_*_response_free` (`Box::from_raw`), a native Use-After-Free would occur.
  2. `OnSendComplete` / `OnBodyReadComplete` in `InflightOperationTable` called `ctReg.Dispose()` on `[UnmanagedCallersOnly]` Tokio worker threads, which synchronously blocks waiting for any in-progress `RequestCancel` callback to finish; since `RequestCancel` already validates generation, switching to non-blocking `ctReg.Unregister()` is safer.
  3. `OnBodyReadComplete` placed `pinned.Dispose()`, `ctReg.Unregister()`, and `s_freeReadSlots.Push(slot)` after `Encoding.UTF8.GetString(...)` outside any `finally` block; if `GetString` threw, the pinned `MemoryHandle` and slot would leak (same for slot recycling in `OnSendComplete`).

---

### P1 — Cross-Transport Contract Divergence and Fix Regression

#### ISSUE-30: `HyperRequestBodySerializer` and `ImpersonateRequestBodySerializer` Still Auto-Route `Dictionary<string, string>` as Form
- **Resolution**: **Fixed and verified** (commits `272986d`, `1c50998`, `1bbe9dc`, `9d87546`; regression test `AuditReproTests.Issue30HyperAndImpersonateSerializeDictionaryAsJsonAndSupportExplicitForm`). Removed default auto-Form interception on both sides, added explicit `HyperRequestBodySerializer.Form` / `ImpersonateRequestBodySerializer.Form`, updated `API.md`, and cleaned up the residual `IsFormCollectionType` branch at `ModelExtractor.cs:1534`.
- **Locations**:
  - [`src/RestFetch.Transport.Hyper/HyperHandlers.cs:239-241`](../../src/RestFetch.Transport.Hyper/HyperHandlers.cs#L239-L241)
  - [`src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs:297-299`](../../src/RestFetch.Transport.Impersonate/ImpersonateHandlers.cs#L297-L299)
- **Root Cause**:
  - Round 1 (`DOC-05` + `ISSUE-11`) finalized removing automatic `Form` routing so that `[Body(JsonContext = ...)] Dictionary<string, string>` (including OpenAPI `additionalProperties: string`) is always sent as JSON.
  - `ModelExtractor.cs` had removed auto-Form routing for `HttpClientProxy`, yet the default body serializers in Hyper and Impersonate still kept `if (value is IEnumerable<KeyValuePair<string, string>> formPairs) return SerializeFormUrlEncoded(formPairs);` before the JSON branch.
  - Consequently, the exact same `[Body(JsonContext = ...)] Dictionary<string, string>` interface sent `application/json` under `HttpClientProxy` but was hijacked into `application/x-www-form-urlencoded` under `HyperProxy` / `ImpersonateProxy` (while `Dictionary<string, string?>` went through JSON, creating a double split across both transports and nullability).

#### ISSUE-31: Dynamic Header Collection Fix (`ISSUE-02`) Lost `IsOverride = true` Semantics, Failing to Override Existing Headers Such as `Content-Type`
- **Resolution**: **Fixed and verified** (commits `1bbe9dc`, `9d87546`; regression test `AuditReproTests.Issue31DynamicHeaderCollectionOverridesContentType`). Generated code was updated to call `__headers.Set(__hk, __hv)` for the first occurrence of each key and `__headers.Add(__hk, __hv)` for subsequent occurrences of the same key.
- **Location**: [`src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs:825-832`](../../src/RestFetch.SourceGenerator/ApiGroupScaffoldingEmitter.cs#L825-L832)
- **Root Cause**:
  - The earlier fix emitted `if (__clearedKeys.Add(__hk)) __headers.Remove(__hk); __headers.Add(__hk, __hv);`.
  - `__headers.Add` records `HeaderEntry(..., isOverride: false)`. When a dynamic header collection passed `Content-Type` to override the default `Content-Type` set on `HttpContent.Headers` by the serializer (e.g., `application/json; charset=utf-8`), `if (header.IsOverride) msg.Content.Headers.Remove(header.Key);` in `HttpClientProxy.SendAsync` (`:86`) did not trigger, resulting in duplicate/conflicting `Content-Type` headers.

---

### P2 — Edge-Case Details and Diagnostic Refinements

#### ISSUE-32 (Round 2 Code Review Summary): Lifetime Boundaries, Lock Ordering, and Minor Compile-Time Diagnostics
1. **`ArrayPool` lifetime boundary for `Task<HttpResponseMessage>` + `[Body] JsonBody<T>`** ([`src/RestFetch.SourceGenerator/MethodEmitter.cs:109-116`](../../src/RestFetch.SourceGenerator/MethodEmitter.cs#L109-L116)): **Clarified via documentation** (commit `9d87546` updated `docs/en-us/HTTP-Client-Design.md:1627` to specify that `HttpResponseMessage.Dispose()` does not dispose `JsonBody<T>`, so `JsonBody<T>` still returns its pooled array on method exit per ADR-0008, and its underlying bytes must not be re-read after return).
2. **`AsyncEnumerableObservable<T>.SubscriptionState.Dispose()` calling `_cts.Cancel()` while holding lock** ([`src/RestFetch.Common/ResponseStream.cs:161-169`](../../src/RestFetch.Common/ResponseStream.cs#L161-L169)): **Fixed and verified** (commits `1bbe9dc`, `9d87546`; moved both `_cts.Cancel()` and `_cts.Dispose()` outside the lock via a `_cancelling`/`_pumpFinished`/`_disposed` state machine; regression test `Issue32bObservableDisposeDoesNotDeadlockWhenCancellationCallbackWaitsForPump` passes).
3. **Negative compile-time values on `[Retry]` not reporting a diagnostic** ([`src/RestFetch.SourceGenerator/ModelExtractor.cs:1910-1945`](../../src/RestFetch.SourceGenerator/ModelExtractor.cs#L1910-L1945)):
   - **First half fixed and verified** (commits `1bbe9dc`, `9d87546`; added `RF0031`, registered in `API.md`, regression test `Issue32cNegativeRetryAttributeReportsRF0031` passes);
   - **Second half (claiming `FindHttpMethodAttribute` at `ModelExtractor.cs:2060` was dead code) verified as an audit false positive and withdrawn**—the method still has 2 active call sites in `CollectCandidateMethods` (`ModelExtractor.cs:698` and `:725`).

---

## Round 2 Revision and Verification Closure Log (2026-11-30)

| Batch | Commit(s) | Coverage |
|---|---|---|
| Native Transport Response Handles & Form Alignment | `272986d`, `1c50998` | `ISSUE-29`, `ISSUE-30` (`HyperResponseHandle`/`ImpersonateResponseHandle` `SafeHandle`, FFI `Unregister()` + `finally` cleanup, removed auto-Form interception and added explicit `.Form` serializers) |
| Core Runtime & Source Generator | `1bbe9dc` | `ISSUE-27`, `ISSUE-30` (removed residual `IsFormCollectionType`), `ISSUE-31`, `ISSUE-32.2`, `ISSUE-32.3` (added `RF0031`) |
| Round 2 Regression Tests & Doc Sync | `9d87546` | `ISSUE-32.1` design-doc boundary note, `API.md` sync for `RF0031` and `.Form`, 6 new `AuditReproTests` regression cases (full suite **156/156 Passed**, Release **0 Warnings / 0 Errors**) |

> Minor lingering note: `[Retry(..., MaxDelay = 0)]` triggers `RF0031` at compile time (`ModelExtractor.cs:2002`: `mdVal < (delay ?? 2.0)`), whereas at runtime (`ResilienceHelper.cs:98`: `maxDelaySeconds > 0 && maxDelaySeconds < delaySeconds`) `MaxDelay = 0` is treated as "unbounded"; this minor boundary discrepancy can be unified later according to the desired semantics.
