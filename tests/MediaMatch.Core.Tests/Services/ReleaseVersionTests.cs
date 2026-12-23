using FluentAssertions;
using MediaMatch.Core.Services;

namespace MediaMatch.Core.Tests.Services;

public sealed class ReleaseVersionTests
{
    [Theory]
    [InlineData("1.0.1", "1.0.0", 1)]
    [InlineData("1.10.0", "1.9.0", 1)]
    [InlineData("v1.0.0", "1.0.0+f0851023", 0)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("1.0.0", "1.0.0-rc.1", 1)]
    [InlineData("1.0.0-rc.2", "1.0.0-rc.10", -1)]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-alpha.beta", "1.0.0-alpha.1", 1)]
    [InlineData("1.0.0-beta", "1.0.0-alpha", 1)]
    public void Compare_FollowsSemVerPrecedenceIgnoringMetadata(string left, string right, int expected)
    {
        Math.Sign(ReleaseVersion.Compare(left, right)).Should().Be(expected);
        Math.Sign(ReleaseVersion.Compare(right, left)).Should().Be(-expected);
    }

    [Theory]
    [InlineData("1.0.0+f0851023abc", "1.0.0")]
    [InlineData(" v2.1.0-rc.1+build.5 ", "2.1.0-rc.1")]
    [InlineData("V3.0.0", "3.0.0")]
    public void StripMetadata_RemovesPrefixAndBuildMetadata(string input, string expected) =>
        ReleaseVersion.StripMetadata(input).Should().Be(expected);
}
