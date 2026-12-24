using System.Diagnostics;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Paths;
using MediaMatch.Infrastructure.Observability;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using Serilog.Events;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace MediaMatch.App.Dialogs;

/// <summary>
/// ContentDialog for viewing application logs, traces, and diagnostics.
/// </summary>
public sealed partial class LogViewerDialog : ContentDialog
{
    private readonly ActivityListener _activityListener;

    public LogViewerViewModel ViewModel { get; }

    public LogViewerDialog()
    {
        ViewModel = new LogViewerViewModel();
        InitializeComponent();
        AutomationProperties.SetAutomationId(this, "LogsDiagnosticsDialog");
        LogListView.ItemsSource = ViewModel.LogEntries;
        TraceListView.ItemsSource = ViewModel.TraceEntries;

        // Initial XAML selections fire before the lists and footer exist.
        TabSelector.SelectionChanged += TabSelector_SelectionChanged;
        LevelFilter.SelectionChanged += LevelFilter_SelectionChanged;
        SearchBox.TextChanged += SearchBox_TextChanged;
        LoadLogs();
        Opened += LogViewerDialog_Opened;
        Closed += LogViewerDialog_Closed;

        _activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ActivityNames.SourceName,
            ActivityStopped = activity =>
            {
                if (DispatcherQueue is null) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    ViewModel.AddTrace(TraceEntryViewModel.FromActivity(activity));
                    ApplyViewState();
                });
            },
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData
        };
        ActivitySource.AddActivityListener(_activityListener);

        Closed += (_, _) => _activityListener.Dispose();
    }

    private void LoadLogs()
    {
        ViewModel.LoadLogs(InMemoryLogSink.Instance.GetEvents()
            .Select(LogEntryViewModel.FromLogEvent));
        ApplyViewState();
    }

    private void ApplyViewState()
    {
        LogsPanel.Visibility = ViewModel.IsTraceDataset
            ? Visibility.Collapsed
            : Visibility.Visible;
        TracesPanel.Visibility = ViewModel.IsTraceDataset && ViewModel.TraceEntries.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        EmptyTraceMessage.Text = ViewModel.EmptyTraceMessage;
        EmptyTraceMessage.Visibility = ViewModel.EmptyTraceMessage.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        LevelFilter.Visibility = ViewModel.IsTraceDataset
            ? Visibility.Collapsed
            : Visibility.Visible;
        RefreshButton.Visibility = ViewModel.IsTraceDataset
            ? Visibility.Collapsed
            : Visibility.Visible;
        OpenLogsFolderButton.Visibility = ViewModel.IsTraceDataset
            ? Visibility.Collapsed
            : Visibility.Visible;
        SearchBox.PlaceholderText = ViewModel.SearchPlaceholder;
        AutomationProperties.SetName(SearchBox, ViewModel.SearchAutomationName);
        ClearButton.Label = ViewModel.ClearButtonText;
        AutomationProperties.SetName(ClearButton, ViewModel.ClearButtonText);
        ToolTipService.SetToolTip(ClearButton, ViewModel.ClearButtonText);
        LogCountText.Text = ViewModel.FooterText;
        OpenExportedFileButton.Visibility = ViewModel.CanOpenExportedFile
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void LogViewerDialog_Opened(
        ContentDialog sender,
        ContentDialogOpenedEventArgs args)
    {
        UpdateResponsiveBounds();
        if (XamlRoot is not null)
            XamlRoot.Changed += XamlRoot_Changed;
    }

    private void LogViewerDialog_Closed(
        ContentDialog sender,
        ContentDialogClosedEventArgs args)
    {
        if (XamlRoot is not null)
            XamlRoot.Changed -= XamlRoot_Changed;
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) =>
        UpdateResponsiveBounds();

    private void UpdateResponsiveBounds()
    {
        if (XamlRoot is null)
            return;

        ContentRoot.Width =
            ContentDialogLayoutPolicy.DiagnosticsContentWidth(XamlRoot.Size.Width);
        ContentRoot.MaxHeight =
            ContentDialogLayoutPolicy.DiagnosticsContentMaxHeight(XamlRoot.Size.Height);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ViewModel.SetSearchText(SearchBox.Text);
        ApplyViewState();
    }

    private void LevelFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ViewModel.SetLogLevelFilter(LevelFilter.SelectedIndex switch
        {
            1 => LogEventLevel.Verbose,
            2 => LogEventLevel.Debug,
            3 => LogEventLevel.Information,
            4 => LogEventLevel.Warning,
            5 => LogEventLevel.Error,
            6 => LogEventLevel.Fatal,
            _ => null
        });
        ApplyViewState();
    }

    private void LogListView_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is not null && args.Item is LogEntryViewModel entry)
            AutomationProperties.SetName(args.ItemContainer, entry.AutomationName);
    }

    private void TraceListView_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is not null && args.Item is TraceEntryViewModel entry)
            AutomationProperties.SetName(args.ItemContainer, entry.AutomationName);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.IsTraceDataset)
            InMemoryLogSink.Instance.Clear();
        ViewModel.ClearSelected();
        ApplyViewState();
    }

    private void RefreshLogs_Click(object sender, RoutedEventArgs e) => LoadLogs();

    private async void OpenLogsFolder_Click(object sender, RoutedEventArgs e)
    {
        var logDir = new MediaMatchPaths().LogDirectory;

        if (!Directory.Exists(logDir))
            Directory.CreateDirectory(logDir);

        await Windows.System.Launcher.LaunchFolderPathAsync(logDir);
    }

    private async void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        ExportStatusText.Text = string.Empty;
        OpenExportedFileButton.Visibility = Visibility.Collapsed;
        var result = await ViewModel.ExportAsync(
            new FileSavePickerDiagnosticsExportTarget(),
            DiagnosticsSystemInfo.Create());

        switch (result.Status)
        {
            case DiagnosticsExportStatus.Succeeded:
                ExportStatusText.Text =
                    UiText.Format("ReviewDiagnosticsExported", Path.GetFileName(result.Path));
                break;
            case DiagnosticsExportStatus.Failed:
                Log.Warning(
                    result.Exception,
                    "Failed to export diagnostics");
                ExportStatusText.Text = UiText.Get("ReviewDiagnosticsExportFailed");
                break;
            case DiagnosticsExportStatus.Cancelled:
                break;
        }

        ToolTipService.SetToolTip(ExportStatusText, ExportStatusText.Text);
        ApplyViewState();
        LiveRegionAnnouncer.Raise(ExportStatusText, ExportStatusText.Text);
    }

    private async void OpenExportedFile_Click(object sender, RoutedEventArgs e)
    {
        var path = ViewModel.LastExportedPath;
        if (path is null)
            return;

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (!await Launcher.LaunchFileAsync(file))
                throw new IOException($"Windows could not open {Path.GetFileName(path)}.");

            ExportStatusText.Text = UiText.Format("ReviewDiagnosticsOpened", Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to open exported diagnostics file");
            ExportStatusText.Text = UiText.Get("ReviewDiagnosticsOpenError");
        }

        LiveRegionAnnouncer.Raise(ExportStatusText, ExportStatusText.Text);
    }

    private void TabSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var selected = sender.SelectedItem?.Tag?.ToString();
        ViewModel.SelectDataset(
            selected == "traces" ? LogViewerDataset.Traces : LogViewerDataset.Logs);
        SearchBox.Text = ViewModel.SearchText;
        ApplyViewState();
    }

    private sealed class FileSavePickerDiagnosticsExportTarget : IDiagnosticsExportTarget
    {
        public async Task<string?> PickSavePathAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName =
                    $"MediaMatch_Diagnostics_{DateTimeOffset.Now:yyyyMMdd_HHmmss}"
            };
            picker.FileTypeChoices.Add(UiText.Get("ReviewTextDocument"), [".txt"]);

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var file = await picker.PickSaveFileAsync();
            return file?.Path;
        }

        public Task WriteAllTextAsync(
            string path,
            string content,
            CancellationToken cancellationToken = default) =>
            File.WriteAllTextAsync(path, content, cancellationToken);
    }
}
