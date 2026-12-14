using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace MediaMatch.App.Dialogs;

/// <summary>
/// ContentDialog for creating or editing a preset definition.
/// </summary>
public sealed partial class PresetEditorDialog : ContentDialog
{
    public PresetEditorViewModel ViewModel { get; }

    /// <summary>The resulting preset after the dialog is closed via Save.</summary>
    public PresetDefinitionSettings Preset => ViewModel.ToPreset();

    /// <summary>
    /// Creates a new preset editor dialog.
    /// Pass an existing preset to edit, or null to create a new one.
    /// </summary>
    public PresetEditorDialog(
        PresetDefinitionSettings? existingPreset = null,
        IEnumerable<string>? existingPresetNames = null)
    {
        ViewModel = new PresetEditorViewModel(existingPresetNames, existingPreset?.Name);
        InitializeComponent();
        AutomationProperties.GetDescribedBy(PresetNameTextBox)
            .Add(PresetNameValidationInfoBar);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PresetEditorViewModel.NameValidationMessage))
                AnnounceNameValidationChange();
        };

        if (existingPreset is not null)
        {
            Title = "Edit Preset";
            ViewModel.LoadFromPreset(existingPreset);
        }
        else
        {
            Title = "New Preset";
        }
    }

    // Deferred so x:Bind has already pushed the new message/name before screen readers read the live region.
    private void AnnounceNameValidationChange() =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (PresetNameValidationInfoBar.IsOpen)
            {
                FrameworkElementAutomationPeer.FromElement(PresetNameValidationInfoBar)
                    ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        });

    private async void BrowseInputFolder_Click(object sender, RoutedEventArgs e)
    {
        var path = await PickFolderAsync();
        if (path is not null)
            ViewModel.InputFolder = path;
    }

    private async void BrowseOutputFolder_Click(object sender, RoutedEventArgs e)
    {
        var path = await PickFolderAsync();
        if (path is not null)
            ViewModel.OutputFolder = path;
    }

    private static async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}
