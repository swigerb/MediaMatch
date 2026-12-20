namespace MediaMatch.App.Services;

/// <summary>
/// Height math for the scrollable HomePage content grid. The grid fills the viewport when it fits;
/// otherwise it grows to the fixed rows plus the list-pane minimums so the panes stay usable and the
/// page scrolls instead of collapsing the star row to zero.
/// </summary>
public static class HomePageLayoutMetrics
{
    /// <summary>Budget for a standard two-line pair with its cards side by side.</summary>
    public const double CompactReviewRowHeight = 56;

    /// <summary>
    /// Two 20 + 16 DIP text groups, 12 DIP of padding and a separator. Across three pairs
    /// the remaining space allows for rounding and one extra line of filename text.
    /// </summary>
    public const double StackedReviewRowHeight = 92;

    /// <summary>Keep at least three complete standard paired rows in the review list.</summary>
    public const double ListViewportFloor = 3 * CompactReviewRowHeight;

    /// <summary>Upper bound so an unusually tall first row cannot force an oversized page.</summary>
    public const double ListViewportCeiling = 240;
    private const double StackedListViewportCeiling = 384;

    /// <summary>Keeps both empty-state input actions available at every valid viewport size.</summary>
    public static bool ShowEmptyStateControls(double viewportWidth, double viewportHeight) =>
        double.IsFinite(viewportWidth) &&
        double.IsFinite(viewportHeight);

    /// <summary>
    /// Reserve three standard pairs even before realization. Let a taller first row (e.g. a
    /// stacked conflict with comparison and actions) grow the viewport, not the whole list.
    /// </summary>
    public static double ListViewportMinimum(double measuredRowHeight, bool isStacked = false) =>
        Math.Clamp(
            Math.Ceiling(Positive(measuredRowHeight)),
            isStacked ? 3 * StackedReviewRowHeight : ListViewportFloor,
            isStacked ? StackedListViewportCeiling : ListViewportCeiling);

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
        if (!double.IsFinite(viewportHeight) || viewportHeight <= 0)
            return double.NaN;

        var fixedHeight = Positive(verticalPadding) + Positive(rowSpacing) * Math.Max(0, rowHeights.Count - 1);
        for (var i = 0; i < rowHeights.Count; i++)
        {
            if (i != flexibleRowIndex)
                fixedHeight += Positive(rowHeights[i]);
        }

        var height = Math.Ceiling(Math.Max(
            viewportHeight,
            fixedHeight +
            Positive(minimumFlexibleRowHeight) +
            Positive(flexibleRowMarginTop) +
            Positive(flexibleRowMarginBottom)));

        // During navigation an unbounded measure can reach LayoutUpdated before Unloaded.
        return height < float.MaxValue ? height : double.NaN;
    }

    private static double Positive(double value) => double.IsNaN(value) || value < 0 ? 0 : value;
}
