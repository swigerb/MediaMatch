using MediaMatch.Core.Configuration;

namespace MediaMatch.App.Services;

/// <summary>
/// The app's type scale. Every text and icon size comes from one of these resource keys, so the
/// Font size setting resizes all of them together. Each size is the Windows default at the Medium
/// (14 px) base, scaled by the chosen base size and rounded to a whole pixel.
/// </summary>
public static class TypeRamp
{
    /// <summary>The Windows base text size that the default sizes below are designed for.</summary>
    public const double DefaultBaseSize = 14;

    private static readonly (string Key, double MediumSize)[] DefaultSizes =
    [
        // Windows control and text style keys. App.xaml points the text styles at these.
        ("ControlContentThemeFontSize", 14),
        ("ContentControlFontSize", 14),
        ("ToolTipContentThemeFontSize", 12),
        ("InfoBarTitleFontSize", 14),
        ("InfoBarMessageFontSize", 14),
        ("SettingsCardDescriptionFontSize", 12),
        ("CaptionTextBlockFontSize", 12),
        ("BodyTextBlockFontSize", 14),
        ("BodyStrongTextBlockFontSize", 14),
        ("BodyLargeTextBlockFontSize", 18),
        ("SubtitleTextBlockFontSize", 20),
        ("TitleTextBlockFontSize", 28),
        ("TitleLargeTextBlockFontSize", 40),
        ("DisplayTextBlockFontSize", 68),

        // Glyph sizes, so icons keep their proportion to the text beside them.
        ("MediaMatchIconTinyFontSize", 10),
        ("MediaMatchIconSmallFontSize", 12),
        ("MediaMatchIconFontSize", 14),
        ("MediaMatchIconMediumFontSize", 16),
        ("MediaMatchIconLargeFontSize", 20),
        ("MediaMatchIconExtraLargeFontSize", 24),
        ("MediaMatchPlaceholderIconFontSize", 32),
        ("MediaMatchEmptyStateIconFontSize", 36),
        ("MediaMatchEmptyStateLargeIconFontSize", 48),

        // Small text with a fixed design, such as log timestamps and level badges.
        ("MediaMatchSmallCodeFontSize", 11),
        ("MediaMatchBadgeFontSize", 10),

        // Command bar button labels in the overflow menu. Windows gives them a fixed size; see
        // TemplateTextTypeScale.
        (CommandOverflowLabelKey, 15),
    ];

    /// <summary>Gets the key for the size of command bar button labels.</summary>
    public const string CommandLabelKey = "CaptionTextBlockFontSize";

    /// <summary>Gets the key for the size of command bar button labels in the overflow menu.</summary>
    public const string CommandOverflowLabelKey = "MediaMatchCommandOverflowLabelFontSize";

    /// <summary>Gets every resource key the type scale sets.</summary>
    public static IReadOnlyList<string> Keys { get; } = DefaultSizes.Select(size => size.Key).ToArray();

    /// <summary>
    /// Gets the keys that a library also defines for its own controls. Those controls find the library's
    /// value before the application resources, so a page showing them needs its own copy of these keys.
    /// </summary>
    public static IReadOnlyList<string> LibraryKeys { get; } = new[] { "SettingsCardDescriptionFontSize" };

    /// <summary>Gets a key that only the type scale dictionary in App.xaml defines, so tests can find it.</summary>
    public const string MarkerKey = "MediaMatchIconFontSize";

    /// <summary>Gets the base text size in pixels for a Font size setting.</summary>
    public static double BaseSize(FontScale scale) => scale switch
    {
        FontScale.Small => 12,
        FontScale.Large => 16,
        FontScale.ExtraLarge => 18,
        _ => DefaultBaseSize
    };

    /// <summary>
    /// Writes the sizes for a Font size setting into a resource dictionary, replacing the values it holds.
    /// </summary>
    public static void Write(IDictionary<object, object> resources, FontScale scale)
    {
        foreach (var (key, size) in Sizes(scale))
            resources[key] = size;
    }

    /// <summary>Gets the size of every type scale resource for a Font size setting.</summary>
    public static IReadOnlyDictionary<string, double> Sizes(FontScale scale)
    {
        var factor = BaseSize(scale) / DefaultBaseSize;
        return DefaultSizes.ToDictionary(
            size => size.Key,
            size => Math.Round(size.MediumSize * factor, MidpointRounding.AwayFromZero),
            StringComparer.Ordinal);
    }
}
