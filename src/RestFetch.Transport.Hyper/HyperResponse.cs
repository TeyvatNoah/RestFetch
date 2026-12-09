using System.Buffers;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace RestFetch.Transport.Hyper;

internal sealed class HyperResponseHandle: SafeHandle {
	public HyperResponseHandle(nint handle): base(IntPtr.Zero, ownsHandle: true) {
		SetHandle(handle);
	}

	public override bool IsInvalid => handle == IntPtr.Zero;

	protected override bool ReleaseHandle() {
		NativeMethods.ResponseFree(handle);
		return true;
	}
}

/// <summary>
/// Native-backed HTTP response returned by <see cref="HyperProxy"/>.
/// In buffered mode, <see cref="BodySpan"/> provides zero-copy access directly over Rust <c>Bytes</c> memory.
/// In streaming mode, <see cref="AsStream"/> pulls chunks lazily with backpressure via <c>rf_hyper_body_read</c>.
/// </summary>
public sealed unsafe class HyperResponse: IDisposable {
	private readonly HyperProxy _owner;
	private readonly HyperResponseHandle _handle;
	private readonly NativeMethods.RfHyperResponseView _view;
	private KeyValuePair<string, IEnumerable<string>>[]? _headersSnapshot;

	internal HyperResponse(HyperProxy owner, nint handle) {
		_owner = owner;
		_handle = new HyperResponseHandle(handle);
		NativeMethods.RfHyperResponseView view = default;
		var rc = NativeMethods.ResponseView(handle, &view);
		if (rc != NativeMethods.RfOk) {
			_handle.Dispose();
			throw new HyperTransportException(rc, $"Failed to read native Hyper response view (code {rc}).");
		}

		_view = view;
	}

	public HttpStatusCode StatusCode {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => (HttpStatusCode)_view.StatusCode;
	}

	public bool IsSuccessStatusCode {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => _view.StatusCode is >= 200 and <= 299;
	}

	public bool IsStreaming {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => _view.IsStreaming != 0;
	}

	public Version Version {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => _view.HttpVersion switch {
			10 => HttpVersion.Version10,
			20 => HttpVersion.Version20,
			30 => HttpVersion.Version30,
			_ => HttpVersion.Version11
		};
	}

	public string ReasonPhrase => StatusCode.ToString();

	/// <summary>
	/// Zero-copy read-only span directly over the native Rust response buffer (buffered mode only).
	/// Valid only while this <see cref="HyperResponse"/> instance has not been disposed.
	/// </summary>
	public ReadOnlySpan<byte> BodySpan {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get {
			ObjectDisposedException.ThrowIf(_handle.IsClosed || _handle.IsInvalid, this);
			return _view.BodyPtr is null || _view.BodyLen == 0
				? []
				: new ReadOnlySpan<byte>(_view.BodyPtr, (int)_view.BodyLen);
		}
	}

	public int BodyLength {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => (int)_view.BodyLen;
	}

	public int HeaderCount {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => (int)_view.HeadersCount;
	}

	public string? ContentType {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => TryGetHeaderValue("content-type");
	}

	public string? MediaType {
		get {
			var ct = ContentType;
			if (string.IsNullOrEmpty(ct)) {
				return null;
			}

			var semi = ct.IndexOf(';');
			return (semi >= 0 ? ct.AsSpan(0, semi) : ct.AsSpan()).Trim().ToString();
		}
	}

	public long? ContentLength {
		get {
			var raw = TryGetHeaderValue("content-length");
			return raw is not null && long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
		}
	}

	public string? TryGetHeaderValue(string name) {
		var addedRef = false;
		try {
			_handle.DangerousAddRef(ref addedRef);
			var count = (int)_view.HeadersCount;
			if (count == 0 || _view.HeadersPtr is null) {
				return null;
			}

			var nameByteLen = name.Length;
			for (var i = 0; i < count; ++i) {
				ref readonly var h = ref _view.HeadersPtr[i];
				if ((int)h.NameLen != nameByteLen || h.NamePtr is null) {
					continue;
				}

				if (AsciiEqualsIgnoreCase(new ReadOnlySpan<byte>(h.NamePtr, nameByteLen), name)) {
					return h.ValuePtr is null || h.ValueLen == 0
						? string.Empty
						: Encoding.UTF8.GetString(h.ValuePtr, (int)h.ValueLen);
				}
			}

			return null;
		} finally {
			if (addedRef) {
				_handle.DangerousRelease();
			}
		}
	}

