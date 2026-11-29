using System.Text.Json;

namespace RestFetch.Transport.Impersonate;

/// <summary>
/// Controls HTTP protocol negotiation in <see cref="ImpersonateProxy"/>.
/// </summary>
public enum ImpersonateHttpVersionMode: byte {
	Auto = 0,
	Http1Only = 1,
	Http2PriorKnowledge = 2
}

/// <summary>
/// Browser / client TLS + HTTP/2 + HTTP header emulation profile backed by <c>wreq-util</c>.
/// </summary>
public readonly record struct BrowserProfile(string Name) {
	public static BrowserProfile None => new(string.Empty);
	public static BrowserProfile Random => new("random");
	public static BrowserProfile WeightedRandom => new("weighted_random");

	public static BrowserProfile Chrome120 => new("chrome_120");
	public static BrowserProfile Chrome131 => new("chrome_131");
	public static BrowserProfile Chrome136 => new("chrome_136");
	public static BrowserProfile Chrome142 => new("chrome_142");
	public static BrowserProfile Chrome145 => new("chrome_145");
	public static BrowserProfile Chrome147 => new("chrome_147");
	public static BrowserProfile Chrome148 => new("chrome_148");
	public static BrowserProfile Chrome149 => new("chrome_149");

	public static BrowserProfile Edge131 => new("edge_131");
	public static BrowserProfile Edge136 => new("edge_136");
	public static BrowserProfile Edge142 => new("edge_142");
	public static BrowserProfile Edge147 => new("edge_147");
	public static BrowserProfile Edge148 => new("edge_148");

	public static BrowserProfile Firefox128 => new("firefox_128");
	public static BrowserProfile Firefox136 => new("firefox_136");
	public static BrowserProfile Firefox142 => new("firefox_142");
	public static BrowserProfile Firefox148 => new("firefox_148");
	public static BrowserProfile Firefox150 => new("firefox_150");
	public static BrowserProfile Firefox151 => new("firefox_151");
	public static BrowserProfile FirefoxAndroid135 => new("firefox_android_135");

	public static BrowserProfile Safari17Dot6 => new("safari_17.6");
	public static BrowserProfile Safari18 => new("safari_18");
	public static BrowserProfile Safari18Dot5 => new("safari_18.5");
	public static BrowserProfile Safari26 => new("safari_26");
	public static BrowserProfile Safari26Dot2 => new("safari_26.2");
	public static BrowserProfile Safari26Dot4 => new("safari_26.4");
	public static BrowserProfile SafariIos18Dot1Dot1 => new("safari_ios_18.1.1");
	public static BrowserProfile SafariIos26Dot2 => new("safari_ios_26.2");

	public static BrowserProfile Opera120 => new("opera_120");
	public static BrowserProfile Opera130 => new("opera_130");
	public static BrowserProfile Opera131 => new("opera_131");

	public static BrowserProfile OkHttp4Dot12 => new("okhttp_4.12");
	public static BrowserProfile OkHttp5 => new("okhttp_5");

	public static BrowserProfile FromName(string name) => new(name);

	public override string ToString() => Name ?? string.Empty;
}

/// <summary>
/// Operating system platform emulated in browser headers (<c>Sec-Ch-Ua-Platform</c>, <c>User-Agent</c>).
/// </summary>
public readonly record struct BrowserPlatform(string Name) {
	public static BrowserPlatform Default => new(string.Empty);
	public static BrowserPlatform Windows => new("windows");
	public static BrowserPlatform MacOS => new("macos");
	public static BrowserPlatform Linux => new("linux");
	public static BrowserPlatform Android => new("android");
	public static BrowserPlatform Ios => new("ios");

	public override string ToString() => Name ?? string.Empty;
}

/// <summary>
/// Configuration options for <see cref="ImpersonateProxy"/>.
/// </summary>
public sealed class ImpersonateClientOptions {
	public BrowserProfile Profile { get; set; } = BrowserProfile.Chrome149;

	public BrowserPlatform Platform { get; set; } = BrowserPlatform.Default;

	public bool EmulateHttp2 { get; set; } = true;

	public bool EmulateHeaders { get; set; } = true;

	public ImpersonateHttpVersionMode HttpVersionMode { get; set; } = ImpersonateHttpVersionMode.Auto;

	public bool AutomaticDecompression { get; set; } = true;

	public bool AllowAutoRedirect { get; set; } = true;

	public byte MaxAutomaticRedirections { get; set; } = 10;

	public bool DangerAcceptInvalidCertificates { get; set; }

	public bool EnableCookieStore { get; set; }

	public int MaxIdleConnectionsPerHost { get; set; } = 64;

	public TimeSpan PooledConnectionIdleTimeout { get; set; } = TimeSpan.FromSeconds(90);

	public TimeSpan? ConnectTimeout { get; set; }

	public int WorkerThreads { get; set; }

	/// <summary>
	/// Optional proxy URL supporting <c>http://</c>, <c>https://</c>, <c>socks5://</c>, and <c>socks5h://</c>.
	/// </summary>
	public string? ProxyAddress { get; set; }

	/// <summary>
	/// Optional explicit User-Agent override. Leave <see langword="null"/> to preserve the emulated browser's User-Agent.
	/// </summary>
	public string? DefaultUserAgent { get; set; }

	public JsonSerializerOptions? SerializerOptions { get; set; }

	public JsonSerializerOptions? DeserializerOptions { get; set; }
}

/// <summary>
/// Exception thrown when the native Rust <c>wreq</c>/BoringSSL engine reports a transport, TLS, redirect, or decompression error.
/// </summary>
public sealed class ImpersonateTransportException(int errorCode, string message): HttpRequestException(message) {
	public int ErrorCode { get; } = errorCode;
}
