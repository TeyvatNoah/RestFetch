using System.Globalization;
using System.Runtime.CompilerServices;

namespace RestFetch;

public sealed class ParamSerializer:
	IParamSerializer<string, string>,
	IParamEncodeSerializer<string, string>,
	IParamSerializer<sbyte, string>,
	IParamEncodeSerializer<sbyte, string>,
	IParamSerializer<short, string>,
	IParamEncodeSerializer<short, string>,
	IParamSerializer<int, string>,
	IParamEncodeSerializer<int, string>,
	IParamSerializer<long, string>,
	IParamEncodeSerializer<long, string>,
	IParamSerializer<byte, string>,
	IParamEncodeSerializer<byte, string>,
	IParamSerializer<ushort, string>,
	IParamEncodeSerializer<ushort, string>,
	IParamSerializer<uint, string>,
	IParamEncodeSerializer<uint, string>,
	IParamSerializer<ulong, string>,
	IParamEncodeSerializer<ulong, string>,
	IParamSerializer<float, string>,
	IParamEncodeSerializer<float, string>,
	IParamSerializer<double, string>,
	IParamEncodeSerializer<double, string>,
	IParamSerializer<decimal, string>,
	IParamEncodeSerializer<decimal, string>,
	IParamSerializer<bool, string>,
	IParamEncodeSerializer<bool, string>,
	IParamSerializer<Guid, string>,
	IParamEncodeSerializer<Guid, string> {

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, string value) => value;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, string value) => Uri.EscapeDataString(value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, sbyte value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, sbyte value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, short value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, short value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, int value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, int value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, long value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, long value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, byte value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, byte value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, ushort value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, ushort value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, uint value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, uint value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, ulong value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, ulong value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, float value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, float value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, double value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, double value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, decimal value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, decimal value) => value.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, bool value) => value ? "true" : "false";

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, bool value) => value ? "true" : "false";

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Serialize(string aliasKey, Guid value) => value.ToString();

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static string Encode(string aliasKey, Guid value) => value.ToString();
}
