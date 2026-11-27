using System.Collections;
using System.Runtime.CompilerServices;

namespace RestFetch;

public readonly struct HeaderEntry(string key, string value, bool isOverride = true) {
	public readonly string Key = key;

	public readonly string Value = value;

	public readonly bool IsOverride = isOverride;
}

public readonly struct HeaderSnapshot {
	internal readonly int BaselineCount;
	internal readonly HeaderEntry[]? SavedEntries;

	internal HeaderSnapshot(int baselineCount, HeaderEntry[]? savedEntries) {
		BaselineCount = baselineCount;
		SavedEntries = savedEntries;
	}
}

public sealed class HeaderCollection: IEnumerable<HeaderEntry> {
	private readonly List<HeaderEntry> _entries;
	private int _snapshotBoundary = -1;
	private HeaderEntry[]? _savedBaseline;

	public int Count {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => _entries.Count;
	}

	public HeaderCollection() {
		_entries = [];
	}

	public HeaderCollection(int capacity) {
		_entries = new(capacity);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Add(HeaderEntry entry) => _entries.Add(entry);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Add(string key, string value) => _entries.Add(new(key, value, isOverride: false));

	public void Set(string key, string value) {
		var replaced = false;
		for (var i = 0; i < _entries.Count; ++i) {
			if (!string.Equals(_entries[i].Key, key, StringComparison.OrdinalIgnoreCase)) {
				continue;
			}

			EnsureBaselineSaved(i);
			if (!replaced) {
				_entries[i] = new(key, value, isOverride: true);
				replaced = true;
			} else {
				_entries.RemoveAt(i);
				--i;
			}
		}

		if (!replaced) {
			_entries.Add(new(key, value, isOverride: true));
		}
	}

	public bool Remove(string key) {
		var removed = false;
		for (var i = _entries.Count - 1; i >= 0; --i) {
			if (string.Equals(_entries[i].Key, key, StringComparison.OrdinalIgnoreCase)) {
				EnsureBaselineSaved(i);
				_entries.RemoveAt(i);
				removed = true;
			}
		}

		return removed;
	}

	public HeaderSnapshot CaptureSnapshot() {
		_snapshotBoundary = _entries.Count;
		_savedBaseline = null;
		return new(_entries.Count, null);
	}

	public void RestoreSnapshot(in HeaderSnapshot snapshot) {
		if (_savedBaseline is { } saved) {
			_entries.Clear();
			_entries.AddRange(saved);
			_savedBaseline = null;
		} else if (_entries.Count > snapshot.BaselineCount) {
			_entries.RemoveRange(snapshot.BaselineCount, _entries.Count - snapshot.BaselineCount);
		}

		_snapshotBoundary = snapshot.BaselineCount;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private void EnsureBaselineSaved(int index) {
		if (_snapshotBoundary >= 0 && index < _snapshotBoundary && _savedBaseline is null) {
			_savedBaseline = new HeaderEntry[_snapshotBoundary];
			_entries.CopyTo(0, _savedBaseline, 0, _snapshotBoundary);
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public List<HeaderEntry>.Enumerator GetEnumerator() => _entries.GetEnumerator();

	IEnumerator<HeaderEntry> IEnumerable<HeaderEntry>.GetEnumerator() => _entries.GetEnumerator();

	IEnumerator IEnumerable.GetEnumerator() => _entries.GetEnumerator();
}
