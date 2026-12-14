using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
#if WINDOWS
using Windows.Storage.Pickers;
#endif

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for the Filter panel — media info inspection with tabbed detail view.
/// </summary>
public partial class FilterPanelViewModel : ViewModelBase
{
    private readonly IMediaAnalysisService? _analysisService;
    private readonly ILogger<FilterPanelViewModel> _logger;
    private int _selectionVersion;
    private MediaAnalysisResult? _selectedAnalysis;

    /// <summary>Gets the collection of files loaded for analysis.</summary>
    public ObservableCollection<FilterFileItemViewModel> Files { get; } = [];

    /// <summary>Gets the collection of media info key-value entries for the selected file.</summary>
    public ObservableCollection<MediaInfoEntry> MediaInfoEntries { get; } = [];

    /// <summary>Gets the local file details displayed by the selected non-MediaInfo tab.</summary>
    public ObservableCollection<MediaInfoEntry> DetailEntries { get; } = [];

    /// <summary>Gets or sets the currently selected file in the panel.</summary>
    [ObservableProperty]
    public partial FilterFileItemViewModel? SelectedFile { get; set; }

    /// <summary>Gets or sets the selected detail tab index.</summary>
    [ObservableProperty]
    public partial int SelectedTabIndex { get; set; }

    /// <summary>Gets or sets the status message displayed in the panel.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    /// <summary>Gets or sets the explanatory message for the selected detail view.</summary>
    [ObservableProperty]
    public partial string DetailMessage { get; set; } = "Select a file to view details.";

    /// <summary>Gets the available tab labels for the detail view.</summary>
    public string[] TabOptions { get; } = ["Archives", "Types", "Parts", "Attributes", "MediaInfo"];

