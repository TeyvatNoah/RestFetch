using System.Runtime.CompilerServices;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace RestFetch.Transport.Impersonate;

/// <summary>
/// Modern keyed dependency injection extensions for <see cref="ImpersonateProxy"/> and browser-emulated RestFetch APIs.
/// </summary>
public static class ImpersonateServiceCollectionExtensions {
	private sealed class DefaultImpersonateTransportKey;

	private static readonly object s_defaultTransportKey = new DefaultImpersonateTransportKey();

	extension(IServiceCollection services) {
		/// <summary>
		/// Idempotently ensures the default shared <see cref="ImpersonateProxy"/> singleton exists.
		/// </summary>
		public IServiceCollection TryAddDefaultImpersonateTransport(Action<ImpersonateClientOptions>? configure = null) {
			services.TryAddKeyedSingleton(s_defaultTransportKey, (_, _) => CreateProxy(configure));
			services.TryAddKeyedSingleton<IHttpClientProxyService<ImpersonateResponse>>(
				s_defaultTransportKey,
				(provider, _) => provider.GetRequiredKeyedService<ImpersonateProxy>(s_defaultTransportKey));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) the default shared <see cref="ImpersonateProxy"/> singleton.
		/// </summary>
		public IServiceCollection AddImpersonateTransport(Action<ImpersonateClientOptions>? configure = null) {
			var token = new object();
			services.AddKeyedSingleton(token, (_, _) => CreateProxy(configure));
			services.AddKeyedSingleton<ImpersonateProxy>(s_defaultTransportKey, (provider, _) => provider.GetRequiredKeyedService<ImpersonateProxy>(token));
			services.AddKeyedSingleton<IHttpClientProxyService<ImpersonateResponse>>(s_defaultTransportKey, (provider, _) => provider.GetRequiredKeyedService<ImpersonateProxy>(token));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a keyed <see cref="ImpersonateProxy"/> singleton
		/// (e.g., isolated per browser profile, proxy, or cookie store) accessible via <paramref name="transportKey"/>.
		/// </summary>
		public IServiceCollection AddKeyedImpersonateTransport(object transportKey, Action<ImpersonateClientOptions>? configure = null) {
			var token = new object();
			services.AddKeyedSingleton(token, (_, _) => CreateProxy(configure));
			services.AddKeyedSingleton<ImpersonateProxy>(transportKey, (provider, _) => provider.GetRequiredKeyedService<ImpersonateProxy>(token));
			services.AddKeyedSingleton<IHttpClientProxyService<ImpersonateResponse>>(transportKey, (provider, _) => provider.GetRequiredKeyedService<ImpersonateProxy>(token));
			return services;
		}

		public IServiceCollection AddImpersonateRestFetchApi<TApiImpl>(
			string? baseAddress = null,
			object? transportKey = null,
			Action<TApiImpl, IHttpClientProxyService<ImpersonateResponse>>? configure = null)
			where TApiImpl: class, IRestFetchApi<TApiImpl, ImpersonateResponse> {
			if (transportKey is null) {
				services.TryAddDefaultImpersonateTransport();
			}

			var effectiveTransportKey = transportKey ?? s_defaultTransportKey;
			services.AddSingleton(provider => CreateApiInstance(provider, effectiveTransportKey, baseAddress, configure));
			return services;
		}

		public IServiceCollection AddImpersonateRestFetchApi<TApi, TApiImpl>(
			string? baseAddress = null,
			object? transportKey = null,
			Action<TApiImpl, IHttpClientProxyService<ImpersonateResponse>>? configure = null)
			where TApi: class
			where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, ImpersonateResponse> {
			if (transportKey is null) {
				services.TryAddDefaultImpersonateTransport();
			}

			var effectiveTransportKey = transportKey ?? s_defaultTransportKey;
			var token = new object();
			services.AddKeyedSingleton(token, (provider, _) => CreateApiInstance(provider, effectiveTransportKey, baseAddress, configure));
			services.AddSingleton(provider => provider.GetRequiredKeyedService<TApiImpl>(token));
			services.AddSingleton<TApi>(provider => provider.GetRequiredKeyedService<TApiImpl>(token));
			return services;
		}

		public IServiceCollection AddKeyedImpersonateRestFetchApi<TApiImpl>(
			object serviceKey,
			string? baseAddress = null,
			object? transportKey = null,
			Action<TApiImpl, IHttpClientProxyService<ImpersonateResponse>>? configure = null)
			where TApiImpl: class, IRestFetchApi<TApiImpl, ImpersonateResponse> {
			if (transportKey is null) {
				services.TryAddDefaultImpersonateTransport();
			}

			var effectiveTransportKey = transportKey ?? s_defaultTransportKey;
			services.AddKeyedSingleton(serviceKey, (provider, _) => CreateApiInstance(provider, effectiveTransportKey, baseAddress, configure));
			return services;
		}

		public IServiceCollection AddKeyedImpersonateRestFetchApi<TApi, TApiImpl>(
			object serviceKey,
			string? baseAddress = null,
			object? transportKey = null,
			Action<TApiImpl, IHttpClientProxyService<ImpersonateResponse>>? configure = null)
			where TApi: class
			where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, ImpersonateResponse> {
			if (transportKey is null) {
				services.TryAddDefaultImpersonateTransport();
			}

			var effectiveTransportKey = transportKey ?? s_defaultTransportKey;
			var token = new object();
			services.AddKeyedSingleton(token, (provider, _) => CreateApiInstance(provider, effectiveTransportKey, baseAddress, configure));
			services.AddKeyedSingleton(serviceKey, (provider, _) => provider.GetRequiredKeyedService<TApiImpl>(token));
			services.AddKeyedSingleton<TApi>(serviceKey, (provider, _) => provider.GetRequiredKeyedService<TApiImpl>(token));
			return services;
		}
	}

