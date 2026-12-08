# RestFetch.Transport.Impersonate

English | [简体中文](./README-zh.md)

Browser TLS (JA3/JA4, GREASE, BoringSSL) and HTTP/2 (Akamai H2 `SETTINGS`, pseudo-header order, header casing) fingerprint-emulating transport for [RestFetch](https://github.com/TeyvatNoah/RestFetch), powered by Rust [`wreq`](https://github.com/0x676e67/wreq) and [`wreq-util`](https://github.com/0x676e67/wreq-util).

## Highlights

- **100+ Browser Profiles**: Built-in Chrome (up to 149), Edge (up to 148), Firefox (up to 151), Safari / iOS Safari (up to 26.4), Opera (up to 131), OkHttp (up to 5), plus `BrowserProfile.Random` and StatCounter market-share `BrowserProfile.WeightedRandom`.
- **Full Transport Feature Set**: BoringSSL TLS, HTTP/2 parity, `gzip`/`deflate`/`br`/`zstd` automatic decompression, optional Cookie Store, HTTP/HTTPS/SOCKS5/SOCKS5h proxy support, pull-based streaming SSE, and generation-safe cross-FFI `CancellationToken` cancellation.
- **Zero-Boilerplate RestFetch Integration**: Uses `[TransportDefaults(...)]` on `ImpersonateProxy` and modern Keyed DI extensions (`AddImpersonateTransport`, `AddKeyedImpersonateTransport`, `AddImpersonateRestFetchApi`, `AddKeyedImpersonateRestFetchApi`).
- **Native AOT & Multi-RID Ready**: Prebuilt native libraries bundled for `win-x64`, `linux-x64`, `linux-arm64`, and `osx-arm64`.

## Quick Start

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

## Keyed Dependency Injection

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
