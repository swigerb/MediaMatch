namespace MediaMatch.App.Controls;

/// <summary>A rectangle in window coordinates.</summary>
public readonly record struct MediaPreviewBounds(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;
}

/// <summary>Where a preview card goes, in window coordinates.</summary>
public readonly record struct MediaPreviewPosition(double X, double Y);

/// <summary>
/// Places a preview card so the row being read stays visible: below the row when it fits,
/// otherwise above it, otherwise beside the poster. The card always stays inside the window.
/// </summary>
public static class MediaPreviewPlacement
{
    public const double Gap = 4;
    public const double WindowMargin = 8;

    /// <param name="poster">The thumbnail that opened the card.</param>
    /// <param name="row">The row or tile that holds the thumbnail; the card avoids covering it.</param>
    public static MediaPreviewPosition Place(
        MediaPreviewBounds poster,
        MediaPreviewBounds row,
        double cardWidth,
        double cardHeight,
        double windowWidth,
        double windowHeight)
    {
        var lowestTop = windowHeight - WindowMargin - cardHeight;
        var rightmostLeft = windowWidth - WindowMargin - cardWidth;
        var below = row.Bottom + Gap;
        if (below <= lowestTop)
            return new MediaPreviewPosition(Clamp(poster.X, rightmostLeft), below);

        var above = row.Y - Gap - cardHeight;
        if (above >= WindowMargin)
            return new MediaPreviewPosition(Clamp(poster.X, rightmostLeft), above);

        // A tall row in a short window: put the card beside the poster instead.
        var right = poster.Right + Gap;
        var left = poster.X - Gap - cardWidth;
        var x = right <= rightmostLeft
            ? right
            : left >= WindowMargin
                ? left
                : Clamp(right, rightmostLeft);
        return new MediaPreviewPosition(x, Clamp(poster.Y, lowestTop));
    }

    private static double Clamp(double value, double maximum) =>
        Math.Max(WindowMargin, Math.Min(value, maximum));
}
