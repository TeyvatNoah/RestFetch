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
	// 零分配共享静态只读前缀(Copy-on-Write) + 最多 2 个内联动态槽位; 仅在溢出或 COW 修改时分配 List
	private HeaderEntry[]? _staticPrefix;
	private HeaderEntry _dyn0;
	private HeaderEntry _dyn1;
	private int _dynCount;
	private List<HeaderEntry>? _entries;
	private int _snapshotBoundary = -1;
	private HeaderEntry[]? _savedBaseline;

	public int Count {
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		get => _entries is not null
			? _entries.Count
			: (_staticPrefix?.Length ?? 0) + _dynCount;
	}

	public HeaderCollection() { }

	public HeaderCollection(int capacity) {
		if (capacity > 2) {
			_entries = new(capacity);
		}
	}

	/// <summary>
	/// 零拷贝共享编译期静态 Header 模板; 仅在发生冲突覆盖/删除或溢出时才触发 Copy-on-Write。
	/// </summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public HeaderCollection(HeaderEntry[] staticPrefix) {
		_staticPrefix = staticPrefix;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Add(HeaderEntry entry) {
		if (_entries is not null) {
			_entries.Add(entry);
			return;
		}

		if (_dynCount == 0) {
			_dyn0 = entry;
			_dynCount = 1;
			return;
		}

		if (_dynCount == 1) {
			_dyn1 = entry;
			_dynCount = 2;
			return;
		}

		Materialize(Count + 2);
		_entries!.Add(entry);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Add(string key, string value) => Add(new HeaderEntry(key, value, isOverride: false));

	public void Set(string key, string value) {
		if (_entries is null) {
			// 快速检查静态前缀是否冲突: 若无冲突直接放入内联槽位(0 堆分配!)
			if (_staticPrefix is { } prefix) {
				for (var i = 0; i < prefix.Length; ++i) {
					if (string.Equals(prefix[i].Key, key, StringComparison.OrdinalIgnoreCase)) {
						Materialize(Count + 1);
						goto UseList;
					}
				}
			}

			if (_dynCount >= 1 && string.Equals(_dyn0.Key, key, StringComparison.OrdinalIgnoreCase)) {
				var idx = (_staticPrefix?.Length ?? 0);
				if (_snapshotBoundary >= 0 && idx < _snapshotBoundary) {
					Materialize(Count + 1);
					goto UseList;
				}

				_dyn0 = new(key, value, isOverride: true);
				if (_dynCount == 2 && string.Equals(_dyn1.Key, key, StringComparison.OrdinalIgnoreCase)) {
					_dyn1 = default;
					_dynCount = 1;
				}

				return;
			}

			if (_dynCount == 2 && string.Equals(_dyn1.Key, key, StringComparison.OrdinalIgnoreCase)) {
				var idx = (_staticPrefix?.Length ?? 0) + 1;
				if (_snapshotBoundary >= 0 && idx < _snapshotBoundary) {
					Materialize(Count + 1);
					goto UseList;
				}

				_dyn1 = new(key, value, isOverride: true);
				return;
			}

			Add(new HeaderEntry(key, value, isOverride: true));
			return;
		}

	UseList:
		var entries = _entries!;
		var replaced = false;
		for (var i = 0; i < entries.Count; ++i) {
			if (!string.Equals(entries[i].Key, key, StringComparison.OrdinalIgnoreCase)) {
				continue;
			}

			EnsureBaselineSaved(i);
			if (!replaced) {
				entries[i] = new(key, value, isOverride: true);
				replaced = true;
			} else {
				entries.RemoveAt(i);
				--i;
			}
		}

		if (!replaced) {
			entries.Add(new(key, value, isOverride: true));
		}
	}

	public bool Remove(string key) {
		if (_entries is null) {
			if (Count == 0) {
				return false;
			}

			Materialize(Count);
		}

		var entries = _entries!;
		var removed = false;
		for (var i = entries.Count - 1; i >= 0; --i) {
			if (string.Equals(entries[i].Key, key, StringComparison.OrdinalIgnoreCase)) {
				EnsureBaselineSaved(i);
				entries.RemoveAt(i);
				removed = true;
			}
		}

		return removed;
	}

	public HeaderSnapshot CaptureSnapshot() {
		var count = Count;
		_snapshotBoundary = count;
		_savedBaseline = null;
		return new(count, null);
	}

	public void RestoreSnapshot(in HeaderSnapshot snapshot) {
		if (_entries is not null) {
			if (_savedBaseline is { } saved) {
				_entries.Clear();
				_entries.AddRange(saved);
				_savedBaseline = null;
			} else if (_entries.Count > snapshot.BaselineCount) {
				_entries.RemoveRange(snapshot.BaselineCount, _entries.Count - snapshot.BaselineCount);
			}
		} else {
			var prefixLen = _staticPrefix?.Length ?? 0;
			var targetDyn = Math.Max(0, snapshot.BaselineCount - prefixLen);
			if (_dynCount > targetDyn) {
				if (targetDyn <= 1) _dyn1 = default;
				if (targetDyn == 0) _dyn0 = default;
				_dynCount = targetDyn;
			}
		}

		_snapshotBoundary = snapshot.BaselineCount;
	}

	private void Materialize(int minCapacity) {
		if (_entries is not null) {
			return;
		}

		var list = new List<HeaderEntry>(Math.Max(minCapacity, 4));
		if (_staticPrefix is { } prefix) {
			for (var i = 0; i < prefix.Length; ++i) {
				list.Add(prefix[i]);
			}
		}

		if (_dynCount >= 1) list.Add(_dyn0);
		if (_dynCount >= 2) list.Add(_dyn1);

		_staticPrefix = null;
		_dyn0 = default;
		_dyn1 = default;
		_dynCount = 0;
		_entries = list;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private void EnsureBaselineSaved(int index) {
		if (_snapshotBoundary >= 0 && index < _snapshotBoundary && _savedBaseline is null) {
			_savedBaseline = new HeaderEntry[_snapshotBoundary];
			_entries!.CopyTo(0, _savedBaseline, 0, _snapshotBoundary);
		}
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public Enumerator GetEnumerator() => new(this);

	IEnumerator<HeaderEntry> IEnumerable<HeaderEntry>.GetEnumerator() => GetEnumeratorBoxed();

	IEnumerator IEnumerable.GetEnumerator() => GetEnumeratorBoxed();

	private IEnumerator<HeaderEntry> GetEnumeratorBoxed() {
		if (_entries is not null) {
			foreach (var e in _entries) {
				yield return e;
			}

			yield break;
		}

		if (_staticPrefix is { } prefix) {
			for (var i = 0; i < prefix.Length; ++i) {
				yield return prefix[i];
			}
		}

		if (_dynCount >= 1) yield return _dyn0;
		if (_dynCount >= 2) yield return _dyn1;
	}

	public struct Enumerator {
		private readonly HeaderCollection _collection;
		private int _index;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		internal Enumerator(HeaderCollection collection) {
			_collection = collection;
			_index = -1;
		}

		public readonly HeaderEntry Current {
			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			get {
				if (_collection._entries is { } entries) {
					return entries[_index];
				}

				var prefixLen = _collection._staticPrefix?.Length ?? 0;
				if (_index < prefixLen) {
					return _collection._staticPrefix![_index];
				}

				return _index == prefixLen ? _collection._dyn0 : _collection._dyn1;
			}
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public bool MoveNext() {
			var next = _index + 1;
			if (next < _collection.Count) {
				_index = next;
				return true;
			}

			return false;
		}
	}
}
