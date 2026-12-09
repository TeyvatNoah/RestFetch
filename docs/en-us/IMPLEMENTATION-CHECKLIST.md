# RestFetch Implementation Checklist

> This is a **chronologically accumulated implementation log**: the "Next Steps" in each section represent the plan at the time it was written, and subsequent sections document whether those items were completed.
> **Single Source of Truth Notice**: Wherever diagnostic codes (`RF00xx`) or early prototype API names in older historical log entries (such as legacy `TryAdd*` DI, synchronous `IStreamFactory.CreateStream`, tri-state enum `TakeOwnershipOfBody`, class-level `[Query]`, or split retry exception subclasses) differ from the current implementation, **`API.md` and `src/RestFetch.SourceGenerator/DiagnosticDescriptors.cs` are always authoritative**.
> Current status (this section is the authoritative summary): P0–P4, the OpenAPI module (Phases 1–3 + C# 15 `union` + multi-platform Native AOT CLI), native Rust transports (`RestFetch.Transport.Hyper` + `RestFetch.Transport.Impersonate`), and modern Keyed DI have all shipped; only two items from the design doc remain **explicitly deferred by the user**—
> (1) custom `Task` types; (2) u8 `string` (requires public interface changes).
> Verification baseline: `dotnet build -c Release -p:Entry=./BodyExample.cs RestFetch.slnx` 0 warnings 0 errors; `dotnet test` **118/118** (excluding `AuditReproTests` added during the audit); GitHub (13.62 MB / 8,003 files) and OpenAI (1.31 MB OpenAPI 3.1 / 1,280 files) full zero-reflection builds compile with `0 Warning(s), 0 Error(s)`.

Source: Decision set from the grilling session (`docs/en-us/HTTP-Client-Design.md` synchronized; decision rationales in `docs/en-us/adr/0001`–`0007`; terminology in `GLOSSARY.md`).
Ordered by compilation dependencies; items within the same P-stage are mutually independent and can proceed in parallel.

## P0 Foundational Types (`src/RestFetch.Common`)

1. **`RequestId` / `RequestIdGenerator`** — No dependencies.
   Acceptance: Monotonically increasing, `Interlocked` increment, `RequestId` is a `readonly struct`, formattable into `ApiContext`.

2. **`ApiContext`** — Depends on ADR `0003`.
   `sealed class`, all fields `readonly` except mutable `Url`; `ApiContextKey` (`ResiliencePropertyKey<ApiContext>`) is a `public static readonly` field on each API group type.
   Acceptance: No object pooling; no "current attempt / remaining budget" fields added (per-attempt state stays in local variables of generated code).

3. **`ResourceManager`** — Depends on ADRs `0002`, `0004`, `0007`.
   `sealed class`; 4 inline `IDisposable?` slots + `List<IDisposable>?` overflow; `Add<T>(T resource) where T : class, IDisposable`; LIFO disposal; `Reset()` disposes all and resets to empty (for attempt-scope reuse); `Promote<T>` only re-registers into the request scope without removing from the attempt scope.
   Acceptance: Zero allocations beyond itself when registering ≤4 resources; an exception from one `Dispose()` does not stop subsequent disposals; exception path swallows dispose exceptions while normal path throws the first; no deduplication or identity lookup.

4. **Exception Types** — `RestFetchTimeoutException`, `RestFetchRetryException` (later merged the early-draft `UnsafeRetryHTTPMethodException`/`UnsafeRetryHTTPRequestBodyException`).
   Acceptance: `RestFetchTimeoutException` distinguishes "total timeout" from "per-attempt timeout" (different semantics; see ADR `0006`).

## P1 Configuration & Attributes (Attributes in `src/RestFetch.SourceGenerator` + Runtime Types in `src/RestFetch.Common`)

5. **Attribute Injection** — Subject to hard constraints in `AGENTS.md`.
   `RetryAttribute`, `TimeoutAttribute`, etc. are injected via `<EmbeddedResource>`, must also have `<Compile Remove>`, and are registered in `RegisterPostInitializationOutput()`.
   **Status: All 18 attribute files implemented** (`AfterResponse`/`BaseAddress`/`BeforeSend`/`Body`/`Retry`/`Timeout`/`ExceptionFactory`/`Header`/`HttpClientProxy`/`HttpMethod` (including 9 concrete HTTP methods)/`IdGenerator`/`Metadata`/`OnError`/`OnSseEventError`/`OnSuccess`/`Param`/`Query`/`Response`), verified by compiling all valid and invalid usages in a temporary project.
   Hard constraints discovered during implementation (synced to the "Hard Constraints on Attribute Parameter Types" section of the design doc): `double?`/`bool?`/`TimeSpan` are not valid attribute parameter types → durations use `double` seconds + `<0` sentinels, `MaxRetryAttempts` uses `-1` sentinel, the two ownership switches on `[Body]` ultimately use `bool` with source-generator inspection of `NamedArguments` presence to emulate tri-state; `partial interface` API groups require all class-level attributes to include `Interface` in `AttributeTargets`.
   Acceptance: Attribute files do not participate in the generator's own compilation; adding an attribute updates the `EmbeddedResource` list in the `.csproj`.

6. **`RetryOptions<TResponse>` / `TimeoutOptions`** — Follows override precedence in design doc `:1907`: runtime method-level > compile-time method-level > runtime type-level > compile-time type-level, overriding rather than merging.
   Acceptance: `Ignore` can suppress type-level configuration at the method level.

7. **`IRestFetchApi<TSelf>` Configuration API + `Build()`** — Depends on ADR `0001`, design doc `:1917`.
   `AddRetryFor` / `AddTimeoutFor` / `AddResiliencePipeline(For)`; `Build()` pre-builds pipelines into `ResiliencePipeline<TResponse>?[]` (indexed by compile-time method ordinal), making configuration immutable thereafter.
   Acceptance: Calling any `Add*` after `Build()` throws `InvalidOperationException`; combining a hand-written pipeline with `Retry`/`Timeout` throws in `Build()`; `AddRetryFor(nameof(X))` resolves to an array index in `Build()`.

8. **Preserve Incremental Caching** — All models flowing through the pipeline must be immutable `record`s, and every `ImmutableArray` must be wrapped in `EquatableArray`.
   Acceptance: Editing unrelated files does not re-execute the generator (verifiable by comparing output timestamps with `-p:EmitCompilerGeneratedFiles=true`).

## P2 Source Generator

9. **Diagnostics** — No dependencies.
   Warnings: A method with `Retry`/`Timeout` is overloaded or generic (ADR `0001`); `AttemptTimeout * (MaxRetryAttempts + 1) > TotalTimeout`.
   Errors: `AttemptTimeout > TotalTimeout`; hand-written pipeline conflicts with `Retry`/`Timeout`; Body is `Stream`/`HttpContent`/`HttpRequestMessage` without exemption (`Stream` cannot be exempted, Q30).
   Acceptance: Each diagnostic has a distinct ID, targets the exact member location, and never false-positives on zero-config methods.

10. **Method Body Skeleton + Zero-Cost Path** — Depends on ADR `0006`, design doc `:1917`.
    When the slot is `null`, issue `SendAsync` directly: no Polly entry, no `ResilienceContext` allocation, no `ApiContext` injection, no generated `IOnRetry`/`IRetryPredicate` calls. When configured: create a linked `CancellationTokenSource.CancelAfter(TotalTimeout)` at entry for all downstream calls; Polly holds only the inner `AttemptTimeout`.
    Acceptance: Zero-cost path allocation count = 2 (`ApiContext` + `ResourceManager`).

11. **Attempt Scope** — Depends on ADRs `0002`, `0004`.
    One reusable attempt-scoped `ResourceManager`, `Reset()` per attempt; explicitly `Promote` resources that must survive to request lifetime on success; on failed attempts, dispose and `Reset()` after `IOnRetry` and before backoff; if `IOnRetry` throws, a generated `try/finally` wrapper guarantees disposal before rethrowing.
    Acceptance: Throwing inside `IOnRetry` never leaks discarded responses; every `Stream` produced by `IStreamFactory` is disposed.

12. **Pipeline Construction & `CreateShouldHandle`** — Depends on ADR `0001`, design doc `:2046`.
    Build phase performs only non-generic checks (HTTP Method from attribute, fixed at compile time); body type checks never enter `CreateShouldHandle` and are handled per-request by `ValidateRequestBody`; runtime checks (status codes, exception types) run inside the predicate on each attempt. The predicate must be `static` and must not reference any method type parameters (including `typeof(TRequestBody)`).
    Generic method slots are built on the first invocation of the first monomorphization and published via `Interlocked.CompareExchange` (duplicate builds are acceptable since building is pure), with `Volatile.Read` on the read path.
    `Build()` is idempotent; calling a request method before `Build()` throws `InvalidOperationException` (never `Debug.Assert`); configuration phase is single-threaded; unknown method names in `AddRetryFor` throw `ArgumentException` in `Build()`; `Dispose()` only sets the disposed flag + disposes self-owned proxy + clears `_config`.
    Acceptance: Zero closure captures and zero type parameters in the predicate; `ApiContextKey` injection happens only on paths with a `ResilienceContext`.

13. **Backoff Scheduling** — Depends on ADR `0005`.
    `delay = max(computed backoff, Retry-After)`; if `Retry-After > MaxDelay`, abort retrying and return the last response; check remaining `TotalTimeout` budget before sleeping and abort if insufficient; cancellation takes precedence over returning the response.
    Acceptance: All three abort paths follow the normal failure flow ("last result → `IExceptionFactory` → `IOnError`"), and `RestFetchTimeoutException` is thrown only when the budget is genuinely exhausted.

14. **Code Generation for Special Return Types** — Depends on the "Response Body and Request Method Return Values" section of the design doc.
    `Stream` → return `ResponseStream` (wraps `TResponse`, disposing both together); `HttpResponseMessage` → compile-time decision not to register body/request resources; `IAsyncEnumerable<T>` → `TResponse` disposed by iterator `try/finally`, iteration-time exceptions route to `IOnError` without rolling back already-yielded items.
    Acceptance: Breaking out of `await foreach` disposes `TResponse`.

## P3 Hooks & Serialization

15. **Hook Interfaces** — All hooks explicitly accept `ApiContext context` (ordinary pass-by-value reference, since `ApiContext` is a class); `IOnError.OnError(Exception? e, ...)` (aligned with design doc and `API.md`); `IOnError` is the sole exception sink and exceptions thrown by `IOnError` itself are swallowed.
    Acceptance: No `ref readonly ApiContext` anywhere in interface signatures.

16. **`IStreamFactory` / `JsonBody<T>`** — Depends on ADR `0002`, ADR `0008`.
    `IStreamFactory`: asynchronous factory `CreateAsync(CancellationToken)` (zero-allocation for synchronous implementations via `ValueTask.FromResult`), returns a fresh instance each time, ownership transfers with `StreamContent`; `JsonBody<T>`: lazily serializes once, `ArrayPool<byte>` buffer lives for the request lifetime and is returned solely in `JsonBody<T>.Dispose()`.
    Acceptance: `JsonBody<T>` serializes only once across retries; buffer returns at end of request lifetime (`ReadOnlyMemoryContent.Dispose()` does not return it); serializer implementations contain no `ArrayPool.Return`; at most 1 file handle open simultaneously during retries.

16b. **`TRequestBodyContent` Scoped to Attempt Lifetime** — `Reset()` the attempt-scoped `ResourceManager` per attempt, `Promote` on success, dispose after `IOnRetry` and before backoff on failure; `JsonBody<T>` parameter is registered into the request scope immediately upon argument binding (not after serialization succeeds).
     Acceptance: After retrying `IStreamFactory` twice, the first `StreamContent` (including its `Stream`) is disposed; buffers are still returned if serialization throws.

16c. **Ownership Truth Table & Diagnostics** — `JsonBody<T>` argument `true` / result `true`; `Stream`/`HttpContent` argument `false` / result `false`; everything else argument `false` / result `true`.
     Acceptance: `[Body(TakeOwnershipOfArgument = false)] JsonBody<T>` is a compile error; `[Body] object` is a compile error.

17. **Default Transport (`HttpClientProxy`)** — Depends on design doc `:2040`.
    Acceptance: `IAsyncEnumerable<T>` return uses `HttpCompletionOption.ResponseHeadersRead`; `HttpRequestException`/`HttpIOException`/`SocketException`/`TimeoutRejectedException`/an `OperationCanceledException` with inner `TimeoutException` fall within the predicate's retryable set.

## P4 Testing & Benchmarks

18. **Regression Tests** (each item corresponds to a finalized decision; any missing test means an unverified decision):
    Double-dispose idempotency / LIFO order / buffer return after `Reset()` / abort when `Retry-After` exceeds `MaxDelay` / abort on insufficient budget / cancel during backoff / no response leak when `IOnRetry` throws / original exception preserved when `IOnError` throws / zero-config method skips Polly / immutability after `Build()` / generic method calling `Post<Stream>` then `Post<User>` keeps the latter's `ValidateRequestBody` unaffected and applies `AddRetryFor` to both monomorphizations / calling request method before `Build()` throws `InvalidOperationException` / `AddRetryFor("NoSuchMethod")` throws `ArgumentException` in `Build()` / concurrent first invocation of a generic method publishes only one pipeline (`CompareExchange` semantics) / method without `[Metadata]` has `ApiContext.Metadata == null` / parameter-level `[Metadata]` with `null` value inserts key with `null` value into dictionary / `JsonBody<T>` buffer still returned when serialization throws (`ArrayPool` leak check) / first `Stream` from `IStreamFactory` is closed after two retry attempts.

19. **Benchmarks** (`src/Benchmark`): allocated bytes and latency for zero-config path, retry configured with first-attempt success, 503 with one retry, and cancel during backoff.
    Acceptance: Zero-config path incurs zero regression from introducing `Retry`.

## Known Risks (Re-verify During Implementation)

- `ApiContext.Metadata` is `Dictionary<string, object?>?`, instantiated only when the source generator detects `[Metadata]` on the method or parameters (capacity = static key count + annotated parameter count); `null` parameter values write `Key: null` rather than skipping; collisions between static and parameter keys are not eliminated at compile time and rely on "write static first, parameter second" override order. The acceptance baseline of "only 2 allocations per request" holds only for methods **without `[Metadata]`**, so benchmarks must measure both paths separately.
- Sharing a generic method's pipeline built on the first monomorphization (ADR `0001`): converged by design to "semantically equivalent sharing," but "predicates must not reference method type parameters" is a runtime contract that cannot be statically enforced (user predicates are ordinary generic methods) and must be documented in docs and XML comments.
- Race between `Build()` and first request converged to "single immutable `BuiltConfig` reference + `Volatile`"; implementations must not regress to `bool _isBuilt` plus separate array fields (two stores that can reorder on ARM64).
- The three `IStreamFactory` contracts (synchronous/fresh stream, new instance per call, ownership transfer) cannot be checked statically or at runtime; returning the same instance causes silent "second attempt sends an exhausted stream" bugs and must be documented in docs and XML comments.
- `ResiliencePipeline` has no public `Dispose` and slot lifetime is bound to the API group instance; if stateful strategies holding timers (e.g., CircuitBreaker) are added later, a losing CAS builder discarding its pipeline would become a real leak.

## Landed Work (Kept in Sync with Code)

- **All of P0**: `RequestId` / `RequestIdGenerator` / `ApiContext` / `ResourceManager` / three exception types; 14 unit tests passing in `src/RestFetch.Tests`.
- **P1 Attributes**: All 18 attribute files landed (`internal` + `[CompilerGenerated]`, without `[EmbeddedAttribute]` which does not exist in user compilations). Parameter tri-state used `enum TakeOwnershipOfBody`; durations used `double` seconds + `-1` sentinel.
- **P1 Runtime Options**: `RetryOptions<TResponse>` / `TimeoutOptions` / `RetryPredicateArguments<TResponse>`.
- **P1 Serialization Contracts**: `IRequestBodySerializer{,<TRequestBody,TRequestBodyContent>,<TRequestBodyContent>}`, `IResponseBodyDeserializer{,<TResponse,TReturn>,<TResponse>}`, `RequestBodySerializer.Json`, `ResponseBodyDeserializer.Json` (strictly via the `JsonTypeInfo` path; `JsonContent.Create(object, Type, ...)` carries `RequiresUnreferencedCode`/`RequiresDynamicCode` and fails under AOT).
- **P2 Phase 1**: `RestFetchGenerator` injects all attributes via `RegisterPostInitializationOutput` (sorted by resource name for incremental stability); `CreateSyntaxProvider` discovers API groups (`Parser` → `ApiGroupModel`/`ApiMethodModel`/`ParameterModel`, all records + `EquatableArray` + `LocationInfo`); diagnostics `RF0001`–`RF0007` implemented and verified against sample project. Request method body emission not yet wired.

### Decisions Made

- The **fast path** of the default JSON serializer uses `JsonSerializerContext` → `JsonTypeInfo<T>` (zero reflection, AOT-safe); when `JsonContext` is `null`, it **falls back to reflection**, matching the example implementation in the design doc. Reflection fallback is isolated in two private methods (`CreateByReflection` / `ParseByReflection`), locally silencing trimming warnings with `#pragma warning disable IL2026, IL3050` and guarding entry with `RuntimeFeature.IsDynamicCodeSupported` to block AOT with an actionable error message. The repository owner explicitly authorized this decision to take precedence over `AGENTS.md`'s no-suppression rule.
- Added 5 tests covering both paths + `204 No Content`: `RequestBodySerializerFastPathUsesJsonTypeInfo` / `RequestBodySerializerFallbackUsesReflection` / `ResponseBodyDeserializerFastPathUsesJsonTypeInfo` / `ResponseBodyDeserializerFallbackUsesReflection` / `ResponseBodyDeserializerNoContentReturnsDefault` (total 19 tests, all green).

- **P2 Runtime Contracts** (completed, 25 tests green): `IHttpClientProxyService<TResponse>` / `IHttpClientProxy<TSelf, TResponse>` / `IHttpClientProxy`, `IRestFetchApiService<TSelf, TResponse>` / `IRestFetchApi<TSelf, TResponse>` plus two non-generic shorthands, `HttpClientProxyOptions` (`HttpClientProxyMessageHandlerOptions` / `HttpClientProxyFactoryOptions`), default transport `HttpClientProxy` (`HttpRequestMessage` and factory-created `HttpClient` always handed to `ResourceManager`; `BaseAddress` intentionally not `required` because marking it so would force explicit assignment on both `new HttpClientProxy()` and `Create()` for zero benefit). `ResourceManager.Register` renamed to `TakeOwnership` per design doc. Contract usability verified by `src/RestFetch.Tests/HttpClientProxyTests.cs` (including a hand-written `FakeApi` implementing all four `static abstract Create` overloads + shared/taken ownership assertions).
- **Next Steps (P2 Method Body Emission)**: Emit `Client` field and four `Create` overloads, `Build()`/`BuiltConfig`/`_config` single-field publication, `Dispose()`; then emit per-method URL construction / Header merging / Query serialization / Body serialization / pipeline slot `SendAsync` / deserialization / four Hook invocations based on compile-time metadata.

### P2 Method Body Emission (Completed, End-to-End Verified)

The generator now emits complete implementations for each API group (`src/RestFetch.SourceGenerator/Emitter.cs`):

- Class declaration implements both `IDisposable` and `IRestFetchApi<TSelf>`; constructors, `Create` overloads, 10 configuration methods, `Build()`, and `Dispose()` are all emitted.
- Each request method emits a public `partial` implementation + private `__Xxx` helper; URLs are directly concatenated (static paths), and `ApiContext` is constructed with parameters (`RequestIdGenerator.NextId()`, `Client.Options`, `httpMethod: global::RestFetch.GetAttribute.Method`).
- **Zero-cost path**: When `BuiltConfig.Pipelines[i]` is `null`, skips `ResilienceContext` allocation and Polly, directly calling `Client.SendAsync<TRequestBodyContent>(null, __context, __resourceManager, __token)`.
- **Pipeline path**: `ResilienceContextPool.Shared.Get(__token)` → `Properties.Set(ApiContextKey, __context)` → `ExecuteAsync(callback, __resilienceContext, state)` → return in `finally`. The callback is `static` and state is a 4-tuple `(Client, __context, __resourceManager, __token)`, achieving zero closure allocations.
- Throws `InvalidOperationException` if `Build()` has not been called (replacing `Debug.Assert`, which is stripped in Release).
- Unsupported shapes: method-level reports `RF0008`, API-group-level (nested/generic/interface) reports `RF0009` and skips emission.

Verified (in a temporary project, since deleted) across four scenarios, all green: zero-cost 1 call, `500 → 500 → 200` succeeding on 3rd call, persistent 500 stopping at 3 calls, and throwing `InvalidOperationException` before `Build()`.

Pitfalls encountered (fixed—do not regress):

1. The right `ExecuteAsync` overload is `(callback, ResilienceContext context, TState state)`—`context` **precedes** `state`; reversing them picks `(callback, TState, CancellationToken)` via implicit `ResilienceContext → CancellationToken` conversion, failing with `CS0411`/`CS8130`.
2. `AddRetry`/`AddTimeout` live on `Polly.RetryResiliencePipelineBuilderExtensions` / `Polly.TimeoutResiliencePipelineBuilderExtensions`; since generated files have no `using`s, they must be emitted as `global::Polly.RetryResiliencePipelineBuilderExtensions.AddRetry(__builder, options)`.
3. Attribute class names are PascalCase (`GetAttribute`) while HTTP method constants are uppercase (`GET`); emitting `global::RestFetch.GETAttribute.Method` fails with `CS0234`.
4. `SymbolDisplayFormat.FullyQualifiedFormat` drops nullable reference annotations, stripping `?` from return types and mismatching the user's `partial` declaration (`CS8819`).
5. Configuration dictionary value types must be nullable (`Dictionary<string, RetryOptions<TResponse>?>`); otherwise `AddRetryFor(name, null)` triggers `CS8601`.

### P3 Exception Factory (Completed)

- `src/RestFetch.Common/IExceptionFactory.cs`: `IExceptionFactory<in TResponse>` (`static abstract ValueTask<Exception?> CreateException(TResponse, ApiContext, CancellationToken)`) + non-generic `IExceptionFactory : IExceptionFactory<HttpResponseMessage>`.
- `src/RestFetch.Core/DefaultExceptionFactory.cs` (earlier version was synchronous without reading the body; **final contract updated to asynchronously read the error response body into `RestFetchApiException.ResponseBody`**): `!IsSuccessStatusCode` → `RestFetchApiException`, `2xx` → `null`.
- `src/RestFetch.Common/RestFetchApiException.cs`: derives from `RestFetchException`, carries `ApiMethodName`/`RequestId`/`Version`/`ReasonPhrase`/`StatusCode`, with `ResponseBody` as `init` (populated on demand by custom factories).
- Generated code: immediately calls `__resourceManager.TakeOwnership(__response)` upon receiving a response (the final `TResponse` belongs to request lifetime while intermediate attempts are disposed by Polly, relying on idempotent `Dispose()`), then calls the factory and throws if non-`null` (routing to `catch` → `DisposeSilently()`). Factory resolution chain: method-level `[ExceptionFactory<T>]` → type-level → `DefaultExceptionFactory`; `ConfigureAwait` follows the same precedence.
- Added diagnostic `RF0010`: `T` in `[ExceptionFactory<T>]` does not implement `IExceptionFactory`/`IExceptionFactory<TResponse>` (checks `AllInterfaces`).
- Added 4 test cases in `src/RestFetch.Tests/ExceptionFactoryTests.cs`; 29 tests total, all green. Verified (in temporary project, deleted): default factory on `500` → `RestFetchApiException status=InternalServerError id=N`; `[ExceptionFactory<CustomFactory>(ConfigureAwait = true)]` → custom exception populated with method name and `RequestId`.

### P3 Hook Emission (Completed, End-to-End Verified)

- `src/RestFetch.Common/Hooks.cs`: `IBeforeSendHook<in TRequestBodyContent>` (+ non-generic alias `IBeforeSendHook`), `IAfterResponseHook<in TResponse>` (+ alias), `IOnSuccess`, `IOnError`.
- Refactored model to generic `HookModel(string Kind, string TypeName, bool ConfigureAwait)` + `ApiGroupModel.Hooks`/`ApiMethodModel.Hooks`: `[ExceptionFactory]` is just one Kind, so adding another hook only requires adding a row to `Parser.HookKinds`; method-level overrides type-level.
- Emission order matches the design doc's "Hook Execution Order": `BeforeSend` → `SendAsync` (with retry pipeline) → `TakeOwnership(__response)` → `AfterResponse` → `ExceptionFactory` → deserialization → `OnSuccess` → `Dispose()` return; in `catch`, invoke `OnError` first (swallowing exceptions thrown by `OnError` itself so the original exception is preserved) followed by `DisposeSilently()`.
- `BeforeSend` runs once (request-scoped, outside the retry unit); body argument temporarily hardcoded to `(HttpContent?)null` until `[Body]` emission replaces it with actual content.
- Emitted call must be `BeforeSend((HttpContent?)null, ...)` rather than `BeforeSend<HttpContent>(null, ...)`: implementing the non-generic alias makes the method non-generic, so explicit type arguments cause `CS0308`.
- Parameterized `RF0010` message with member name / type name / interface name / attribute name, using `MinimallyQualifiedFormat` for type names (user-facing diagnostics vs. `global::` fully qualified names in generated code).
- Fixed three pre-existing bugs along the way: (1) `DiagnosticDescriptors.Map` registered only 7 IDs and `Get()` used the indexer, so triggering `RF0008`/`RF0009`/`RF0010` threw `KeyNotFoundException` and silently broke the entire generator (`CS8785`)—now all descriptors are registered with an `Unregistered` fallback; (2) every method emitted a private helper with the same name `__BuildUrl(int)`, causing `CS0111` on multi-method groups—now suffixed by index `__BuildUrl{index}()`; (3) Polly's `AddRetry`/`AddTimeout` overloads collided with RestFetch's own overloads, making `AddRetry()` ambiguous (`CS0121`)—fixed by adding `= null` defaults to RestFetch's option parameters.
- `Directory.Build.props`: `CompilerGeneratedFilesOutputPath=GeneratedFiles` resides inside the project directory and was picked up by default `Compile` globs, causing `CS0111`/`CS0579` duplicate definitions on subsequent builds after `-p:EmitCompilerGeneratedFiles=true`; added to `DefaultItemExcludes`.
- Verified (in temporary project, deleted): `[on-success] body=Payload` / `body=<null>` (`Task` method), method-level `[OnError]` overriding type-level, exceptions from `OnError` swallowed while original `RestFetchApiException` rethrows; `RF0010` reports `'NotAHook' does not implement RestFetch.IOnSuccess and therefore cannot be used with '[OnSuccess<NotAHook>]' (member: GetHealth)`. All 29 tests green; Release build of generator has 0 warnings.

### P3 `[Header]` Emission (Completed, End-to-End Verified)

- Models: `HeaderModel(string Key, string? Value)` (compile-time static headers, `Value == null` cancels) + `DynamicHeaderModel(string? Key)` (`Key == null` expands `IEnumerable<KeyValuePair<string,string>>`); `ApiMethodModel.StaticHeaders` and `ParameterModel.DynamicHeaders`.
- `Parser`: `ParseStaticHeaders` collects type-level/method-level headers (non-2-arg forms report `RF0003`), `MergeHeaders` indexes with `StringComparer.OrdinalIgnoreCase` (later overrides earlier, `Value is null` entries dropped/cancelled, ordered by first appearance); parameter-level checks: 2-arg reports `RF0003`, 1-arg requires `string`, 0-arg requires `IEnumerable<KeyValuePair<string,string>>`, multiple `[Header]` on the same parameter reports `RF0006`.
- Generated code: static headers emit `private static readonly global::System.Collections.Generic.KeyValuePair<string, string>[] __StaticHeaders{index}` (one entry per key, constant array, zero runtime allocation); dynamic headers emit `__BuildHeaders{index}(<dynamic params>)` with `new List<KVP>(staticCount + dynamicCount)` + `AddRange(__StaticHeaders{index})` + single-key `if (p is not null) __list.Add(new KVP("K", p))` + spread `if (p is not null) __list.AddRange(p)`; when no headers exist, passes `headers: null` directly (zero allocation).
- `__headers` must be declared **before** constructing `ApiContext` (`headers:` is a constructor argument); `ApiContext.Headers` is read-only, and downstream `HttpClientProxy` performs `Remove` then `TryAddWithoutValidation` on matching keys to enforce override semantics rather than appending multi-values.
- Public `partial` method parameter lists must reproduce the user's declaration order verbatim (`DeclareParameters`), otherwise `CS8799`/`CS0759`; implementation declarations must not repeat default values, otherwise `CS1066`.
- Verified (in temporary project, deleted): static deduplication + method overriding type → `Foo=from-type, X-Both=method`; `[Header("X-Only", null)]` cancellation works; dynamic `Content-Length=512` + spread `A=1, B=2`, nullable `null` parameter skipped; `RF0003`×2 and `RF0006` all caught at compile time. All 29 tests green; Release build of generator has 0 warnings.

### P3 `[Param]` / Route Parameters (Completed, End-to-End Verified)

- Models: `ParamModel(string? Alias, bool UrlEncode, string? SerializerType)` attached to `ParameterModel.Param`; `PathParameterModel(string Token, string Name, string? MemberPath, string ParameterName, string ParameterType, bool UrlEncode, string? SerializerType)` in `ApiMethodModel.PathParameters` (one per `{...}` in route).
- Parsing: `ParseParamAttribute` reads both constructor arguments (`[Param("uid")]`) and named arguments (`Alias`/`UrlEncode`); when the generic argument is `ParamAttribute.AutoSerializer`, `SerializerType` is `null` (built-in conversion). `ResolvePathParameters` scans `{...}`: member paths (`{user.Id}`) match by **parameter name** ignoring `Alias`, otherwise match by `Alias ?? paramName`; unmatched reports `RF0011`, unreferenced `[Param]` reports `RF0012`, empty `Alias` reports `RF0013`, duplicate parameter mapping to the same name reports `RF0014`.
- Emission: routes without placeholders still emit `return string.Concat(<base>, "<path>");` (zero extra allocation); with placeholders, emits `using var __builder = global::Cysharp.Text.ZString.CreateStringBuilder();` + per-segment `__builder.Append(...)`, with segment expression `string ? raw : Convert.ToString(x, InvariantCulture)` wrapped in `Uri.EscapeDataString` when `UrlEncode` is true; `__BuildUrlN`'s parameter list is deduplicated by name (a member path may reference the same parameter multiple times).
- (Superseded by later sections) Custom `[Param<T>]` converters were not yet implemented at this point and returned true in `IsUnsupported` → `RF0008`; now `IParamSerializer`/`IParamEncodeSerializer` are supported, with invalid implementations reporting `RF0022`.
- Verified (in temporary project, deleted): `/user/{id}` + `[Param] int` → `/user/42`; `[Param("uid")]` → `/user/7`; `{user.Id}/{user.Name}` → `/user/5/a%20b%2Fc`; `[Param(UrlEncode = false)]` → `/user/a b/c`; `RF0005`/`RF0011`/`RF0012`/`RF0013`/`RF0014` all caught at compile time. All 29 tests green; Release build of generator has 0 warnings.

### P3 `[Query]` (Completed, End-to-End Verified)

- Runtime: added `src/RestFetch.WebUtilities/QueryStringSerializerHelper.cs` — `Alias<TSerializer, T>(string aliasKey, T value) where TSerializer: IAliasQueryStringSerializer<T> where T: allows ref struct` and `ValueOnly<TSerializer, T>(T value) where TSerializer: IQueryStringSerializer<T> where T: allows ref struct`, whose sole purpose is letting generated code invoke static abstract interface members without emitting generic constraints.
- Model: `QueryModel(string? Alias, bool ValueOnly, string? SerializerType, bool IsNonNullableValueType)` (`SerializerType == null` → `global::RestFetch.WebUtilities.QueryString`); `ParameterModel.Query`.
- Parsing: `ParseQueryAttribute` (constructor arg 0 is alias, named args `Alias`/`ValueOnly`); `ImplementsQuerySerializer` checks for `[Query<T>]` that `T.AllInterfaces` contains `RestFetch.WebUtilities.IAliasQueryStringSerializer<paramType>` (`ValueOnly = false`) or `IQueryStringSerializer<paramType>` (`ValueOnly = true`), else `RF0015`; non-generic `[Query]` relies on the library's default serializer and skips this check; empty `Alias` reports `RF0013`.
- Emission: `__BuildQueryN(...)` uses `ZString.CreateStringBuilder()` appending items separated by `&`; each item is wrapped in `if (p is not null)` (omitted for non-nullable value types); call site runs `var __query = __BuildQueryN(...); if (__query.Length > 0) { __context.Url = string.Concat(__context.Url, "?", __query); }` after `__BuildUrlN`.
- Verified: `[Query] int id` + `[Query("name")] string?` + `[Query(ValueOnly = true)] string` → `?id=42&tag1` and `?id=42&name=a%20b&tag1` (`Uri.OriginalString` preserves percent-encoding whereas `ToString()` decodes spaces—do not misread); `[Query<QueryString>] object` → `RF0015`.
- Note: `__BuildQueryN` allocates one `string` per nullable parameter (dictated by WebUtilities' string-returning contract at the time); zero-cost path applied only when no `[Query]` parameters exist.

### P3 `[Body]` (Partially Completed: Json/Raw/Stream/StreamFactory/JsonBody)

- Runtime: `src/RestFetch.Common/JsonBody.cs` (`ArrayPool<byte>` + private `PooledBufferWriter`, `Dispose()` as sole return point, `implicit operator JsonBody<T>(T)`, `Create(T, JsonSerializerContext?)`); `src/RestFetch.Common/IStreamFactory.cs`; added four nested serializers to `RequestBodySerializer`: `Raw`/`StreamSerializer`/`StreamFactory`/`JsonBody` (`Stream` renamed `StreamSerializer` due to `CA1711`).
- Model: `BodyModel(SerializerType, PayloadType, JsonContextType, TakeOwnershipOfArgument, TakeOwnershipOfSerializeResult, ConfigureAwait)`; `ParameterModel.Body`.
- Parsing: dispatches by parameter type (`HttpContent`→`Raw`, `Stream`→`StreamSerializer`, `IStreamFactory`→`StreamFactory`, `JsonBody<T>`→`JsonBody`, rest→`Json`); explicit `[Body<T>]` recognized only these five at the time and reported `RF0016` otherwise; ownership follows truth table `JsonBody<T>`=(true,true), `Stream`/`HttpContent`=(false,false), rest=(false,true), overridable via `TakeOwnershipOfArgument`/`TakeOwnershipOfSerializeResult` (enum `TakeOwnershipOfBody.Default/Take/Leave`), with `Leave` on `JsonBody<T>` reporting `RF0017`.
- Emission: serialization statements placed at the start of `try` in `__Xxx` (before `BeforeSend`) in order "argument ownership → serialize → result ownership"; `__body` passed into the Polly callback via the 5th element (`__transportBody`) of the state tuple since static lambdas cannot capture.
- Verified: `[Body] User` → `JsonContent {"id":1,"name":"a"}`; `[Body] JsonBody<User>` → `ReadOnlyMemoryContent {"Id":2,"Name":"b"}`; `[Body] HttpContent` → `StringContent raw`; `RF0016`/`RF0017` caught.
- Pending at that time: `OctetStream`/`MultipartFormData`/`SystemString`/`ByteArray`/`ByteMemory`/`Form`/`JsonBuffered` and custom `[Body<T>]` serializers (currently all `RF0016`); `ValidateRequestBody` (per-request `AllowUnsafeRequestBody` check) not yet wired.

### P3 `[Response]` (Completed, End-to-End Verified)

- Model: `ResponseModel(SerializerType, JsonContextType, SkipNullableCheck, ConfigureAwait)`; `ApiMethodModel.Response`.
- Parsing: `Parser.ParseResponseAttribute` (only recognized `ResponseBodyDeserializer.Json` at this point, reporting `RF0018` otherwise; `JsonContext` walked `BaseType` chain to verify derivation from `JsonSerializerContext`, else `RF0019`).
- Emission: `ResponseBodyDeserializer.Json.Parse<ReturnType>(__response, __context, <Context>.Default or null, <skipNullableCheck>, __token)` + `.ConfigureAwait(false)` controlled by `ConfigureAwait` (then interpreted as "whether `.ConfigureAwait(false)` is needed", appended when `true`, matching doc `:788` at the time).
- Contract change: `Parse` on `IResponseBodyDeserializer` / `IResponseBodyDeserializer<TResponse, TReturn>` gained a `bool skipNullableCheck` parameter (synced to docs), unused by built-in `Json`.
- Verified: without context (reflection), `[Response(JsonContext = typeof(TestContext))]` (source-generated), and `[Response(SkipNullableCheck = true, ConfigureAwait = true)]` all returned correctly; `RF0018`/`RF0019` caught.

### Next Steps (Remaining P3) — All Completed, See Subsequent Sections

- Emission for `[Header]`/`[Query]`/`[Param]`/`[Body]`/`[Response]`; route parameter substitution; return shapes beyond `Task<T>`; `IAsyncEnumerable<T>`; `OnSseEventError`.
- `[AllowAnyStatusCode]` (TODO in doc `:1310`): shorthand for "do not throw on status code," avoiding a dedicated factory class for a single semantic.
- Codify the `Temp/gen` scenarios into tests under `RestFetch.Tests` (requiring the test project to reference the generator with `OutputItemType="Analyzer"`).
### P3 Special Return Type: `IAsyncEnumerable<T>` (Completed, End-to-End Verified)

- `SseEventResult<T>` (`Value`/`Exception`/`ShouldRethrow`/`IsSuccess`) lets the generated iterator avoid `yield return` inside `try-catch`.
- `IOnSseEventError` members are `static virtual` with a default implementation returning `true` (skip the event and continue iterating); `DefaultOnSseEventError` serves as the generated type argument.
- Generated code uses `while (true) { MoveNextAsync(); if (Exception is {} e) { if (!ShouldRethrow) continue; OnError(e); throw e; } yield return Value; }`, allowing `OnError` to cover iteration-time exceptions as well, with `DisposeAsync()` + `ResourceManager.Dispose()` in `finally`.
- `ParseCore` must carry `[EnumeratorCancellation]`, which must not appear on the interface signature (else `CS8425`, an error in Release).
- The iterator path also needs `EmitUrlBuilder`/`EmitQueryBuilder`; omitting them causes `CS0103`.
- Pending at that time: raw event shapes such as `elementType` = `string`/`SseItem<T>`, applying `ConfigureAwait` to iterators, `[AllowAnyStatusCode]`.

### P3 Retry Safety Validation & `[AllowAnyStatusCode]` (Completed, End-to-End Verified)

- `DefaultRetryPredicate.ValidateHttpMethod(HttpMethod, RetryOptions<TResponse>?, ApiContext)`: `POST`/`PATCH`/`CONNECT` without `AllowUnsafeHttpMethod` throw `UnsafeRetryHTTPMethodException`.
- `DefaultRetryPredicate.ValidateRequestBody<TRequestBody>(TRequestBody?, RetryOptions<TResponse>?, ApiContext)`: `Stream` is always rejected; `HttpContent`/`HttpRequestMessage` are allowed only under `AllowUnsafeRequestBody`, otherwise throw `UnsafeRetryHTTPRequestBodyException`.
- `BuiltConfig` added `RetryOptions<TResponse>?[] RetryOptions`; `Build()` freezes them once via `__BuildPipeline(name, out retryOptions)` so the hot path performs only array indexing with zero dictionary lookups.
- Validations execute only when RestFetch-style retries are configured (Polly `RetryStrategyOptions` and hand-written pipelines are excluded—configuration responsibility rests with the user).
- `[AllowAnyStatusCode]` (type/interface/method) is equivalent to "do not emit exception factory call," taking precedence over `[ExceptionFactory<T>]` when both are present.
- Verified: `GET + retry` succeeds, `POST + Stream`/`POST + HttpContent` hit the two exceptions respectively, `POST + Json` (`AllowUnsafeHttpMethod = true`) succeeds; both type-level and method-level `[AllowAnyStatusCode]` let 500 proceed to normal deserialization, while absent it throws `RestFetchApiException`.
- Pending (completed in the next section): wiring compile-time `[Retry]`/`[Timeout]` attributes into `Build()`.

### P3 Wiring Compile-Time `[Retry]`/`[Timeout]` into `Build()` (Completed, End-to-End Verified)

- Override chain (override, never merge): runtime method-level > compile-time method-level > runtime type-level > compile-time type-level, frozen into `RetryOptions`/`TimeoutOptions` array slots on `BuiltConfig`.
- Class level emits four static arrays aligned by method ordinal: `__CompileTimeRetryFor`/`__CompileTimeTimeoutFor` (method-level) and `__CompileTimeRetry`/`__CompileTimeTimeout` (type-level, single element); `RetryInitializer`/`TimeoutInitializer` render `double` seconds as `TimeSpan.FromSeconds`, and `Ignore` or unset as `null`. Enums in attributes are read as `int` (attribute classes live in `EmbeddedResource`, so the generator cannot see their CLR types).
- `__BuildPipeline(index, methodName, out retryOptions, out timeoutOptions)`: `out` parameters assigned before every `return`; `__LookupExact` checks only runtime dictionaries, with compile-time config as fallback.
- Lower bound of `MaxRetryAttempts` is 1 (Polly 8.x `ValidateObject` rejects 0 with `ValidationException: The field MaxRetryAttempts must be between 1 and 2147483647`), so `[Retry(0)]` is translated to `Ignore = true` during parsing; `BuiltConfig` throws `ArgumentOutOfRangeException` in `Build()` for `MaxRetryAttempts < 1`, `Delay < 0`, or `MaxDelay < Delay`, surfacing misconfiguration at build time rather than inside the first request's strategy factory.
- All timeouts moved to generated code (see benchmark table in ADR 0006): total timeout = entry linked CTS, per-attempt timeout = a linked CTS per attempt inside the `__Send` helper that catches `OperationCanceledException` and throws `RestFetchTimeoutException` when the outer token was not cancelled; `catch` likewise translates total-timeout OCE into semantic `RestFetchTimeoutException` (`__error` replaces the original exception; otherwise rethrows with `throw;` preserving stack trace).
- `ResilienceContext.CancellationToken` inside the callback is unusable (`CanBeCanceled == false`), so generated code puts `__token` into the state tuple and sends using it rather than the policy context token.
- Methods configuring only `[Timeout]` no longer allocate an empty pipeline: `__BuildPipeline`'s zero-cost check inspects only Retry/Polly configuration.
- Request methods must be instance methods: `_config`/`Client`/pipeline slots are instance state, so `static` request methods are rejected as unsupported (`RF0008`).
- Verified: type-level `[Retry(2)]` + `[Timeout(AttemptTimeout = 0.05)]` → `RestFetchTimeoutException`, calls=3; `[Retry(5)]` + `[Timeout(TotalTimeout = 0.05)]` → `RestFetchTimeoutException`, calls=1 (token cancels during backoff, aborting retries immediately); `AttemptTimeout` alone → times out on the zero-cost path; `/fast` succeeds on 1st attempt calls=1; unconfigured calls=1.
### P3 `[Retry(Predicate)]` / `[Retry(OnRetry)]` (Completed, End-to-End Verified)

- Added `src/RestFetch.Common/IRetryPredicate.cs` (`IRetryPredicate<TResponse>` + non-generic alias) and `IOnRetry.cs` (`IOnRetry<TResponse>` + alias); changed `DefaultRetryPredicate` from `static class` to `sealed class DefaultRetryPredicate : IRetryPredicate`, with `CreateShouldHandle` still returning static `ShouldHandle`.
- Added `Func<global::Polly.Retry.OnRetryArguments<TResponse>, ValueTask>? OnRetry` to `RetryOptions<TResponse>` (note `OnRetryArguments<T>` is in namespace `Polly.Retry`, not `Polly`).
- Generator: emits two additional method-ordinal-aligned class-level arrays—`__ShouldHandleFor` (`Func<RetryOptions<T>, Func<RetryPredicateArguments<T>, ValueTask<bool>>>[]`) and `__OnRetryFor` (`Func<OnRetryArguments<T>, ValueTask>?[]`)—plus corresponding `__ShouldHandle{i}`/`__OnRetry{i}` static methods; override semantics match compile-time `RetryOptions` (when method-level `[Retry]` exists, class-level `Predicate`/`OnRetry` are not inherited).
- Runtime `RetryOptions.ShouldHandle`/`OnRetry` take priority; fallback to the `Predicate`-generated handler occurs only when compile-time configuration wins (both `__LookupExact(_retryFor, ...)` and `_retry` are `null`), preserving "override rather than merge."
- Custom predicates receive **RestFetch's** `RestFetch.RetryPredicateArguments<T>`, whereas Polly's `ShouldHandle` expects its own identically named type, so generated code adapts via a lambda (`args => __shouldHandle(new RetryPredicateArguments<T>(args.Context, args.Outcome, args.AttemptNumber))`); direct assignment causes `CS0029`.
- Updated `EmitValidations` to emit `<Predicate>.ValidateRequestBody<T>(...)` based on the effective predicate; `DefaultRetryPredicate.ValidateHttpMethod` is emitted only for the default predicate (custom predicates receive `httpMethod` directly in `CreateShouldHandle` and can reject at build time there).
- Converged default predicate to a whitelist: transport exceptions (`HttpRequestException`/`HttpIOException`/`SocketException`/`TimeoutRejectedException`/`RestFetchTimeoutException`/cancellation with inner `TimeoutException`) + status codes 408/429/500/502/503/504; returns `false` if cancellation is requested. `RestFetchTimeoutException` was added because attempt timeouts must be retryable to remain consistent with `[Timeout]` semantics.
- Diagnostics: `RF0020 InvalidRetryPredicate`, `RF0021 InvalidOnRetry` (registered in `DiagnosticDescriptors.Map`).
- Verified (in temporary project, deleted): `CREATE predicate method=GET attempts=2` / `CREATE predicate method=POST attempts=1` (factory invoked once per method), `HANDLE #0..#2` + `ONRETRY #0..#1` + `calls=3`, `VALIDATE body=Payload` with body, invalid types trigger `RF0020`/`RF0021`.
- Pending at that time: `ApiResponse<T>`, `HttpResponseMessage`/`Stream` return shapes.

### P3 Special Return Shapes: `ApiResponse<T>` / Raw Response / `Stream` (Completed, End-to-End Verified)

- Runtime additions: `src/RestFetch.Common/ApiResponse.cs` (`sealed record ApiResponse<T>(HttpStatusCode StatusCode, string? ReasonPhrase, string Url, T? Content, IEnumerable<KeyValuePair<string, IEnumerable<string>>>? Headers)`) and `src/RestFetch.Common/ResponseStream.cs` (`sealed class ResponseStream : Stream`, delegating read/write/seek, `Dispose()`/`DisposeAsync()` releasing both inner stream and owner idempotently, ensuring owner is still disposed even if inner stream disposal throws).
- `ResourceManager.Release<T>(T)`: detaches a registered resource without disposing it (shifting remaining entries left in place to preserve LIFO order), used strictly by the two return shapes that hand the response off to the caller on the success path.
- Generator: `ClassifyReturnShape(string?)` returns one of four states (`Value`/`ApiResponse`/`RawResponse`/`Stream`), calling `TrimEnd('?')` before matching (`Task<HttpResponseMessage?>` has a trailing nullable marker); `ApiResponsePayloadType` slices using first `<` and last `>` instead of length arithmetic (a trailing `?` shifts length formulas off-by-one, emitting double angle brackets like `Parse<Payload?>>`).
- `Task<TResponse>` and `Task<Stream>` omit exception factory calls; `Stream` branch constructs `new ResponseStream(await __response.Content.ReadAsStreamAsync(__token), __response)` then calls `Release(__response)`; `ApiResponse` branch merges `Headers` and `Content.Headers` and materializes them via `Enumerable.ToArray`.
- Tests: 8 cases in `src/RestFetch.Tests/ResponseShapeTests.cs` (record value semantics, `ResponseStream` double-dispose/exception path/`DisposeAsync`, `Release` without disposal preserving LIFO, returning `false` for unregistered resources). Total 37 tests, all green.
- Verified (in temporary project, deleted): `API status=OK reason=Fine url=http://127.0.0.1/api id=7 name=a headers=Content-Type:application/json; charset=utf-8`, `RAW status=500 content=oops` (no throw), `STREAM body=stream-body` + `STREAM disposed=ObjectDisposedException`.

### P3 `IAsyncEnumerable<T>` Data Shapes & Iterator Path Fixes (Completed, End-to-End Verified)

- Rewrote `src/RestFetch.Common/ResponseAsyncEnumerableDeserializer.cs` into "shared line reading + pluggable data mapping": added `internal interface ISseDataMapper<TReturn> { static abstract TReturn? Map(string data, JsonSerializerContext? jsonContext); }` with four implementations (`JsonDataMapper`/`RawStringDataMapper`/`JsonNodeDataMapper`/`JsonDocumentDataMapper`), so core `ParseCore<TReturn, TMapper, TSseEventOnError>` handles only SSE line splitting, `data:` concatenation, and `IOnSseEventError` dispatch, while the four public containers (`Json`/`RawString`/`JsonNodeDeserializer`/`JsonDocumentDeserializer`) simply forward. Using `static abstract` instead of `Func<T>` achieves zero per-iterator allocation.
- Generator `ResolveAsyncEnumerableDeserializer(method, elementType)` selects container by element type: `string` → `RawString`, `JsonNode` → `JsonNodeDeserializer`, `JsonDocument` → `JsonDocumentDeserializer`, rest → `Json`; explicit `[Response<T>]` takes precedence.
- Fixed four pre-existing bugs on the iterator path (previously SSE had only been tested without retry/timeout; wiring `[Timeout]` exposed them):
  1. Pattern variable scope in `using var __totalCts = __timeoutOptions?.TotalTimeout is { } __totalTimeout ? ... : null;` did not escape the ternary → refactored to `var __totalTimeout = __timeoutOptions?.TotalTimeout;` followed by `CancelAfter(__totalTimeout!.Value)`.
  2. The state tuple in `ExecuteAsync` referenced `__token`, whereas the iterator local was named `__effectiveToken` → `CS0103` + `CS8821` (static anonymous function treated as capturing `this`).
  3. Indexing `__config.Pipelines[i]` again across a lambda after `if (... is null)` lost nullable narrowing → `CS8602`; fixed by caching `var __pipeline = __config.Pipelines[i];`.
  4. `catch (global::System.Exception __exception)` left `__exception` unused when no `IOnError` was configured → `CS0168`; changed to nameless `catch (global::System.Exception)`.
  Also unified `AfterResponse`/`ExceptionFactory`/`OnSuccess`/`OnError` on the iterator path to use `__effectiveToken` (so total timeout can interrupt those hooks) and emitted `ValidateHttpMethod` based on the effective predicate.
- Fixed nullability bug in `IQueryStringSerializer` calls: `[Query] string? name` previously emitted `Alias<QueryString, string?>`, whereas default `QueryString` implements `IAliasQueryStringSerializer<string>` → `CS8631`. Added `ValueTypeName` to `QueryModel` to strip `?` from nullable reference types for the generic argument (generated code already null-checks the parameter), while keeping nullable value types like `int?` intact.
- `src/RestFetch.Examples` now builds and runs: added `src/RestFetch.Examples/C12.cs` (`[BaseAddress]`/`[Header]`/`[Param]`/`[Query]`/`[Retry]` override sample + offline `MockProxy : IHttpClientProxy<MockProxy, HttpResponseMessage>`), invoked from `Program.cs` via `C12.Create(...)` + `Build()`. Fixed a genuine bug in `RestFetch.Examples.csproj`: in Release, the SDK cleared `CompilerGeneratedFilesOutputPath`, causing `<Compile Remove="./$(...)/**/*.cs" />` to degenerate into `./**/*.cs` and exclude all source files (`error CS5001: Program does not contain a static 'Main' method`); added `Condition="'$(CompilerGeneratedFilesOutputPath)' != ''"`.
- Hoisted array arguments in `src/RestFetch.Tests/ResponseShapeTests.cs` to `static readonly` fields (`CA1861` is an error in Release).
- Build status: `dotnet build -c Release RestFetch.slnx` all green, 0 warnings 0 errors; `dotnet test` (Debug) 37/37.
- Follow-up: streaming deserialization of `data` (see later section).

### P3 Custom Request Body Serializers / Response Body Deserializers (Completed, End-to-End Verified)

- Request body: `[Body<TMySerializer>]` accepts types implementing `IRequestBodySerializer<paramType, HttpContent>` (closed: generated code calls `Serialize(...)` without type arguments) or `IRequestBodySerializer<HttpContent>` (open: generated code emits `Serialize<paramType>(...)`); anything else reports `RF0016` (message updated to list supported serializers). Non-`HttpContent` transport bodies (`TRequestBodyContent != HttpContent`) were not yet supported at this stage because `BeforeSend` and ownership tracking were modeled around `HttpContent`.
- Response body: `[Response<TMyDeserializer>]` accepts types implementing `IResponseBodyDeserializer<HttpResponseMessage, TReturn>` (closed: `Parse(...)` without type arguments) or `IResponseBodyDeserializer<HttpResponseMessage>` (open: `Parse<TReturn>(...)`); otherwise reports `RF0018`.
- Generator notes: `BodyModel.IsClosedSerializer`/`ResponseModel.IsClosedDeserializer` booleans determine whether to emit type arguments; custom serializer type names must not get a `RequestBodySerializer.` prefix (otherwise `global::RestFetch.RequestBodySerializer.global::UpperSerializer` causes `error CS7000: Unexpected use of an aliased name` + `CS0117`), so `Parser` distinguishes via `isCustomSerializer`.
- Generic `TReturn?` gotcha: on `IResponseBodyDeserializer<in TResponse, TReturn>`, `TReturn?` for a **value type** `TReturn` is simply `TReturn` (unconstrained), so implementing `IResponseBodyDeserializer<HttpResponseMessage, int>` must declare `Task<int>`—writing `Task<int?>` fails with `CS0738`.
- Verified (in temporary project, deleted): `/u type=StringContent ct=text/x-upper body=ABC` (closed), `/e ... ct=text/x-echo body=echo:42` (open), `skipped=5` (closed custom deserializer returning content length, while default Json path returned `12345`).

### P3 Remaining Built-in Request Body Serializers (Completed, End-to-End Verified)

- Added 7 serializers in `src/RestFetch.Common/RequestBodySerializer.cs`: `OctetStreamSerializer` (`Stream` → `StreamContent` + `application/octet-stream`), `SystemString` (`string` → `StringContent`, `text/plain; charset=utf-8`), `ByteArray`, `ByteMemory` (`ReadOnlyMemoryContent`, zero-copy), `Form` (`IEnumerable<KeyValuePair<string,string?>>` → `a=1%202&b=`, `null` values as empty string, matching `FormUrlEncodedContent`), `JsonBuffered` (`ByteArrayContent` + `application/json`, allowing `BeforeSend` to read raw bytes for signing), and `MultipartFormData` (one part per file).
- `JsonBuffered` fast path uses the **non-generic** overload `JsonSerializer.SerializeToUtf8Bytes(value, typeof(TRequestBody), jsonContext)`: the generic overload triggers `CS8620` due to nullability variance between `JsonTypeInfo<TRequestBody>` and parameter `JsonTypeInfo<TRequestBody?>`; reflection fallback remains guarded by `RuntimeFeature.IsDynamicCodeSupported` with `IL2026/IL3050` pragmas.
- Added `src/RestFetch.Common/RestFetchFileInfo.cs`: `(name, fileName, Func<Stream> openRead, contentType)` as recommended form (opens a fresh stream per attempt, retry-safe); `(fileName, byte[], contentType)` from memory (replayable); `(fileName, Stream, contentType)` single-use only (documented); `static FromFileInfo(FileInfo)` fixes field name to `file`.
- Generator: `Parser.IsFileLike` **automatically** routes `FileInfo`/`RestFetchFileInfo` and their `IEnumerable`s to `MultipartFormData` (no explicit `[Body<T>]` needed); explicit `[Body<T>]` permits `JsonBuffered`/`SystemString`/`ByteArray`/`ByteMemory`/`Form`/`OctetStreamSerializer`/`MultipartFormData`, and `RF0016` message lists all built-in serializers.
- Naming constraint: `CA1711` forbids type names ending in `Stream`, so `OctetStream` in the design doc table is named `OctetStreamSerializer` (consistent with `StreamSerializer`), synced to the design doc table.
- Tests: 9 cases in `src/RestFetch.Tests/RequestBodySerializerTests.cs` (`SystemString`, `ByteArray`+`ByteMemory`, `Form` encoding, `JsonBuffered` reflection & `JsonTypeInfo` paths, `OctetStreamSerializer` content type, multi-file and single-file multipart, `FromFileInfo` opening a new stream each time). Total 51 green, Release build 0 warnings.
- Verified (in temporary project, deleted): `/s type=StringContent ct=text/plain; charset=utf-8`, `/f ... body=a=1%202&b=`, `/j type=ByteArrayContent ct=application/json body={"Id":9}`, `/o ct=application/octet-stream`, `/mf ... body=f.txt`, `/one type=MultipartFormDataContent body=g.txt` (auto-dispatch verified).

### P3 SSE Metadata Shapes: `SseEvent` / `SseEvent<T>` / `SseItem<T>` (Completed, End-to-End Verified)

- Runtime addition `src/RestFetch.Common/SseEvent.cs`: `readonly struct SseEvent` (`Id`/`EventType`/`Data` as `string?`) and `readonly struct SseEvent<T>` (`Data` as `T?`), both implementing `IEquatable<T>`/`==`/`!=`/`GetHashCode`, plus implicit conversion `SseEvent<string> → SseEvent` (structs cannot inherit from each other, only share layout).
- `SseEventResult<T>` gained `Id`/`EventType` properties and `FromValue(value, id, eventType)`/`FromException(exception, shouldRethrow, id, eventType)` overloads; `CompleteAsync` forwards metadata so skipping/rethrowing in `IOnSseEventError` never loses metadata.
- Parser (`ResponseAsyncEnumerableDeserializer.ParseCore`) now recognizes `event:` and `id:` lines: `event` applies only to the current message and resets after dispatch; `id` persists across messages as the "last event ID" per SSE spec (verified: a third message without `id:` still carried `2` from the prior message).
- Generator: `ApiMethodModel` added `AsyncEnumerablePayloadType`/`AsyncEnumerableContainer`; `Parser.SseContainerKind` recognizes three known containers (`System.Net.ServerSentEvents.SseItem<T>`, `RestFetch.SseEvent<T>`, non-generic `RestFetch.SseEvent`), treating all other element types as direct data payloads. The deserializer only maps `data → payload`, while generated code wraps at `yield`: `new SseEvent<T>(__item.Id, __item.EventType, __item.Value)`, `new SseEvent(...)`, `new SseItem<T?>(__item.Value, __item.EventType ?? "message") { EventId = __item.Id }` (BCL's `EventId` is an `init` property and must be set in an object initializer).
- Two nullability pitfalls with generic arguments: `TReturn` in `Parse<TReturn>` must have trailing `?` **stripped** (the deserializer returns `SseEventResult<TReturn?>`), while the `__item` declaration restores `?`; the type argument for `SseItem<T?>` must strip `?` first and append a single `?` to avoid emitting `User??`.
- Tests: 5 cases in `src/RestFetch.Tests/SseEventTests.cs` (metadata, implicit conversion, equality, metadata & `ShouldRethrow` preservation on success/failure results). Total 42 green.
- Verified (in temporary project, deleted): `EVENT id=1 type=user data=11/a`, `RAW id=2 type=null data=plain-text`, `BCL eventId=2 type=user data=22`.
- Pending at that time: streaming deserialization of `data` (marked `PARTIAL` at design doc `:1636`).

### P4 Regression Tests: End-to-End Generated Code (Completed)

`src/RestFetch.Tests/GeneratedApiTests.cs` declares API groups directly inside the test project (`_InjectRestFetchSourceGeneratorLocally` in `Directory.Build.targets` injects the generator DLL into all projects, so no extra `OutputItemType="Analyzer"` is needed), using `ScriptedProxy` (returns scripted responses while recording URL/headers/body) across 9 paths: route params + `[Query]` (including `ValueOnly`) + static/dynamic `[Header]` reaching transport, `[Body]` JSON serialization and `Content-Type`, retry until success, retry exhaustion throwing final status code, `[Retry(0)]` not falling back to type-level config, Hook order (success and failure), and per-element SSE yielding.

This round of testing exposed and fixed two generator defects:

- `IAfterResponseHook` previously ran after `ExecuteAsync` (once per pipeline), contradicting the design doc order (`SendAsync → AfterResponse → CreateShouldHandle → OnRetry`). Both `TakeOwnership` and `AfterResponse` were moved inside per-attempt `__Send<MethodName>`: intermediate attempt responses belong to attempt lifetime (disposed by Polly, relying on idempotent `Dispose()`), and the final response is promoted to request lifetime.
- Method-level `[Retry(Ignore = true)]` / `[Retry(0)]` / `[Timeout(Ignore = true)]` previously fell back to type-level configuration (e.g., a POST method with `[Retry(0)]` still inherited class-level retries), violating doc `:1927` ("can be used at the method level to ignore this method"). Added `__HasCompileTimeRetryFor`/`__HasCompileTimeTimeoutFor` boolean arrays so any method-level attribute (including `Ignore`) short-circuits the override chain.

### P4 Benchmarks (Completed)

`src/Benchmark/RestFetchBenchmarks.cs` uses offline `NullProxy : IHttpClientProxy<NullProxy, HttpResponseMessage>` (returns an empty 200 response directly) across four scenarios:

| Scenario | Description |
|---|---|
| `TransportOnly` | Manually invokes `IHttpClientProxyService.SendAsync` + `ResourceManager` as the "transport + response object" baseline |
| `ZeroCostPath` | `Task Ping()` without `[Retry]`/`[Timeout]`: no Polly entry, no `ResilienceContext` allocation |
| `WithRetryPipeline` | `[Retry(1, Delay = 0)]` succeeding on first attempt: pipeline present, single attempt |
| `PathQueryAndHeaders` | `[Param]` + `[Query]` + static/dynamic `[Header]` all enabled |

`--dry` runs warmup only (for CI); `--short` gathers numbers with `Job.ShortRun`. Local machine (Hyper-V VM, `Job.ShortRun`, single run, non-rigorous):

| Method | Mean | Allocated | Relative to TransportOnly |
|---|---|---|---|
| `TransportOnly` | 13.0 ns | 208 B | 1.00× |
| `ZeroCostPath` | 40.4 ns | 456 B | 2.19× |
| `WithRetryPipeline` | 162.6 ns | 456 B | 2.19× (4× latency) |
| `PathQueryAndHeaders` | 112.9 ns | 776 B | 3.73× |

Two conclusions already hold: **framework overhead on the zero-cost path is ≈ 248 B/op (the 2 objects `ApiContext` + `ResourceManager`, matching the design doc's "only two allocations"), and adding a `Retry` pipeline adds zero steady-state allocations** (`ResilienceContextPool` reuse works, adding only ~120 ns of policy dispatch overhead); the 320 B in `[Query]` stemmed entirely from `IQueryStringSerializer` returning `string` (recorded as a follow-up item in the `[Query]` section).

### P3 Type-Level `[Query]` & Design Doc TODO Reconciliation (Historical Record — Type-Level `[Query]` Was Later Removed Per Design Doc to Permit Parameter-Level Only)

- **Type-level `[Query]`**: `Parser.ParseGroup` parsed `[Query]` on types and propagated it through `ParseMethod`/`ParseParameter`; unannotated parameters became query parameters (`ApplyGroupQuery` inherited only `Alias`/`ValueOnly`/`Serializer`, while `IsNonNullableValueType` and generic arguments came from each concrete parameter type). Explicit `[Param]`/`[Body]`/`[Header]`/`[Query]` on parameters always took precedence; `CancellationToken` was excluded; type-level `[Query<T>]` still went through `RF0015`.
- **Design doc TODO reconciliation** (`docs/en-us/HTTP-Client-Design.md`): `:676` type-level `[Query]` → `DONE`; `:1790`/`:1791`/`:1792` three `ApiContext` pooling TODOs → `DONE (not adopted)` citing ADR 0003 (no return point once escaped); `:2323` "overloaded methods should error" → `DONE` (changed to shared pipeline slot + warning diagnostic per ADR 0001).
- **`RF0018` wording**: updated from "not yet implemented, only default Json supported" to "not applicable to this method's return type: `Task<T>` requires `IResponseBodyDeserializer<HttpResponseMessage, ReturnType>`, `IAsyncEnumerable<T>` requires `IResponseAsyncEnumerableDeserializer<HttpResponseMessage>`," covering doc `:1642` ("shape mismatch must error").
- Added 2 tests in `ClassQueryApiTests`: `/search?term=a%20b&page=2` (unannotated parameters automatically become query params) and `/typed/7?name=n` (`[Param]` takes precedence over type-level `[Query]`). Total 62 green.

### P3/P4 Streaming SSE `data` Deserialization (Completed)

- **Contract**: `ISseDataMapper<TReturn>.Map(in ReadOnlySequence<byte> data, JsonSerializerContext? jsonContext)` — mappers receive the **undecoded UTF-8 byte sequence** directly and can feed it straight into `Utf8JsonReader`/`JsonDocument.Parse(ReadOnlySequence<byte>)` without first materializing a `string`. Four implementations: `JsonDataMapper<TReturn>` (`JsonTypeInfo<TReturn>` fast path + reflection fallback), `RawStringDataMapper<TReturn>`, `JsonNodeDataMapper<TReturn>`, `JsonDocumentDataMapper<TReturn>`.
- **Parser**: `ResponseAsyncEnumerableDeserializer.ParseCore` switched to `PipeReader.Create(stream)`. Each `data:` line records only `ReadOnlyMemory<byte>` slices from the pipe buffer; upon dispatch, `PayloadSegment : ReadOnlySequenceSegment<byte>` chains them into a sequence with static `"\n"` inserted between lines — zero payload byte copies.
- **Three pitfalls to remember**:
  1. `AdvanceTo` must not advance past an undispatched event (since `lines` holds slices into it), or recycled buffer memory yields corrupt data; simultaneously, already-parsed bytes must **not be re-parsed**, or `data: xxx` gets appended twice. Solved with `pendingBytes`: track the offset from `consumed` to where parsing paused and slice `result.Buffer.Slice(pendingBytes)` on each read.
  2. A single line may span multiple pipe segments, so `lines` stores a list of segments, and `\n` must be inserted at **line boundaries** rather than segment boundaries (otherwise a 256 KB payload gets 64 spurious `\n` bytes: observed `actual=262208` vs `expected=262144`).
  3. `yield` cannot appear inside a `try` with a `catch`, so cancellation uses a `cancelled` flag + `break`; `await reader.CompleteAsync()` in `finally` is permitted.
- **New tests** (`src/RestFetch.Tests/SseStreamingTests.cs`, 8 cases): multi-line `data` joined with `\n`, comments ignored, CRLF handling, events surviving across 3-byte chunked reads, intact 256 KB single event, `id` persisting across events, chunked JSON parsing, malformed JSON skipped via `DefaultOnSseEventError` (`ShouldRethrow == false`). Total **70** green.
- Doc sync: `:662` SSE parser TODO → `DONE`; `:1638` PARTIAL → `DONE` (noting two trade-offs: giant events enlarge pipe buffers and `pendingBytes` tracking is required); `:1642`/`:1643` return-type validation TODOs → `DONE` (`RF0018` shape awareness).

### P3 Custom `[Param<T>]` Converters + Composable Parameter Roles (Completed, End-to-End Verified)

- **Runtime**: `src/RestFetch.Common/IParamSerializer.cs` defines `IParamSerializer<in TValue, out TReturn>.Serialize(string aliasKey, TValue value)` and `IParamEncodeSerializer<in TValue, out TReturn>.Encode(string aliasKey, TValue value)`. The only difference is who is responsible for URL encoding.
- **Validation (`RF0022`)**: `Parser.ImplementsParamSerializer` picks the expected interface based on `UrlEncode` — `true` requires `IParamEncodeSerializer<paramType, TReturn>`, `false` requires `IParamSerializer<paramType, TReturn>`; non-generic `[Param]` and `[Param<...AutoSerializer>]` use built-in conversion and skip this check. Verified: implementing only `IParamSerializer` with `[Param<T>]` (`UrlEncode` defaults to `true`) reports `error RF0022` at compile time.
- **Emission**: `Emitter.PathSegmentExpression` emits `Convert.ToString(<T>.Encode/.Serialize(<Literal(Alias or paramName)>, value), CultureInfo.InvariantCulture)` when `SerializerType is not null`, and **skips** `Uri.EscapeDataString` (the `Encode` variant encodes itself, avoiding double-encoding `a b` into `a%2520b`).
- **Composable roles**: `Parser.ParseParameter` no longer reports `RF0006` for `distinctRoles.Length > 1`; `Param`/`Query`/`Body` are determined via `distinctRoles.Contains(...)`; `ResolvePathParameters` relaxed its candidate condition from `candidate.Roles.Length != 1` to `candidate.Param is not null`. `[Header]` + `[Param]` and `[Header]` + `[Query]` can now decorate the same parameter; only duplicate attributes of the same kind (e.g., two `[Header]`s) still report `RF0006`.
- **Tests**: 6 cases in `src/RestFetch.Tests/ParamSerializerTests.cs` — `Serialize` controls text without encoding (`/slug/hello-world`), `Encode` encodes exactly once (`/enc/name%3Aa%20b`), `TReturn = int` routes through `Convert.ToString` (`/double/42`), built-in behavior preserved without converter (`/builtin/a b/c`), `[Param] [Header]` on same parameter, `[Query] [Header]` on same parameter. Total **76** green.
- **Generator trade-off (`RestFetchGenerator`)**: **still emit code** even when Error-level diagnostics occur. Skipping emission floods users with misleading `CS0535` ("must implement `IRestFetchApi.Create()`") errors that bury the real `RF00xx` cause; continuing emission isolates errors to the offending method body. Documented in comments on `RegisterSourceOutput`.
- **Docs**: `docs/en-us/HTTP-Client-Design.md:584` (`UrlEncode` interface pairing → DONE + `RF0022`), `:594-596` (custom converter evaluation, no double-encoding, composable roles), and after `:485` (`[Header]` composable with `[Param]`/`[Query]`/`[Body]`).

### P3 Zero-Allocation Per-Parameter `[Query]` (Completed, End-to-End Verified)

- **Contracts (`RestFetch.WebUtilities`)**: added `IQueryStringWriter` (`AppendEncoded(scoped ReadOnlySpan<char>)` / `AppendRaw(span)` / `AppendRaw(char)`), `ref struct ZStringQueryStringWriter` (holds `ref Utf16ValueStringBuilder`, `AppendEncoded` uses `UrlEncoder.Default.Encode` with `ArrayPool<char>` when buffer > 256 chars), `IQueryStringAppender<in T>.Append<TWriter>(ref TWriter, ReadOnlySpan<char> aliasKey, T value)`, and forwarding helper `QueryStringSerializerHelper.Append<TSerializer, TWriter, T>`. `aliasKey.IsEmpty` indicates `ValueOnly = true`.
- **Default implementations**: `QueryString<TEncoder>` implements appenders in `QueryString.Appender.cs` for `sbyte`/`short`/`int`/`long`/`byte`/`ushort`/`uint`/`ulong`/`float`/`double`/`decimal`/`string`; numbers use `TryFormat(..., CultureInfo.InvariantCulture)` without encoding (matching `ToString(InvariantCulture)` in `QueryString.g.cs`), while keys are encoded via `AppendEncoded`.
- **Generator**: added `IsAppender` to `QueryModel`; `Parser.UsesQueryAppender` checks `IQueryStringAppender<paramType>` for explicit `[Query<T>]` (stripping `?` via `WithValueAnnotation` before comparing so `string?` matches `IQueryStringAppender<string>`), and matches the built-in scalar allowlist when non-generic (this list must stay in sync with `QueryString.Appender.cs`); updated `RF0015` message to mention `IQueryStringAppender`.
- **Single-pass URL + query construction**: `EmitUrlBuilder` now emits `var __builder = ZString.CreateStringBuilder(); try { ... } finally { __builder.Dispose(); }`, writing base address, route segments, and query string into the same builder and calling `ToString()` once at the end; removed `EmitQueryCall`/`EmitQueryBuilder`, and `EmitBuildUrlCall`'s parameter list is the name-deduplicated union of path and query parameters (allowing one parameter to serve both roles).
- **Two compile-time hard constraints**: `scoped` on `AppendEncoded` cannot be omitted (passing `stackalloc` spans from serializers fails with `CS8350`); generated code cannot use `using var __builder` (a `using` variable cannot be passed by `ref`, `CS1657`, so a plain local + `try/finally` is required to guarantee pooled buffer return).
- **Measurements**: 100k probe of `id=42&name=a%20b&c`: string-interface path 80 B/op vs. appender path 64 B/op (just the final string itself). Benchmark `PathQueryAndHeaders` dropped from 112.9 ns / 776 B to 95.2 ns / 568 B (`ZeroCostPath` baseline 456 B)—both latency and allocations improved. `dotnet test` 76 passing, `dotnet build -c Release RestFetch.slnx` 0 warnings 0 errors.
- **Docs**: `docs/en-us/HTTP-Client-Design.md:656-670` added `IQueryStringWriter`/`IQueryStringAppender<T>` contracts, precedence (appender > string interface), default supported types, single-pass URL construction, precise definition of "per-parameter zero allocation," and the two hard constraints above.

### P3 `MediaTypeHeaderValue` as Header Value / Generic Method `[Param] T` (Completed, End-to-End Verified)

- **`MediaTypeHeaderValue`**: `Parser.IsFormattableHeaderValue` walks the `BaseType` chain matching `System.Net.Http.Headers.MediaTypeHeaderValue` / `MediaTypeWithQualityHeaderValue`; `DynamicHeaderModel` added `IsFormattable`, and `Emitter` generates `parameter.ToString()` inside `__BuildHeadersN` (skipping `null`). Verified: `new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" }` → `Content-Type: application/json; charset=utf-8`; `MediaTypeWithQualityHeaderValue { Quality = 0.5 }` → `application/json; q=0.5`.
- **Generic methods**: `ApiMethodModel` added `TypeParameterList` (`<T, U>`) and `Constraints` (` where T : ... `). `Parser.Constraints` only reorders without rewriting (`class`/`struct`/`unmanaged`/`notnull` first, `new()` last), since both halves of a `partial` declaration must match constraints verbatim. Type parameter lists and constraints must appear on the public `partial` method, private `__X`, `__BuildUrlN`, and `__BuildHeadersN`; all call sites pass explicit type arguments (`__BuildHeaders5<T>()` may not reference `T` in its parameter list, where inference fails with `CS0411`).
- **Two shape restrictions lifted along the way**: (1) when a request method has no `CancellationToken` parameter, generated code previously passed literal `cancellationToken` (`CS0103`)—now passes `global::System.Threading.CancellationToken.None`, removing the "must have token parameter" check in `IsUnsupported`; (2) `DeclareParameters` no longer invents a `CancellationToken` parameter when the method is parameterless (which caused signature mismatch with the user declaration).
- **Tests**: `GeneratedApi.GetBookById<T>([Param] T book) where T : IBook` + `[Get("/books/{book.bid}/{book.user.uid}")]` → `http://example.test/books/7/9`; `GeneratedApiTests.TypedHeaderValuesAreFormattedThroughToString` / `NullTypedHeaderValueIsSkipped`. Total **79** green, `dotnet build -c Release RestFetch.slnx` 0 warnings 0 errors.
- **Docs**: `docs/en-us/HTTP-Client-Design.md:491` (`MediaTypeHeaderValue` → DONE), `:600` (generic type parameters → DONE, noting verbatim constraint matching and explicit type arguments).

### P3 `IObservable<T>` Return Type (Completed, End-to-End Verified)

- **No new deserializer interface**: `IObservable<T>` shares `IResponseAsyncEnumerableDeserializer<TResponse>`, `ISseDataMapper<TReturn>`, `[OnSseEventError<T>]`, and `SseEvent`/`SseEvent<T>`/`SseItem<T>` with `IAsyncEnumerable<T>`.
- **Runtime adapter** `src/RestFetch.Common/AsyncEnumerableObservable.cs`: `public sealed class AsyncEnumerableObservable<T> : IObservable<T>`, constructor accepts `Func<CancellationToken, IAsyncEnumerable<T>>`; each `Subscribe` creates a new `Subscription` (with its own `CancellationTokenSource`) and starts `PumpAsync`; `Dispose()` sets `_disposed` + calls `Cancel()` (swallowing `ObjectDisposedException`, normal once the request completes); `PumpAsync` checks `_disposed` before `OnNext`, calls `OnCompleted` on normal completion, `OnError` on exception, stays silent on `OperationCanceledException` when cancelled, and disposes CTS in `finally`.
- **Generator**: `Parser.AsyncEnumerableElement` recognizes both `System.Collections.Generic.IAsyncEnumerable<T>` and `System.IObservable<T>`; `Parser.ReturnsObservable` sets `ApiMethodModel.ReturnsObservable`, and `ReturnsAsyncEnumerable = ReturnsAsyncEnumerable(...) || ReturnsObservable(...)` to reuse `EmitAsyncEnumerableMethod`; the private iterator returns `IAsyncEnumerable<elementType>`, the public method returns the adapter, and the subscription token parameter is named `__subscriptionToken` (substituting the user's `CancellationToken` parameter if declared, otherwise appended).
- **Tests**: `GeneratedApi.StreamEventsAsObservable()` (`IObservable<string?>`, `[Get("/events-observable")]`) + `RecordingObserver<T>`; `ObservableStreamsEventsAndCompletes` (`data: a`/`data: b` items + `OnCompleted`), `DisposingObservableSubscriptionCancelsTheRequest`. Total **81** green, Release 0 warnings 0 errors.
- **Docs**: `docs/en-us/HTTP-Client-Design.md:1656` (TODO → DONE, with four semantic rules).
- **Deferred**: custom `Task` types (`:1657`), OpenAPI (`:2333`), u8 `string` (`:2343`, requires interface changes).

### P3 `[Metadata]` / `[IdGenerator<T>]` / `[HttpClientProxy<T>]` / Method-Level `[BaseAddress]` (Completed, End-to-End Verified)

These four attributes previously had only definitions and documentation while the generator ignored them (`metadata` always `null`, ID always `RequestIdGenerator`, `Create()` always `HttpClientProxy`, `[BaseAddress]` type-level only). Now fully wired:

- **Models**: `MetadataModel(string Key, string? Value)`; `ApiGroupModel.ProxyTypeName`/`IdGeneratorTypeName`; `ApiMethodModel.BaseAddress`/`IdGeneratorTypeName`/`StaticMetadata`; `ParameterModel.DynamicMetadata`.
- **Parsing**: `Parser.GetTypeArgumentAttribute(symbol, attributeName, requiredInterface, diagnostics)` handles `[HttpClientProxy<T>]`/`[IdGenerator<T>]` uniformly (not implementing `IHttpClientProxyService<HttpResponseMessage>` reports `RF0023`; not implementing `IRequestIdGenerator` reports `RF0024`); `Parser.ParseStaticMetadata(ISymbol, ...)` accepts only 2-arg forms (1-arg `[Metadata(key)]` on methods reports `RF0004`; `null` value is valid); `ParseParameter` collects parameter-level `[Metadata("key")]` into `DynamicMetadata` and reports `RF0004` if more than one; `GetBaseAddress(ISymbol)` now reads method-level attributes too.
- **Emission**: `EmitInfrastructure` drives `Create()`/`Create(string)` with `var proxyType = group.ProxyTypeName ?? "global::RestFetch.HttpClientProxy";`; `id: <IdGeneratorName(group, method)>.NextId()` (method-level > type-level > built-in); `metadata: <MetadataInitializer(method)>` (`null` when none declared, else `new Dictionary<string, object?>(staticCount + dynamicCount)` populated item by item); `EmitUrlBuilder` resolves base address via `method.BaseAddress ?? group.BaseAddress`.
- **Shape constraint**: `IsUnsupported` no longer rejects parameters without URL/body roles unconditionally—parameters annotated with `[Metadata("key")]` are valid (they flow only into the dictionary).
- **Tests** `src/RestFetch.Tests/AttributeWiringTests.cs`: `FixedIdGenerator` (`NextId() => new(4242L)`), `WiredProxy` (records `ApiContext`), `WiredApi` (type-level `[BaseAddress("http://type.test")]` + `[HttpClientProxy<WiredProxy>]` + `[IdGenerator<FixedIdGenerator>]`); four tests cover Metadata materialization (static `source` + dynamic `user`), ID replacement (`Id == 4242`), factory replacement (`Create()` returns `WiredProxy`), and method-level `[BaseAddress]` override (`http://method.test/override` vs. `http://type.test/meta`). Total **85** green, Release 0 warnings 0 errors (`Assert.Equal` asserts `api.Client.BaseAddress` is `null`: `[BaseAddress]` is used when composing URLs, not written back onto the proxy).
- **Docs**: added "Generator Behavior" paragraphs (precedence, zero allocation, `RF0023`/`RF0024`/`RF0004`) to the `IdGenerator`, `HttpClientProxyAttribute`, and `MetadataAttribute` sections of `docs/en-us/HTTP-Client-Design.md`.

### P4 Regression Tests for Policies & Request Bodies (Completed, 90/90 Passing)

Added coverage for five previously uncovered behaviors, uncovering and fixing two real bugs in the process.

- **`src/RestFetch.Tests/PolicyTests.cs`**: `OnlyServiceUnavailable : IRetryPredicate` (custom predicate retrying only on 503 or exceptions), `TrackingStreamFactory : IStreamFactory` + `TrackingStream : MemoryStream` (tracks creation/disposal counts), `PolicyProxy` (returns queued status codes while recording `Calls` and request `Content-Type`), `PolicyApi` (`[Retry(2, Predicate = typeof(...))]`, `[AllowAnyStatusCode]`, `[Timeout(AttemptTimeout = 0.05)]`, `[Body] JsonBody<PolicyPayload>`, `[Body] IStreamFactory`). Five test cases lock down: custom predicate replacing default predicate, `[AllowAnyStatusCode]` suppressing the exception factory, attempt timeout throwing `RestFetchTimeoutException`, `JsonBody` buffer returning upon request completion, and stream factory creating a fresh stream per attempt.
- **Bug 1: `JsonBody<T>` sent no `Content-Type`.** `RequestBodySerializer.JsonBody.Serialize` returned `new ReadOnlyMemoryContent(...)` as-is, which carries no media type, sending JSON requests without a `Content-Type` header. Fixed by explicitly setting `application/json` (matching `OctetStreamSerializer`).
- **Bug 2: `IStreamFactory` was invoked only once.** Serialization occurred at method entry (`EmitBody`), handing the same `StreamContent` to transport across retries so the second attempt sent an already-exhausted stream—directly violating ADR `0008` ("factory yields a fresh stream per attempt"). Fix: `EmitBody` only takes ownership of the `IStreamFactory` parameter without creating `__body`; `__Send{Method}` gains an `IStreamFactory? __streamFactory` parameter, constructs `new StreamContent(__streamFactory.CreateStream())` inside **each attempt**, and disposes only factory-produced content in `finally` (caller-supplied content remains request-scoped); to keep state tuple arity unchanged, slot 4 carries the factory itself instead of `__body`.
- **Environment note**: `dotnet test -c Release` locally errored with `Invalid platform type: anycpu` (unrelated to code), so tests were run in Debug; in `Release`, `CA1861` is an error requiring array arguments to be hoisted to `private static readonly` fields.

### P3 BaseAddress Precedence (Completed, End-to-End Verified)

- **Rule**: compile-time method-level `[BaseAddress]` > runtime `IHttpClientProxyService.BaseAddress` (API group type-level) > compile-time type-level `[BaseAddress]`. Runtime configuration always overrides compile-time configuration except for compile-time method-level overrides—there is no "runtime method-level BaseAddress" API (an API group instance holds a single proxy).
- **Implementation**: `Emitter.EmitUrlBuilder` emits `method.BaseAddress is not null ? "<method literal>" : group.BaseAddress is not null ? (Client.BaseAddress ?? "<type literal>") : Client.BaseAddress`. When method-level exists, **no code** reading `Client.BaseAddress` is emitted.
- **Test**: `AttributeWiringTests.RuntimeProxyBaseAddressIsUsedWhenNoMethodLevelBaseAddress` (runtime `proxy.BaseAddress = "http://runtime.test"` → `/meta` uses runtime value; `[BaseAddress("http://method.test")]` on the same instance retains the compile-time value). Total **91** green.

### Dependency Injection Extensions `RestFetch.Extensions` (Historical Initial Version — Later Refactored to Last-Write-Wins Overwrite Semantics + Modern Keyed DI; See Final Section and `API.md` Section 7)

Rewritten in "minimalist form + `TryAdd` first-registration-wins," replacing the reference-only `HttpClientFactoryExtensions`.

- **Files**: `src/RestFetch.Extensions/RestFetchServiceCollectionExtensions.cs` (old reference implementation deleted), `src/RestFetch.Extensions/README.md` (template placeholder replaced).
- **API** (three members inside `extension(IServiceCollection)`, all returning `IHttpClientBuilder` for chaining `ConfigurePrimaryHttpMessageHandler`):
  - `AddRestFetchApi<TApiImpl>(string? baseAddress, string? httpClientName, Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure)`;
  - `AddRestFetchApi<TApi, TApiImpl>(...)` (`TApiImpl : class, TApi, IRestFetchApi<TApiImpl, HttpResponseMessage>`);
  - `AddRestFetchApiService<TApiImpl>(...)` (registers keyed service only, enabling multiple configurations for the same implementation).
- **Conventions**: key fixed to `typeof(TApiImpl)`; all registrations used `TryAdd*`, so replacing transport meant registering `IHttpClientProxyService<HttpResponseMessage>` under the same key before `AddRestFetchApi`; removed `KeyedService.AnyKey` fallback (wrong keys threw `InvalidOperationException`) and `AddKeyedRestFetchApi<TKey, TApi, TApiImpl>` (dual registration under the same key could silently overwrite user registrations); API group constructed via `Create(true, clientProxy)` without owning the proxy; default client name `typeof(TApiImpl).FullName`; `TResponse` fixed to `HttpResponseMessage`.
- **Request ID bypasses DI**: remains compile-time selected `IRequestIdGenerator` (`[IdGenerator<T>]` or default `RequestIdGenerator`)—ID generation must be an allocation-free, inlineable static call.
- **No trailing-slash normalization on `BaseAddress`** (avoids runtime `TrimEnd` diverging from "what you specify is what you get").
- **Tests** `src/RestFetch.Tests/DependencyInjectionTests.cs` (6 cases): default transport is `HttpClientProxy` with `Build()` called, `configure` sets runtime `BaseAddress`, separated `TApi`/`TApiImpl` registration, pre-registered transport wins (`TryAdd` semantics), `AddRestFetchApiService` registers keyed only, duplicate registration is idempotent. Total **97** green.
- **Pitfall**: `TApi` cannot be an interface inheriting `IRestFetchApi<...>`—static abstract members lack a most specific implementation across interface inheritance chains, failing with `CS8920` when used as a type argument; tests use marker interface `IGeneratedApiContract` instead.

### Full `await` Audit: Unified `ConfigureAwait(false)` Semantics (Completed, 97/97 Passing)

Audit scope: generated code emitted via `-p:EmitCompilerGeneratedFiles=true` into `GeneratedFiles/**` (line-by-line review of 154 `await` sites) + runtime (`RestFetch.Common`/`WebUtilities`/`Extensions`, 11 `await` sites).

- **Unified semantics**: the `ConfigureAwait` `bool` means "whether to capture the caller's `SynchronizationContext`." Default `false` → emitted `await` appends `.ConfigureAwait(false)`; `true` → no suffix (preserves context, e.g., for UI updates).
- **3 genuine bugs fixed**:
  1. `Emitter.ConfigureAwaitSuffix(bool)` had inverted polarity relative to docs (previously appended only on `true`), causing all hooks (`BeforeSend`/`AfterResponse`/`ExceptionFactory`/`OnSuccess`/`OnError`/`OnSseEventError`) as well as default exception factories and deserializers to capture the caller's context by default—the exact opposite of the design doc's "hooks use `ConfigureAwait(false)` by default." Fixed to `captureContext ? "" : ".ConfigureAwait(false)"`.
  2. `[Body]` serialization used an inline ternary (`body.ConfigureAwait ? ";" : ".ConfigureAwait(false);"`), opposite in polarity to `ConfigureAwaitSuffix`, giving contradictory behavior for the same property; unified to call `ConfigureAwaitSuffix`.
  3. `ReadAsStreamAsync` in the `Stream` return shape reused the `[Response(ConfigureAwait)]` toggle, improperly applying a user switch to an internal framework call; changed to unconditional `.ConfigureAwait(false)`.
- **Runtime gap fixed**: `ResponseBodyDeserializer.JsonNodeDeserializer`/`JsonDocumentDeserializer` previously used `await using var stream = await ...`, where `await using` cannot attach `ConfigureAwait` to `DisposeAsync` (`ConfiguredAsyncDisposable` is not a `Stream` and cannot be typed as one); replaced with explicit `try/finally { await stream.DisposeAsync().ConfigureAwait(false); }`.
- **`await foreach`**: generated code does not use `await foreach` (iterators deliberately use `bool MoveNextAsync()` + `yield` so `IOnError` can be called in `try-catch`); the sole site in runtime (`AsyncEnumerableObservable.PumpAsync`) already had `.ConfigureAwait(false)`.
- **All other non-configurable await sites** (transport `SendAsync`, Polly `ExecuteAsync`, iterator `MoveNextAsync`/`DisposeAsync`, `__Send*` helper internals, `Timeout` linked CTS waits) already had `.ConfigureAwait(false)`—verified no omissions.
- Docs: updated `#### ConfigureAwait(false)` (under Body) in `docs/en-us/HTTP-Client-Design.md` with two paragraphs defining the library-wide convention, and fixed 10 examples that had inverted `(ConfigureAwait = true)` to `(ConfigureAwait = false)`.

## Four Code Cleanliness Improvements (Completed)

- `ConfigureAwait` `bool` represents whether to capture the synchronization context with no semantic inversion: default `false` emits `.ConfigureAwait(false)`, and `true` emits bare `await x` (no suffix, semantically equivalent to `.ConfigureAwait(true)`); synchronized XML docs on 8 attributes, `Style-Conventions.md`, and the `#### ConfigureAwait(false)` section of the design doc.
- Added `src/RestFetch.Common/ThrowHelper.cs`: `Throw`/`ThrowArgumentNull<T>`/`ThrowObjectDisposed`/`ThrowArgumentOutOfRange`/`ThrowArgumentException`/`ThrowInvalidOperation`/`ThrowNotSupported`/`ThrowUnsafeRetryHttpMethod`/`ThrowUnsafeRetryHttpRequestBody`/`ThrowRestFetchTimeout`, all marked `[DoesNotReturn]`. Replaced all `throw new` in runtime and generated code with `ThrowHelper` calls.
- **Measured constraint**: Roslyn does not leverage `[DoesNotReturn]` for definite assignment analysis (`CS0165`) or "not all code paths return a value" (`CS0161`)—reproduced in both `Temp/dnr` (cross-assembly) and `Temp/dnr2` (same-assembly). Therefore bare `throw;` at the end of `catch` must remain (it allocates no exception), and `__Send*` was changed to return `ValueTask<(HttpResponseMessage? Response, bool TimedOut)>` so the caller translates timeouts via `if (__timedOut) { ThrowHelper.ThrowRestFetchTimeout(...); }`, avoiding definite-assignment reliance after `try`.
- All `class`/`record` types without subclasses are marked `sealed` (exception: `QueryString<TEncoder>`, subclassed by `QueryString` with `protected` members); `RestFetchException`/`HttpClientProxyOptions` remain `abstract`; 6 Hook attributes sealed.
- Non-virtual runtime methods under 10 lines with at most one `if` annotated `[MethodImpl(AggressiveInlining)]` (`RequestId`/`SseEvent`/`SseEventResult`/internal `ResourceManager` methods/generated `Create` and `__ThrowIfBuilt`/`QueryStringSerializerHelper`/`ZStringQueryStringWriter.AppendRaw`); `[MethodImpl]` cannot be applied directly to properties (`CS0592`).
- Recorded all four conventions in `docs/en-us/Style-Conventions.md` (exceptions, types & inlining, `ConfigureAwait` pass-through).


## Migrating SSE Parser to `RestFetch.WebUtilities` (Completed, 100/100)

- **Motivation**: The parser previously lived in `src/RestFetch.Common/ResponseAsyncEnumerableDeserializer.cs`, forcing non-RestFetch consumers who wanted to reuse it to pull in the entire Core package.
- **New location** (all under `src/RestFetch.WebUtilities/`, zero Core dependency):
  - `SseEventParser.cs`: `ParseAsync<T, TMapper>(PipeReader, JsonSerializerContext?, CancellationToken)`; byte slicing + `PipeReader`, zero `data` copying and zero intermediate `string`s; parses `data:`/`event:`/`id:`/`retry:` (`event` scoped to current message; `id`/`retry` persist across messages), handles CRLF, joins multi-line `data` with `\n`.
  - `SseEventResult.cs`: Rust-like `Result` carrying `Id`/`Event`/`Retry`/`Value`/`Exception`/`ShouldRethrow`/`IsSuccess` and `WithShouldRethrow(bool)`. The parser never throws domain exceptions; failed events default `ShouldRethrow` to `true`.
  - `ISseDataMapper.cs`: `ISseDataMapper<T>.Map(in ReadOnlySequence<byte>, JsonSerializerContext?)` + `SseJsonDataMapper<T>`/`SseRawStringDataMapper<T>`/`SseJsonNodeDataMapper<T>`/`SseJsonDocumentDataMapper<T>`.
  - `SseEvent.cs` (existing type): added `SseEvent<string>` → `SseEvent` implicit conversion; fields are `Id`/`Event`/`Retry`/`Data`.
  - `ThrowHelper.cs` (`internal`): package-local `[DoesNotReturn]` helper with no dependency on Core's namesake.
- **Core reduced to a thin adapter**: `ResponseAsyncEnumerableDeserializer` obtains the stream from `HttpResponseMessage`, builds a `PipeReader`, enumerates parser results, passes failed events to `[OnSseEventError<T>]`, and updates `ShouldRethrow` (exceptions thrown by the handler are treated as abort requests).
- **Dependency change**: `src/RestFetch.Common/RestFetch.Common.csproj` added a `ProjectReference` to `RestFetch.WebUtilities` (`packages.lock.json` recomputed via `--force-evaluate`), so the `RestFetch.Common` package now carries that dependency.
- **Generator**: updated container type name from `global::RestFetch.SseEvent` to `global::RestFetch.WebUtilities.SseEvent`, added `__item.Retry` to constructor args, populated `Event` on BCL `SseItem<T>` from `__item.Event`, and updated `Parser.SseContainerKind` name checks.
- **Tests**: rewrote `SseEventTests` (`Event`/`Retry`/`WithShouldRethrow`), added `RetryFieldIsParsedAndPersistsAcrossEvents` and `ParserIsUsableDirectlyOnPipeReader` to `SseStreamingTests` (driving `SseEventParser` directly with a `PipeReader`, proving independence from Core) → **100** total tests green.

## Adding "Tests + Native AOT Smoke" to CI (Completed)

- **Problem**: `.github/workflows/lint.yml` and `release.yml` only ran per-project `./build.sh` (`dotnet publish -c Release`) and packaging, **never running `dotnet test`** and performing no real AOT publish step—a glaring gap for a library whose core value proposition is Native AOT.
- **Tests**: added `dotnet test src/RestFetch.Tests/RestFetch.Tests.csproj -c Release` to both workflows (always in `lint`, prior to packing in `release`).
- **AOT Smoke** (`lint.yml`): `sudo apt-get install -y clang zlib1g-dev`, then
  `dotnet publish src/RestFetch.Examples/RestFetch.Examples.csproj -c Release -r linux-x64 -p:AotSmoke=true -p:RestoreLockedMode=false --self-contained -o ./artifacts/aot`,
  executing the native binary and asserting `grep -q 'User: 114514 - demo'`.
- **Three implementation constraints encountered**:
  1. Cannot pass `-p:PublishAot=true` globally: it propagates to `RestFetch.SourceGenerator` (`netstandard2.0`) and fails with `error NETSDK1207: Ahead-of-time compilation is not supported for the target framework`. Solved with an in-project `PropertyGroup` gated by `Condition="'$(AotSmoke)' == 'true'"` setting `PublishAot`/`PublishTrimmed`.
  2. `-p:RestoreLockedMode=false` is mandatory: AOT introduces `Microsoft.DotNet.ILCompiler` / `Microsoft.NET.ILLink.Tasks` and RIDs that mismatch the lockfile (`NU1004`). Note this rewrites lockfiles with RIDs, so locally restore afterward using `dotnet restore --use-lock-file --force-evaluate -p:Configuration=Release` per `AGENTS.md`.
  3. Reflection-fallback `IL2026`/`IL3050` warnings **cannot** be suppressed with `#pragma warning disable` (trimming analysis operates on IL, ignoring source pragmas and making `ilc` exit with code 1); they require `[UnconditionalSuppressMessage]` at 5 sites: `JsonBody<T>.SerializeByReflection`, `RequestBodySerializer.Json.CreateByReflection`, `RequestBodySerializer.JsonBuffered.SerializeByReflection`, `ResponseBodyDeserializer.Json.ParseByReflection`, and `SseJsonDataMapper<T>.DeserializeByReflection`.
- **Example project changes**: added `[JsonSerializable(typeof(User))] public sealed partial class ExampleJsonContext: JsonSerializerContext` to `src/RestFetch.Examples/C12.cs`, annotated two methods with `[Response(JsonContext = typeof(ExampleJsonContext))]`, and set `JsonSerializerIsReflectionEnabledByDefault=false` in the `AotSmoke` property group so the smoke test also verifies all JSON uses source-generated `JsonTypeInfo`. Verified locally: `dotnet publish ... -r win-x64 -p:AotSmoke=true` produces a native binary printing `User: 114514 - demo` (exit code 0).
- **Fixed along the way**: `src/RestFetch.Tests`/`src/RestFetch.Examples`/`src/Benchmark` explicitly set `PlatformTarget=anycpu` in their Release property groups, causing `dotnet test -c Release` to fail with `Invalid platform type: anycpu. Valid platform types are X86, X64, ...`; removing that line lets the SDK pick its default (specific architectures still use `-p:Arch=x64`).

## OpenAPI Pre-Compilation Codegen & `rfapi` Native AOT CLI (Completed, 103/103)

Decision rationale in [ADR-0012](./adr/0012-openapi-precompilation-codegen.md); full edge cases and practical pitfalls in [OpenAPI Edge Cases and Practical Pitfalls Handbook](./OpenApi-Edge-Cases-and-Pitfalls.md).

- **Phase 1 (MVP)**: In-memory engine `RestFetch.OpenApi` (`Microsoft.OpenApi` 3.11.1 + YAML) and CLI tool `RestFetch.OpenApi.Cli` (`rfapi`, .NET 11 RID-specific Native AOT packaging matrix `win-x64`/`osx-arm64`/`linux-x64`/`linux-arm64`/`any` + `openapi-cli.yml` 9/9 CI + sequential publishing in `release.yml`); supports property-style `sealed record`s, `JsonStringEnumConverter<TEnum>`, integer enum `x-enumNames`, deterministic ordering, and structured diagnostics `RFOPEN001`–`RFOPEN007`.
- **Phase 2 (Advanced Schemas & Response Shapes)**: `allOf` composition flattening, `discriminator` polymorphism (`[JsonPolymorphic]`/`[JsonDerivedType]` + duplicate discriminator rejection), OpenAPI 3.1 `const`, `text/event-stream` SSE (`IAsyncEnumerable<SseEvent<T?>>`), `multipart/form-data` (`RestFetchFileInfo[]`), and `ReturnApiResponse` (`Task<ApiResponse<T?>>`).
- **Phase 3 (MSBuild Pre-Compilation Incremental Integration)**: `RestFetchOpenApiGenerateTask` + `build/` / `buildTransitive/` + self-contained `build/tasks/net11.0/` packaging; deterministic manifest + content-diff timestamp preservation for zero-rebuild incremental builds, `@(FileWrites)` clean tracking, and VS FUTDC.
- **Engineering & C# 15 `union`**:
  - Tag/Path glob filtering (`IncludeTags`/`ExcludeTags`/`IncludePaths`/`ExcludePaths`) combined with `IncludeUnusedSchemas = false` DTO tree-shaking;
  - `rfapi init`, AOT zero-reflection JSONC `rfapi.json`, selective `--client` generation, and remote `-H|--header` `${ENV_VAR}` expansion;
  - Discriminator-less `oneOf`/`anyOf` and OpenAPI 3.1 multi-type schemas map by default to **C# 15 `union`** (non-shadowing multi-object variants automatically attach `JsonUnionTypeStructuralClassifier`; conflicting/shadowed/string-enum unions fall back cleanly to `JsonNode` + `RFOPEN002`; toggleable via `UseCSharp15Unions = false` / `--no-csharp15-unions`).
- **Real-world industrial spec stress tests & co-fixes**: GitHub REST API (13.62 MB, 8,003 files / 1,281 endpoints, including live zero-reflection invocation of `GET /repos/TeyvatNoah/RestFetch`) and OpenAI OpenAPI 3.1 (1.31 MB, 1,280 files / 148 endpoints) both compiled end-to-end with `0 Warning(s), 0 Error(s)`, while fixing `SYSLIB1031`, `SYSLIB1227`, `SYSLIB1242`, non-fatal OpenAPI lint tolerance, automatic route placeholder completion, skipped hand-written base-less companion `partial class` files, false rejection of `[Body] JsonNode`, and C# 15 pattern-matching unwrapping of nullable value-type `[Body] TUnion?`.

## Core JSON Default Options Dual-Path Split (Completed, 103/103)

- Split `RequestBodySerializer` and `ResponseBodyDeserializer` each into `DefaultAotOptions` (zero reflection, CamelCase, CJK `JavaScriptEncoder`, plus 12 built-in `EmptyStringTo*Converter`s on deserialization) and lazily loaded `ReflectionDefaults.Options` (accessed only when `JsonSerializer.IsReflectionEnabledByDefault` is `true`, fully trimmable by ILLink under Native AOT; omitting `JsonContext` throws `ThrowHelper.ThrowAotReflectionUnavailable` under AOT and falls back to reflection under JIT).
- Removed deprecated `DefaultOptions` from `JsonOptionsCache` and maintained dedicated single-layer `ConditionalWeakTable` fast paths (`GetForDefaultSerializer` / `GetForDefaultDeserializer`) for default AOT serializer/deserializer options.

## Native Rust Transports (Hyper / Impersonate), `[TransportDefaults]`, and Modern Keyed DI (Completed, 118/118)

Initial PoC evaluation in [Hyper-Transport-PoC-Report.md](./Hyper-Transport-PoC-Report.md); full architectural decisions, fingerprint measurements, and pitfalls in [Native-Transports-Decisions-and-Pitfalls.md](./Native-Transports-Decisions-and-Pitfalls.md).

- **`[TransportDefaults]` (`RestFetch.Common` + `RestFetch.SourceGenerator`)**: Custom `IHttpClientProxy<TSelf, TResponse>` implementations can declare default `ExceptionFactory`, `RetryPredicate`, `BodySerializer`, `ResponseDeserializer` (supporting either a complete nested suite isomorphic to `RestFetch.ResponseBodyDeserializer` or a single-type fallback), and `AsyncEnumerableDeserializer`, completely eliminating per-method boilerplate and `RF0026` for custom transports.
- **`RestFetch.Transport.Hyper` (pure Rust `hyper 1.x` + `rustls 0.23`)**: Dedicated `rf_hyper_*` C-ABI, zero-copy `BodySpan` + pull-based `rf_hyper_body_read` streaming backpressure, generational handle table + `oneshot` exactly-once cancellation, pure-Rust gzip/deflate/brotli, HTTP/HTTPS `CONNECT` proxies, safe redirects, Keyed DI (`ScopedBaseAddressHyperProxy` sharing Tokio runtime while isolating `BaseAddress`), 4-RID single-`.nupkg` packaging, and 9/9 CI matrix (`hyper-transport.yml`).
- **`RestFetch.Transport.Impersonate` (Rust `wreq 6` + `wreq-util 3` + BoringSSL)**: Dedicated `rf_imp_*` C-ABI (coexists in-process with Hyper with zero symbol conflicts), stringified `BrowserProfile` (100+ browser profiles including Chrome 149 / Edge 148 / Firefox 151 / Safari 26.4 / Opera / OkHttp / `Random` / `WeightedRandom`) and `BrowserPlatform`, gzip/deflate/br/zstd, Cookie Store, HTTP/HTTPS/SOCKS5/SOCKS5h proxies, Keyed DI, 4-RID single-`.nupkg` packaging, and 9/9 CI matrix (`impersonate-transport.yml`).
- **Fingerprint verification & offline regression suite**: Verified JA4, GREASE, CertComp, ALPS, `X25519MLKEM768`, Akamai H2, and header wire order for Chrome 149 / Edge 148 / Firefox 151 / Safari 26.4 live against `https://tls.peet.ws/api/all`; added a zero-external-dependency local TCP TLS `ClientHello` byte-level parser regression suite in `ImpersonateTransportTests`.
- **`RestFetch.Extensions` overwrite-semantics refactor**: Removed implicit `TryAdd*` that risked `AddHttpClient` split-brain, upgraded all `Add*` methods to standard Last-Write-Wins atomic overwrites, and added `AddKeyedRestFetchApi`, `AddKeyedHttpClientProxyService`, `AddRestFetchApiWithProxy`, `AddKeyedRestFetchApiWithProxy`, and explicit idempotent `TryAddDefaultHttpClientProxyService`.
- **Verification status**: Local `dotnet test -c Release src/RestFetch.Tests/RestFetch.Tests.csproj` **118/118 green** (0 warnings, 0 errors); GitHub Actions `Hyper Transport` and `Impersonate Transport` 4-OS matrices (`win-x64`/`linux-x64`/`linux-arm64`/`osx-arm64`) all green.

## Built-in `ByteArray` Response Deserializer & Auto-Dispatch (Completed, 165/165 Managed Tests Green)

- **Runtime deserializers**: Symmetrically added `ByteArray : IResponseBodyDeserializer<TResponse, byte[]>` and `ApiResponse.ParseByteArray(...)` to `ResponseBodyDeserializer` (`RestFetch.Core`), `HyperResponseDeserializer`, and `ImpersonateResponseDeserializer`; accepts any `Content-Type`, returns a cached empty `Array.Empty<byte>()` task on `204`/`304`/`ContentLength == 0`, and keeps `TResponse` ownership inside `ResourceManager` (disposed automatically before returning). Added `ReadAsByteArray()` / `ReadAsByteArrayAsync(CancellationToken)` to `HyperResponse` and `ImpersonateResponse` (single copy from `BodySpan` in buffered mode; `ContentLength`-sized buffer in streaming mode).
- **Metadata & source-generator auto-routing**: Appended `ByteArray` to `ReturnTypeKind`; added `ByteArray` to `IsFullResponseDeserializerSuite`; updated `ModelExtractor` and `MethodEmitter` to auto-route `Task<byte[]>`, `ValueTask<byte[]>`, `Task<byte[]?>`, `ValueTask<byte[]?>`, `Task<ApiResponse<byte[]>>`, and `ValueTask<ApiResponse<byte[]>>` to `{root}.ByteArray.Parse(...)` and `{root}.ApiResponse.ParseByteArray(...)` without emitting `RestFetch0100`, while preserving the same `ExceptionFactory`, `TotalTimeout`, `OnSuccess`, and non-null check semantics as `Json`/`PlainText`.
- **Tests & documentation**: Added `ByteArrayDeserializerTests` (direct deserializer, arbitrary `Content-Type`, empty bodies, automatic `HttpResponseMessage` disposal, `OnSuccess` / `ReturnTypeInfo`, `[AllowAnyStatusCode]`, non-null enforcement, and `CSharpGeneratorDriver` emission/diagnostic verification) and extended `HyperTransportTests` / `ImpersonateTransportTests`; synchronized English/Chinese `README`, `API.md`, design docs, `Native-Transports-Decisions-and-Pitfalls.md`, package `README`s, and `skills/restfetch/`.
