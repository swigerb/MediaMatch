using FluentAssertions;
using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HelpViewModelTests
{
    [Fact]
    public void Topics_AllHaveReadableTitlesAndBodyText()
    {
        foreach (var topic in HelpTopic.Topics)
        {
            topic.Title.Should().NotBeNullOrWhiteSpace("each Help entry needs a heading");
            topic.Body.Should().NotBeNullOrWhiteSpace("'{0}' needs help text", topic.Title);
        }
    }

    [Fact]
    public void Results_FindsTitleOnlyAndBodyOnlyMatchesIgnoringCaseAndOuterWhitespace()
    {
        var viewModel = new HelpViewModel { Query = "  uNdO\t" };

        // The English catalog mentions undo in Apply's body and History's title, not vice versa.
        var results = viewModel.Results;
        results.Select(topic => topic.Title).Should().Equal(
            UiText.Get("HelpApplyTitle"), UiText.Get("HelpHistoryTitle"));
        results[0].Title.Should().NotContainEquivalentOf("undo");
        results[0].Body.Should().ContainEquivalentOf("undo");
        results[1].Title.Should().ContainEquivalentOf("undo");
        results[1].Body.Should().NotContainEquivalentOf("undo");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t ")]
    public void Results_ClearingUnmatchedSearchRestoresCatalogAndNotifiesBindings(string blank)
    {
        var viewModel = new HelpViewModel { Query = "nonexistent-help-topic-369" };
        viewModel.Results.Should().BeEmpty();
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        viewModel.Query = blank;

        changes.Should().Contain(nameof(HelpViewModel.Results));
        viewModel.Results.Should().Equal(HelpTopic.Topics);
        HelpViewModel.Matches("Help text", blank).Should().BeEmpty();
    }

    [Fact]
    public void Matches_ReturnsEveryNonOverlappingHighlightAtOriginalTextOffsets()
    {
        HelpViewModel.Matches("ReNAME renameRENAME", "  Rename  ")
            .Should().Equal((0, 6), (7, 6), (13, 6));
        HelpViewModel.Matches("aaaaa", "aa").Should().Equal((0, 2), (2, 2));
    }
}
