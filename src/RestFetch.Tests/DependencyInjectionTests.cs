using System.Net;

using Microsoft.Extensions.DependencyInjection;

using RestFetch.Extensions;

using Xunit;

namespace RestFetch.Tests;

public interface IDiSampleContract {
	Task<string> Hello();
}

public sealed partial class DiSampleApi: IDiSampleContract, IRestFetchApi<DiSampleApi> {
	[Get("/hello")]
	public partial Task<string> Hello();
}

public sealed class DependencyInjectionTests {
	[Fact]
	public async Task AddRestFetchApiInterfaceAndImplResolveSameSingletonAndApplyConfigure() {
		var services = new ServiceCollection();
		services.AddRestFetchApi<IDiSampleContract, DiSampleApi>(
			baseAddress: "http://di.local",
			configure: static (_, proxy) => proxy.BaseAddress = "http://configured.local")
			.ConfigurePrimaryHttpMessageHandler(() => new StubMessageHandler());

		using var provider = services.BuildServiceProvider();
		var asInterface = provider.GetRequiredService<IDiSampleContract>();
		var asImpl = provider.GetRequiredService<DiSampleApi>();

		Assert.Same(asInterface, asImpl);

		var result = await asInterface.Hello();
		Assert.Equal("http://configured.local/hello", result);
	}

	[Fact]
	public async Task PreRegisteredKeyedProxyWinsViaTryAdd() {
		var customProxy = new TrackingProxy((ctx, _, _)
			=> Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("custom:" + ctx.Url) }));
		var services = new ServiceCollection();
		services.AddKeyedSingleton<IHttpClientProxyService<HttpResponseMessage>>(typeof(DiSampleApi), customProxy);
		services.AddRestFetchApi<DiSampleApi>(baseAddress: "http://ignored.local");

		using var provider = services.BuildServiceProvider();
		var api = provider.GetRequiredService<DiSampleApi>();
		customProxy.BaseAddress = "http://custom.local";

		var result = await api.Hello();
		Assert.Equal("custom:http://custom.local/hello", result);
	}

	[Fact]
	public void AddRestFetchApiServiceRegistersKeyedOnly() {
		var services = new ServiceCollection();
		services.AddRestFetchApiService<DiSampleApi>(baseAddress: "http://keyed.local");

		using var provider = services.BuildServiceProvider();
		Assert.Null(provider.GetService<DiSampleApi>());
		Assert.NotNull(provider.GetRequiredKeyedService<DiSampleApi>(typeof(DiSampleApi)));
	}

	private sealed class StubMessageHandler: HttpMessageHandler {
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			=> Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
				Content = new StringContent(request.RequestUri!.ToString())
			});
	}
}
