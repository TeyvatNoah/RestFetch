using System.Runtime.CompilerServices;

namespace RestFetch;

public sealed class ResponseStream(Stream inner, IDisposable response): Stream {
	private readonly Stream _inner = inner;
	private readonly IDisposable _response = response;
	private int _disposed;

	public override bool CanRead => _inner.CanRead;

	public override bool CanSeek => _inner.CanSeek;

	public override bool CanWrite => _inner.CanWrite;

	public override long Length => _inner.Length;

	public override long Position {
		get => _inner.Position;
		set => _inner.Position = value;
	}

	public override bool CanTimeout => _inner.CanTimeout;

	public override int ReadTimeout {
		get => _inner.ReadTimeout;
		set => _inner.ReadTimeout = value;
	}

	public override int WriteTimeout {
		get => _inner.WriteTimeout;
		set => _inner.WriteTimeout = value;
	}

	public override void Flush() => _inner.Flush();

	public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

	public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

	public override int Read(Span<byte> buffer) => _inner.Read(buffer);

	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		=> _inner.ReadAsync(buffer, offset, count, cancellationToken);

	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		=> _inner.ReadAsync(buffer, cancellationToken);

	public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

	public override void SetLength(long value) => _inner.SetLength(value);

	public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

	public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);

	public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		=> _inner.WriteAsync(buffer, offset, count, cancellationToken);

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
		=> _inner.WriteAsync(buffer, cancellationToken);

	protected override void Dispose(bool disposing) {
		if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0) {
			try {
				_inner.Dispose();
			} finally {
				_response.Dispose();
			}
		}

		base.Dispose(disposing);
	}

	public override async ValueTask DisposeAsync() {
		if (Interlocked.Exchange(ref _disposed, 1) == 0) {
			try {
				await _inner.DisposeAsync().ConfigureAwait(false);
			} finally {
				_response.Dispose();
			}
		}

		await base.DisposeAsync().ConfigureAwait(false);
	}
}

public sealed class SingleUseAsyncEnumerable<T>(
	string methodName,
	Func<CancellationToken, IAsyncEnumerable<T>> factory,
	CancellationToken methodToken = default): IAsyncEnumerable<T> {
	private readonly string _methodName = methodName;
	private readonly Func<CancellationToken, IAsyncEnumerable<T>> _factory = factory;
	private readonly CancellationToken _methodToken = methodToken;
	private int _consumed;

	public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) {
		if (Interlocked.Exchange(ref _consumed, 1) != 0) {
			ThrowHelper.ThrowSingleUseAsyncEnumerable(_methodName);
		}

		if (!_methodToken.CanBeCanceled || _methodToken == cancellationToken) {
			return _factory(cancellationToken).GetAsyncEnumerator(cancellationToken);
		}

		if (!cancellationToken.CanBeCanceled) {
			return _factory(_methodToken).GetAsyncEnumerator(_methodToken);
		}

		var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_methodToken, cancellationToken);
		return new LinkedEnumerator(_factory(linkedCts.Token).GetAsyncEnumerator(linkedCts.Token), linkedCts);
	}

	private sealed class LinkedEnumerator(IAsyncEnumerator<T> inner, CancellationTokenSource linkedCts): IAsyncEnumerator<T> {
		private readonly IAsyncEnumerator<T> _inner = inner;
		private readonly CancellationTokenSource _linkedCts = linkedCts;

		public T Current => _inner.Current;

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public ValueTask<bool> MoveNextAsync() => _inner.MoveNextAsync();

		public async ValueTask DisposeAsync() {
			try {
				await _inner.DisposeAsync().ConfigureAwait(false);
			} finally {
				_linkedCts.Dispose();
			}
		}
	}
}

public sealed class AsyncEnumerableObservable<T>(Func<CancellationToken, IAsyncEnumerable<T>> factory): IObservable<T> {
	private readonly Func<CancellationToken, IAsyncEnumerable<T>> _factory = factory;

	public IDisposable Subscribe(IObserver<T> observer) {
		var cts = new CancellationTokenSource();
		_ = PumpAsync(_factory, observer, cts);
		return new Subscription(cts);
	}

	private static async Task PumpAsync(
		Func<CancellationToken, IAsyncEnumerable<T>> factory,
		IObserver<T> observer,
		CancellationTokenSource cts) {
		var token = cts.Token;
		try {
			await foreach (var item in factory(token).WithCancellation(token).ConfigureAwait(false)) {
				if (token.IsCancellationRequested) {
					return;
				}

				observer.OnNext(item);
			}

			if (!token.IsCancellationRequested) {
				observer.OnCompleted();
			}
		} catch (OperationCanceledException) when (token.IsCancellationRequested) {
			// 按 Rx 约定: 取消订阅既不调用 OnCompleted 也不调用 OnError
		} catch (Exception ex) {
			if (!token.IsCancellationRequested) {
				observer.OnError(ex);
			}
		}
	}

	private sealed class Subscription(CancellationTokenSource cts): IDisposable {
		private readonly CancellationTokenSource _cts = cts;
		private int _disposed;

		public void Dispose() {
			if (Interlocked.Exchange(ref _disposed, 1) == 0) {
				try {
					_cts.Cancel();
				} finally {
					_cts.Dispose();
				}
			}
		}
	}
}
