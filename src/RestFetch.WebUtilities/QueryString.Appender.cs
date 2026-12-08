using System.Globalization;
using System.Runtime.CompilerServices;

namespace RestFetch.WebUtilities;

public partial class QueryString<TEncoder>:
	IQueryStringAppender<string>,
	IQueryStringAppender<sbyte>,
	IQueryStringAppender<short>,
	IQueryStringAppender<int>,
	IQueryStringAppender<long>,
	IQueryStringAppender<byte>,
	IQueryStringAppender<ushort>,
	IQueryStringAppender<uint>,
	IQueryStringAppender<ulong>,
	IQueryStringAppender<float>,
	IQueryStringAppender<double>,
	IQueryStringAppender<decimal>,
	IQueryStringAppender<bool>,
	IQueryStringAppender<sbyte?>,
	IQueryStringAppender<short?>,
	IQueryStringAppender<int?>,
	IQueryStringAppender<long?>,
	IQueryStringAppender<byte?>,
	IQueryStringAppender<ushort?>,
	IQueryStringAppender<uint?>,
	IQueryStringAppender<ulong?>,
	IQueryStringAppender<float?>,
	IQueryStringAppender<double?>,
	IQueryStringAppender<decimal?>,
	IQueryStringAppender<bool?>
	where TEncoder: IURLEncoder {

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static void AppendKeyPrefix<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (!aliasKey.IsEmpty) {
			if (typeof(TEncoder) == typeof(IURLEncoder) || typeof(TEncoder) == typeof(UrlHelper)) {
				writer.AppendEncoded(aliasKey);
			} else {
				writer.AppendRaw(TEncoder.EncodeURIComponent(aliasKey));
			}
			writer.AppendRaw('=');
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static void AppendSpanFormattable<T, TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, T value)
		where T: ISpanFormattable
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		AppendKeyPrefix(ref writer, aliasKey);
		Span<char> buffer = stackalloc char[64];
		if (value.TryFormat(buffer, out var written, default, CultureInfo.InvariantCulture)) {
			var slice = buffer[..written];
			if (slice.IndexOf('+') >= 0) {
				if (typeof(TEncoder) == typeof(IURLEncoder) || typeof(TEncoder) == typeof(UrlHelper)) {
					writer.AppendEncoded(slice);
				} else {
					writer.AppendRaw(TEncoder.EncodeURIComponent(slice));
				}
			} else {
				writer.AppendRaw(slice);
			}
		} else {
			var str = value.ToString(null, CultureInfo.InvariantCulture);
			if (str.Contains('+')) {
				if (typeof(TEncoder) == typeof(IURLEncoder) || typeof(TEncoder) == typeof(UrlHelper)) {
					writer.AppendEncoded(str.AsSpan());
				} else {
					writer.AppendRaw(TEncoder.EncodeURIComponent(str));
				}
			} else {
				writer.AppendRaw(str);
			}
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, string value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		AppendKeyPrefix(ref writer, aliasKey);
		if (typeof(TEncoder) == typeof(IURLEncoder) || typeof(TEncoder) == typeof(UrlHelper)) {
			writer.AppendEncoded(value.AsSpan());
		} else {
			writer.AppendRaw(TEncoder.EncodeURIComponent(value));
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, sbyte value)
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> AppendSpanFormattable(ref writer, aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, short value)
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> AppendSpanFormattable(ref writer, aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, int value)
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> AppendSpanFormattable(ref writer, aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, long value)
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> AppendSpanFormattable(ref writer, aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, byte value)
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> AppendSpanFormattable(ref writer, aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, ushort value)
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> AppendSpanFormattable(ref writer, aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, uint value)
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> AppendSpanFormattable(ref writer, aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, ulong value)
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> AppendSpanFormattable(ref writer, aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, float value)
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> AppendSpanFormattable(ref writer, aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, double value)
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> AppendSpanFormattable(ref writer, aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, decimal value)
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> AppendSpanFormattable(ref writer, aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, bool value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		AppendKeyPrefix(ref writer, aliasKey);
		writer.AppendRaw(value ? TrueValue : FalseValue);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, sbyte? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is sbyte v) AppendSpanFormattable(ref writer, aliasKey, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, short? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is short v) AppendSpanFormattable(ref writer, aliasKey, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, int? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is int v) AppendSpanFormattable(ref writer, aliasKey, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, long? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is long v) AppendSpanFormattable(ref writer, aliasKey, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, byte? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is byte v) AppendSpanFormattable(ref writer, aliasKey, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, ushort? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is ushort v) AppendSpanFormattable(ref writer, aliasKey, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, uint? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is uint v) AppendSpanFormattable(ref writer, aliasKey, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, ulong? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is ulong v) AppendSpanFormattable(ref writer, aliasKey, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, float? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is float v) AppendSpanFormattable(ref writer, aliasKey, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, double? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is double v) AppendSpanFormattable(ref writer, aliasKey, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, decimal? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is decimal v) AppendSpanFormattable(ref writer, aliasKey, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, bool? value)
		where TWriter: struct, IQueryStringWriter, allows ref struct {
		if (value is bool v) Append(ref writer, aliasKey, v);
	}
}
