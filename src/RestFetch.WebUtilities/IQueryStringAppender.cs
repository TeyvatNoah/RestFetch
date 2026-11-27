using System.Buffers;
using System.Diagnostics.CodeAnalysis;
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

	public QueryStringBuilderWriter() {
		_builder = ZString.CreateStringBuilder();
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void AppendRaw(scoped ReadOnlySpan<char> text) => _builder.Append(text);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void AppendRaw(char value) => _builder.Append(value);

	public void AppendEncoded(scoped ReadOnlySpan<char> text) {
		if (text.IsEmpty) {
			return;
		}

		var maxLen = text.Length * 3;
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
