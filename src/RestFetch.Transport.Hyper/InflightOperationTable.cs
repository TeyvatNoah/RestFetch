using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace RestFetch.Transport.Hyper;

/// <summary>
/// Lock-free generation-tagged operation handle table that eliminates <see cref="GCHandle"/> allocations
/// and prevents use-after-free / double-free races between native Rust callbacks and .NET cancellation.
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

	internal sealed class SendSlot {
		public readonly int Index;
		public uint Generation = 1;
		public TaskCompletionSource<HyperResponse>? Tcs;
		public HyperProxy? OwnerProxy;
		public CancellationToken CancellationToken;
		public CancellationTokenRegistration CtRegistration;
		public nint ClientHandle;
		public long OpId;
		public int CancelRequested;

		public SendSlot(int index) => Index = index;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public ulong MakeHandle() => ((ulong)Generation << 32) | (uint)Index;

		public void AttachOpId(ulong opId) {
			Interlocked.Exchange(ref OpId, (long)opId);
			if (Volatile.Read(ref CancelRequested) != 0) {
				var client = Volatile.Read(ref ClientHandle);
				if (client != 0) {
					_ = NativeMethods.Cancel(client, opId);
				}
			}
		}

		public void RequestCancel() {
			Interlocked.Exchange(ref CancelRequested, 1);
			var opId = (ulong)Volatile.Read(ref OpId);
			var client = Volatile.Read(ref ClientHandle);
			if (opId != 0 && client != 0) {
				_ = NativeMethods.Cancel(client, opId);
			}
		}

		public void ResetAndRecycle() {
			var reg = CtRegistration;
			CtRegistration = default;
			reg.Dispose();

			Tcs = null;
			OwnerProxy = null;
			CancellationToken = default;
			Volatile.Write(ref ClientHandle, 0);
			Volatile.Write(ref OpId, 0);
			Volatile.Write(ref CancelRequested, 0);
			unchecked {
				if (++Generation == 0) {
					Generation = 1;
				}
			}

			s_freeSendSlots.Push(this);
		}
	}

	internal sealed class ReadSlot {
		public readonly int Index;
		public uint Generation = 1;
		public TaskCompletionSource<int>? Tcs;
		public MemoryHandle PinnedBuffer;
		public bool HasPinnedBuffer;
		public CancellationToken CancellationToken;
		public CancellationTokenRegistration CtRegistration;
		public nint ClientHandle;
		public long OpId;
		public int CancelRequested;

		public ReadSlot(int index) => Index = index;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public ulong MakeHandle() => ((ulong)Generation << 32) | (uint)Index;

		public void AttachOpId(ulong opId) {
			Interlocked.Exchange(ref OpId, (long)opId);
			if (Volatile.Read(ref CancelRequested) != 0) {
				var client = Volatile.Read(ref ClientHandle);
				if (client != 0) {
					_ = NativeMethods.Cancel(client, opId);
				}
			}
		}

		public void RequestCancel() {
			Interlocked.Exchange(ref CancelRequested, 1);
			var opId = (ulong)Volatile.Read(ref OpId);
			var client = Volatile.Read(ref ClientHandle);
			if (opId != 0 && client != 0) {
				_ = NativeMethods.Cancel(client, opId);
			}
		}

		public void ResetAndRecycle() {
			var reg = CtRegistration;
			CtRegistration = default;
			reg.Dispose();

			if (HasPinnedBuffer) {
				HasPinnedBuffer = false;
				PinnedBuffer.Dispose();
			}

			Tcs = null;
			CancellationToken = default;
			Volatile.Write(ref ClientHandle, 0);
			Volatile.Write(ref OpId, 0);
			Volatile.Write(ref CancelRequested, 0);
			unchecked {
				if (++Generation == 0) {
					Generation = 1;
				}
			}

			s_freeReadSlots.Push(this);
		}
	}

	internal static SendSlot RentSendSlot(HyperProxy ownerProxy, nint clientHandle, CancellationToken ct) {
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

		slot.OwnerProxy = ownerProxy;
		slot.Tcs = new TaskCompletionSource<HyperResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
		slot.CancellationToken = ct;
		Volatile.Write(ref slot.ClientHandle, clientHandle);
		Volatile.Write(ref slot.OpId, 0);
		Volatile.Write(ref slot.CancelRequested, 0);

		if (ct.CanBeCanceled) {
			slot.CtRegistration = ct.UnsafeRegister(static state => ((SendSlot)state!).RequestCancel(), slot);
		}

		return slot;
	}

	internal static ReadSlot RentReadSlot(nint clientHandle, MemoryHandle pinnedBuffer, bool hasPinnedBuffer, CancellationToken ct) {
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

		slot.Tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
		slot.PinnedBuffer = pinnedBuffer;
		slot.HasPinnedBuffer = hasPinnedBuffer;
		slot.CancellationToken = ct;
		Volatile.Write(ref slot.ClientHandle, clientHandle);
		Volatile.Write(ref slot.OpId, 0);
		Volatile.Write(ref slot.CancelRequested, 0);

		if (ct.CanBeCanceled) {
			slot.CtRegistration = ct.UnsafeRegister(static state => ((ReadSlot)state!).RequestCancel(), slot);
		}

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
		var idx = (int)(uint)userHandle;
		var gen = (uint)(userHandle >> 32);
		var table = Volatile.Read(ref s_sendSlots);
		if ((uint)idx >= (uint)table.Length) {
			if (respPtr != 0) {
				NativeMethods.ResponseFree(respPtr);
			}
			return;
		}

		var slot = table[idx];
		if (slot is null || slot.Generation != gen) {
			if (respPtr != 0) {
				NativeMethods.ResponseFree(respPtr);
			}
			return;
		}

		var tcs = slot.Tcs;
		var ownerProxy = slot.OwnerProxy;
		var ct = slot.CancellationToken;
		string? errMsg = null;
		if (errCode != NativeMethods.RfOk && errPtr is not null && errLen > 0) {
			errMsg = Encoding.UTF8.GetString(errPtr, (int)errLen);
		}

		slot.ResetAndRecycle();

		if (tcs is null) {
			if (respPtr != 0) {
				NativeMethods.ResponseFree(respPtr);
			}
			return;
		}

		if (errCode == NativeMethods.RfOk) {
			if (respPtr == 0 || ownerProxy is null) {
				if (respPtr != 0) {
					NativeMethods.ResponseFree(respPtr);
				}
				tcs.TrySetException(new HyperTransportException(NativeMethods.RfErrHttp, "Hyper returned a null response handle."));
				return;
			}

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
	}

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
	internal static void OnBodyReadComplete(
		ulong userHandle,
		nuint bytesRead,
		int errCode,
		byte* errPtr,
		nuint errLen) {
		var idx = (int)(uint)userHandle;
		var gen = (uint)(userHandle >> 32);
		var table = Volatile.Read(ref s_readSlots);
		if ((uint)idx >= (uint)table.Length) {
			return;
		}

		var slot = table[idx];
		if (slot is null || slot.Generation != gen) {
			return;
		}

		var tcs = slot.Tcs;
		var ct = slot.CancellationToken;
		string? errMsg = null;
		if (errCode != NativeMethods.RfOk && errPtr is not null && errLen > 0) {
			errMsg = Encoding.UTF8.GetString(errPtr, (int)errLen);
		}

		// Releases pinned MemoryHandle BEFORE completing the Task so the buffer is unpinned only after Rust finishes touching it.
		slot.ResetAndRecycle();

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
	}
}
