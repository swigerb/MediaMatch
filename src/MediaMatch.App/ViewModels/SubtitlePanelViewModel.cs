using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for the Subtitles search/download panel.
/// </summary>
public partial class SubtitlePanelViewModel : ViewModelBase, IHomePanelStatusProvider
{
    private readonly ISubtitleProvider? _subtitleProvider;
    private readonly ISubtitleDownloadService? _downloadService;
    private readonly IFolderPickerService? _folderPicker;
    private readonly ILogger<SubtitlePanelViewModel> _logger;

    /// <summary>Gets the collection of subtitle search results.</summary>
    public ObservableCollection<SubtitleResultViewModel> Results { get; } = [];

    /// <summary>Gets or sets the subtitle search query text.</summary>
    [ObservableProperty]
    public partial string SearchQuery { get; set; } = string.Empty;

    /// <summary>Gets or sets the selected language filter index.</summary>
    [ObservableProperty]
    public partial int SelectedLanguageIndex { get; set; }

    /// <summary>Gets or sets a value indicating whether a search is in progress.</summary>
    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    /// <summary>Gets or sets the status message displayed in the panel.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the user needs to configure API credentials.</summary>
    [ObservableProperty]
    public partial bool NeedsLogin { get; set; }

    /// <summary>Gets or sets the explicitly selected destination folder.</summary>
    [ObservableProperty]
    public partial string DestinationFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets whether a batch download is running.</summary>
    [ObservableProperty]
    public partial bool IsDownloading { get; set; }

    /// <summary>Gets or sets the latest download summary state.</summary>
    [ObservableProperty]
    public partial SubtitleDownloadSummary DownloadSummary { get; set; } =
        SubtitleDownloadSummary.None;

    /// <summary>Gets a value indicating whether a download summary should be shown.</summary>
    public bool HasDownloadSummary => DownloadSummary != SubtitleDownloadSummary.None;

    /// <summary>Gets the available language filter labels.</summary>
    public string[] LanguageOptions { get; } =
        ["All languages (all)", "English (en)", "Japanese (ja)", "German (de)",
            "French (fr)", "Spanish (es)", "Portuguese (pt)", "Korean (ko)", "Chinese (zh)"];

    private static readonly string[] LanguageCodes =
        ["all", "en", "ja", "de", "fr", "es", "pt", "ko", "zh"];

    /// <summary>Gets a value indicating whether any search results exist.</summary>
    public bool HasResults => Results.Count > 0;

    public string ShellStatusMessage =>
        string.IsNullOrWhiteSpace(StatusMessage)
            ? "Search for subtitles to begin."
            : StatusMessage;

    public string ShellStatusMetrics =>
        $"{Results.Count} result(s) | {Results.Count(result => result.IsSelected)} selected";

    public bool ShellIsBusy => IsSearching || IsDownloading;

    /// <summary>Gets a value indicating whether download can start.</summary>
    public bool CanDownload =>
        _downloadService is not null &&
        !IsDownloading &&
        !string.IsNullOrWhiteSpace(DestinationFolder) &&
        Results.Any(result => result.IsSelected);

