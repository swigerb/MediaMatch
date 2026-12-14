using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Services;

/// <summary>Helpers for showing app-themed modal dialogs.</summary>
public static class ContentDialogExtensions
{
    public static Task<ContentDialogResult> ShowThemedAsync(this ContentDialog dialog) =>
        App.GetService<IDialogService>().ShowAsync(dialog);
}
