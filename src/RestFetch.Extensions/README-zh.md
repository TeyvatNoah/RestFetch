# RestFetch.Extensions

[English](./README.md) | 简体中文

面向 [RestFetch](https://github.com/TeyvatNoah/RestFetch) 的 `Microsoft.Extensions.DependencyInjection` 与 `IHttpClientFactory` 依赖注入扩展包。

## 安装

```shell
dotnet add package RestFetch.Core
dotnet add package RestFetch.Extensions
```

## 核心特性

- **标准 .NET Last-Write-Wins 覆盖语义**：全部 `Add*` 方法采用原子覆盖注册（同步更新代理、API 与 `IHttpClientBuilder` 配置），在测试宿主（如 `ConfigureTestServices`）中覆写安全无脑裂；仅显式命名的 `TryAddDefault*` 采用幂等注册。
- **原生 Keyed Services 支持**：通过 `AddKeyedRestFetchApi`、`AddKeyedHttpClientProxyService` 与 `AddKeyedRestFetchApiWithProxy` 轻松隔离多区域/多租户客户端。
- **传输无关代理绑定**：`AddRestFetchApiWithProxy<TApiImpl, TResponse>` 及其 Keyed 重载支持将任意 API 客户端绑定到自定义 `IHttpClientProxyService<TResponse>` 传输实现。
- **完整 `IHttpClientBuilder` 链式配置**：返回 `IHttpClientBuilder`，可直接串联 `DelegatingHandler`、`SocketsHttpHandler`、客户端证书与默认请求头。

## 快速开始

```csharp
using Microsoft.Extensions.DependencyInjection;
using RestFetch.Extensions;

// 1) 注册基于 IHttpClientFactory 的 RestFetch API
services.AddRestFetchApi<UsersApi>(
	baseAddress: "https://api.example.com",
	configure: (api, proxy) => {
		api.AddTimeout(new TimeoutOptions(AttemptTimeout: 5, TotalTimeout: 20));
	})
	.ConfigureHttpClient(client => client.DefaultRequestHeaders.Add("X-Env", "prod"));

// 2) 按纯契约接口注册（注意：TApi 不能继承包含 static abstract 的 IRestFetchApi<,>）
services.AddRestFetchApi<IUsersContract, UsersApi>("https://api.example.com");

// 3) 多区域 / 多租户 Keyed 注册
services.AddKeyedRestFetchApi<IUsersContract, UsersApi>(
	serviceKey: "eu-west",
	baseAddress: "https://eu.api.example.com");
```

## 相关文档

- [项目主页](https://github.com/TeyvatNoah/RestFetch/blob/main/README-zh.md)
- [API 参考手册](https://github.com/TeyvatNoah/RestFetch/blob/main/docs/zh-cn/API.md)
