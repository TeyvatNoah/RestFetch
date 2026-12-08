using System.Runtime.CompilerServices;

namespace RestFetch.WebUtilities;

public interface IURLEncoder {
	// 基准实测最优编码器: UrlEncoder.Default (SIMD 扫描 + 零中间 byte[] 分配)
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	static virtual string EncodeURIComponent(string? str) => UrlHelper.EncodeURIComponent(str);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	static virtual string EncodeURIComponent(ReadOnlySpan<char> str) => UrlHelper.EncodeURIComponent(str);

	// 基准实测最优解码器: SIMD IndexOf('%') + 栈/池化查表解码 + UTF8.GetString
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	static virtual string DecodeURIComponent(string? str) => UrlHelper.DecodeURIComponent(str);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	static virtual string DecodeURIComponent(ReadOnlySpan<char> str) => UrlHelper.DecodeURIComponent(str);
}
