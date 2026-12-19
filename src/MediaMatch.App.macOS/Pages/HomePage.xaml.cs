using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;
using MediaMatch.Uno;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.macOS.Pages;

/// <summary>
/// Home page with dual-pane file list and toolbar.
/// </summary>
public sealed partial class HomePage : Page
{
    private readonly PortableHomePageCoordinator _coordinator;
    private IReadOnlyList<string> _filePaths = [];

    public HomePage()
    {
        _coordinator = new PortableHomePageCoordinator(
            App.GetService<IRenamePreviewService>(),
            App.GetService<ISettingsRepository>());
        InitializeComponent();
    }

    public void ShowFirstRunWelcome()
    {
        WelcomeInfoBar.Severity = InfoBarSeverity.Informational;
        WelcomeInfoBar.IsOpen = true;
    }

    private async void WelcomeInfoBar_CloseButtonClick(InfoBar sender, object args) =>
        await PersistWelcomeDismissalAsync();

    private async void WelcomeSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (await PersistWelcomeDismissalAsync())
        {
            WelcomeInfoBar.IsOpen = false;
            App.MainWindow.NavigateToSettings();
        }
    }

    private async Task<bool> PersistWelcomeDismissalAsync()
    {
        try
        {
            await App.GetService<ISettingsRepository>().UpdateAsync(_ => { });
            return true;
        }
        catch (SettingsPersistenceException)
        {
            WelcomeInfoBar.Severity = InfoBarSeverity.Warning;
            WelcomeInfoBar.Message =
                "The welcome was dismissed, but this preference could not be saved. It may appear again next time.";
            WelcomeInfoBar.IsOpen = true;
            return false;
        }
    }

    private async void LoadFiles_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add("*");

        var files = await picker.PickMultipleFilesAsync();
        if (files is { Count: > 0 })
        {
            _filePaths = files.Select(file => file.Path ?? file.Name).ToList();
            OriginalList.ItemsSource = files.Select(file => file.Name).ToList();
            NewNamesList.ItemsSource = null;
        }
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            NewNamesList.ItemsSource = await _coordinator.PreviewAsync(_filePaths);
        }
        catch (Exception ex)
        {
            NewNamesList.ItemsSource = new[] { $"Preview failed: {ex.Message}" };
        }
    }
}
