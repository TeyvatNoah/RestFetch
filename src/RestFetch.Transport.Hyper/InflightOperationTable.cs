using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace RestFetch.Transport.Hyper;

/// <summary>
/// Generation-tagged operation handle table that eliminates <see cref="GCHandle"/> allocations
/// and prevents use-after-free, ABA, and double-free races between native Rust callbacks,
/// <see cref="HyperProxy.Dispose"/>, and .NET <see cref="CancellationToken"/> cancellation.
/// </summary>
internal static unsafe class InflightOperationTable {
	private static readonly ConcurrentStack<SendSlot> s_freeSendSlots = new();
	private static readonly ConcurrentStack<ReadSlot> s_freeReadSlots = new();
	private static readonly Lock s_sendTableLock = new();
	private static readonly Lock s_readTableLock = new();

	private static SendSlot[] s_sendSlots = new SendSlot[64];
	private static int s_sendCount;
	private static ReadSlot[] s_readSlots = new ReadSlot[32];
	private static int s_readCount;

	private static void TryCancelNative(HyperClientHandle clientHandle, ulong opId) {
		var addedRef = false;
		try {
			clientHandle.DangerousAddRef(ref addedRef);
			var raw = clientHandle.DangerousGetHandle();
			if (raw != 0) {
				_ = NativeMethods.Cancel(raw, opId);
			}
		} catch (ObjectDisposedException) {
			// Proxy already disposed; Rust client drop already cancels in-flight operations.
		} finally {
			if (addedRef) {
				clientHandle.DangerousRelease();
			}
		}
	}

	internal sealed class SendSlot {
		private readonly Lock _stateLock = new();
		public readonly int Index;
		public uint Generation = 1;
		public TaskCompletionSource<HyperResponse>? Tcs;
		public HyperProxy? OwnerProxy;
		public CancellationToken CancellationToken;
		public CancellationTokenRegistration CtRegistration;
		public HyperClientHandle? ClientHandle;
		public ulong OpId;
		public bool CancelRequested;

		public SendSlot(int index) => Index = index;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static ulong MakeHandle(int index, uint generation) => ((ulong)generation << 32) | (uint)index;

		public void AttachOpId(uint expectedGen, ulong opId) {
			HyperClientHandle? cancelHandle = null;
			lock (_stateLock) {
				if (Generation != expectedGen) {
					return;
				}

				OpId = opId;
				if (CancelRequested) {
					cancelHandle = ClientHandle;
				}
			}

			if (cancelHandle is not null) {
				TryCancelNative(cancelHandle, opId);
			}
		}

		public void RequestCancel(uint expectedGen) {
			HyperClientHandle? cancelHandle = null;
			ulong opId = 0;
			lock (_stateLock) {
				if (Generation != expectedGen) {
					return;
				}

				CancelRequested = true;
				if (OpId != 0) {
					opId = OpId;
					cancelHandle = ClientHandle;
				}
			}

			if (cancelHandle is not null && opId != 0) {
				TryCancelNative(cancelHandle, opId);
			}
		}

		public bool TryClaimForCompletion(
			uint expectedGen,
			out TaskCompletionSource<HyperResponse>? tcs,
			out HyperProxy? ownerProxy,
			out CancellationToken ct,
			out CancellationTokenRegistration ctReg) {
			lock (_stateLock) {
				if (Generation != expectedGen) {
					tcs = null;
					ownerProxy = null;
					ct = default;
					ctReg = default;
					return false;
				}

				tcs = Tcs;
				ownerProxy = OwnerProxy;
				ct = CancellationToken;
				ctReg = CtRegistration;

				Tcs = null;
				OwnerProxy = null;
				CancellationToken = default;
				CtRegistration = default;
				ClientHandle = null;
				OpId = 0;
				CancelRequested = false;

				unchecked {
					if (++Generation == 0) {
						Generation = 1;
					}
				}

				return true;
			}
		}

		public void ResetAndRecycle(uint expectedGen) {
			if (!TryClaimForCompletion(expectedGen, out _, out _, out _, out var ctReg)) {
				return;
			}

			ctReg.Dispose();
			s_freeSendSlots.Push(this);
		}

		public uint Initialize(HyperProxy ownerProxy, HyperClientHandle clientHandle, CancellationToken ct, out TaskCompletionSource<HyperResponse> tcs) {
			tcs = new TaskCompletionSource<HyperResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
			uint gen;
			lock (_stateLock) {
				gen = Generation;
				OwnerProxy = ownerProxy;
				Tcs = tcs;
				CancellationToken = ct;
				ClientHandle = clientHandle;
				OpId = 0;
				CancelRequested = false;
				CtRegistration = default;
			}

			if (ct.CanBeCanceled) {
				var capturedGen = gen;
				var reg = ct.UnsafeRegister(static state => {
					var (s, g) = ((SendSlot, uint))state!;
					s.RequestCancel(g);
				}, (this, capturedGen));

				var shouldDisposeImmediately = false;
				lock (_stateLock) {
					if (Generation == capturedGen) {
						CtRegistration = reg;
					} else {
						shouldDisposeImmediately = true;
					}
				}

				if (shouldDisposeImmediately) {
					reg.Dispose();
				}
			}

			return gen;
		}
	}

