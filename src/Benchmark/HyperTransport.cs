using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RestFetch.Benchmarks;

internal static unsafe partial class NativeBenchServerMethods {
	private const string LibraryName = "restfetch_hyper";

	[LibraryImport(LibraryName, EntryPoint = "rf_bench_server_start")]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
	internal static partial nint Start(ushort* portOut);

	[LibraryImport(LibraryName, EntryPoint = "rf_bench_server_stop")]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
	internal static partial void Stop(nint server);
}

internal sealed unsafe class NativeBenchServer: IDisposable {
	private nint _handle;

	public int Port { get; }

	public string BaseAddress => $"http://127.0.0.1:{Port}";

	public NativeBenchServer() {
		ushort port = 0;
		_handle = NativeBenchServerMethods.Start(&port);
		if (_handle == 0 || port == 0) {
			throw new InvalidOperationException("Failed to start native Rust Hyper loopback benchmark server.");
		}

		Port = port;
	}

	public void Dispose() {
		var h = Interlocked.Exchange(ref _handle, 0);
		if (h != 0) {
			NativeBenchServerMethods.Stop(h);
		}
	}
}
