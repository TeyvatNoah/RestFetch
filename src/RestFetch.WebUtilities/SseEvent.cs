using System.Runtime.CompilerServices;

namespace RestFetch.WebUtilities;

public readonly struct SseEvent<T>(T dat): IEquatable<SseEvent<T>> {
	public readonly string? Id;

	public readonly string? Event;

	public readonly TimeSpan? Retry;

	public readonly T Data = dat;

	// public readonly Exception? Error;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public SseEvent(string? id, string? @event, long? retry, T data, Exception? error = null): this(data) {
		Id = id;
		Event = @event;
		Retry = retry is long r ? TimeSpan.FromMilliseconds(r) : null;
		// Error = error;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public SseEvent(string? id, string? @event, TimeSpan? retry, T data, Exception? error = null): this(data) {
		Id = id;
		Event = @event;
		Retry = retry;
		// Error = error;
	}

	public readonly override string ToString() => Data?.ToString() ?? "";

	public readonly override bool Equals(object? obj) => obj is SseEvent<T> o && o == this;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public readonly bool Equals(SseEvent<T> obj) => this == obj;

	public readonly override int GetHashCode() => HashCode.Combine(Data, Id, Event, Retry);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static bool operator ==(SseEvent<T> left, SseEvent<T> right)
		=> Equals(left.Data, right.Data) && left.Id == right.Id && left.Event == right.Event && left.Retry == right.Retry;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static bool operator !=(SseEvent<T> left, SseEvent<T> right) => !(left == right);
}

public readonly struct SseEvent(string dat): IEquatable<SseEvent> {
	public readonly string? Id;

	public readonly string? Event;

	public readonly TimeSpan? Retry;

	public readonly string Data = dat;

	// public readonly Exception? Error;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public SseEvent(string? id, string? @event, long? retry, string data, Exception? error = null): this(data) {
		Id = id;
		Event = @event;
		Retry = retry is long r ? TimeSpan.FromMilliseconds(r) : null;
		// Error = error;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public SseEvent(string? id, string? @event, TimeSpan? retry, string data, Exception? error = null): this(data) {
		Id = id;
		Event = @event;
		Retry = retry;
		// Error = error;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static implicit operator SseEvent(SseEvent<string> ev) => new(ev.Id, ev.Event, ev.Retry, ev.Data);

	public readonly override string ToString() => Data ?? string.Empty;

	public readonly override bool Equals(object? obj) => obj is SseEvent o && o == this;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public readonly bool Equals(SseEvent obj) => this == obj;

	public readonly override int GetHashCode() => HashCode.Combine(Data, Id, Event, Retry);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static bool operator ==(SseEvent left, SseEvent right)
		=> left.Data == right.Data && left.Id == right.Id && left.Event == right.Event && left.Retry == right.Retry;

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static bool operator !=(SseEvent left, SseEvent right) => !(left == right);
}
