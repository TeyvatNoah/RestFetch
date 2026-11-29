using System.Runtime.CompilerServices;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace RestFetch.Extensions;

/// <summary>
/// Dependency injection extensions for RestFetch APIs and <see cref="HttpClientProxy"/> services.
/// All <c>Add*</c> methods follow standard .NET last-write-wins (overwrite) semantics so repeated registrations
/// (for example in test host overrides) atomically replace proxy, API, and <see cref="IHttpClientBuilder"/> configuration.
/// </summary>
public static class RestFetchServiceCollectionExtensions {
	private static long s_proxyCounter;
	private static long s_clientCounter;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static string NextProxyKey() => $"RestFetch.HttpClientProxy.{Interlocked.Increment(ref s_proxyCounter)}";

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static string NextHttpClientName() => $"RestFetch.HttpClient.{Interlocked.Increment(ref s_clientCounter)}";

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static HttpClientProxy CreateHttpClientProxy(
		IServiceProvider provider,
		string httpClientName,
		string? baseAddress = null,
		HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null) {
		var factory = provider.GetRequiredService<IHttpClientFactory>();
		return new HttpClientProxy(
			new HttpClientProxyOptions.HttpClientProxyFactoryOptions(() => factory.CreateClient(httpClientName)) {
				SerializerOptions = options?.SerializerOptions,
				DeserializerOptions = options?.DeserializerOptions,
				CompletionOption = options?.CompletionOption ?? HttpCompletionOption.ResponseHeadersRead
			}) {
			BaseAddress = baseAddress
		};
	}

