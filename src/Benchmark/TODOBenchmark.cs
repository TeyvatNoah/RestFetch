using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;

namespace TODO.Benchmark;

[SimpleJob(RuntimeMoniker.Net90, launchCount: 3, warmupCount:35)]
[SimpleJob(RuntimeMoniker.NativeAot90, launchCount:3, warmupCount:35)]
[AsciiDocExporter]
// [HtmlExporter]
// [CsvExporter]
// [MarkdownExporterAttribute.GitHub]
[Orderer(BenchmarkDotNet.Order.SummaryOrderPolicy.FastestToSlowest)]
[MemoryDiagnoser]
[MinColumn, MaxColumn]
public class TODOBenchmark {
	[Params(1, 2)]
	public int a;

	[ParamsSource(nameof(GetData))]
	public int b;


	[Benchmark(Baseline = true, Description = "")]
	public int Method1() => a + 1;

	[Benchmark]
	public int Method2() => a + 2;

	[Benchmark]
	[BenchmarkCategory("Group1")]
	public int Method3() => a + 3;

	[Benchmark]
	[Arguments(100, 10)]
	[Arguments(200, 20)]
	public int Method4(int x, int y) => a + x + y;

	[Benchmark]
	[ArgumentsSource(nameof(GetData))]
	public int Method4(int x) => a + x;

	[GlobalSetup]
	// [GlobalSetup(Target = nameof(Method1))]
	public void Init() => a = 1;

	[GlobalCleanup]
	public void Cleanup() => a = 0;

	public static int[] GetData() => [1, 2, 3];
}
