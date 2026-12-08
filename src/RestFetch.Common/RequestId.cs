using System.Globalization;
using System.Runtime.CompilerServices;

namespace RestFetch;

public interface IRequestIdGenerator {
	static abstract RequestId NextId();
}

public readonly struct RequestId: IEquatable<RequestId> {
	private readonly long _numericId;
	private readonly string? _stringId;

	public bool IsNumeric {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => _stringId is null;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public RequestId(long id) {
		_numericId = id;
		_stringId = null;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public RequestId(string id) {
		_numericId = 0;
		_stringId = id;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static implicit operator RequestId(long id) => new(id);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static implicit operator RequestId(string id) => new(id);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool Equals(RequestId other)
		=> _stringId is null
			? other._stringId is null && _numericId == other._numericId
			: other._stringId is not null && string.Equals(_stringId, other._stringId, StringComparison.Ordinal);

	public override bool Equals(object? obj) => obj is RequestId other && Equals(other);

	public override int GetHashCode()
		=> _stringId is null
			? HashCode.Combine(false, _numericId)
			: HashCode.Combine(true, StringComparer.Ordinal.GetHashCode(_stringId));

	public override string ToString()
		=> _stringId ?? _numericId.ToString(CultureInfo.InvariantCulture);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static bool operator ==(RequestId left, RequestId right) => left.Equals(right);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static bool operator !=(RequestId left, RequestId right) => !left.Equals(right);
}

public sealed class RequestIdGenerator: IRequestIdGenerator {
	private static long _counter;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static RequestId NextId() => new(Interlocked.Increment(ref _counter));
}
