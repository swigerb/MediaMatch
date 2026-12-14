namespace MediaMatch.App.Services;

/// <summary>
/// Height math for the scrollable HomePage content grid. The grid fills the viewport when it fits;
/// otherwise it grows to the fixed rows plus the list-pane minimums so the panes stay usable and the
/// page scrolls instead of collapsing the star row to zero.
/// </summary>
public static class HomePageLayoutMetrics
{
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
        double minimumFlexibleRowHeight)
    {
        if (double.IsNaN(viewportHeight) || viewportHeight <= 0)
            return double.NaN;

        var fixedHeight = Positive(verticalPadding) + Positive(rowSpacing) * Math.Max(0, rowHeights.Count - 1);
        for (var i = 0; i < rowHeights.Count; i++)
        {
            if (i != flexibleRowIndex)
                fixedHeight += Positive(rowHeights[i]);
        }

        return Math.Ceiling(Math.Max(viewportHeight, fixedHeight + Positive(minimumFlexibleRowHeight)));
    }

    private static double Positive(double value) => double.IsNaN(value) || value < 0 ? 0 : value;
}
