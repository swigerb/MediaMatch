using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;
using MediaMatch.Uno;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Web.Pages;

/// <summary>
/// Browser-adapted home page. The full match/rename pipeline requires direct
/// file system access, which is not available in the WASM sandbox, so this
/// page exposes only an Upload Files entry point that uses Uno's file picker
/// (backed by the browser's native file input).
/// </summary>
public sealed partial class HomePage : Page
{
    private readonly PortableHomePageCoordinator _coordinator;
    private IReadOnlyList<string> _fileNames = [];

    public HomePage()
    {
        _coordinator = new PortableHomePageCoordinator(
            App.GetService<IRenamePreviewService>(),
            App.GetService<ISettingsRepository>());
        InitializeComponent();
    }

    private async void LoadFiles_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add("*");

        var files = await picker.PickMultipleFilesAsync();
        if (files is { Count: > 0 })
        {
            _fileNames = files.Select(file => file.Name).ToList();
            OriginalList.ItemsSource = _fileNames;
            NewNamesList.ItemsSource = null;
        }
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            NewNamesList.ItemsSource = await _coordinator.PreviewAsync(_fileNames);
        }
        catch (Exception ex)
        {
            NewNamesList.ItemsSource = new[] { $"Preview failed: {ex.Message}" };
        }
    }
}
