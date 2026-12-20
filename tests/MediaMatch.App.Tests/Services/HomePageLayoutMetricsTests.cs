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
            rowSpacing: 0,
            MinimumWindowRows,
            flexibleRowIndex: 6,
            minimumLists,
            flexibleRowMarginTop: 8,
            flexibleRowMarginBottom: 0);

        minimumLists.Should().Be(228);
        height.Should().Be(24 + 226 + 228 + 8);
        height.Should().BeGreaterThan(320, "the page must scroll instead of collapsing the lists to 0x0");
    }

    [Fact]
    public void ContentHeight_UnboundedNavigationMeasurement_DefersUntilNextLayout()
    {
        HomePageLayoutMetrics.ContentHeight(double.PositiveInfinity, 24, 0, MinimumWindowRows, 6, 110, 4, 0)
            .Should().Be(double.NaN);
        HomePageLayoutMetrics.ContentHeight(320, 24, 0, [double.PositiveInfinity, 0], 1, 110, 4, 0)
            .Should().Be(double.NaN);
        HomePageLayoutMetrics.ContentHeight(320, 24, 0, [40, 0], 1, 110, 4, 0)
            .Should().Be(320);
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
            minimumFlexibleRowHeight: 110,
            flexibleRowMarginTop: 8,
            flexibleRowMarginBottom: 0);

        height.Should().Be(900);
    }

    [Fact]
    public void ContentHeight_FlexibleRowActualHeight_DoesNotFeedBackIntoRequiredHeight()
    {
        var rows = (double[])MinimumWindowRows.Clone();
        rows[6] = 5000;

        HomePageLayoutMetrics.ContentHeight(320, 24, 0, rows, 6, 110, 4, 0)
            .Should().Be(HomePageLayoutMetrics.ContentHeight(
                320, 24, 0, MinimumWindowRows, 6, 110, 4, 0));
    }

    [Theory]
    [InlineData(false, 110, 110, 8, true, 0)]
    [InlineData(true, 110, 110, 8, false, 110)]
    [InlineData(true, 110, 140, 8, false, 140)]
    public void MinimumListAreaHeight_DependsOnVisibilityAndStacking(
        bool visible, double source, double preview, double spacing, bool stacked, double expected) =>
        HomePageLayoutMetrics.MinimumListAreaHeight(visible, source, preview, spacing, stacked)
            .Should().Be(expected);

    // Pane chrome from HomePage.xaml: "Source Files"/"Matched Names" header (BodyStrong + 8,4 padding ~28 DIP),
    // pane RowSpacing 4 and a 1 DIP list border top and bottom.
    private const double PaneHeader = 28;
    private const double PaneSpacing = 4;
    private const double PaneBorder = 2;

    // A clean paired row is two 20/16-DIP lines, 32-DIP checkbox/action chrome and 8-DIP padding.
    private const double MatchedRowHeight = HomePageLayoutMetrics.CompactReviewRowHeight;

    [Theory]
    // 520x640 DIP, console open: ShortPageHeight spacing (4), page viewport ~320 DIP, panes side by side.
    [InlineData(320, 4, false, MatchedRowHeight)]
    // Same window with a two-line preview warning.
    [InlineData(320, 4, false, MatchedRowHeight + 32)]
    // 520x640 DIP, console closed.
    [InlineData(552, 4, false, MatchedRowHeight)]
    // 780x960 DIP intermediate width, console open (normal spacing).
    [InlineData(672, 8, false, MatchedRowHeight)]
    // Below 520 DIP the panes stack; each must still show a full row.
    [InlineData(320, 4, true, MatchedRowHeight)]
    public void ReviewLists_AtMinimumAndIntermediateWindows_ShowAtLeastOneFullMatchedRow(
        double viewport, double spacing, bool stacked, double measuredRow)
    {
        var listViewport = ListViewportFor(viewport, spacing, stacked, measuredRow, out var contentHeight);

        listViewport.Should().BeGreaterThanOrEqualTo(HomePageLayoutMetrics.ListViewportFloor);
        HomePageLayoutMetrics.CompleteRowsInViewport(listViewport, MatchedRowHeight)
            .Should().BeGreaterThanOrEqualTo(3);
        listViewport.Should().BeGreaterThanOrEqualTo(measuredRow, "one complete Matched Names row must fit");
        contentHeight.Should().BeGreaterThanOrEqualTo(viewport);
    }

    [Fact]
    public void ReviewLists_MinimumWindowConsoleOpen_PageScrollsInsteadOfClippingRows()
    {
        var listViewport = ListViewportFor(320, 4, stacked: false, MatchedRowHeight, out var contentHeight);

        // Before r3 the 110 DIP pane minimum left only 110 - 28 - 4 - 2 = 76 DIP for the list.
        HomePageLayoutMetrics.ListViewportHeight(110, PaneHeader, PaneSpacing, PaneBorder).Should().Be(76);
        listViewport.Should().Be(HomePageLayoutMetrics.ListViewportFloor);
        contentHeight.Should().BeGreaterThan(320, "the outer page scrolls to reach both lists");
    }

    [Theory]
    [InlineData(520, 320, true)]
    [InlineData(520, 552, true)]
    [InlineData(520, 640, true)]
    [InlineData(520, 680, true)]
    [InlineData(780, 320, true)]
    [InlineData(double.NaN, 320, false)]
    [InlineData(520, double.NaN, false)]
    public void EmptyStateControls_ValidViewport_RemainAvailableAtMinimumSize(
        double width, double height, bool expected)
    {
        HomePageLayoutMetrics.ShowEmptyStateControls(width, height).Should().Be(expected);
    }

    [Fact]
    public void ReviewLists_LargeWindow_FillViewportWithoutExtraScrolling()
    {
        var listViewport = ListViewportFor(1100, 8, stacked: false, MatchedRowHeight, out var contentHeight);

        contentHeight.Should().Be(1100);
        listViewport.Should().BeGreaterThan(HomePageLayoutMetrics.ListViewportCeiling);
    }

    [Theory]
    [InlineData(4, 0, 172)]
    [InlineData(8, 0, 176)]
    [InlineData(4, 4, 176)]
    public void ContentHeight_AccountsForActiveFlexibleRowMargin(
        double topMargin,
        double bottomMargin,
        double expectedMinimum)
    {
        var height = HomePageLayoutMetrics.ContentHeight(
            320,
            24,
            0,
            [40, 48, 36, 0, 40, 30, 0, 32],
            6,
            HomePageLayoutMetrics.ListViewportFloor,
            topMargin,
            bottomMargin);

        height.Should().Be(24 + 226 + expectedMinimum);
    }

    [Fact]
    public void PairedReviewRows_DefaultViewportFitsAtLeastTwiceTheFourRowBaseline()
    {
        const double issueViewportPhysicalPixels = 703;
        const double issueScale = 1.5;

        HomePageLayoutMetrics.CompleteRowsInViewport(
                viewportHeight: issueViewportPhysicalPixels,
                HomePageLayoutMetrics.CompactReviewRowHeight * issueScale)
            .Should().BeGreaterThanOrEqualTo(8);
    }

    [Theory]
    [InlineData(0, 168)]
    [InlineData(double.NaN, 168)]
    [InlineData(112, 168)]
    [InlineData(168.2, 169)]
    [InlineData(900, 240)]
    public void ListViewportMinimum_ClampsMeasuredRowBetweenFloorAndCeiling(double row, double expected) =>
        HomePageLayoutMetrics.ListViewportMinimum(row).Should().Be(expected);

    [Theory]
    [InlineData(0, 276)]
    [InlineData(92, 276)]
    [InlineData(315.5, 316)]
    [InlineData(1200, 384)]
    public void ListViewportMinimum_StackedPairs_ReserveThreeRowsAndAllowATallerConflict(double measured, double expected)
    {
        var minimum = HomePageLayoutMetrics.ListViewportMinimum(measured, isStacked: true);
        minimum.Should().Be(expected);
        // The current Rename panel is the last of seven rows. Title and footer use 48 + 40 DIP.
        var rows = MinimumWindowRows[..7];
        const double page = 640 - 48 - 40;
        var pane = HomePageLayoutMetrics.PaneMinimumHeight(52, PaneSpacing, PaneBorder, minimum);
        var content = HomePageLayoutMetrics.ContentHeight(page, 24, 0, rows, 6, pane, 4, 0);
        var allocated = HomePageLayoutMetrics.FlexibleRowHeight(content, 24, 0, rows, 6) - 4;
        var viewport = HomePageLayoutMetrics.ListViewportHeight(allocated, 52, PaneSpacing, PaneBorder);
        viewport.Should().BeGreaterThanOrEqualTo(minimum);
        var clippedByPage = Math.Max(0, content - page - 12 - PaneBorder / 2);
        HomePageLayoutMetrics.CompleteRowsInViewport(viewport - clippedByPage, HomePageLayoutMetrics.StackedReviewRowHeight)
            .Should().BeGreaterThanOrEqualTo(3);
    }

    private static double ListViewportFor(
        double viewport, double spacing, bool stacked, double measuredRow, out double contentHeight)
    {
        var listMinimum = HomePageLayoutMetrics.ListViewportMinimum(measuredRow);
        var paneMinimum = Math.Max(110, HomePageLayoutMetrics.PaneMinimumHeight(PaneHeader, PaneSpacing, PaneBorder, listMinimum));
        var listAreaMinimum = HomePageLayoutMetrics.MinimumListAreaHeight(true, paneMinimum, paneMinimum, spacing, stacked);
        contentHeight = HomePageLayoutMetrics.ContentHeight(
            viewport, 24, 0, MinimumWindowRows, 6, listAreaMinimum, spacing, 0);
        var listArea = HomePageLayoutMetrics.FlexibleRowHeight(
            contentHeight, 24, 0, MinimumWindowRows, 6) - spacing;
        var pane = HomePageLayoutMetrics.PaneHeight(listArea, spacing, stacked);
        return HomePageLayoutMetrics.ListViewportHeight(pane, PaneHeader, PaneSpacing, PaneBorder);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0)]
    public void ContentHeight_ViewportNotMeasured_ReturnsNaN(double viewport) =>
        double.IsNaN(HomePageLayoutMetrics.ContentHeight(
            viewport, 24, 0, MinimumWindowRows, 6, 110, 4, 0))
            .Should().BeTrue();
}
