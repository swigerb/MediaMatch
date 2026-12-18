using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Services;

/// <summary>
/// Provides non-modal InfoBar notifications at the top of pages.
/// Auto-dismisses after 5 seconds. Supports success, error, and info severity.
/// </summary>
public sealed class NotificationService
{
    private InfoBar? _infoBar;
    private Action? _restoreDefault;

    /// <summary>
    /// Binds the service to an InfoBar control on the page.
    /// Call this from code-behind after InitializeComponent.
    /// </summary>
    public void SetInfoBar(InfoBar infoBar, Action? restoreDefault = null)
    {
        _infoBar = infoBar;
        _restoreDefault = restoreDefault;
        HasActiveNotification = false;
    }

    /// <summary>Gets whether the bound InfoBar is showing an operation notification.</summary>
    public bool HasActiveNotification { get; private set; }

    public void ShowSuccess(string message)
        => Show(message, InfoBarSeverity.Success);

    public void ShowError(string message)
        => Show(message, InfoBarSeverity.Error);

    public void ShowWarning(string message)
        => Show(message, InfoBarSeverity.Warning);

    public void ShowInfo(string message)
        => Show(message, InfoBarSeverity.Informational);

    /// <summary>Clears a notification that belongs to a superseded workflow state.</summary>
    public void Clear()
    {
        if (_infoBar is null) return;
        HasActiveNotification = false;
        App.MainWindow.DispatcherQueue.TryEnqueue(() =>
        {
            if (_restoreDefault is null)
                _infoBar.IsOpen = false;
            else
                _restoreDefault();
        });
    }

    /// <summary>Dismisses the current operation notification and restores the page status.</summary>
    public void Dismiss()
    {
        HasActiveNotification = false;
        _restoreDefault?.Invoke();
    }

    private void Show(string message, InfoBarSeverity severity)
    {
        if (_infoBar is null) return;

        App.MainWindow.DispatcherQueue.TryEnqueue(() =>
        {
            HasActiveNotification = true;
            _infoBar.Message = message;
            _infoBar.Severity = severity;
            _infoBar.IsClosable = true;
            // InfoBar owns the accessibility notification when IsOpen and LiveSetting change.
            _infoBar.IsOpen = true;
        });
    }
}
