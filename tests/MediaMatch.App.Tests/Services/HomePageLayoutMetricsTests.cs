using FluentAssertions;
using MediaMatch.App.Services;

namespace MediaMatch.App.Tests.Services;

public sealed class HomePageLayoutMetricsTests
{
    // Row heights mirror the preview.8 520x640 DIP High Contrast evidence: about 250 DIP of fixed rows,
    // with row 6 (the review lists) collapsed to zero once the console reduces the page to about 320 DIP.
    private static readonly double[] MinimumWindowRows = [40, 48, 36, 0, 40, 30, 0, 32];

    [Fact]
    public void ContentHeight_ConsoleShrinksMinimumWindow_GrowsToKeepStackedListsUsable()
    {
        var minimumLists = HomePageLayoutMetrics.MinimumListAreaHeight(
            isListAreaVisible: true,
            sourcePaneMinHeight: 110,
            previewPaneMinHeight: 110,
            paneRowSpacing: 8,
            panesStacked: true);

        var height = HomePageLayoutMetrics.ContentHeight(
            viewportHeight: 320,
            verticalPadding: 24,
            rowSpacing: 8,
            MinimumWindowRows,
            flexibleRowIndex: 6,
            minimumLists);

        minimumLists.Should().Be(228);
        height.Should().Be(24 + 56 + 226 + 228);
        height.Should().BeGreaterThan(320, "the page must scroll instead of collapsing the lists to 0x0");
    }

    [Fact]
    public void ContentHeight_TallViewport_FillsViewportSoListsTakeRemainingSpace()
    {
        var height = HomePageLayoutMetrics.ContentHeight(
            viewportHeight: 900,
            verticalPadding: 24,
            rowSpacing: 8,
            MinimumWindowRows,
            flexibleRowIndex: 6,
            minimumFlexibleRowHeight: 110);

        height.Should().Be(900);
    }

    [Fact]
    public void ContentHeight_FlexibleRowActualHeight_DoesNotFeedBackIntoRequiredHeight()
    {
        var rows = (double[])MinimumWindowRows.Clone();
        rows[6] = 5000;

        HomePageLayoutMetrics.ContentHeight(320, 24, 8, rows, 6, 110)
            .Should().Be(HomePageLayoutMetrics.ContentHeight(320, 24, 8, MinimumWindowRows, 6, 110));
    }

    [Theory]
    [InlineData(false, 110, 110, 8, true, 0)]
    [InlineData(true, 110, 110, 8, false, 110)]
    [InlineData(true, 110, 140, 8, false, 140)]
    public void MinimumListAreaHeight_DependsOnVisibilityAndStacking(
        bool visible, double source, double preview, double spacing, bool stacked, double expected) =>
        HomePageLayoutMetrics.MinimumListAreaHeight(visible, source, preview, spacing, stacked)
            .Should().Be(expected);

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0)]
    public void ContentHeight_ViewportNotMeasured_ReturnsNaN(double viewport) =>
        double.IsNaN(HomePageLayoutMetrics.ContentHeight(viewport, 24, 8, MinimumWindowRows, 6, 110))
            .Should().BeTrue();
}