	private static ImpersonateProxy CreateProxy(Action<ImpersonateClientOptions>? configure) {
		var options = new ImpersonateClientOptions();
		configure?.Invoke(options);
		return new ImpersonateProxy(options);
	}

	private static TApiImpl CreateApiInstance<TApiImpl>(
		IServiceProvider provider,
		object transportKey,
		string? baseAddress,
		Action<TApiImpl, IHttpClientProxyService<ImpersonateResponse>>? configure)
		where TApiImpl: class, IRestFetchApi<TApiImpl, ImpersonateResponse> {
		var sharedProxy = provider.GetRequiredKeyedService<IHttpClientProxyService<ImpersonateResponse>>(transportKey);
		IHttpClientProxyService<ImpersonateResponse> effectiveProxy;

		if (sharedProxy is ImpersonateProxy impProxy) {
			effectiveProxy = baseAddress is not null || configure is not null
				? new ScopedBaseAddressImpersonateProxy(impProxy, baseAddress)
				: impProxy;
		} else {
			effectiveProxy = sharedProxy;
			if (baseAddress is not null) {
				effectiveProxy.BaseAddress = baseAddress;
			}
		}

		var instance = TApiImpl.Create(sharedClient: true, effectiveProxy);
		configure?.Invoke(instance, effectiveProxy);
		return instance.Build();
	}

	private sealed class ScopedBaseAddressImpersonateProxy(ImpersonateProxy inner, string? baseAddress): IHttpClientProxyService<ImpersonateResponse> {
		private readonly ImpersonateProxy _inner = inner;

		public string? BaseAddress { get; set; } = baseAddress ?? inner.BaseAddress;

		public object? Options {
			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			get => _inner.Options;
			init { }
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public Task<ImpersonateResponse> SendAsync<TRequestBodyContent>(
			TRequestBodyContent? body,
			ApiContext context,
			ResourceManager resourceManager,
			CancellationToken token)
			=> _inner.SendWithBaseAddressAsync(BaseAddress, body, context, resourceManager, token);

		public void Dispose() { }
	}
}