    /// <summary>Gets a value indicating whether any files are loaded.</summary>
    public bool HasFiles => Files.Count > 0;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterPanelViewModel"/> class for design-time use.
    /// </summary>
    public FilterPanelViewModel() : this(null, null) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterPanelViewModel"/> class.
    /// </summary>
    /// <param name="analysisService">The media analysis service.</param>
    /// <param name="logger">The logger instance.</param>
    public FilterPanelViewModel(IMediaAnalysisService? analysisService, ILogger<FilterPanelViewModel>? logger)
    {
        _analysisService = analysisService;
        _logger = logger ?? NullLogger<FilterPanelViewModel>.Instance;

        Files.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasFiles));
    }

    /// <summary>
    /// Adds files from the specified paths to the panel.
    /// </summary>
    /// <param name="filePaths">The file paths to add.</param>
    public void AddFiles(IEnumerable<string> filePaths)
    {
        foreach (var path in filePaths)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) continue;

            Files.Add(new FilterFileItemViewModel
            {
                FileName = fi.Name,
                FilePath = fi.FullName,
                FolderName = fi.Directory?.Name ?? string.Empty
            });
        }
    }

    partial void OnSelectedFileChanged(FilterFileItemViewModel? value)
    {
        var selectionVersion = ++_selectionVersion;
        _selectedAnalysis = null;
        MediaInfoEntries.Clear();
        StatusMessage = string.Empty;
        RefreshDetailEntries();

        if (value is not null)
            _ = AnalyzeSelectedFileAsync(value.FilePath, selectionVersion);
    }

    partial void OnSelectedTabIndexChanged(int value) => RefreshDetailEntries();

    private void RefreshDetailEntries()
    {
        DetailEntries.Clear();
        var selectedFile = SelectedFile;
        if (selectedFile is null)
        {
            DetailMessage = "Select a file to view details.";
            return;
        }

        switch (SelectedTabIndex)
        {
            case 0:
                DetailMessage = "Unavailable: archive contents are not inspected.";
                break;
            case 1:
                DetailMessage = string.Empty;
                DetailEntries.Add(new MediaInfoEntry("File", selectedFile.FileName));
                DetailEntries.Add(new MediaInfoEntry(
                    "Extension",
                    Path.GetExtension(selectedFile.FilePath).TrimStart('.')));
                if (_selectedAnalysis is not null)
                    DetailEntries.Add(new MediaInfoEntry(
                        "Media type",
                        _selectedAnalysis.MediaType.ToString()));
                break;
            case 2:
                DetailMessage = "Unavailable: content parts are not inspected.";
                break;
            case 3:
                DetailMessage = string.Empty;
                PopulateFileAttributes(selectedFile);
                break;
            case 4:
                DetailMessage = string.Empty;
                break;
            default:
                DetailMessage = "Unavailable: this detail view is not supported.";
                break;
        }
    }

    private void PopulateFileAttributes(FilterFileItemViewModel selectedFile)
    {
        DetailEntries.Add(new MediaInfoEntry("File", selectedFile.FileName));
        DetailEntries.Add(new MediaInfoEntry("Folder", selectedFile.FolderName));
        DetailEntries.Add(new MediaInfoEntry("Path", selectedFile.FilePath));

        var fileInfo = new FileInfo(selectedFile.FilePath);
        if (!fileInfo.Exists)
        {
            DetailEntries.Add(new MediaInfoEntry("Status", "Unavailable"));
            return;
        }

        DetailEntries.Add(new MediaInfoEntry("Size", FormatFileSize(fileInfo.Length)));
        DetailEntries.Add(new MediaInfoEntry(
            "Modified",
            fileInfo.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")));
        DetailEntries.Add(new MediaInfoEntry("Attributes", fileInfo.Attributes.ToString()));
    }

    [RelayCommand]
    private Task LoadMediaInfoAsync(string filePath) =>
        AnalyzeSelectedFileAsync(filePath, ++_selectionVersion);

    private async Task AnalyzeSelectedFileAsync(string filePath, int selectionVersion)
    {
        if (_analysisService is null)
        {
            StatusMessage = "Media analysis service not available.";
            return;
        }

        try
        {
            var result = await _analysisService.AnalyzeAsync(filePath);
            if (selectionVersion != _selectionVersion ||
                SelectedFile is null ||
                !string.Equals(SelectedFile.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _selectedAnalysis = result;
            MediaInfoEntries.Clear();
            if (result is not null)
            {
                MediaInfoEntries.Add(new MediaInfoEntry("File", Path.GetFileName(filePath)));
                MediaInfoEntries.Add(new MediaInfoEntry("MediaType", result.MediaType.ToString()));
                MediaInfoEntries.Add(new MediaInfoEntry("Quality", result.VideoQuality ?? "Unknown"));
                MediaInfoEntries.Add(new MediaInfoEntry("Year", result.Year?.ToString() ?? "N/A"));
                MediaInfoEntries.Add(new MediaInfoEntry("ReleaseGroup", result.ReleaseGroup ?? "N/A"));
            }

            RefreshDetailEntries();
        }
        catch (Exception ex)
        {
            if (selectionVersion != _selectionVersion)
                return;

            _logger.LogWarning(ex, "Failed to analyze {File}", filePath);
            StatusMessage = $"Analysis error: {ex.Message}";
        }
    }

    [RelayCommand]
    private void Clear()
    {
        Files.Clear();
        MediaInfoEntries.Clear();
        SelectedFile = null;
        StatusMessage = string.Empty;
    }

    private static string FormatFileSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
    };

#if WINDOWS
    [RelayCommand]
    private async Task LoadFilesAsync()
    {
        var picker = new FileOpenPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;

        AddFiles(files.Select(f => f.Path));
    }
#endif
}

/// <summary>
/// A file item in the Filter panel's tree view.
/// </summary>
public partial class FilterFileItemViewModel : ViewModelBase
{
    /// <summary>Gets or sets the file name.</summary>
    [ObservableProperty]
    public partial string FileName { get; set; } = string.Empty;

    /// <summary>Gets or sets the full file path.</summary>
    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    /// <summary>Gets or sets the parent folder name.</summary>
    [ObservableProperty]
    public partial string FolderName { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether this item is selected.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>
/// A key-value pair for media info display.
/// </summary>
/// <param name="Key">The property key.</param>
/// <param name="Value">The property value.</param>
public sealed record MediaInfoEntry(string Key, string Value);
