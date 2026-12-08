using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace RestFetch.WebUtilities;

public readonly struct SseEventResult<T> {
	public readonly T Value;

	public readonly Exception? Error;

	public bool IsSuccess {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => Error is null;
	}

	[MemberNotNullWhen(true, nameof(Error))]
	public bool IsError {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => Error is not null;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private SseEventResult(T value) {
		Value = value;
		Error = null;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private SseEventResult(Exception error) {
		Value = default!;
		Error = error;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static SseEventResult<T> Ok(T value) => new(value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static SseEventResult<T> Fail(Exception error) => new(error);
}
