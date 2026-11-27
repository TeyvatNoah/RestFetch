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
	public void DisposeThrowsFirstErrorAndReleasesTheRest() {
		var afterFailure = new Recorder();
		var manager = new ResourceManager();
		manager.TakeOwnership(new Recorder(throwOnDispose: true));
		manager.TakeOwnership(afterFailure);

		var exception = Assert.Throws<InvalidOperationException>(manager.Dispose);

		Assert.Equal("dispose failed", exception.Message);
		Assert.True(afterFailure.Disposed);
	}

	[Fact]
	public void DisposeOnErrorSwallowsDisposeFailuresAndReleasesTheRest() {
		var afterFailure = new Recorder();
		var manager = new ResourceManager();
		manager.TakeOwnership(new Recorder(throwOnDispose: true));
		manager.TakeOwnership(afterFailure);

		manager.DisposeOnError();

		Assert.True(afterFailure.Disposed);
	}

	[Fact]
	public void ResetDisposesCurrentResourcesAndAllowsReuse() {
		var first = new Recorder();
		var second = new Recorder();
		using var manager = new ResourceManager();
		manager.TakeOwnership(first);

		manager.Reset();
		Assert.True(first.Disposed);

		manager.TakeOwnership(second);
		Assert.False(second.Disposed);

		manager.Dispose();
		Assert.True(second.Disposed);
	}

	[Fact]
	public void PromoteTransfersResourceToParentScope() {
		var resource = new Recorder();
		using var parent = new ResourceManager();
		using var attempt = new ResourceManager(parent);
		attempt.Promote(resource);

		Assert.False(resource.Disposed);
		parent.Dispose();
		Assert.True(resource.Disposed);
	}

	private sealed class OrderRecorder(int index, List<int> sink): IDisposable {
		public void Dispose() => sink.Add(index);
	}
}