	internal sealed class ReadSlot {
		private readonly Lock _stateLock = new();
		public readonly int Index;
		public uint Generation = 1;
		public TaskCompletionSource<int>? Tcs;
		public MemoryHandle PinnedBuffer;
		public bool HasPinnedBuffer;
		public CancellationToken CancellationToken;
		public CancellationTokenRegistration CtRegistration;
		public HyperClientHandle? ClientHandle;
		public ulong OpId;
		public bool CancelRequested;

		public ReadSlot(int index) => Index = index;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static ulong MakeHandle(int index, uint generation) => ((ulong)generation << 32) | (uint)index;

		public void AttachOpId(uint expectedGen, ulong opId) {
			HyperClientHandle? cancelHandle = null;
			lock (_stateLock) {
				if (Generation != expectedGen) {
					return;
				}

				OpId = opId;
				if (CancelRequested) {
					cancelHandle = ClientHandle;
				}
			}

			if (cancelHandle is not null) {
				TryCancelNative(cancelHandle, opId);
			}
		}

		public void RequestCancel(uint expectedGen) {
			HyperClientHandle? cancelHandle = null;
			ulong opId = 0;
			lock (_stateLock) {
				if (Generation != expectedGen) {
					return;
				}

				CancelRequested = true;
				if (OpId != 0) {
					opId = OpId;
					cancelHandle = ClientHandle;
				}
			}

			if (cancelHandle is not null && opId != 0) {
				TryCancelNative(cancelHandle, opId);
			}
		}

		public bool TryClaimForCompletion(
			uint expectedGen,
			out TaskCompletionSource<int>? tcs,
			out CancellationToken ct,
			out CancellationTokenRegistration ctReg,
			out MemoryHandle pinnedBuffer,
			out bool hasPinnedBuffer) {
			lock (_stateLock) {
				if (Generation != expectedGen) {
					tcs = null;
					ct = default;
					ctReg = default;
					pinnedBuffer = default;
					hasPinnedBuffer = false;
					return false;
				}

				tcs = Tcs;
				ct = CancellationToken;
				ctReg = CtRegistration;
				pinnedBuffer = PinnedBuffer;
				hasPinnedBuffer = HasPinnedBuffer;

				Tcs = null;
				CancellationToken = default;
				CtRegistration = default;
				PinnedBuffer = default;
				HasPinnedBuffer = false;
				ClientHandle = null;
				OpId = 0;
				CancelRequested = false;

				unchecked {
					if (++Generation == 0) {
						Generation = 1;
					}
				}

				return true;
			}
		}

		public void ResetAndRecycle(uint expectedGen) {
			if (!TryClaimForCompletion(expectedGen, out _, out _, out var ctReg, out var pinned, out var hasPinned)) {
				return;
			}

			ctReg.Dispose();
			if (hasPinned) {
				pinned.Dispose();
			}

			s_freeReadSlots.Push(this);
		}

		public uint Initialize(HyperClientHandle clientHandle, MemoryHandle pinned, bool hasPinnedBuffer, CancellationToken ct, out TaskCompletionSource<int> tcs) {
			tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
			uint gen;
			lock (_stateLock) {
				gen = Generation;
				Tcs = tcs;
				PinnedBuffer = pinned;
				HasPinnedBuffer = hasPinnedBuffer;
				CancellationToken = ct;
				ClientHandle = clientHandle;
				OpId = 0;
				CancelRequested = false;
				CtRegistration = default;
			}

			if (ct.CanBeCanceled) {
				var capturedGen = gen;
				var reg = ct.UnsafeRegister(static state => {
					var (s, g) = ((ReadSlot, uint))state!;
					s.RequestCancel(g);
				}, (this, capturedGen));

				var shouldDisposeImmediately = false;
				lock (_stateLock) {
					if (Generation == capturedGen) {
						CtRegistration = reg;
					} else {
						shouldDisposeImmediately = true;
					}
				}

				if (shouldDisposeImmediately) {
					reg.Dispose();
				}
			}

			return gen;
		}
	}

	internal static SendSlot RentSendSlot(
		HyperProxy ownerProxy,
		HyperClientHandle clientHandle,
		CancellationToken ct,
		out uint generation,
		out TaskCompletionSource<HyperResponse> tcs) {
		if (!s_freeSendSlots.TryPop(out var slot)) {
			lock (s_sendTableLock) {
				var idx = s_sendCount++;
				if (idx >= s_sendSlots.Length) {
					var next = new SendSlot[s_sendSlots.Length * 2];
					Array.Copy(s_sendSlots, next, s_sendSlots.Length);
					Volatile.Write(ref s_sendSlots, next);
				}

				slot = new SendSlot(idx);
				s_sendSlots[idx] = slot;
			}
		}

		generation = slot.Initialize(ownerProxy, clientHandle, ct, out tcs);
		return slot;
	}

