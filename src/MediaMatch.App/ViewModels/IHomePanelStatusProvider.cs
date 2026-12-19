using System.ComponentModel;

namespace MediaMatch.App.ViewModels;

/// <summary>Provides the status owned by the active Home page panel.</summary>
public interface IHomePanelStatusProvider : INotifyPropertyChanged
{
    /// <summary>Gets the current operation or guidance message.</summary>
    string ShellStatusMessage { get; }

    /// <summary>Gets context-specific counts and selection details.</summary>
    string ShellStatusMetrics { get; }

    /// <summary>Gets compact metrics for a constrained shell status bar.</summary>
    string ShellCompactStatusMetrics => ShellStatusMetrics;

    /// <summary>Gets whether the panel currently has loaded items represented by its counts.</summary>
    bool ShellHasLoadedItems => false;

    /// <summary>Gets whether the current message is an error that takes priority over counts.</summary>
    bool ShellStatusIsError => false;

    /// <summary>Gets whether the panel is currently performing work.</summary>
    bool ShellIsBusy { get; }

    /// <summary>Gets whether the active operation is loading Home inventory.</summary>
    bool ShellIsLoading => false;
}
