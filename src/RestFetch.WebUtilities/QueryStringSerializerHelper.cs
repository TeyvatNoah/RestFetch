using System.Runtime.CompilerServices;

namespace RestFetch.WebUtilities;

public static class QueryStringSerializerHelper {
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Alias<TSerializer, T>(string aliasKey, T value)
		where TSerializer: IAliasQueryStringSerializer<T>
		where T: allows ref struct
		=> TSerializer.Serialize(aliasKey, value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string ValueOnly<TSerializer, T>(T value)
		where TSerializer: IQueryStringSerializer<T>
		where T: allows ref struct
		=> TSerializer.Serialize(value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string ValueOnlyGeneric<TSerializer, T>(T? value)
		where TSerializer: IQueryStringSerializer
		where T: allows ref struct
		=> TSerializer.Serialize(value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void Append<TSerializer, T, TWriter>(ref TWriter writer, ReadOnlySpan<char> aliasKey, T value)
		where TSerializer: IQueryStringAppender<T>
		where T: allows ref struct
		where TWriter: struct, IQueryStringWriter, allows ref struct
		=> TSerializer.Append(ref writer, aliasKey, value);
}
