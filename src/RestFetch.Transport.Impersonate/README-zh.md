# RestFetch.Transport.Impersonate

[English](./README.md) | 简体中文

面向 [RestFetch](https://github.com/TeyvatNoah/RestFetch) 的浏览器 TLS（JA3/JA4、GREASE、BoringSSL）与 HTTP/2（Akamai H2 `SETTINGS`、伪头部顺序、头部大小写）指纹仿真传输层，底层由 Rust [`wreq`](https://github.com/0x676e67/wreq) 与 [`wreq-util`](https://github.com/0x676e67/wreq-util) 驱动。

## 核心亮点

- **100+ 浏览器 Profile**：内置 Chrome（最高 149）、Edge（最高 148）、Firefox（最高 151）、Safari / iOS Safari（最高 26.4）、Opera（最高 131）、OkHttp（最高 5），以及 `BrowserProfile.Random` 与基于 StatCounter 市场份额加权的 `BrowserProfile.WeightedRandom`。
- **完整传输特性集**：支持 BoringSSL TLS、HTTP/2 完整对齐、`gzip`/`deflate`/`br`/`zstd` 自动解压、可选 Cookie Store、HTTP/HTTPS/SOCKS5/SOCKS5h 代理、拉模式流式 SSE 以及代际安全的跨 FFI `CancellationToken` 取消。
- **零样板 RestFetch 集成**：`ImpersonateProxy` 内置 `[TransportDefaults(...)]` 标注，并提供现代 Keyed DI 扩展（`AddImpersonateTransport`、`AddKeyedImpersonateTransport`、`AddImpersonateRestFetchApi`、`AddKeyedImpersonateRestFetchApi`）。
- **Native AOT 与多 RID 开箱即用**：内置 `win-x64`、`linux-x64`、`linux-arm64` 与 `osx-arm64` 预编译原生库。

## 快速开始

```csharp
using RestFetch;
using RestFetch.Transport.Impersonate;

[HttpClientProxy<ImpersonateProxy>]
[BaseAddress("https://tls.peet.ws")]
public sealed partial class FingerprintApi: IRestFetchApi<FingerprintApi, ImpersonateResponse> {
	[Get("/api/all")]
	public partial Task<string> InspectFingerprintAsync(CancellationToken ct = default);
}

using var proxy = new ImpersonateProxy(new ImpersonateClientOptions {
	Profile = BrowserProfile.Chrome149,
	Platform = BrowserPlatform.Windows,
	EnableCookieStore = true
}) {
	BaseAddress = "https://tls.peet.ws"
};

using var api = FingerprintApi.Create(sharedClient: false, proxy).Build();
var json = await api.InspectFingerprintAsync();
```

## Keyed 依赖注入

```csharp
using Microsoft.Extensions.DependencyInjection;
using RestFetch.Transport.Impersonate;

services.AddImpersonateTransport(opts => {
	opts.Profile = BrowserProfile.Chrome149;
	opts.Platform = BrowserPlatform.Windows;
});

services.AddKeyedImpersonateTransport("firefox-proxied", opts => {
	opts.Profile = BrowserProfile.Firefox151;
	opts.Platform = BrowserPlatform.Linux;
	opts.ProxyAddress = "socks5h://127.0.0.1:1080";
});

services.AddImpersonateRestFetchApi<FingerprintApi>("https://tls.peet.ws");
services.AddKeyedImpersonateRestFetchApi<FingerprintApi>(
	serviceKey: "firefox-api",
	baseAddress: "https://tls.peet.ws",
	transportKey: "firefox-proxied");
```
