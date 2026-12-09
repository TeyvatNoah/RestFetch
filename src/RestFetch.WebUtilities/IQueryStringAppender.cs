using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;

using Cysharp.Text;

namespace RestFetch.WebUtilities;

public interface IQueryStringWriter {
	void AppendEncoded(scoped ReadOnlySpan<char> text);

	void AppendRaw(scoped ReadOnlySpan<char> text);

	void AppendRaw(char value);
}

public interface IQueryStringAppender<in T> where T: allows ref struct {
	static abstract void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, T value)
		where TWriter: struct, IQueryStringWriter, allows ref struct;
}

public ref struct QueryStringBuilderWriter: IQueryStringWriter {
	private Utf16ValueStringBuilder _builder;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public QueryStringBuilderWriter() {
		_builder = ZString.CreateStringBuilder();
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void AppendRaw(scoped ReadOnlySpan<char> text) => _builder.Append(text);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void AppendRaw(char value) => _builder.Append(value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void AppendFormatted<T>(T value, bool urlEncode) {
		if (value is bool b) {
			_builder.Append(b ? "true" : "false");
			return;
		}

		if (value is ISpanFormattable formattable) {
			Span<char> buf = stackalloc char[64];
			if (formattable.TryFormat(buf, out var written, default, CultureInfo.InvariantCulture)) {
				var span = buf[..written];
				if (urlEncode) {
					AppendEncoded(span);
				} else {
					_builder.Append(span);
				}

				return;
			}
		}

		var str = Convert.ToString(value, CultureInfo.InvariantCulture);
		if (!string.IsNullOrEmpty(str)) {
			if (urlEncode) {
				_builder.Append(Uri.EscapeDataString(str));
			} else {
				_builder.Append(str);
			}
		}
	}

	public void AppendEncoded(scoped ReadOnlySpan<char> text) {
		if (text.IsEmpty) {
			return;
		}

		// SIMD 快速路径: 纯安全字符直接写入, 零编码开销
		if (!text.ContainsAnyExcept(UrlHelper.UnreservedChars)) {
			_builder.Append(text);
			return;
		}

		// UTF-16 单码元 UTF-8 百分号编码最多展开为 9 字符(CJK 3 字节 -> %XX%YY%ZZ)
		var maxLen = text.Length * 9;
		if (maxLen <= 256) {
			Span<char> stackBuf = stackalloc char[256];
			var status = UrlEncoder.Default.Encode(text, stackBuf, out _, out var written);
			if (status == OperationStatus.Done) {
				_builder.Append(stackBuf[..written]);
				return;
			}
		}

		AppendEncodedSlow(text, maxLen);
	}

	private void AppendEncodedSlow(scoped ReadOnlySpan<char> text, int maxLen) {
		var rented = ArrayPool<char>.Shared.Rent(maxLen);
		try {
			var status = UrlEncoder.Default.Encode(text, rented, out _, out var written);
			if (status != OperationStatus.Done) {
				ThrowEncodeFailed(status);
			}

			_builder.Append(rented.AsSpan(0, written));
		} finally {
			ArrayPool<char>.Shared.Return(rented);
		}
	}

	[DoesNotReturn]
	private static void ThrowEncodeFailed(OperationStatus status)
		=> throw new InvalidDataException($"Failed to URL-encode query string component: {status}.");

	public readonly override string ToString() => _builder.ToString();

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Dispose() => _builder.Dispose();
}
