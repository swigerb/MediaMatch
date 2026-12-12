using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace MediaMatch.App.Converters;

/// <summary>
/// Converts match mode category strings to themed SolidColorBrush values.
/// Returns the mode accent color when active, or DefaultBrush when inactive.
/// </summary>
public sealed class MatchModeBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not string mode || string.IsNullOrEmpty(mode) || mode == "none")
            return GetThemeBrush("CardStrokeColorDefaultBrush");

        var resourceKey = mode switch
        {
            "episode" => "AccentFillColorDefaultBrush",
            "movie" => "SystemFillColorCautionBrush",
            "music" => "SystemFillColorCriticalBrush",
            "smart" => "SystemFillColorSuccessBrush",
            _ => "CardStrokeColorDefaultBrush"
        };

        return GetThemeBrush(resourceKey);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotImplementedException();

    private static Brush GetThemeBrush(string resourceKey) =>
        Microsoft.UI.Xaml.Application.Current.Resources[resourceKey] as Brush
        ?? throw new InvalidOperationException($"Theme brush '{resourceKey}' was not found.");
}
