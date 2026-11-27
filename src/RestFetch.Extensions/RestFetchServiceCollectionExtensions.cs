using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace RestFetch.Extensions;

public static class RestFetchServiceCollectionExtensions {
	extension(IServiceCollection services) {
		public IHttpClientBuilder AddRestFetchApi<TApiImpl>(
			string? baseAddress = default,
			string? httpClientName = default,
			Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = default)
			where TApiImpl: class, IRestFetchApi<TApiImpl, HttpResponseMessage> {
			var builder = RegisterKeyedCore(services, baseAddress, httpClientName, configure);
			services.TryAddSingleton(static provider => provider.GetRequiredKeyedService<TApiImpl>(typeof(TApiImpl)));
			return builder;
		}

		public IHttpClientBuilder AddRestFetchApi<TApi, TApiImpl>(
			string? baseAddress = default,
			string? httpClientName = default,
			Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = default)
			where TApi: class
			where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HttpResponseMessage> {
			var builder = RegisterKeyedCore(services, baseAddress, httpClientName, configure);
			services.TryAddSingleton(static provider => provider.GetRequiredKeyedService<TApiImpl>(typeof(TApiImpl)));
			services.TryAddSingleton<TApi>(static provider => provider.GetRequiredKeyedService<TApiImpl>(typeof(TApiImpl)));
			return builder;
		}

		public IHttpClientBuilder AddRestFetchApiService<TApiImpl>(
			string? baseAddress = default,
			string? httpClientName = default,
			Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = default)
			where TApiImpl: class, IRestFetchApi<TApiImpl, HttpResponseMessage>
			=> RegisterKeyedCore(services, baseAddress, httpClientName, configure);
	}

	private static IHttpClientBuilder RegisterKeyedCore<TApiImpl>(
		IServiceCollection services,
		string? baseAddress,
		string? httpClientName,
		Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure)
		where TApiImpl: class, IRestFetchApi<TApiImpl, HttpResponseMessage> {
		var key = typeof(TApiImpl);
		var clientName = httpClientName ?? typeof(TApiImpl).FullName ?? typeof(TApiImpl).Name;

		services.TryAddKeyedSingleton<IHttpClientProxyService<HttpResponseMessage>>(key, (provider, _) => {
			var factory = provider.GetRequiredService<IHttpClientFactory>();
			return new HttpClientProxy(
				new HttpClientProxyOptions.HttpClientProxyFactoryOptions(() => factory.CreateClient(clientName))) {
				BaseAddress = baseAddress
			};
		});

		services.TryAddKeyedSingleton(key, (provider, _) => {
			var clientProxy = provider.GetRequiredKeyedService<IHttpClientProxyService<HttpResponseMessage>>(key);
			var instance = TApiImpl.Create(sharedClient: true, clientProxy);
			configure?.Invoke(instance, clientProxy);
			return instance.Build();
		});

		return services.AddHttpClient(clientName);
	}
}
