using Xunit;

namespace RestFetch.Tests;

public sealed class RequestIdTests {
	[Fact]
	public void EqualsReturnsFalseForOtherTypesInsteadOfThrowing() {
		var id = new RequestId(42L);

		Assert.False(id.Equals("42"));
		Assert.False(id.Equals((object?)null));
		Assert.True(id.Equals((object)new RequestId(42L)));
	}

	[Fact]
	public void NumericAndStringIdsAreNeverEqual() {
		Assert.NotEqual(new RequestId(0L), new RequestId("0"));
	}

	[Fact]
	public void EqualityAndHashCodeFollowTheShape() {
		var left = new RequestId("abc");
		var right = new RequestId("abc");

		Assert.True(left == right);
		Assert.Equal(left.GetHashCode(), right.GetHashCode());
		Assert.True(new RequestId(7L) != new RequestId(8L));
	}

	[Fact]
	public void ImplicitConversionsProduceTheExpectedShape() {
		RequestId fromNumber = 123L;
		RequestId fromText = "abc";

		Assert.True(fromNumber.IsNumeric);
		Assert.Equal("123", fromNumber.ToString());
		Assert.False(fromText.IsNumeric);
		Assert.Equal("abc", fromText.ToString());
	}
}
