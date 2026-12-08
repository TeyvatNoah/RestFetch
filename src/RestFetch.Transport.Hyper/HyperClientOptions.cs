using System.Text.Json;

namespace RestFetch.Transport.Hyper;

/// <summary>
/// Controls HTTP protocol negotiation in <see cref="HyperProxy"/>.
/// </summary>
public enum HyperHttpVersionMode: byte {
	/// <summary>
	/// Automatically negotiate HTTP/2 via ALPN over HTTPS or fall back to HTTP/1.1.
	/// </summary>
	Auto = 0,

	/// <summary>
	/// Force HTTP/1.1 only.
	/// </summary>
	Http1Only = 1,

	/// <summary>
	/// Force HTTP/2 prior knowledge (including cleartext <c>h2c</c>).
	/// </summary>
	Http2PriorKnowledge = 2
}

/// <summary>
/// Configuration options for <see cref="HyperProxy"/>.
/// </summary>
public sealed class HyperClientOptions {
	public HyperHttpVersionMode HttpVersionMode { get; set; } = HyperHttpVersionMode.Auto;

	public bool AutomaticDecompression { get; set; } = true;

	public bool AllowAutoRedirect { get; set; } = true;

	public byte MaxAutomaticRedirections { get; set; } = 10;

	public bool DangerAcceptInvalidCertificates { get; set; }

	public int MaxIdleConnectionsPerHost { get; set; } = 64;

	public TimeSpan PooledConnectionIdleTimeout { get; set; } = TimeSpan.FromSeconds(90);

	public TimeSpan? ConnectTimeout { get; set; }

	public int WorkerThreads { get; set; }

	public string? ProxyAddress { get; set; }

	public string? DefaultUserAgent { get; set; }

	public JsonSerializerOptions? SerializerOptions { get; set; }

	public JsonSerializerOptions? DeserializerOptions { get; set; }
}

/// <summary>
/// Exception thrown when the native Rust Hyper engine reports a transport, TLS, redirect, or decompression error.
/// </summary>
public sealed class HyperTransportException(int errorCode, string message): HttpRequestException(message) {
	public int ErrorCode { get; } = errorCode;
}
