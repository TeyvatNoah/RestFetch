using System.Net;
using System.Text.Encodings.Web;
using System.Web;

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Order;

using TODO.Benchmark;

namespace RestFetch.Benchmarks;

public enum UrlSampleKind {
	ShortAsciiClean,
	LongAsciiClean,
	AsciiWithSpecials,
	ShortUnicode,
	LongMixedUnicode
}

internal static class UrlSampleData {
	private static readonly string[] s_rawSamples = [
		// ShortAsciiClean (12 chars)
		"user_name-42",
		// LongAsciiClean (80 chars)
		"abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_.~user_id_114514",
		// AsciiWithSpecials (41 chars)
		"hello world&a=1+2/3?k=v#hash (test:100%)",
		// ShortUnicode (12 chars)
		"中文查询参数测试1234",
		// LongMixedUnicode (80 chars)
		"RestFetch性能测试: query=hello world&tag=高并发/零分配#2026 (user_id=114514, rate=99.9%)!"
	];

	private static readonly string[] s_encodedSamples = [
		Uri.EscapeDataString(s_rawSamples[0]),
		Uri.EscapeDataString(s_rawSamples[1]),
		Uri.EscapeDataString(s_rawSamples[2]),
		Uri.EscapeDataString(s_rawSamples[3]),
		Uri.EscapeDataString(s_rawSamples[4])
	];

	public static string GetRaw(UrlSampleKind kind) => s_rawSamples[(int)kind];

	public static string GetEncoded(UrlSampleKind kind) => s_encodedSamples[(int)kind];
}

[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByParams)]
[BenchmarkCategory("UrlCodec", "UrlEncode")]
public class UrlEncodeBenchmark {
	private string _input = null!;

	[ParamsAllValues]
	public UrlSampleKind Sample { get; set; }

	[GlobalSetup]
	public void Setup() => _input = UrlSampleData.GetRaw(Sample);

	[Benchmark(Baseline = true)]
	public string UrlEncoderDefault() => UrlEncoder.Default.Encode(_input);

	[Benchmark]
	public string UriEscapeDataString() => Uri.EscapeDataString(_input);

	[Benchmark]
	public string WebUtilityUrlEncode() => WebUtility.UrlEncode(_input);

	[Benchmark]
	public string HttpUtilityUrlEncode() => HttpUtility.UrlEncode(_input);

	[Benchmark]
	public string NodeUrlEncode() => NodeURL.EncodeURIComponent(_input);

	[Benchmark]
	public string BunUrlEncode() => BunURL.EncodeURIComponent(_input);
}

[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByParams)]
[BenchmarkCategory("UrlCodec", "UrlDecode")]
public class UrlDecodeBenchmark {
	private string _input = null!;

	[ParamsAllValues]
	public UrlSampleKind Sample { get; set; }

	[GlobalSetup]
	public void Setup() => _input = UrlSampleData.GetEncoded(Sample);

	[Benchmark(Baseline = true)]
	public string UriUnescapeDataString() => Uri.UnescapeDataString(_input);

	[Benchmark]
	public string UrlHelperDecode() => RestFetch.WebUtilities.UrlHelper.DecodeURIComponent(_input);

	[Benchmark]
	public string WebUtilityUrlDecode() => WebUtility.UrlDecode(_input);

	[Benchmark]
	public string HttpUtilityUrlDecode() => HttpUtility.UrlDecode(_input);

	[Benchmark]
	public string NodeUrlDecode() => NodeURL.DecodeURIComponent(_input, decodeSpaces: false);

	[Benchmark]
	public string BunUrlDecodeDfa() => BunURL.DecodeURIComponent(_input);

	[Benchmark]
	public string BunUrlDecodeBytes() => BunURL.DecodeURIComponent(_input, decodeSpaces: false);
}