	public KeyValuePair<string, IEnumerable<string>>[] SnapshotHeaders() {
		if (_headersSnapshot is not null) {
			return _headersSnapshot;
		}

		var addedRef = false;
		try {
			_handle.DangerousAddRef(ref addedRef);
			var count = (int)_view.HeadersCount;
			if (count == 0 || _view.HeadersPtr is null) {
				_headersSnapshot = [];
				return _headersSnapshot;
			}

			var grouped = new Dictionary<string, List<string>>(count, StringComparer.OrdinalIgnoreCase);
			for (var i = 0; i < count; ++i) {
				ref readonly var h = ref _view.HeadersPtr[i];
				if (h.NamePtr is null || h.NameLen == 0) {
					continue;
				}

				var key = Encoding.ASCII.GetString(h.NamePtr, (int)h.NameLen);
				var val = h.ValuePtr is null || h.ValueLen == 0
					? string.Empty
					: Encoding.UTF8.GetString(h.ValuePtr, (int)h.ValueLen);
				if (!grouped.TryGetValue(key, out var list)) {
					list = new List<string>(1);
					grouped[key] = list;
				}

				list.Add(val);
			}

			var arr = new KeyValuePair<string, IEnumerable<string>>[grouped.Count];
			var idx = 0;
			foreach (var kv in grouped) {
				arr[idx++] = new(kv.Key, kv.Value);
			}

			_headersSnapshot = arr;
			return arr;
		} finally {
			if (addedRef) {
				_handle.DangerousRelease();
			}
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public string ReadAsString() {
		var span = BodySpan;
		return span.IsEmpty ? string.Empty : Encoding.UTF8.GetString(span);
	}

	public async Task<string> ReadAsStringAsync(CancellationToken cancellationToken = default) {
		if (!IsStreaming) {
			return ReadAsString();
		}

		var stream = AsStream();
		try {
			using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
			return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
		} finally {
			await stream.DisposeAsync().ConfigureAwait(false);
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public byte[] ReadAsByteArray() {
		var span = BodySpan;
		return span.IsEmpty ? [] : span.ToArray();
	}

	public async Task<byte[]> ReadAsByteArrayAsync(CancellationToken cancellationToken = default) {
		if (!IsStreaming) {
			return ReadAsByteArray();
		}

		var stream = AsStream();
		try {
			var capacity = ContentLength is > 0 and <= int.MaxValue ? (int)ContentLength.Value : 0;
			using var ms = capacity > 0 ? new MemoryStream(capacity) : new MemoryStream();
			await stream.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
			if (ms.Length == 0) {
				return [];
			}

			if (ms.TryGetBuffer(out var seg) && seg.Offset == 0 && seg.Array is not null && seg.Count == seg.Array.Length) {
				return seg.Array;
			}

			return ms.ToArray();
		} finally {
			await stream.DisposeAsync().ConfigureAwait(false);
		}
	}

	public Stream AsStream() {
		ObjectDisposedException.ThrowIf(_handle.IsClosed || _handle.IsInvalid, this);
		if (IsStreaming) {
			return new HyperBodyStream(this);
		}

		var span = BodySpan;
		return new MemoryStream(span.IsEmpty ? [] : span.ToArray(), writable: false);
	}

	internal ValueTask<int> ReadStreamChunkAsync(MemoryHandle pinned, int length, CancellationToken cancellationToken) {
		var pinnedOwnedBySlot = false;
		InflightOperationTable.ReadSlot? slot = null;
		uint gen = 0;
		HyperClientHandle? clientHandle = null;
		var clientAddedRef = false;
		var respAddedRef = false;
		try {
			_handle.DangerousAddRef(ref respAddedRef);
			var rawResp = _handle.DangerousGetHandle();
			ObjectDisposedException.ThrowIf(rawResp == 0, this);
			cancellationToken.ThrowIfCancellationRequested();

			clientHandle = _owner.GetNativeHandleOrThrow();
			clientHandle.DangerousAddRef(ref clientAddedRef);
			var rawClient = clientHandle.DangerousGetHandle();

			slot = InflightOperationTable.RentReadSlot(clientHandle, pinned, hasPinnedBuffer: true, cancellationToken, out gen, out var tcs);
			pinnedOwnedBySlot = true;
			var userHandle = InflightOperationTable.ReadSlot.MakeHandle(slot.Index, gen);

			ulong opId = 0;
			var rc = NativeMethods.BodyRead(
				rawClient,
				rawResp,
				(byte*)pinned.Pointer,
				(nuint)length,
				&opId,
				&InflightOperationTable.OnBodyReadComplete,
				userHandle);

			if (rc != NativeMethods.RfOk) {
				slot.ResetAndRecycle(gen);
				return ValueTask.FromException<int>(new HyperTransportException(rc, $"rf_hyper_body_read failed (code {rc})."));
			}

			slot.AttachOpId(gen, opId);
			return new ValueTask<int>(tcs.Task);
		} catch {
			if (pinnedOwnedBySlot && slot is not null) {
				slot.ResetAndRecycle(gen);
			} else {
				pinned.Dispose();
			}

			throw;
		} finally {
			if (clientAddedRef && clientHandle is not null) {
				clientHandle.DangerousRelease();
			}

			if (respAddedRef) {
				_handle.DangerousRelease();
			}
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool AsciiEqualsIgnoreCase(ReadOnlySpan<byte> utf8, string asciiName) {
		for (var i = 0; i < asciiName.Length; ++i) {
			var b = utf8[i];
			var c = asciiName[i];
			if (b == c) {
				continue;
			}

			if (((uint)(b - 'A') <= 'Z' - 'A' ? b + 32 : b) != ((uint)(c - 'A') <= 'Z' - 'A' ? c + 32 : c)) {
				return false;
			}
		}

		return true;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Dispose() {
		_handle.Dispose();
	}

	private sealed class HyperBodyStream(HyperResponse response): Stream {
		private readonly HyperResponse _response = response;

		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position {
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override void Flush() { }

		public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

		public override int Read(byte[] buffer, int offset, int count)
			=> ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

		public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
			=> ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
			if (buffer.IsEmpty) {
				return ValueTask.FromResult(0);
			}

			return _response.ReadStreamChunkAsync(buffer.Pin(), buffer.Length, cancellationToken);
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}
}
