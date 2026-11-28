using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;

namespace RestFetch.WebUtilities;

// Provides a concrete type for direct use of the default encoder.
public class UrlHelper: IURLEncoder {
	// RFC 3986 unreserved characters (UrlEncoder.Default 不编码该集合中的任何字符)
	internal static readonly SearchValues<char> UnreservedChars =
		SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.~");

	// ASCII hex lookup table (0..127); invalid entries are -1.
	private static ReadOnlySpan<sbyte> HexValueTable => [
		-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,
		-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,
		-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,
		 0, 1, 2, 3, 4, 5, 6, 7, 8, 9,-1,-1,-1,-1,-1,-1,
		-1,10,11,12,13,14,15,-1,-1,-1,-1,-1,-1,-1,-1,-1,
		-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,
		-1,10,11,12,13,14,15,-1,-1,-1,-1,-1,-1,-1,-1,-1,
		-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1,
	];

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string EncodeURIComponent(string? str) => str is null ? "" : UrlEncoder.Default.Encode(str);

	public static string EncodeURIComponent(ReadOnlySpan<char> str) {
		if (str.IsEmpty) {
			return string.Empty;
		}

		// SIMD 快速路径: 无需编码时直接返回原切片字符串
		if (!str.ContainsAnyExcept(UnreservedChars)) {
			return str.ToString();
		}

		// UTF-16 单码元在 UTF-8 下最多占 3 字节 -> 百分号编码最多 9 字符 (代理对 2 码元 -> 4 字节 = 12 字符 <= 2 * 9)
		var maxLen = str.Length * 9;
		if (maxLen <= 256) {
			Span<char> stackDest = stackalloc char[256];
			var stackStatus = UrlEncoder.Default.Encode(str, stackDest, out _, out var stackWritten);
			if (stackStatus == OperationStatus.Done) {
				return stackDest[..stackWritten].ToString();
			}
		}

		return EncodeURIComponentSlow(str, maxLen);
	}

	private static string EncodeURIComponentSlow(ReadOnlySpan<char> str, int maxLen) {
		var destination = ArrayPool<char>.Shared.Rent(maxLen);
		Span<char> destSpan = destination;
		try {
			var status = UrlEncoder.Default.Encode(str, destSpan, out _, out int len);
			switch (status) {
				case OperationStatus.Done:
					return destSpan[..len].ToString();
				case OperationStatus.DestinationTooSmall:
					ThrowInternalBufferOverflowException();
					return string.Empty;
				case OperationStatus.InvalidData:
				case OperationStatus.NeedMoreData:
					ThrowInvalidDataException(str);
					return string.Empty;
				default:
					ThrowNotImplementedException();
					return string.Empty;
			}
		} finally {
			ArrayPool<char>.Shared.Return(destination);
		}

		[DoesNotReturn]
		static void ThrowInvalidDataException(ReadOnlySpan<char> str) => throw new InvalidDataException($"Invalid URI component: {str}");
		[DoesNotReturn]
		static void ThrowNotImplementedException() => throw new NotImplementedException();
		[DoesNotReturn]
		static void ThrowInternalBufferOverflowException() => throw new InternalBufferOverflowException("Destination buffer too small.");
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string DecodeURIComponent(string? str) {
		if (string.IsNullOrEmpty(str)) {
			return string.Empty;
		}

		var span = str.AsSpan();
		var firstPercent = span.IndexOf('%');
		if (firstPercent < 0) {
			return str;
		}

		return DecodeFromPercent(span, firstPercent);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string DecodeURIComponent(ReadOnlySpan<char> str) {
		if (str.IsEmpty) {
			return string.Empty;
		}

		var firstPercent = str.IndexOf('%');
		if (firstPercent < 0) {
			return str.ToString();
		}

		return DecodeFromPercent(str, firstPercent);
	}

	private static string DecodeFromPercent(ReadOnlySpan<char> span, int firstPercent) {
		var maxBytes = Encoding.UTF8.GetMaxByteCount(span.Length);
		if (maxBytes <= 256) {
			Span<byte> stackBuf = stackalloc byte[256];
			var written = DecodeIntoBuffer(span, firstPercent, stackBuf);
			return Encoding.UTF8.GetString(stackBuf[..written]);
		}

		var rented = ArrayPool<byte>.Shared.Rent(maxBytes);
		try {
			var written = DecodeIntoBuffer(span, firstPercent, rented);
			return Encoding.UTF8.GetString(rented, 0, written);
		} finally {
			ArrayPool<byte>.Shared.Return(rented);
		}
	}

	private static int DecodeIntoBuffer(ReadOnlySpan<char> span, int firstPercent, Span<byte> dest) {
		var hexTable = HexValueTable;
		var outIdx = firstPercent > 0 ? Encoding.UTF8.GetBytes(span[..firstPercent], dest) : 0;
		var len = span.Length;

		for (var i = firstPercent; i < len; ++i) {
			var c = span[i];
			if (c == '%' && i + 2 < len) {
				var c1 = span[i + 1];
				var c2 = span[i + 2];
				if ((uint)c1 < 128u && (uint)c2 < 128u) {
					var hi = hexTable[c1];
					var lo = hexTable[c2];
					if (hi >= 0 && lo >= 0) {
						dest[outIdx++] = (byte)((hi << 4) | (byte)lo);
						i += 2;
						continue;
					}
				}
			}

			if (c < 128) {
				dest[outIdx++] = (byte)c;
			} else if (char.IsHighSurrogate(c) && i + 1 < len && char.IsLowSurrogate(span[i + 1])) {
				outIdx += Encoding.UTF8.GetBytes(span.Slice(i, 2), dest[outIdx..]);
				++i;
			} else {
				outIdx += Encoding.UTF8.GetBytes(span.Slice(i, 1), dest[outIdx..]);
			}
		}

		return outIdx;
	}
}