	internal static ReadSlot RentReadSlot(
		HyperClientHandle clientHandle,
		MemoryHandle pinned,
		bool hasPinnedBuffer,
		CancellationToken ct,
		out uint generation,
		out TaskCompletionSource<int> tcs) {
		if (!s_freeReadSlots.TryPop(out var slot)) {
			lock (s_readTableLock) {
				var idx = s_readCount++;
				if (idx >= s_readSlots.Length) {
					var next = new ReadSlot[s_readSlots.Length * 2];
					Array.Copy(s_readSlots, next, s_readSlots.Length);
					Volatile.Write(ref s_readSlots, next);
				}

				slot = new ReadSlot(idx);
				s_readSlots[idx] = slot;
			}
		}

		generation = slot.Initialize(clientHandle, pinned, hasPinnedBuffer, ct, out tcs);
		return slot;
	}

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
	internal static void OnSendComplete(
		ulong userHandle,
		ushort statusCode,
		int errCode,
		nint respPtr,
		byte* errPtr,
		nuint errLen) {
		TaskCompletionSource<HyperResponse>? tcs = null;
		var respOwnershipTransferred = false;
		try {
			var idx = (int)(uint)userHandle;
			var gen = (uint)(userHandle >> 32);
			var table = Volatile.Read(ref s_sendSlots);
			if ((uint)idx >= (uint)table.Length) {
				return;
			}

			var slot = table[idx];
			if (slot is null || !slot.TryClaimForCompletion(gen, out tcs, out var ownerProxy, out var ct, out var ctReg)) {
				return;
			}

			string? errMsg = null;
			try {
				if (errCode != NativeMethods.RfOk && errPtr is not null && errLen > 0) {
					errMsg = Encoding.UTF8.GetString(errPtr, (int)errLen);
				}
			} finally {
				_ = ctReg.Unregister();
				s_freeSendSlots.Push(slot);
			}

			if (tcs is null) {
				return;
			}

			if (errCode == NativeMethods.RfOk) {
				if (respPtr == 0 || ownerProxy is null) {
					tcs.TrySetException(new HyperTransportException(NativeMethods.RfErrHttp, "Hyper returned a null response handle."));
					return;
				}

				// Transfer respPtr ownership into HyperResponse (ctor frees respPtr if ResponseView fails).
				respOwnershipTransferred = true;
				var response = new HyperResponse(ownerProxy, respPtr);
				if (!tcs.TrySetResult(response)) {
					response.Dispose();
				}
			} else if (errCode == NativeMethods.RfErrCancelled) {
				tcs.TrySetCanceled(ct.IsCancellationRequested ? ct : CancellationToken.None);
			} else if (errCode == NativeMethods.RfErrTimeout) {
				tcs.TrySetException(new TimeoutException(errMsg ?? "Hyper request timed out."));
			} else {
				tcs.TrySetException(new HyperTransportException(errCode, errMsg ?? $"Hyper request failed (code {errCode})."));
			}
		} catch (Exception ex) {
			// NEVER allow a managed exception to escape across an [UnmanagedCallersOnly] FFI boundary.
			tcs?.TrySetException(ex);
		} finally {
			if (!respOwnershipTransferred && respPtr != 0) {
				try {
					NativeMethods.ResponseFree(respPtr);
				} catch {
					// Best-effort native cleanup inside [UnmanagedCallersOnly].
				}
			}
		}
	}

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
	internal static void OnBodyReadComplete(
		ulong userHandle,
		nuint bytesRead,
		int errCode,
		byte* errPtr,
		nuint errLen) {
		TaskCompletionSource<int>? tcs = null;
		try {
			var idx = (int)(uint)userHandle;
			var gen = (uint)(userHandle >> 32);
			var table = Volatile.Read(ref s_readSlots);
			if ((uint)idx >= (uint)table.Length) {
				return;
			}

			var slot = table[idx];
			if (slot is null || !slot.TryClaimForCompletion(gen, out tcs, out var ct, out var ctReg, out var pinned, out var hasPinned)) {
				return;
			}

			string? errMsg = null;
			try {
				if (errCode != NativeMethods.RfOk && errPtr is not null && errLen > 0) {
					errMsg = Encoding.UTF8.GetString(errPtr, (int)errLen);
				}
			} finally {
				// Non-blocking Unregister + guaranteed pinned MemoryHandle & slot release BEFORE completing the Task.
				_ = ctReg.Unregister();
				if (hasPinned) {
					pinned.Dispose();
				}
				s_freeReadSlots.Push(slot);
			}

			if (tcs is null) {
				return;
			}

			if (errCode == NativeMethods.RfOk) {
				tcs.TrySetResult((int)bytesRead);
			} else if (errCode == NativeMethods.RfErrCancelled) {
				tcs.TrySetCanceled(ct.IsCancellationRequested ? ct : CancellationToken.None);
			} else {
				tcs.TrySetException(new HyperTransportException(errCode, errMsg ?? $"Hyper stream read failed (code {errCode})."));
			}
		} catch (Exception ex) {
			// NEVER allow a managed exception to escape across an [UnmanagedCallersOnly] FFI boundary.
			tcs?.TrySetException(ex);
		}
	}
}
