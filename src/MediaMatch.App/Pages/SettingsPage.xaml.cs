using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace MediaMatch.App.Pages;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }
    private readonly Button _retryLoadSettingsButton;

    public SettingsPage()
    {
        ViewModel = App.GetService<SettingsViewModel>();
        InitializeComponent();
        _retryLoadSettingsButton = new Button
        {
            Content = "Retry",
            Command = ViewModel.LoadSettingsCommand,
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetName(_retryLoadSettingsButton, "Retry loading settings");
        AutomationProperties.SetAutomationId(
            _retryLoadSettingsButton,
            "RetryLoadSettingsButton");
        SettingsNotification.ActionButton = _retryLoadSettingsButton;

        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.StatusMessage) &&
                string.IsNullOrEmpty(ViewModel.StatusMessage))
            {
                SettingsNotification.IsOpen = false;
            }
            else if (e.PropertyName == nameof(SettingsViewModel.StatusMessage))
            {
                ShowNotification(ViewModel.StatusMessage, ViewModel.StatusSeverity);
            }

            if (e.PropertyName is
                nameof(SettingsViewModel.HasLoadedSettings) or
                nameof(SettingsViewModel.NeedsSettingsLoadRetry))
            {
                UpdateLoadState();
            }
        };
        UpdateLoadState();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        // Load persisted settings when navigating to this page
        await ViewModel.LoadSettingsCommand.ExecuteAsync(null);

        // Show welcome banner if this is a first-run redirect
        if (e.Parameter is string param && param == "first-run")
        {
            ViewModel.ShowWelcomeBanner = true;
        }
    }

    private void ShowNotification(string message, SettingsStatusSeverity severity)
    {
        SettingsNotification.Message = message;
        SettingsNotification.Severity = severity switch
        {
            SettingsStatusSeverity.Success => InfoBarSeverity.Success,
            SettingsStatusSeverity.Warning => InfoBarSeverity.Warning,
            SettingsStatusSeverity.Error => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational
        };
        SettingsNotification.IsOpen = true;
    }

    private void UpdateLoadState()
    {
        SettingsNotification.IsClosable = ViewModel.HasLoadedSettings;
        _retryLoadSettingsButton.Visibility = ViewModel.NeedsSettingsLoadRetry
            ? Visibility.Visible
            : Visibility.Collapsed;
    }
}
