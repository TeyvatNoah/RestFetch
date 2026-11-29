using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace RestFetch;

public sealed class ResourceManager: IDisposable {
	private IDisposable? _slot0;
	private IDisposable? _slot1;
	private IDisposable? _slot2;
	private IDisposable? _slot3;
	private List<IDisposable>? _overflow;
	private int _count;
	private bool _disposed;
	private readonly ResourceManager? _parentScope;

	public ResourceManager(ResourceManager? parentScope = null) {
		_parentScope = parentScope;
	}

	public T TakeOwnership<T>(T resource) where T: class, IDisposable {
		if (_disposed) {
			resource.Dispose();
			return resource;
		}

		switch (_count) {
			case 0:
				_slot0 = resource;
				break;
			case 1:
				_slot1 = resource;
				break;
			case 2:
				_slot2 = resource;
				break;
			case 3:
				_slot3 = resource;
				break;
			default:
				_overflow ??= [];
				_overflow.Add(resource);
				break;
		}

		++_count;
		return resource;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public bool Release(IDisposable resource) => Absolve(resource);

	public bool Absolve(IDisposable resource) {
		if (_disposed || _count == 0) {
			return false;
		}

		if (_overflow is not null) {
			for (var i = _overflow.Count - 1; i >= 0; --i) {
				if (ReferenceEquals(_overflow[i], resource)) {
					_overflow.RemoveAt(i);
					--_count;
					return true;
				}
			}
		}

		if (ReferenceEquals(_slot3, resource)) {
			RemoveInlineAt(3);
			return true;
		}

		if (ReferenceEquals(_slot2, resource)) {
			RemoveInlineAt(2);
			return true;
		}

		if (ReferenceEquals(_slot1, resource)) {
			RemoveInlineAt(1);
			return true;
		}

		if (ReferenceEquals(_slot0, resource)) {
			RemoveInlineAt(0);
			return true;
		}

		return false;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public void Promote<T>(T resource) where T: class, IDisposable {
		if (_parentScope is { } parent) {
			parent.TakeOwnership(resource);
		}
	}

	public void Reset(bool swallowExceptions = false) {
		if (_count == 0) {
			return;
		}

		var firstError = DisposeAllCore();
		if (!swallowExceptions && firstError is not null) {
			ExceptionDispatchInfo.Capture(firstError).Throw();
		}
	}

	public void Dispose() {
		if (_disposed) {
			return;
		}

		_disposed = true;
		if (_count == 0) {
			return;
		}

		var firstError = DisposeAllCore();
		if (firstError is not null) {
			ExceptionDispatchInfo.Capture(firstError).Throw();
		}
	}

	public void DisposeOnError() {
		if (_disposed) {
			return;
		}

		_disposed = true;
		if (_count == 0) {
			return;
		}

		_ = DisposeAllCore();
	}

	private Exception? DisposeAllCore() {
		Exception? firstError = null;
		var count = _count;
		_count = 0;

		var s0 = _slot0;
		var s1 = _slot1;
		var s2 = _slot2;
		var s3 = _slot3;
		_slot0 = null;
		_slot1 = null;
		_slot2 = null;
		_slot3 = null;

		if (count > 4 && _overflow is { } overflow) {
			_overflow = null;
			var span = CollectionsMarshal.AsSpan(overflow);
			for (var i = span.Length - 1; i >= 0; --i) {
				TryDispose(span[i], ref firstError);
			}
		}

		if (s3 is not null) {
			TryDispose(s3, ref firstError);
		}

		if (s2 is not null) {
			TryDispose(s2, ref firstError);
		}

		if (s1 is not null) {
			TryDispose(s1, ref firstError);
		}

		if (s0 is not null) {
			TryDispose(s0, ref firstError);
		}

		return firstError;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static void TryDispose(IDisposable resource, ref Exception? firstError) {
		try {
			resource.Dispose();
		} catch (Exception ex) {
			firstError ??= ex;
		}
	}

	private void RemoveInlineAt(int index) {
		switch (index) {
			case 0:
				_slot0 = _slot1;
				_slot1 = _slot2;
				_slot2 = _slot3;
				break;
			case 1:
				_slot1 = _slot2;
				_slot2 = _slot3;
				break;
			case 2:
				_slot2 = _slot3;
				break;
			case 3:
				break;
			default:
				Debug.Fail("Invalid inline slot index.");
				break;
		}

		if (_overflow is not null && _overflow.Count > 0) {
			_slot3 = _overflow[0];
			_overflow.RemoveAt(0);
		} else {
			_slot3 = null;
		}

		--_count;
	}
}
