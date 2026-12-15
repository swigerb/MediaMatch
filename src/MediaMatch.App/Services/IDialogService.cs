using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Services;

/// <summary>Shows application dialogs against the current window.</summary>
public interface IDialogService
{
    Task<ContentDialogResult> ShowAsync(ContentDialog dialog);
}
