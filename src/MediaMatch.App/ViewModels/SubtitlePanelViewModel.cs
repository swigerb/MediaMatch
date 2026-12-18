using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Application.Services;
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
    private readonly INavigationService? _navigationService;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;
    private readonly ILogger<SubtitlePanelViewModel> _logger;
    private Func<IReadOnlyList<string>>? _loadedFilesProvider;
    private CancellationTokenSource? _searchCancellation;
    private int _operationId;
    private bool _usesCustomDestination;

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

    /// <summary>Gets the current source video used for source-relative subtitle saving.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DestinationDisplayText))]
    [NotifyPropertyChangedFor(nameof(HasSourceVideo))]
    public partial string SourceVideoPath { get; private set; } = string.Empty;

    /// <summary>Gets the latest actionable subtitle provider failure.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchFailure))]
    [NotifyPropertyChangedFor(nameof(SearchFailureRequiresConfiguration))]
    [NotifyPropertyChangedFor(nameof(HasVisibleDownloadSummary))]
    public partial string SearchFailureMessage { get; private set; } = string.Empty;

    /// <summary>Gets whether the latest failure requires updating provider configuration.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchFailureRequiresConfiguration))]
    public partial bool SearchFailureIsAuthentication { get; private set; }

    /// <summary>Gets or sets whether a batch download is running.</summary>
    [ObservableProperty]
    public partial bool IsDownloading { get; set; }

    /// <summary>Gets or sets the latest download summary state.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadSummary))]
    [NotifyPropertyChangedFor(nameof(HasVisibleDownloadSummary))]
    public partial SubtitleDownloadSummary DownloadSummary { get; set; } =
        SubtitleDownloadSummary.None;

    /// <summary>Gets a value indicating whether a download summary should be shown.</summary>
    public bool HasDownloadSummary => DownloadSummary != SubtitleDownloadSummary.None;

    public bool HasVisibleDownloadSummary =>
        HasDownloadSummary && !HasSearchFailure;

    /// <summary>Gets the available language filter labels.</summary>
    public string[] LanguageOptions { get; } =
        ["All languages (all)", "English (en)", "Japanese (ja)", "German (de)",
            "French (fr)", "Spanish (es)", "Portuguese (pt)", "Korean (ko)", "Chinese (zh)"];

    private static readonly string[] LanguageCodes =
        ["all", "en", "ja", "de", "fr", "es", "pt", "ko", "zh"];

    /// <summary>Gets a value indicating whether any search results exist.</summary>
    public bool HasResults => Results.Count > 0;

    public bool HasSourceVideo => !string.IsNullOrWhiteSpace(SourceVideoPath);

    public bool HasSearchFailure => !string.IsNullOrWhiteSpace(SearchFailureMessage);

    public bool SearchFailureRequiresConfiguration =>
        HasSearchFailure && SearchFailureIsAuthentication;

    public string DestinationDisplayText =>
        _usesCustomDestination
            ? DestinationFolder
            : string.IsNullOrWhiteSpace(DestinationFolder)
                ? "Same folder as source video"
                : $"Same folder as source video ({DestinationFolder})";

    public string ShellStatusMessage =>
        NeedsLogin || string.IsNullOrWhiteSpace(StatusMessage)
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
                return "Drop a supported video or choose a custom folder, then select subtitles.";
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
        : this(subtitleProvider, null, null, null, logger)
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
        : this(subtitleProvider, downloadService, folderPicker, null, logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtitlePanelViewModel"/> class.
    /// </summary>
    public SubtitlePanelViewModel(
        ISubtitleProvider? subtitleProvider,
        ISubtitleDownloadService? downloadService,
        IFolderPickerService? folderPicker,
        INavigationService? navigationService,
        ILogger<SubtitlePanelViewModel>? logger,
        IProviderFailureDiagnostics? failureDiagnostics = null)
    {
        _subtitleProvider = subtitleProvider;
        _downloadService = downloadService;
        _folderPicker = folderPicker;
        _navigationService = navigationService;
        _failureDiagnostics = failureDiagnostics;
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

    partial void OnDestinationFolderChanged(string value)
    {
        OnPropertyChanged(nameof(DestinationDisplayText));
        NotifyDownloadStateChanged();
    }

    partial void OnIsDownloadingChanged(bool value) => NotifyDownloadStateChanged();

    partial void OnNeedsLoginChanged(bool value) =>
        OnPropertyChanged(nameof(ShellStatusMessage));

    /// <summary>Provides the files currently loaded in Rename.</summary>
    public void SetLoadedFilesProvider(Func<IReadOnlyList<string>> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _loadedFilesProvider = provider;
    }

    /// <summary>Notifies the panel that the loaded Rename files changed.</summary>
    public void NotifyLoadedFilesChanged() => UseLoadedFilesCommand.NotifyCanExecuteChanged();

    /// <summary>Loads supported videos dropped directly on the Subtitles panel.</summary>
    public async Task LoadDroppedVideosAsync(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var sourceVideos = paths
            .Where(path =>
                !string.IsNullOrWhiteSpace(path) &&
                File.Exists(path) &&
                MediaFileDiscovery.IsSupportedVideo(path))
            .Select(Path.GetFullPath)
            .Distinct(comparer)
            .ToArray();

        if (sourceVideos.Length == 0)
        {
            StatusMessage =
                "Drop a supported video file (for example .mkv, .mp4, or .avi).";
            return;
        }

        SetSourceVideos(sourceVideos);
        SearchQuery = Path.GetFileNameWithoutExtension(sourceVideos[0]);
        await SearchQueriesAsync(
            sourceVideos
                .Select(Path.GetFileNameWithoutExtension)
                .OfType<string>()
                .Where(query => !string.IsNullOrWhiteSpace(query))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            SearchMode.DroppedVideos);
    }

    /// <summary>Reports a native storage-item failure without exposing exception details.</summary>
    public void ReportDroppedItemsError(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        _logger.LogWarning(ex, "Subtitle source video drop failed");
        SetSearchFailure(
            "The dropped video could not be read. Try dropping it again.",
            isAuthentication: false);
        StatusMessage = SearchFailureMessage;
    }

    [RelayCommand]
    private void OpenSettings() => _navigationService?.NavigateTo("settings", "opensubtitles");

    [RelayCommand]
    private async Task FindAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchQuery)) return;

        await SearchQueriesAsync(new[] { SearchQuery }, SearchMode.Query);
    }

    [RelayCommand]
    private async Task UseLoadedFilesAsync()
    {
        var paths = GetLoadedFilePaths();
        if (paths.Count == 0)
        {
            StatusMessage = "Load files in Rename first.";
            return;
        }

        var queries = paths
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        SetSourceVideos(paths
            .Where(MediaFileDiscovery.IsSupportedVideo)
            .ToArray());
        await SearchQueriesAsync(queries, SearchMode.LoadedFiles);
    }

    private async Task SearchQueriesAsync(
        IReadOnlyList<string> queries,
        SearchMode mode)
    {
        if (_subtitleProvider is null || !_subtitleProvider.IsAvailable)
        {
            BeginOperation();
            NeedsLogin = true;
            SearchFailureMessage = string.Empty;
            SearchFailureIsAuthentication = false;
            StatusMessage = string.Empty;
            Results.Clear();
            return;
        }

        var operationId = BeginOperation();
        var cancellationToken = _searchCancellation!.Token;
        var operationScope = _failureDiagnostics?.BeginScope();
        NeedsLogin = false;
        SearchFailureMessage = string.Empty;
        SearchFailureIsAuthentication = false;
        IsSearching = true;
        Results.Clear();
        var language = LanguageCodes[Math.Clamp(
            SelectedLanguageIndex, 0, LanguageCodes.Length - 1)];
        StatusMessage = mode == SearchMode.LoadedFiles
            ? $"Searching {queries.Count} loaded file(s)..."
            : $"Searching for \"{queries[0]}\"...";

        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var query in queries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var subtitles = await _subtitleProvider.SearchAsync(
                    query,
                    language,
                    cancellationToken);
                if (!IsCurrentOperation(operationId, cancellationToken))
                    return;

                foreach (var sub in subtitles)
                {
                    if (!seen.Add(GetSubtitleKey(sub)))
                        continue;

                    Results.Add(new SubtitleResultViewModel
                    {
                        Title = sub.Name,
                        Language = sub.Language,
                        SubtitleCount = 1,
                        Descriptor = sub
                    });
                }
            }

            var failures = operationScope?.Failures ?? [];
            if (failures.Count > 0)
            {
                var failure = failures[0];
                SetSearchFailure(
                    failure.Message,
                    failure.Kind == ProviderFailureKind.Authentication);
                StatusMessage = failure.Message;
            }
            else
            {
                StatusMessage = $"{Results.Count} subtitle(s) found.";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Subtitle search failed for {Query}", SearchQuery);
            SetSearchFailure(
                "OpenSubtitles search could not be completed. Try again.",
                isAuthentication: false);
            StatusMessage = SearchFailureMessage;
        }
        finally
        {
            operationScope?.Dispose();
            if (operationId == _operationId)
                IsSearching = false;
        }
    }

    private IReadOnlyList<string> GetLoadedFilePaths()
    {
        if (_loadedFilesProvider is null)
            return Array.Empty<string>();

        try
        {
            return _loadedFilesProvider()
                .Where(File.Exists)
                .Distinct(
                    OperatingSystem.IsWindows()
                        ? StringComparer.OrdinalIgnoreCase
                        : StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Loaded Rename files could not be read for subtitle search");
            return Array.Empty<string>();
        }
    }

    private static string GetSubtitleKey(SubtitleDescriptor subtitle) =>
        !string.IsNullOrWhiteSpace(subtitle.Hash)
            ? $"hash:{subtitle.Hash}"
            : !string.IsNullOrWhiteSpace(subtitle.DownloadUrl)
                ? $"url:{subtitle.DownloadUrl}"
                : string.Join(
                    "|",
                    subtitle.ProviderName,
                    subtitle.Name,
                    subtitle.Language,
                    subtitle.FileName);

    private enum SearchMode
    {
        Query,
        LoadedFiles,
        DroppedVideos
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
                _usesCustomDestination = true;
                DestinationFolder = Path.GetFullPath(folder);
                StatusMessage = $"Subtitles will be saved to this custom folder: {DestinationFolder}.";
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
        SearchFailureMessage = string.Empty;
        SearchFailureIsAuthentication = false;
        foreach (var sub in selected)
        {
            sub.OutputPath = string.Empty;
            sub.DownloadState = SubtitleDownloadState.NotStarted;
        }

        StatusMessage = $"Downloading {selected.Count} subtitle(s)...";
        IsDownloading = true;
        using var failureScope = _failureDiagnostics?.BeginScope();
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
            StatusMessage = succeeded == selected.Count
                ? $"Downloaded {succeeded} subtitle(s) to {DestinationFolder}."
                : $"Downloaded {succeeded} of {selected.Count} subtitle(s); {selected.Count - succeeded} failed.";
            DownloadSummary = succeeded switch
            {
                0 => SubtitleDownloadSummary.Error,
                var count when count == selected.Count => SubtitleDownloadSummary.Success,
                _ => SubtitleDownloadSummary.Warning
            };
            var failure = failureScope?.Failures.FirstOrDefault();
            if (failure is not null)
            {
                SetSearchFailure(
                    failure.Message,
                    failure.Kind == ProviderFailureKind.Authentication);
            }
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

    private void SetSourceVideos(IReadOnlyList<string> paths)
    {
        SourceVideoPath = paths.FirstOrDefault() ?? string.Empty;
        if (!_usesCustomDestination)
            DestinationFolder = string.IsNullOrWhiteSpace(SourceVideoPath)
                ? string.Empty
                : Path.GetDirectoryName(SourceVideoPath) ?? string.Empty;
    }

    private int BeginOperation()
    {
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = new CancellationTokenSource();
        return Interlocked.Increment(ref _operationId);
    }

    private bool IsCurrentOperation(
        int operationId,
        CancellationToken cancellationToken) =>
        operationId == _operationId &&
        !cancellationToken.IsCancellationRequested;

    private void SetSearchFailure(
        string message,
        bool isAuthentication)
    {
        SearchFailureIsAuthentication = isAuthentication;
        SearchFailureMessage = message;
    }

    [RelayCommand]
    private void UseSourceFolder()
    {
        var sourceFolder = Path.GetDirectoryName(SourceVideoPath);
        if (string.IsNullOrWhiteSpace(sourceFolder))
            return;

        _usesCustomDestination = false;
        DestinationFolder = sourceFolder;
        StatusMessage = $"Subtitles will be saved beside the source video in {sourceFolder}.";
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