	extension(IServiceCollection services) {
		/// <summary>
		/// Registers or overwrites (last-write-wins) a RestFetch API singleton <typeparamref name="TApiImpl"/>
		/// backed by an isolated <see cref="HttpClientProxy"/> and named <see cref="HttpClient"/>.
		/// </summary>
		public IHttpClientBuilder AddRestFetchApi<TApiImpl>(
			string? baseAddress = null,
			string? httpClientName = null,
			Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
			HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
			where TApiImpl: class, IRestFetchApi<TApiImpl, HttpResponseMessage> {
			var proxyKey = NextProxyKey();
			var builder = services.AddKeyedHttpClientProxyService(proxyKey, baseAddress, httpClientName, options);
			services.AddSingleton(provider => CreateFromKeyedProxy(provider, proxyKey, configure));
			return builder;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a RestFetch API singleton accessible as both
		/// <typeparamref name="TApi"/> and <typeparamref name="TApiImpl"/> (resolving to the same instance).
		/// </summary>
		public IHttpClientBuilder AddRestFetchApi<TApi, TApiImpl>(
			string? baseAddress = null,
			string? httpClientName = null,
			Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
			HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
			where TApi: class
			where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HttpResponseMessage> {
			var proxyKey = NextProxyKey();
			var builder = services.AddKeyedHttpClientProxyService(proxyKey, baseAddress, httpClientName, options);

			var token = new object();
			services.AddKeyedSingleton(token, (provider, _) => CreateFromKeyedProxy(provider, proxyKey, configure));
			services.AddSingleton(provider => provider.GetRequiredKeyedService<TApiImpl>(token));
			services.AddSingleton<TApi>(provider => provider.GetRequiredKeyedService<TApiImpl>(token));
			return builder;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a keyed RestFetch API singleton under <paramref name="serviceKey"/>
		/// backed by an isolated <see cref="HttpClientProxy"/> and named <see cref="HttpClient"/>.
		/// </summary>
		public IHttpClientBuilder AddKeyedRestFetchApi<TApiImpl>(
			object serviceKey,
			string? baseAddress = null,
			string? httpClientName = null,
			Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
			HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
			where TApiImpl: class, IRestFetchApi<TApiImpl, HttpResponseMessage> {
			var proxyKey = NextProxyKey();
			var builder = services.AddKeyedHttpClientProxyService(proxyKey, baseAddress, httpClientName, options);
			services.AddKeyedSingleton(serviceKey, (provider, _) => CreateFromKeyedProxy(provider, proxyKey, configure));
			return builder;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a keyed RestFetch API singleton under <paramref name="serviceKey"/>
		/// accessible as both <typeparamref name="TApi"/> and <typeparamref name="TApiImpl"/> (same instance).
		/// </summary>
		public IHttpClientBuilder AddKeyedRestFetchApi<TApi, TApiImpl>(
			object serviceKey,
			string? baseAddress = null,
			string? httpClientName = null,
			Action<TApiImpl, IHttpClientProxyService<HttpResponseMessage>>? configure = null,
			HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null)
			where TApi: class
			where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HttpResponseMessage> {
			var proxyKey = NextProxyKey();
			var builder = services.AddKeyedHttpClientProxyService(proxyKey, baseAddress, httpClientName, options);

			var token = new object();
			services.AddKeyedSingleton(token, (provider, _) => CreateFromKeyedProxy(provider, proxyKey, configure));
			services.AddKeyedSingleton(serviceKey, (provider, _) => provider.GetRequiredKeyedService<TApiImpl>(token));
			services.AddKeyedSingleton<TApi>(serviceKey, (provider, _) => provider.GetRequiredKeyedService<TApiImpl>(token));
			return builder;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a RestFetch API singleton bound to a pre-registered keyed
		/// <see cref="IHttpClientProxyService{TResponse}"/>. Works with any custom transport response type.
		/// </summary>
		public IServiceCollection AddRestFetchApiWithProxy<TApiImpl, TResponse>(
			object proxyKey,
			Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
			where TResponse: IDisposable
			where TApiImpl: class, IRestFetchApi<TApiImpl, TResponse> {
			services.AddSingleton(provider => CreateFromKeyedProxy(provider, proxyKey, configure));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a RestFetch API singleton (<typeparamref name="TApi"/> and
		/// <typeparamref name="TApiImpl"/>) bound to a pre-registered keyed <see cref="IHttpClientProxyService{TResponse}"/>.
		/// </summary>
		public IServiceCollection AddRestFetchApiWithProxy<TApi, TApiImpl, TResponse>(
			object proxyKey,
			Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
			where TResponse: IDisposable
			where TApi: class
			where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, TResponse> {
			var token = new object();
			services.AddKeyedSingleton(token, (provider, _) => CreateFromKeyedProxy(provider, proxyKey, configure));
			services.AddSingleton(provider => provider.GetRequiredKeyedService<TApiImpl>(token));
			services.AddSingleton<TApi>(provider => provider.GetRequiredKeyedService<TApiImpl>(token));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a keyed RestFetch API singleton under <paramref name="serviceKey"/>
		/// bound to a pre-registered keyed <see cref="IHttpClientProxyService{TResponse}"/>.
		/// </summary>
		public IServiceCollection AddKeyedRestFetchApiWithProxy<TApiImpl, TResponse>(
			object serviceKey,
			object proxyKey,
			Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
			where TResponse: IDisposable
			where TApiImpl: class, IRestFetchApi<TApiImpl, TResponse> {
			services.AddKeyedSingleton(serviceKey, (provider, _) => CreateFromKeyedProxy(provider, proxyKey, configure));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a keyed RestFetch API singleton (<typeparamref name="TApi"/> and
		/// <typeparamref name="TApiImpl"/>) under <paramref name="serviceKey"/> bound to a pre-registered keyed
		/// <see cref="IHttpClientProxyService{TResponse}"/>.
		/// </summary>
		public IServiceCollection AddKeyedRestFetchApiWithProxy<TApi, TApiImpl, TResponse>(
			object serviceKey,
			object proxyKey,
			Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure = null)
			where TResponse: IDisposable
			where TApi: class
			where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, TResponse> {
			var token = new object();
			services.AddKeyedSingleton(token, (provider, _) => CreateFromKeyedProxy(provider, proxyKey, configure));
			services.AddKeyedSingleton(serviceKey, (provider, _) => provider.GetRequiredKeyedService<TApiImpl>(token));
			services.AddKeyedSingleton<TApi>(serviceKey, (provider, _) => provider.GetRequiredKeyedService<TApiImpl>(token));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a keyed <see cref="HttpClientProxy"/> singleton under <paramref name="proxyKey"/>.
		/// </summary>
		public IHttpClientBuilder AddKeyedHttpClientProxyService(
			object proxyKey,
			string? baseAddress = null,
			string? httpClientName = null,
			HttpClientProxyOptions.HttpClientProxyCommonOptions? options = null) {
			var clientName = httpClientName ?? NextHttpClientName();
			services.AddKeyedSingleton<IHttpClientProxyService<HttpResponseMessage>, HttpClientProxy>(
				proxyKey,
				(provider, _) => CreateHttpClientProxy(provider, clientName, baseAddress, options));
			return services.AddHttpClient(clientName);
		}

		/// <summary>
		/// Idempotently registers a default unkeyed <see cref="IHttpClientProxyService{TResponse}"/> singleton.
		/// Does not register under <see cref="KeyedService.AnyKey"/> so misspelled keyed proxy lookups fail fast.
		/// </summary>
		public IHttpClientBuilder TryAddDefaultHttpClientProxyService(string? httpClientName = null) {
			var clientName = httpClientName ?? string.Empty;
			services.TryAddSingleton<IHttpClientProxyService<HttpResponseMessage>>(
				provider => CreateHttpClientProxy(provider, clientName));
			return services.AddHttpClient(clientName);
		}
	}

	private static TApiImpl CreateFromKeyedProxy<TApiImpl, TResponse>(
		IServiceProvider provider,
		object proxyKey,
		Action<TApiImpl, IHttpClientProxyService<TResponse>>? configure)
		where TResponse: IDisposable
		where TApiImpl: class, IRestFetchApi<TApiImpl, TResponse> {
		var proxy = provider.GetRequiredKeyedService<IHttpClientProxyService<TResponse>>(proxyKey);
		var instance = TApiImpl.Create(sharedClient: true, proxy);
		configure?.Invoke(instance, proxy);
		return instance.Build();
	}
}
