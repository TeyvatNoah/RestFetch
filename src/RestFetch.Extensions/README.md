# RestFetch.Extensions

English | [简体中文](./README-zh.md)

`Microsoft.Extensions.DependencyInjection` and `IHttpClientFactory` integration for [RestFetch](https://github.com/TeyvatNoah/RestFetch).

## Installation

```shell
dotnet add package RestFetch.Core
dotnet add package RestFetch.Extensions
```

## Highlights

- **Standard .NET Last-Write-Wins Semantics**: All `Add*` methods atomically overwrite prior registrations (proxy, API, and `IHttpClientBuilder` configuration), making test-host overrides (`ConfigureTestServices`) safe and predictable. Only explicit `TryAddDefault*` methods use idempotent registration.
- **First-Class Keyed Services**: Supports multi-tenant / multi-region APIs via `AddKeyedRestFetchApi`, `AddKeyedHttpClientProxyService`, and `AddKeyedRestFetchApiWithProxy`.
- **Transport-Agnostic Proxy Binding**: `AddRestFetchApiWithProxy<TApiImpl, TResponse>` and its keyed overload bind any API client to a custom keyed `IHttpClientProxyService<TResponse>`.
- **Full `IHttpClientBuilder` Integration**: Returns `IHttpClientBuilder` for configuring `DelegatingHandler` pipelines, `SocketsHttpHandler`, certificates, and default headers.

## Quick Start

```csharp
using Microsoft.Extensions.DependencyInjection;
using RestFetch.Extensions;

// 1) Register a concrete RestFetch API backed by IHttpClientFactory
services.AddRestFetchApi<UsersApi>(
	baseAddress: "https://api.example.com",
	configure: (api, proxy) => {
		api.AddTimeout(new TimeoutOptions(AttemptTimeout: 5, TotalTimeout: 20));
	})
	.ConfigureHttpClient(client => client.DefaultRequestHeaders.Add("X-Env", "prod"));

// 2) Register by pure contract interface (Note: TApi must NOT inherit IRestFetchApi<,>)
services.AddRestFetchApi<IUsersContract, UsersApi>("https://api.example.com");

// 3) Keyed registration for multi-region / multi-tenant clients
services.AddKeyedRestFetchApi<IUsersContract, UsersApi>(
	serviceKey: "eu-west",
	baseAddress: "https://eu.api.example.com");
```

## Documentation

- [Repository README](https://github.com/TeyvatNoah/RestFetch/blob/main/README.md)
- [API Reference](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/en-us/API.md)
