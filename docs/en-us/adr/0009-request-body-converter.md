# ADR 0009: Request Body Converter and Transport Request Body

## Context

Earlier terminology referred to the type responsible for "turning a user-declared body type into sendable content" as a "Request Body Serializer" (`IRequestBodySerializer`), and consequently treated the `body` parameter of `BeforeSend` as a "serialized result". That mental model is wrong in two cases:

- HTTP libraries in many languages have only Request and Response abstractions, whereas the BCL adds `HttpContent`. To keep RestFetch decoupled from the BCL, the `body` parameter of `BeforeSend` must be generic, with its type being the **shape required by the underlying transport implementation** rather than the type declared in the user's method signature. Under the default implementation it is `HttpContent`; another transport implementation may use `RequestMessage` or something else.
- Streaming request bodies (`Stream`, `IStreamFactory`) are never "serialized": the converter merely wraps them into `StreamContent`, and bytes are never materialized into readable memory. Here `body` is non-`null` yet unserialized, whereas browser/gateway signing specifically requires raw bytes.

## Decision

Split the two concepts into distinct names and define the `BeforeSend` contract accordingly:

- **Request body converter**: transforms the user-declared body type into the transport request body. It does **not necessarily** serialize; for streaming bodies it merely wraps. The type name `IRequestBodySerializer` is kept for now (to avoid premature API churn; see "Consequences").
- **Transport request body**: i.e., `TRequestBodyContent`. Under the default implementation this is `HttpContent`. It is **`null` only when the request method has no request body (`GET`, `HEAD`, etc.)**; whenever a request body exists, it is guaranteed non-null.
- `BeforeSend` runs in the **attempt scope (inside the Retry execution unit, once per attempt)**, symmetric with `AfterResponse`. This enables recomputing timestamp/nonce signatures on retries, refreshing expired auth tokens, and observing the newly produced instance per attempt for streaming bodies.
- Whether the `body` received by `BeforeSend` is "already serialized" depends on its form: **buffered** (`JsonBody<T>`, `JsonBuffered`) -> serialized, bytes readable, replayable across attempts; **streaming** (`Stream`, `IStreamFactory`) -> unserialized, consumed on read, fresh instance per attempt.

Therefore, "signing the body and appending the signature to URL/Headers" is valid only when the request body is buffered and mutations to `ApiContext.Url` and `ApiContext.Headers` obey retry-idempotency conventions (never appending signature parameters or headers multiple times across retries).

## Status

accepted (revised: `BeforeSend` moved from request scope to attempt scope to align with the Retry execution unit and `AfterResponse`)

## Consequences

- `BeforeSend` cannot assume `body` has readable bytes; signing an unknown form will silently produce an incorrect signature—something that cannot be caught at compile time and must be governed by documentation and the body-form table.
- Three entries—"Transport Request Body", "Buffered Body", and "Streaming Body"—are added to the glossary, and "Request Body Serializer" is renamed to "Request Body Converter", explicitly listing "Serializer" under `_Avoid_`.
- Public type names (`IRequestBodySerializer`, `RequestBodySerializer.Json`, `BodyAttribute.TakeOwnershipOfSerializeResult`) still use `Serializer` terminology. Renaming would affect attribute named parameters (binary and source compatibility) and documentation across the board; it is deferred until a unified pre-1.0 pass, while terminology is corrected in documentation and the glossary now.
- The serializer contract (borrowing, ownership, and truth table) remains unchanged; see ADR 0008.
