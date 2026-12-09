using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace RestFetch.Transport.Impersonate;

/// <summary>
/// Pooled contiguous byte buffer representing an HTTP request payload for <see cref="ImpersonateProxy"/>.
/// </summary>
public sealed class ImpersonateRequestBody: IDisposable {
	private byte[]? _rented;
	private readonly ReadOnlyMemory<byte> _external;
	private readonly int _length;

	public string? ContentType { get; }

	public int Length {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => _rented is not null ? _length : _external.Length;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public ImpersonateRequestBody(byte[] rentedBuffer, int length, string? contentType) {
		_rented = rentedBuffer;
		_length = length;
		ContentType = contentType;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public ImpersonateRequestBody(ReadOnlyMemory<byte> bytes, string? contentType) {
		_external = bytes;
		ContentType = contentType;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public ReadOnlyMemory<byte> AsMemory()
		=> _rented is not null ? _rented.AsMemory(0, _length) : _external;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public ReadOnlySpan<byte> AsSpan()
		=> _rented is not null ? _rented.AsSpan(0, _length) : _external.Span;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static ImpersonateRequestBody FromString(string text, string contentType = "text/plain; charset=utf-8") {
		var maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
		var buf = ArrayPool<byte>.Shared.Rent(maxBytes);
		var written = Encoding.UTF8.GetBytes(text, buf);
		return new ImpersonateRequestBody(buf, written, contentType);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static ImpersonateRequestBody FromBytes(ReadOnlyMemory<byte> bytes, string contentType = "application/octet-stream")
		=> new(bytes, contentType);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Dispose() {
		var buf = Interlocked.Exchange(ref _rented, null);
		if (buf is not null) {
			ArrayPool<byte>.Shared.Return(buf);
		}
	}
}
