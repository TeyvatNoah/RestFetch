using System.Runtime.CompilerServices;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace RestFetch.Transport.Hyper;

/// <summary>
/// Modern keyed dependency injection extensions for <see cref="HyperProxy"/> and Hyper-backed RestFetch APIs.
/// </summary>
public static class HyperServiceCollectionExtensions {
	private sealed class DefaultHyperTransportKey;

	private static readonly object s_defaultTransportKey = new DefaultHyperTransportKey();

	extension(IServiceCollection services) {
		/// <summary>
		/// Idempotently ensures the default shared <see cref="HyperProxy"/> singleton (single Tokio runtime and connection pool)
		/// is registered. Does not overwrite an existing default transport registration.
		/// </summary>
		public IServiceCollection TryAddDefaultHyperTransport(Action<HyperClientOptions>? configure = null) {
			services.TryAddKeyedSingleton(s_defaultTransportKey, (_, _) => CreateHyperProxy(configure));
			services.TryAddKeyedSingleton<IHttpClientProxyService<HyperResponse>>(
				s_defaultTransportKey,
				(provider, _) => provider.GetRequiredKeyedService<HyperProxy>(s_defaultTransportKey));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) the default shared <see cref="HyperProxy"/> singleton used by
		/// <c>AddHyperRestFetchApi</c> / <c>AddKeyedHyperRestFetchApi</c> calls that omit <c>transportKey</c>.
		/// </summary>
		public IServiceCollection AddHyperTransport(Action<HyperClientOptions>? configure = null) {
			var token = new object();
			services.AddKeyedSingleton(token, (_, _) => CreateHyperProxy(configure));
			services.AddKeyedSingleton<HyperProxy>(s_defaultTransportKey, (provider, _) => provider.GetRequiredKeyedService<HyperProxy>(token));
			services.AddKeyedSingleton<IHttpClientProxyService<HyperResponse>>(s_defaultTransportKey, (provider, _) => provider.GetRequiredKeyedService<HyperProxy>(token));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a keyed <see cref="HyperProxy"/> singleton (isolated Tokio runtime,
		/// connection pool, proxy, and TLS configuration) accessible via <paramref name="transportKey"/>.
		/// </summary>
		public IServiceCollection AddKeyedHyperTransport(object transportKey, Action<HyperClientOptions>? configure = null) {
			var token = new object();
			services.AddKeyedSingleton(token, (_, _) => CreateHyperProxy(configure));
			services.AddKeyedSingleton<HyperProxy>(transportKey, (provider, _) => provider.GetRequiredKeyedService<HyperProxy>(token));
			services.AddKeyedSingleton<IHttpClientProxyService<HyperResponse>>(transportKey, (provider, _) => provider.GetRequiredKeyedService<HyperProxy>(token));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a Hyper-backed RestFetch API singleton <typeparamref name="TApiImpl"/>.
		/// When <paramref name="transportKey"/> is <see langword="null"/>, shares the default Hyper transport runtime while
		/// keeping <paramref name="baseAddress"/> isolated per API registration.
		/// </summary>
		public IServiceCollection AddHyperRestFetchApi<TApiImpl>(
			string? baseAddress = null,
			object? transportKey = null,
			Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
			where TApiImpl: class, IRestFetchApi<TApiImpl, HyperResponse> {
			if (transportKey is null) {
				services.TryAddDefaultHyperTransport();
			}

			var effectiveTransportKey = transportKey ?? s_defaultTransportKey;
			services.AddSingleton(provider => CreateApiInstance(provider, effectiveTransportKey, baseAddress, configure));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a Hyper-backed RestFetch API singleton accessible as both
		/// <typeparamref name="TApi"/> and <typeparamref name="TApiImpl"/> (resolving to the exact same instance).
		/// </summary>
		public IServiceCollection AddHyperRestFetchApi<TApi, TApiImpl>(
			string? baseAddress = null,
			object? transportKey = null,
			Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
			where TApi: class
			where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HyperResponse> {
			if (transportKey is null) {
				services.TryAddDefaultHyperTransport();
			}

			var effectiveTransportKey = transportKey ?? s_defaultTransportKey;
			var token = new object();
			services.AddKeyedSingleton(token, (provider, _) => CreateApiInstance(provider, effectiveTransportKey, baseAddress, configure));
			services.AddSingleton(provider => provider.GetRequiredKeyedService<TApiImpl>(token));
			services.AddSingleton<TApi>(provider => provider.GetRequiredKeyedService<TApiImpl>(token));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a keyed Hyper-backed RestFetch API singleton under <paramref name="serviceKey"/>.
		/// </summary>
		public IServiceCollection AddKeyedHyperRestFetchApi<TApiImpl>(
			object serviceKey,
			string? baseAddress = null,
			object? transportKey = null,
			Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
			where TApiImpl: class, IRestFetchApi<TApiImpl, HyperResponse> {
			if (transportKey is null) {
				services.TryAddDefaultHyperTransport();
			}

			var effectiveTransportKey = transportKey ?? s_defaultTransportKey;
			services.AddKeyedSingleton(serviceKey, (provider, _) => CreateApiInstance(provider, effectiveTransportKey, baseAddress, configure));
			return services;
		}

		/// <summary>
		/// Registers or overwrites (last-write-wins) a keyed Hyper-backed RestFetch API singleton under <paramref name="serviceKey"/>
		/// accessible as both <typeparamref name="TApi"/> and <typeparamref name="TApiImpl"/> (same instance).
		/// </summary>
		public IServiceCollection AddKeyedHyperRestFetchApi<TApi, TApiImpl>(
			object serviceKey,
			string? baseAddress = null,
			object? transportKey = null,
			Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure = null)
			where TApi: class
			where TApiImpl: class, TApi, IRestFetchApi<TApiImpl, HyperResponse> {
			if (transportKey is null) {
				services.TryAddDefaultHyperTransport();
			}

			var effectiveTransportKey = transportKey ?? s_defaultTransportKey;
			var token = new object();
			services.AddKeyedSingleton(token, (provider, _) => CreateApiInstance(provider, effectiveTransportKey, baseAddress, configure));
			services.AddKeyedSingleton(serviceKey, (provider, _) => provider.GetRequiredKeyedService<TApiImpl>(token));
			services.AddKeyedSingleton<TApi>(serviceKey, (provider, _) => provider.GetRequiredKeyedService<TApiImpl>(token));
			return services;
		}
	}

	private static HyperProxy CreateHyperProxy(Action<HyperClientOptions>? configure) {
		var options = new HyperClientOptions();
		configure?.Invoke(options);
		return new HyperProxy(options);
	}

	private static TApiImpl CreateApiInstance<TApiImpl>(
		IServiceProvider provider,
		object transportKey,
		string? baseAddress,
		Action<TApiImpl, IHttpClientProxyService<HyperResponse>>? configure)
		where TApiImpl: class, IRestFetchApi<TApiImpl, HyperResponse> {
		var sharedProxy = provider.GetRequiredKeyedService<IHttpClientProxyService<HyperResponse>>(transportKey);
		IHttpClientProxyService<HyperResponse> effectiveProxy;

		if (sharedProxy is HyperProxy hyperProxy) {
			// Wrap in a zero-overhead BaseAddress overlay whenever baseAddress or configure is supplied so per-API
			// BaseAddress mutations never leak across APIs sharing the same underlying Tokio runtime.
			effectiveProxy = baseAddress is not null || configure is not null
				? new ScopedBaseAddressHyperProxy(hyperProxy, baseAddress)
				: hyperProxy;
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

	/// <summary>
	/// Lightweight per-API view over a shared DI singleton <see cref="HyperProxy"/>.
	/// Isolates <see cref="BaseAddress"/> per API without spawning extra Tokio runtimes or connection pools.
	/// </summary>
	private sealed class ScopedBaseAddressHyperProxy(HyperProxy inner, string? baseAddress): IHttpClientProxyService<HyperResponse> {
		private readonly HyperProxy _inner = inner;

		public string? BaseAddress { get; set; } = baseAddress ?? inner.BaseAddress;

		public object? Options {
			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			get => _inner.Options;
			init { }
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public Task<HyperResponse> SendAsync<TRequestBodyContent>(
			TRequestBodyContent? body,
			ApiContext context,
			ResourceManager resourceManager,
			CancellationToken token)
			=> _inner.SendWithBaseAddressAsync(BaseAddress, body, context, resourceManager, token);

		public void Dispose() {
			// Underlying HyperProxy lifetime is owned by the DI ServiceProvider singleton.
		}
	}
}
