using FluentAssertions;
using MediaMatch.App.Services;

namespace MediaMatch.App.Tests.Services;

public sealed class HomeShellStatusLayoutPolicyTests
{
    private const string Message = "No files loaded. Add files to begin.";
    private const string Metrics =
        "0 file(s) | 0 matched | 0/0 selected for Apply | 0 needs review";
    private const string CompactMetrics =
        "0 files · 0 matched · 0 selected · 0 to review";

    [Theory]
    [InlineData("Search for subtitles to begin.", "Subtitles status: Search for subtitles to begin. 0 result(s) | 0 selected")]
    [InlineData("Searching 2 loaded file(s)...", "Subtitles status: Searching 2 loaded file(s). 0 result(s) | 0 selected")]
    [InlineData("2 subtitle(s) found", "Subtitles status: 2 subtitle(s) found. 0 result(s) | 0 selected")]
    [InlineData("", "Subtitles status: 0 result(s) | 0 selected")]
    public void GetAccessibleName_EndsEachPartWithOneMark(string message, string expected) =>
        HomeShellStatusLayoutPolicy.GetAccessibleName("Subtitles", message, "0 result(s) | 0 selected")
            .Should().Be(expected);

    [Theory]
    [InlineData(504)]
    [InlineData(784)]
    public void GetPresentation_AtMinimumAndDefault_UsesOneCompactStatus(double width)
    {
        var presentation = HomeShellStatusLayoutPolicy.GetPresentation(
            width,
            Message,
            Metrics,
            CompactMetrics,
            hasLoadedItems: false,
            isError: false);

        presentation.Message.Should().BeEmpty(
            "the empty-state instruction is duplicated in the workspace");
        presentation.Metrics.Should().Be(CompactMetrics);
    }

    [Fact]
    public void GetPresentation_AtMaximized_ShowsFullMessageAndMetrics()
    {
        var presentation = HomeShellStatusLayoutPolicy.GetPresentation(
            1008,
            Message,
            Metrics,
            CompactMetrics,
            hasLoadedItems: false,
            isError: false);

        presentation.Message.Should().Be(Message);
        presentation.Metrics.Should().Be(Metrics);
    }

    [Fact]
    public void GetPresentation_AtNarrowWidth_PrioritizesErrorsOverMetrics()
    {
        const string error = "Matching failed: provider request timed out.";

        var presentation = HomeShellStatusLayoutPolicy.GetPresentation(
            504,
            error,
            Metrics,
            CompactMetrics,
            hasLoadedItems: true,
            isError: true);

        presentation.Message.Should().Be(error);
        presentation.Metrics.Should().BeEmpty(
            "the current error must remain readable instead of being starved by counts");
    }

    [Theory]
    [InlineData(504)]
    [InlineData(784)]
    public void GetPresentation_WithLoadedFiles_ShowsCompactCountsAtNarrowWidths(double width)
    {
        const string message = "12 file(s) loaded";
        const string compactMetrics =
            "12 files · 9 matched · 5 selected · 3 to review";

        var presentation = HomeShellStatusLayoutPolicy.GetPresentation(
            width,
            message,
            Metrics,
            compactMetrics,
            hasLoadedItems: true,
            isError: false);

        presentation.Message.Should().Be(message);
        presentation.Metrics.Should().Be(compactMetrics);
    }

    [Fact]
    public void GetPresentation_UsesExplicitStateInsteadOfMessageText()
    {
        var presentation = HomeShellStatusLayoutPolicy.GetPresentation(
            504,
            "No files loaded. Add files to begin.",
            Metrics,
            CompactMetrics,
            hasLoadedItems: true,
            isError: false);

        presentation.Message.Should().Be(Message);
        presentation.Metrics.Should().Be(CompactMetrics);
    }
}
