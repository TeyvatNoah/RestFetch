using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RestFetch.Transport.Impersonate;

internal static unsafe partial class NativeMethods {
	internal const string LibraryName = "restfetch_impersonate";
	internal const uint ExpectedAbiVersion = 1;

	internal const int RfOk = 0;
	internal const int RfErrInvalidArg = -1;
	internal const int RfErrCancelled = -2;
	internal const int RfErrTimeout = -3;
	internal const int RfErrConnect = -4;
	internal const int RfErrTls = -5;
	internal const int RfErrHttp = -6;
	internal const int RfErrRedirect = -7;
	internal const int RfErrDecompress = -8;
	internal const int RfErrPanic = -99;

	[StructLayout(LayoutKind.Sequential)]
	internal struct RfImpHeader {
		public byte* NamePtr;
		public nuint NameLen;
		public byte* ValuePtr;
		public nuint ValueLen;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct RfImpClientConfig {
		public uint StructSize;
		public byte HttpVersionMode;
		public byte AutoDecompress;
		public byte FollowRedirects;
		public byte MaxRedirects;
		public byte DangerAcceptInvalidCerts;
		public byte EnableCookieStore;
		public byte EmulateHttp2;
		public byte EmulateHeaders;
		public uint PoolMaxIdlePerHost;
		public ulong PoolIdleTimeoutMs;
		public ulong ConnectTimeoutMs;
		public uint WorkerThreads;
		public uint Reserved;
		public byte* ProfilePtr;
		public nuint ProfileLen;
		public byte* PlatformPtr;
		public nuint PlatformLen;
		public byte* ProxyUrlPtr;
		public nuint ProxyUrlLen;
		public byte* UserAgentPtr;
		public nuint UserAgentLen;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct RfImpRequest {
		public byte* MethodPtr;
		public nuint MethodLen;
		public byte* UrlPtr;
		public nuint UrlLen;
		public RfImpHeader* HeadersPtr;
		public nuint HeadersCount;
		public byte* BodyPtr;
		public nuint BodyLen;
		public byte StreamMode;
		public byte Reserved0;
		public byte Reserved1;
		public byte Reserved2;
		public byte Reserved3;
		public byte Reserved4;
		public byte Reserved5;
		public byte Reserved6;
		public ulong TimeoutMs;
	}

	[StructLayout(LayoutKind.Sequential)]
	internal struct RfImpResponseView {
		public ushort StatusCode;
		public byte HttpVersion;
		public byte IsStreaming;
		public uint Reserved;
		public byte* BodyPtr;
		public nuint BodyLen;
		public RfImpHeader* HeadersPtr;
		public nuint HeadersCount;
	}

	[LibraryImport(LibraryName, EntryPoint = "rf_imp_abi_version")]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
	internal static partial uint AbiVersion();

	[LibraryImport(LibraryName, EntryPoint = "rf_imp_client_create")]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
	internal static partial nint ClientCreate(RfImpClientConfig* config, byte* errBuf, nuint errCap);

	[LibraryImport(LibraryName, EntryPoint = "rf_imp_client_destroy")]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
	internal static partial void ClientDestroy(nint client);

	[LibraryImport(LibraryName, EntryPoint = "rf_imp_send")]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
	internal static partial int Send(
		nint client,
		RfImpRequest* request,
		ulong* opIdOut,
		delegate* unmanaged[Cdecl]<ulong, ushort, int, nint, byte*, nuint, void> callback,
		ulong userHandle);

	[LibraryImport(LibraryName, EntryPoint = "rf_imp_cancel")]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
	internal static partial int Cancel(nint client, ulong opId);

	[LibraryImport(LibraryName, EntryPoint = "rf_imp_response_view")]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
	internal static partial int ResponseView(nint resp, RfImpResponseView* viewOut);

	[LibraryImport(LibraryName, EntryPoint = "rf_imp_body_read")]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
	internal static partial int BodyRead(
		nint client,
		nint resp,
		byte* dstPtr,
		nuint dstLen,
		ulong* opIdOut,
		delegate* unmanaged[Cdecl]<ulong, nuint, int, byte*, nuint, void> callback,
		ulong userHandle);

	[LibraryImport(LibraryName, EntryPoint = "rf_imp_response_free")]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
	internal static partial void ResponseFree(nint resp);

	internal static void EnsureAbiCompatible() {
		var version = AbiVersion();
		if (version != ExpectedAbiVersion) {
			throw new InvalidOperationException(
				$"Incompatible restfetch_impersonate native ABI version: expected {ExpectedAbiVersion}, loaded {version}.");
		}
	}
}

/// <summary>
/// Reference-counted <see cref="SafeHandle"/> owning a native <c>rf_imp</c> client pointer.
/// Guarantees <c>rf_imp_client_destroy</c> cannot execute while any concurrent <c>Send</c>,
/// <c>BodyRead</c>, or <c>Cancel</c> FFI call holds an active reference.
/// </summary>
internal sealed class ImpersonateClientHandle: SafeHandle {
	public ImpersonateClientHandle(nint rawHandle): base(0, ownsHandle: true) => SetHandle(rawHandle);

	public override bool IsInvalid => handle == 0;

	protected override bool ReleaseHandle() {
		var h = Interlocked.Exchange(ref handle, 0);
		if (h != 0) {
			NativeMethods.ClientDestroy(h);
		}

		return true;
	}
}
