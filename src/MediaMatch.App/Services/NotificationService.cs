using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Services;

/// <summary>
/// Provides non-modal InfoBar notifications at the top of pages.
/// Auto-dismisses after 5 seconds. Supports success, error, and info severity.
/// </summary>
public sealed class NotificationService
{
    private InfoBar? _infoBar;

    public event EventHandler? ContentChanged;

    /// <summary>
    /// Binds the service to an InfoBar control on the page.
    /// Call this from code-behind after InitializeComponent.
    /// </summary>
    public void SetInfoBar(InfoBar infoBar)
    {
        _infoBar = infoBar;
    }

    public void ShowSuccess(string message)
        => Show(message, InfoBarSeverity.Success);

    public void ShowError(string message)
        => Show(message, InfoBarSeverity.Error);

    public void ShowWarning(string message, Func<bool>? shouldShow = null)
        => Show(message, InfoBarSeverity.Warning, shouldShow);

    public void ShowInfo(string message)
        => Show(message, InfoBarSeverity.Informational);

    /// <summary>Clears a notification that belongs to a superseded workflow state.</summary>
    public void Clear()
    {
        if (_infoBar is null) return;
        App.MainWindow.DispatcherQueue.TryEnqueue(() =>
        {
            _infoBar.IsOpen = false;
            ClearExclusiveContent();
            ContentChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void Show(
        string message,
        InfoBarSeverity severity,
        Func<bool>? shouldShow = null)
    {
        if (_infoBar is null) return;

        App.MainWindow.DispatcherQueue.TryEnqueue(() =>
        {
            if (shouldShow is not null && !shouldShow())
                return;

            _infoBar.Message = message;
            _infoBar.Severity = severity;
            _infoBar.IsClosable = true;
            ClearExclusiveContent();
            // InfoBar owns the accessibility notification when IsOpen and LiveSetting change.
            _infoBar.IsOpen = true;
            ContentChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void ClearExclusiveContent()
    {
        if (_infoBar is null)
            return;

        _infoBar.Title = string.Empty;
        if (_infoBar.ActionButton is FrameworkElement action)
            action.Visibility = Visibility.Collapsed;
    }
}
