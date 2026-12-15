using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Expressions;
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
    private readonly IDialogService _dialogService;
    private readonly IExpressionEngine _expressionEngine;
    private bool _editExpressionPending;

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
        : this(
            existingPreset,
            existingPresetNames,
            App.GetService<IDialogService>(),
            App.GetService<IExpressionEngine>(),
            App.GetService<MediaMatch.Core.Services.IMediaProviderRegistry>())
    {
    }

    public PresetEditorDialog(
        PresetDefinitionSettings? existingPreset,
        IEnumerable<string>? existingPresetNames,
        IDialogService dialogService,
        IExpressionEngine expressionEngine,
        MediaMatch.Core.Services.IMediaProviderRegistry? providerRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(expressionEngine);
        _dialogService = dialogService;
        _expressionEngine = expressionEngine;
        ViewModel = new PresetEditorViewModel(
            existingPresetNames,
            existingPreset?.Name,
            expressionEngine,
            providerRegistry);
        InitializeComponent();
        AutomationProperties.GetDescribedBy(PresetNameTextBox)
            .Add(PresetNameValidationInfoBar);
        AutomationProperties.GetDescribedBy(RenamePatternTextBox)
            .Add(PresetExpressionValidationMessage);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PresetEditorViewModel.NameValidationMessage))
                AnnounceNameValidationChange();
            if (e.PropertyName == nameof(
                    PresetEditorViewModel.RenamePatternValidationMessage))
            {
                AnnounceExpressionValidationChange();
            }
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

    public async Task<ContentDialogResult> ShowManagedAsync(
        CancellationToken cancellationToken = default)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await _dialogService.ShowAsync(this);
            cancellationToken.ThrowIfCancellationRequested();

            if (!TakeEditExpressionPending())
                return result;

            var expressionDialog = new ExpressionEditorDialog(
                _expressionEngine,
                ViewModel.RenamePattern,
                applyMode: true);
            var expressionResult = await _dialogService.ShowAsync(expressionDialog);
            cancellationToken.ThrowIfCancellationRequested();

            if (expressionDialog.ViewModel.TryGetAppliedExpression(
                    expressionResult == ContentDialogResult.Primary,
                    out var expression))
            {
                ViewModel.RenamePattern = expression;
            }
        }
    }

    private bool TakeEditExpressionPending()
    {
        var pending = _editExpressionPending;
        _editExpressionPending = false;
        return pending;
    }

    private void EditExpression_Click(object sender, RoutedEventArgs e)
    {
        _editExpressionPending = true;
        Hide();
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

    private void AnnounceExpressionValidationChange() =>
        DispatcherQueue.TryEnqueue(() =>
            FrameworkElementAutomationPeer.FromElement(
                    PresetExpressionValidationMessage)
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged));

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
