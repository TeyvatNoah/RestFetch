using Xunit;

namespace RestFetch.Tests;

public sealed class ResourceManagerTests {
	private sealed class Recorder(bool throwOnDispose = false): IDisposable {
		public bool Disposed { get; private set; }

		public void Dispose() {
			this.Disposed = true;
			if (throwOnDispose) {
				throw new InvalidOperationException("dispose failed");
			}
		}
	}

	[Fact]
	public void ResourcesAreDisposedInReverseOrder() {
		var order = new List<int>();
		using (var manager = new ResourceManager()) {
			manager.TakeOwnership(new OrderRecorder(0, order));
			manager.TakeOwnership(new OrderRecorder(1, order));
			manager.TakeOwnership(new OrderRecorder(2, order));
		}

		Assert.Equal([2, 1, 0], order);
	}

	[Fact]
	public void OverflowBeyondInlineCapacityIsDisposedInReverseOrder() {
		var order = new List<int>();
		using (var manager = new ResourceManager()) {
			for (var i = 0; i < 7; ++i) {
				manager.TakeOwnership(new OrderRecorder(i, order));
			}
		}

		Assert.Equal([6, 5, 4, 3, 2, 1, 0], order);
	}

	[Fact]
	public void AbsolveRemovesWithoutDisposing() {
		var resource = new Recorder();
		using (var manager = new ResourceManager()) {
			manager.TakeOwnership(resource);
			Assert.True(manager.Absolve(resource));
			Assert.False(manager.Absolve(resource));
		}

		Assert.False(resource.Disposed);
	}

	[Fact]
	public void AbsolveKeepsRemainingResourcesDisposable() {
		var first = new Recorder();
		var second = new Recorder();
		var third = new Recorder();
		using (var manager = new ResourceManager()) {
			manager.TakeOwnership(first);
			manager.TakeOwnership(second);
			manager.TakeOwnership(third);
			manager.Absolve(second);
		}

		Assert.True(first.Disposed);
		Assert.False(second.Disposed);
		Assert.True(third.Disposed);
	}

	[Fact]
	public void DisposeIsIdempotent() {
		var resource = new Recorder();
		var manager = new ResourceManager();
		manager.TakeOwnership(resource);
		manager.Dispose();
		manager.Dispose();
		Assert.True(resource.Disposed);
	}

	[Fact]
	public void TakeOwnershipAfterDisposeDisposesImmediately() {
		var manager = new ResourceManager();
		manager.Dispose();

		var resource = manager.TakeOwnership(new Recorder());

		Assert.True(resource.Disposed);
	}

	[Fact]
	public void DisposeAggregatesErrorsAndReleasesTheRest() {
		var afterFailure = new Recorder();
		var manager = new ResourceManager();
		manager.TakeOwnership(new Recorder(throwOnDispose: true));
		manager.TakeOwnership(afterFailure);

		var exception = Assert.Throws<AggregateException>(manager.Dispose);

		Assert.StartsWith("One or more resources failed to dispose during request cleanup.", exception.Message, StringComparison.Ordinal);
		Assert.True(afterFailure.Disposed);
	}

	[Fact]
	public async Task AsyncResourcesAreReleasedByDisposeAsync() {
		var resource = new AsyncRecorder();
		await using (var manager = new ResourceManager()) {
			await manager.TakeOwnershipAsync(resource);
			Assert.False(manager.AbsolveAsync(new AsyncRecorder()));
		}

		Assert.True(resource.Disposed);
	}

	private sealed class OrderRecorder(int index, List<int> sink): IDisposable {
		public void Dispose() => sink.Add(index);
	}

	private sealed class AsyncRecorder: IAsyncDisposable {
		public bool Disposed { get; private set; }

		public ValueTask DisposeAsync() {
			this.Disposed = true;
			return ValueTask.CompletedTask;
		}
	}
}
