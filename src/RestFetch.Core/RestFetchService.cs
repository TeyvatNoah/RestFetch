namespace RestFetch;

public static class RestFetchService {
	public static TApi For<TApi>()
		where TApi: class, IRestFetchApi<TApi, HttpResponseMessage>
		=> TApi.Create();

	public static TApi For<TApi>(string baseAddress)
		where TApi: class, IRestFetchApi<TApi, HttpResponseMessage>
		=> TApi.Create(baseAddress);

	public static TApi For<TApi>(IHttpClientProxyService<HttpResponseMessage> client)
		where TApi: class, IRestFetchApi<TApi, HttpResponseMessage>
		=> TApi.Create(client);

	public static TApi For<TApi>(bool sharedClient, IHttpClientProxyService<HttpResponseMessage> client)
		where TApi: class, IRestFetchApi<TApi, HttpResponseMessage>
		=> TApi.Create(sharedClient, client);
}

public static class RestFetchService<TResponse> where TResponse: IDisposable {
	public static TApi For<TApi>()
		where TApi: class, IRestFetchApi<TApi, TResponse>
		=> TApi.Create();

	public static TApi For<TApi>(string baseAddress)
		where TApi: class, IRestFetchApi<TApi, TResponse>
		=> TApi.Create(baseAddress);

	public static TApi For<TApi>(IHttpClientProxyService<TResponse> client)
		where TApi: class, IRestFetchApi<TApi, TResponse>
		=> TApi.Create(client);

	public static TApi For<TApi>(bool sharedClient, IHttpClientProxyService<TResponse> client)
		where TApi: class, IRestFetchApi<TApi, TResponse>
		=> TApi.Create(sharedClient, client);
}

public static class RestFetchService<THttpClient, TResponse> where TResponse: IDisposable {
	public static TApi For<TApi>()
		where TApi: class, IRestFetchApi<TApi, TResponse>
		=> TApi.Create();

	public static TApi For<TApi>(string baseAddress)
		where TApi: class, IRestFetchApi<TApi, TResponse>
		=> TApi.Create(baseAddress);

	public static TApi For<TApi>(IHttpClientProxyService<TResponse> client)
		where TApi: class, IRestFetchApi<TApi, TResponse>
		=> TApi.Create(client);

	public static TApi For<TApi>(bool sharedClient, IHttpClientProxyService<TResponse> client)
		where TApi: class, IRestFetchApi<TApi, TResponse>
		=> TApi.Create(sharedClient, client);
}
