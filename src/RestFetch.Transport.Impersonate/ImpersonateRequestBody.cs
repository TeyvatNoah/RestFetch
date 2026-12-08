using System.Buffers;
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

	public int Length => _rented is not null ? _length : _external.Length;

	public ImpersonateRequestBody(byte[] rentedBuffer, int length, string? contentType) {
		_rented = rentedBuffer;
		_length = length;
		ContentType = contentType;
	}

	public ImpersonateRequestBody(ReadOnlyMemory<byte> bytes, string? contentType) {
		_external = bytes;
		ContentType = contentType;
	}

	public ReadOnlyMemory<byte> AsMemory()
		=> _rented is not null ? _rented.AsMemory(0, _length) : _external;

	public ReadOnlySpan<byte> AsSpan()
		=> _rented is not null ? _rented.AsSpan(0, _length) : _external.Span;

	public static ImpersonateRequestBody FromString(string text, string contentType = "text/plain; charset=utf-8") {
		var maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
		var buf = ArrayPool<byte>.Shared.Rent(maxBytes);
		var written = Encoding.UTF8.GetBytes(text, buf);
		return new ImpersonateRequestBody(buf, written, contentType);
	}

	public static ImpersonateRequestBody FromBytes(ReadOnlyMemory<byte> bytes, string contentType = "application/octet-stream")
		=> new(bytes, contentType);

	public void Dispose() {
		var buf = Interlocked.Exchange(ref _rented, null);
		if (buf is not null) {
			ArrayPool<byte>.Shared.Return(buf);
		}
	}
}
