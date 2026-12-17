using FluentAssertions;
using MediaMatch.App.Services;

namespace MediaMatch.App.Tests.Services;

public sealed class FocusReturnPolicyTests
{
    [Fact]
    public void Select_AvailableInvoker_ReturnsInvoker()
    {
        var target = FocusReturnPolicy.Select(
            new FocusReturnCandidate<string>(
                "MatchPreviewButton",
                "match",
                IsAvailable: true),
            new FocusReturnCandidate<string>(
                "ChooseMatchButton",
                "row",
                IsAvailable: true));

        target.Should().Be("match");
    }

    [Fact]
    public void Select_MissingInvokerOrRow_SkipsBackAndUsesInReviewFallback()
    {
        var target = FocusReturnPolicy.Select(
            new FocusReturnCandidate<string>(
                "MatchPreviewButton",
                "match",
                IsAvailable: false),
            new FocusReturnCandidate<string>(
                "ChooseMatchButton",
                "row",
                IsAvailable: false),
            new FocusReturnCandidate<string>(
                "PART_BackButton",
                "back",
                IsAvailable: true),
            new FocusReturnCandidate<string>(
                "PairedReviewList",
                "review",
                IsAvailable: true));

        target.Should().Be("review");
    }

    [Theory]
    [InlineData(0, 2, 0)]
    [InlineData(1, 2, 1)]
    [InlineData(2, 2, 1)]
    [InlineData(-1, 2, 0)]
    [InlineData(0, 0, null)]
    public void SelectHistorySessionIndex_UsesNearestRemainingSession(
        int previousIndex,
        int availableCount,
        int? expected)
    {
        FocusReturnPolicy
            .SelectHistorySessionIndex(previousIndex, availableCount)
            .Should().Be(expected);
    }
}