    /// <summary>Explains why the download command is currently unavailable.</summary>
    public string DownloadHint
    {
        get
        {
            if (_downloadService is null)
                return "Subtitle downloads are not available in this configuration.";
            if (IsDownloading)
                return "Wait for the current download to finish.";
            if (string.IsNullOrWhiteSpace(DestinationFolder))
                return "Choose a destination folder, then select subtitles to download.";
            if (!Results.Any(result => result.IsSelected))
                return "Select at least one subtitle to download.";
            return string.Empty;
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtitlePanelViewModel"/> class for design-time use.
    /// </summary>
    public SubtitlePanelViewModel() : this(null, null, null, null) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtitlePanelViewModel"/> class.
    /// </summary>
    /// <param name="subtitleProvider">The subtitle provider for search and download.</param>
    /// <param name="logger">The logger instance.</param>
    public SubtitlePanelViewModel(
        ISubtitleProvider? subtitleProvider,
        ILogger<SubtitlePanelViewModel>? logger)
        : this(subtitleProvider, null, null, logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtitlePanelViewModel"/> class.
    /// </summary>
    public SubtitlePanelViewModel(
        ISubtitleProvider? subtitleProvider,
        ISubtitleDownloadService? downloadService,
        IFolderPickerService? folderPicker,
        ILogger<SubtitlePanelViewModel>? logger)
    {
        _subtitleProvider = subtitleProvider;
        _downloadService = downloadService;
        _folderPicker = folderPicker;
        _logger = logger ?? NullLogger<SubtitlePanelViewModel>.Instance;

        Results.CollectionChanged += (_, args) =>
        {
            if (args.NewItems is not null)
            {
                foreach (SubtitleResultViewModel item in args.NewItems)
                    item.PropertyChanged += Result_PropertyChanged;
            }
            if (args.OldItems is not null)
            {
                foreach (SubtitleResultViewModel item in args.OldItems)
                    item.PropertyChanged -= Result_PropertyChanged;
            }
            OnPropertyChanged(nameof(HasResults));
            NotifyDownloadStateChanged();
        };
    }

    partial void OnDestinationFolderChanged(string value) => NotifyDownloadStateChanged();

    partial void OnIsDownloadingChanged(bool value) => NotifyDownloadStateChanged();

    partial void OnDownloadSummaryChanged(SubtitleDownloadSummary value) =>
        OnPropertyChanged(nameof(HasDownloadSummary));

    [RelayCommand]
    private async Task FindAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchQuery)) return;

        if (_subtitleProvider is null || !_subtitleProvider.IsAvailable)
        {
            NeedsLogin = true;
            StatusMessage = "OpenSubtitles account required. Please configure your API key in Settings.";
            return;
        }

        NeedsLogin = false;
        IsSearching = true;
        Results.Clear();
        var language = LanguageCodes[Math.Clamp(
            SelectedLanguageIndex, 0, LanguageCodes.Length - 1)];
        StatusMessage = $"Searching for \"{SearchQuery}\"...";

        try
        {
            var subtitles = await _subtitleProvider.SearchAsync(SearchQuery, language);
            foreach (var sub in subtitles)
            {
                Results.Add(new SubtitleResultViewModel
                {
                    Title = sub.Name,
                    Language = sub.Language,
                    SubtitleCount = 1,
                    Descriptor = sub
                });
            }

            StatusMessage = $"{Results.Count} subtitle(s) found.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Subtitle search failed for {Query}", SearchQuery);
            StatusMessage = $"Search error: {ex.Message}";
        }
        finally
        {
            IsSearching = false;
        }
    }

    [RelayCommand]
    private async Task ChooseDestinationAsync()
    {
        if (_folderPicker is null) return;

        try
        {
            var folder = await _folderPicker.PickFolderAsync();
            if (!string.IsNullOrWhiteSpace(folder))
            {
                DestinationFolder = Path.GetFullPath(folder);
                StatusMessage = $"Subtitles will be saved to {DestinationFolder}.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Subtitle destination selection failed");
            StatusMessage = "Could not open the subtitle destination picker. Try again.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadSelectedAsync()
    {
        if (_downloadService is null || string.IsNullOrWhiteSpace(DestinationFolder)) return;

        var selected = Results.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0)
        {
            StatusMessage = "No subtitles selected.";
            return;
        }

        DownloadSummary = SubtitleDownloadSummary.None;
        foreach (var sub in selected)
        {
            sub.OutputPath = string.Empty;
            sub.DownloadState = SubtitleDownloadState.NotStarted;
        }

        StatusMessage = $"Downloading {selected.Count} subtitle(s)...";
        IsDownloading = true;
        try
        {
            foreach (var sub in selected)
            {
                try
                {
                    sub.OutputPath = await _downloadService.DownloadAndSaveAsync(
                        sub.Descriptor, DestinationFolder);
                    sub.DownloadState = SubtitleDownloadState.Success;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Subtitle download failed for {Subtitle}", sub.Title);
                    sub.OutputPath = ex.Message;
                    sub.DownloadState = SubtitleDownloadState.Error;
                }
            }

            var succeeded = selected.Count(item => item.DownloadState == SubtitleDownloadState.Success);
            DownloadSummary = succeeded switch
            {
                0 => SubtitleDownloadSummary.Error,
                var count when count == selected.Count => SubtitleDownloadSummary.Success,
                _ => SubtitleDownloadSummary.Warning
            };
            StatusMessage = succeeded == selected.Count
                ? $"Downloaded {succeeded} subtitle(s) to {DestinationFolder}."
                : $"Downloaded {succeeded} of {selected.Count} subtitle(s); {selected.Count - succeeded} failed.";
        }
        finally
        {
            IsDownloading = false;
        }
    }

    private void Result_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SubtitleResultViewModel.IsSelected))
            NotifyDownloadStateChanged();
    }

    private void NotifyDownloadStateChanged()
    {
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(DownloadHint));
        DownloadSelectedCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>
/// Represents a subtitle search result in the panel.
/// </summary>
public partial class SubtitleResultViewModel : ViewModelBase
{
    /// <summary>Gets or sets the subtitle title or file name.</summary>
    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the subtitle language.</summary>
    [ObservableProperty]
    public partial string Language { get; set; } = string.Empty;

    /// <summary>Gets or sets the number of subtitle entries in this result.</summary>
    [ObservableProperty]
    public partial int SubtitleCount { get; set; }

    /// <summary>Gets or sets a value indicating whether this result is selected for download.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>Gets or sets the per-item download outcome.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateLabel))]
    public partial SubtitleDownloadState DownloadState { get; set; } =
        SubtitleDownloadState.NotStarted;

    /// <summary>Gets or sets the saved output path or error detail.</summary>
    [ObservableProperty]
    public partial string OutputPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the underlying subtitle descriptor from the provider.</summary>
    public SubtitleDescriptor Descriptor { get; set; } = null!;

    /// <summary>Gets the accessible name for selecting this result.</summary>
    public string SelectionAutomationName => $"Select {Title}, {Language}";

    /// <summary>Gets a visible label for the per-item download outcome.</summary>
    public string StateLabel => DownloadState switch
    {
        SubtitleDownloadState.Success => "Downloaded",
        SubtitleDownloadState.Error => "Error",
        _ => string.Empty
    };
}

/// <summary>Represents a subtitle row's latest download outcome.</summary>
public enum SubtitleDownloadState
{
    NotStarted,
    Success,
    Error
}

/// <summary>Represents the summary severity of the latest subtitle download batch.</summary>
public enum SubtitleDownloadSummary
{
    None,
    Success,
    Warning,
    Error
}
