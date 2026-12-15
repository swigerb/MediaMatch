namespace MediaMatch.App.Services;

/// <summary>
/// Height math for the scrollable HomePage content grid. The grid fills the viewport when it fits;
/// otherwise it grows to the fixed rows plus the list-pane minimums so the panes stay usable and the
/// page scrolls instead of collapsing the star row to zero.
/// </summary>
public static class HomePageLayoutMetrics
{
    /// <summary>Maximum planned height of one warning-free paired review row.</summary>
    public const double CompactReviewRowHeight = 56;

    /// <summary>Keep at least three complete paired rows at minimum window size.</summary>
    public const double ListViewportFloor = 3 * CompactReviewRowHeight;

    /// <summary>Upper bound so an unusually tall first row cannot force an oversized page.</summary>
    public const double ListViewportCeiling = 240;

    /// <summary>Viewport limits where the paired empty-state controls cannot be reached safely.</summary>
    public const double CompactEmptyStateMaximumWidth = 520;
    public const double CompactEmptyStateMaximumHeight = 640;

    /// <summary>Hides focusable empty-state actions only in the minimum compact layout.</summary>
    public static bool ShowEmptyStateControls(double viewportWidth, double viewportHeight) =>
        double.IsFinite(viewportWidth) &&
        double.IsFinite(viewportHeight) &&
        (viewportWidth > CompactEmptyStateMaximumWidth || viewportHeight > CompactEmptyStateMaximumHeight);

    /// <summary>
    /// Minimum list viewport so at least one realized review row is fully visible.
    /// </summary>
    public static double ListViewportMinimum(double measuredRowHeight) =>
        Math.Min(ListViewportCeiling, Math.Max(ListViewportFloor, Math.Ceiling(Positive(measuredRowHeight))));

    /// <summary>Counts complete paired rows that fit in a measured review viewport.</summary>
    public static int CompleteRowsInViewport(double viewportHeight, double rowHeight)
    {
        var positiveRowHeight = Positive(rowHeight);
        return positiveRowHeight <= 0
            ? 0
            : (int)Math.Floor(Positive(viewportHeight) / positiveRowHeight);
    }

    /// <summary>
    /// Pane minimum = header + header/list spacing + list border + list viewport, so the header
    /// and border no longer eat into the viewport the pane minimum was meant to guarantee.
    /// </summary>
    public static double PaneMinimumHeight(
        double headerHeight,
        double paneRowSpacing,
        double verticalBorderThickness,
        double listViewportMinimum) =>
        Positive(headerHeight) + Positive(paneRowSpacing) + Positive(verticalBorderThickness) +
        Positive(listViewportMinimum);

    /// <summary>The list viewport left inside a pane of the given height.</summary>
    public static double ListViewportHeight(
        double paneHeight,
        double headerHeight,
        double paneRowSpacing,
        double verticalBorderThickness) =>
        Positive(Positive(paneHeight) - Positive(headerHeight) - Positive(paneRowSpacing) -
                 Positive(verticalBorderThickness));

    /// <summary>The height the flexible row receives once the content grid has the given height.</summary>
    public static double FlexibleRowHeight(
        double contentHeight,
        double verticalPadding,
        double rowSpacing,
        IReadOnlyList<double> rowHeights,
        int flexibleRowIndex)
    {
        var fixedHeight = Positive(verticalPadding) + Positive(rowSpacing) * Math.Max(0, rowHeights.Count - 1);
        for (var i = 0; i < rowHeights.Count; i++)
        {
            if (i != flexibleRowIndex)
                fixedHeight += Positive(rowHeights[i]);
        }

        return Positive(contentHeight - fixedHeight);
    }

    /// <summary>The height each pane receives from a list area of the given height.</summary>
    public static double PaneHeight(double listAreaHeight, double paneRowSpacing, bool panesStacked) =>
        panesStacked
            ? Positive(Positive(listAreaHeight) - Positive(paneRowSpacing)) / 2
            : Positive(listAreaHeight);

    public static double MinimumListAreaHeight(
        bool isListAreaVisible,
        double sourcePaneMinHeight,
        double previewPaneMinHeight,
        double paneRowSpacing,
        bool panesStacked)
    {
        if (!isListAreaVisible)
            return 0;

        return panesStacked
            ? Positive(sourcePaneMinHeight) + Positive(paneRowSpacing) + Positive(previewPaneMinHeight)
            : Math.Max(Positive(sourcePaneMinHeight), Positive(previewPaneMinHeight));
    }

    public static double ContentHeight(
        double viewportHeight,
        double verticalPadding,
        double rowSpacing,
        IReadOnlyList<double> rowHeights,
        int flexibleRowIndex,
        double minimumFlexibleRowHeight,
        double flexibleRowMarginTop,
        double flexibleRowMarginBottom)
    {
        if (double.IsNaN(viewportHeight) || viewportHeight <= 0)
            return double.NaN;

        var fixedHeight = Positive(verticalPadding) + Positive(rowSpacing) * Math.Max(0, rowHeights.Count - 1);
        for (var i = 0; i < rowHeights.Count; i++)
        {
            if (i != flexibleRowIndex)
                fixedHeight += Positive(rowHeights[i]);
        }

        return Math.Ceiling(Math.Max(
            viewportHeight,
            fixedHeight +
            Positive(minimumFlexibleRowHeight) +
            Positive(flexibleRowMarginTop) +
            Positive(flexibleRowMarginBottom)));
    }

    private static double Positive(double value) => double.IsNaN(value) || value < 0 ? 0 : value;
}
