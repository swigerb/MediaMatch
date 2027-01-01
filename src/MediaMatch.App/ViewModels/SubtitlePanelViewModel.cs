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
    private CancellationTokenSource? _operationCancellation;
    private IReadOnlyList<string> _sourceVideoPaths = [];
    private int _operationId;
    private bool _usesCustomDestination;
    private bool _settingDefaultDestination;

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
    [NotifyPropertyChangedFor(nameof(ShellStatusMessage))]
    public partial string StatusMessage { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the user needs to configure API credentials.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShellStatusMessage))]
    public partial bool NeedsLogin { get; set; }

    /// <summary>Gets or sets the explicitly selected destination folder.</summary>
    [ObservableProperty]
    public partial string DestinationFolder { get; set; } = string.Empty;

    /// <summary>Gets the current source video used for source-relative subtitle saving.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DestinationDisplayText))]
    [NotifyPropertyChangedFor(nameof(HasSourceVideo))]
    [NotifyCanExecuteChangedFor(nameof(UseSourceFolderCommand))]
    public partial string SourceVideoPath { get; private set; } = string.Empty;

    /// <summary>Gets the latest actionable subtitle provider failure.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchFailure))]
    [NotifyPropertyChangedFor(nameof(SearchFailureRequiresConfiguration))]
    [NotifyPropertyChangedFor(nameof(ShellStatusMessage))]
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
    public partial SubtitleDownloadSummary DownloadSummary { get; set; } =
        SubtitleDownloadSummary.None;

    /// <summary>Gets a value indicating whether a download summary should be shown.</summary>
    public bool HasDownloadSummary => DownloadSummary != SubtitleDownloadSummary.None;

    private static readonly string[] LanguageCodes =
        ["all", "en", "ja", "de", "fr", "es", "pt", "ko", "zh"];

    /// <summary>Gets the available language filter labels.</summary>
    public string[] LanguageOptions { get; } = LanguageCodes
        .Select(code => $"{LanguageName(code)} ({code})")
        .ToArray();

    private static string LanguageName(string code) => code switch
    {
        "all" => UiText.Get("PanelAllLanguages"),
        "en" => UiText.Get("PanelEnglish"),
        "ja" => UiText.Get("PanelJapanese"),
        "de" => UiText.Get("PanelGerman"),
        "fr" => UiText.Get("PanelFrench"),
        "es" => UiText.Get("PanelSpanish"),
        "pt" => UiText.Get("PanelPortuguese"),
        "ko" => UiText.Get("PanelKorean"),
        "zh" => UiText.Get("PanelChinese"),
        _ => code
    };

    /// <summary>Gets a value indicating whether any search results exist.</summary>
    public bool HasResults => Results.Count > 0;

    public bool HasSourceVideo => !string.IsNullOrWhiteSpace(SourceVideoPath);

    public bool HasSearchFailure => !string.IsNullOrWhiteSpace(SearchFailureMessage);

    public bool SearchFailureRequiresConfiguration =>
        HasSearchFailure && SearchFailureIsAuthentication;

    public string DestinationDisplayText
    {
        get
        {
            if (_usesCustomDestination)
                return DestinationFolder;

            if (Results.Any(result => string.IsNullOrWhiteSpace(result.SourceVideoPath)))
                return UiText.Get("PanelChooseCustomFolder");

            return UiText.Get("PanelSourceFolder");
        }
    }

    public string ShellStatusMessage =>
        NeedsLogin || HasSearchFailure
            ? string.Empty
            : string.IsNullOrWhiteSpace(StatusMessage)
                ? UiText.Get("PanelSearchSubtitles")
                : StatusMessage;

    public string ShellStatusMetrics =>
        UiText.Format("PanelResultsSelected", Results.Count, Results.Count(result => result.IsSelected));

    public bool ShellHasLoadedItems => Results.Count > 0;

    public bool ShellIsBusy => IsSearching || IsDownloading;

    /// <summary>Gets a value indicating whether download can start.</summary>
    public bool CanDownload =>
        _downloadService is not null &&
        !IsDownloading &&
        Results.Any(result => result.IsSelected) &&
        Results
            .Where(result => result.IsSelected)
            .All(result => TryGetDestinationFolder(result, out _));

    /// <summary>Explains why the download command is currently unavailable.</summary>
    public string DownloadHint
    {
        get
        {
            if (_downloadService is null)
                return UiText.Get("PanelDownloadsUnavailable");
            if (IsDownloading)
                return UiText.Get("PanelWaitForDownload");
            if (Results
                .Where(result => result.IsSelected)
                .Any(result => !TryGetDestinationFolder(result, out _)))
                return UiText.Get("PanelDropOrChoose");
            if (!Results.Any(result => result.IsSelected))
                return UiText.Get("PanelSelectSubtitle");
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
            OnPropertyChanged(nameof(DestinationDisplayText));
            NotifyDownloadStateChanged();
        };
    }

    partial void OnDestinationFolderChanged(string value)
    {
        if (!_settingDefaultDestination &&
            !string.IsNullOrWhiteSpace(value) &&
            _sourceVideoPaths.Count == 0)
        {
            _usesCustomDestination = true;
        }
        OnPropertyChanged(nameof(DestinationDisplayText));
        NotifyDownloadStateChanged();
    }

    partial void OnIsDownloadingChanged(bool value) => NotifyDownloadStateChanged();

    /// <summary>Provides the files currently loaded in Rename.</summary>
    public void SetLoadedFilesProvider(Func<IReadOnlyList<string>> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _loadedFilesProvider = provider;
        NotifyLoadedFilesChanged();
    }

    /// <summary>
    /// Shows the missing-key guidance before the first search and removes it once a key is saved.
    /// </summary>
    public void RefreshProviderAvailability() =>
        NeedsLogin = _subtitleProvider is not { IsAvailable: true };

    /// <summary>Notifies the panel that the loaded Rename files changed.</summary>
    public void NotifyLoadedFilesChanged() => UseLoadedFilesCommand.NotifyCanExecuteChanged();

    // Enabled only when Rename holds a supported video, so the button never answers with
    // guidance that a screen reader would not hear. Existence is checked when it runs.
    private bool CanUseLoadedFiles()
    {
        if (_loadedFilesProvider is null)
            return false;

        try
        {
            return _loadedFilesProvider().Any(MediaFileDiscovery.IsSupportedVideo);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Loaded Rename files could not be read for subtitle search");
            return false;
        }
    }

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
                UiText.Get("PanelDropSupportedVideo");
            return;
        }

        SetSourceVideos(sourceVideos);
        SearchQuery = Path.GetFileNameWithoutExtension(sourceVideos[0]);
        await SearchQueriesAsync(
            sourceVideos
                .Select(path => new SubtitleSearchRequest(
                    Path.GetFileNameWithoutExtension(path),
                    path))
                .ToArray());
    }

    /// <summary>Reports a native storage-item failure without exposing exception details.</summary>
    public void ReportDroppedItemsError(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        _logger.LogWarning(ex, "Subtitle source video drop failed");
        BeginOperation();
        IsSearching = false;
        IsDownloading = false;
        DownloadSummary = SubtitleDownloadSummary.None;
        SetSearchFailure(
            UiText.Get("PanelDroppedVideoError"),
            isAuthentication: false);
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void OpenSettings() => _navigationService?.NavigateTo("settings", "opensubtitles");

    [RelayCommand]
    private async Task FindAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchQuery)) return;

        SetSourceVideos(_sourceVideoPaths);
        var sourceVideo = _sourceVideoPaths.Count == 1 ? _sourceVideoPaths[0] : null;
        await SearchQueriesAsync(
            new[]
            {
                // An edited query may be for another title, so it searches by name only.
                new SubtitleSearchRequest(
                    SearchQuery,
                    sourceVideo,
                    MatchFile: SearchQuery == Path.GetFileNameWithoutExtension(sourceVideo))
            });
    }

    [RelayCommand(CanExecute = nameof(CanUseLoadedFiles))]
    private async Task UseLoadedFilesAsync()
    {
        var paths = GetLoadedFilePaths();
        if (paths.Count == 0)
        {
            StatusMessage = UiText.Get("PanelLoadRenameFiles");
            return;
        }

        var sourceVideos = paths
            .Where(MediaFileDiscovery.IsSupportedVideo)
            .ToArray();
        if (sourceVideos.Length == 0)
        {
            StatusMessage = UiText.Get("PanelLoadRenameVideo");
            return;
        }

        SetSourceVideos(sourceVideos);
        await SearchQueriesAsync(
            sourceVideos
                .Select(path => new SubtitleSearchRequest(
                    Path.GetFileNameWithoutExtension(path),
                    path))
                .ToArray());
    }

    // Always available, so a focused Cancel is not disabled while the search winds down.
    // With no search running it does nothing.
    [RelayCommand]
    private void CancelSearch()
    {
        if (!IsSearching)
            return;

        // A new operation cancels the running search's requests, and it adds nothing afterward.
        BeginOperation();
        IsSearching = false;
        StatusMessage = UiText.Format("PanelSearchCancelled", Results.Count);
    }

    private static string FormatSearchProgress(
        IReadOnlyList<SubtitleSearchRequest> requests,
        int searched)
    {
        var progress = requests.Count == 1
            ? UiText.Format("PanelSearching", requests[0].Query)
            : UiText.Format(
                "PanelSearchingFileProgress",
                Math.Min(searched + 1, requests.Count),
                requests.Count);
        return $"{progress} {UiText.Get("PanelSearchCancelHint")}";
    }

    private async Task SearchQueriesAsync(
        IReadOnlyList<SubtitleSearchRequest> requests)
    {
        var operationId = BeginOperation();
        var cancellationToken = _operationCancellation!.Token;
        ResetOperationFeedback();

        if (_subtitleProvider is null || !_subtitleProvider.IsAvailable)
        {
            NeedsLogin = true;
            Results.Clear();
            StatusMessage = string.Empty;
            IsSearching = false;
            IsDownloading = false;
            return;
        }

        var operationScope = _failureDiagnostics?.BeginScope();
        NeedsLogin = false;
        IsSearching = true;
        IsDownloading = false;
        Results.Clear();
        var language = LanguageCodes[Math.Clamp(
            SelectedLanguageIndex, 0, LanguageCodes.Length - 1)];
        StatusMessage = FormatSearchProgress(requests, searched: 0);

        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var searched = 0;
            foreach (var queryGroup in requests.GroupBy(
                         request => request.Query,
                         StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                StatusMessage = FormatSearchProgress(requests, searched);
                var exactMatches = new List<IReadOnlyList<SubtitleDescriptor>>();
                foreach (var request in queryGroup)
                {
                    exactMatches.Add(request is { MatchFile: true, SourceVideoPath: { } videoPath }
                        ? await SubtitleSearch.FindExactAsync(
                            _subtitleProvider, videoPath, language, cancellationToken)
                        : []);
                    searched++;
                }

                var subtitles = await _subtitleProvider.SearchAsync(
                    queryGroup.Key,
                    language,
                    cancellationToken);
                if (!IsCurrentOperation(operationId, cancellationToken))
                    return;

                foreach (var (request, exact) in queryGroup.Zip(exactMatches))
                {
                    foreach (var sub in SubtitleSearch.Combine(exact, subtitles))
                    {
                        var resultKey = string.Join(
                            "|",
                            request.SourceVideoPath,
                            GetSubtitleKey(sub));
                        if (!seen.Add(resultKey))
                            continue;

                        Results.Add(new SubtitleResultViewModel
                        {
                            Title = sub.Name,
                            Language = sub.Language,
                            SubtitleCount = 1,
                            Descriptor = sub,
                            SourceVideoPath = request.SourceVideoPath ?? string.Empty
                        });
                    }
                }
            }

            var failures = operationScope?.Failures ?? [];
            if (failures.Count > 0)
            {
                if (!IsCurrentOperation(operationId, cancellationToken))
                    return;

                var failure = failures[0];
                SetSearchFailure(
                    FormatProviderFailure(failure),
                    failure.Kind == ProviderFailureKind.Authentication);
                StatusMessage = string.Empty;
            }
            else
            {
                StatusMessage = UiText.Format("PanelSubtitlesFound", Results.Count);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!IsCurrentOperation(operationId, cancellationToken))
                return;

            _logger.LogError(ex, "Subtitle search failed for {Query}", SearchQuery);
            SetSearchFailure(
                UiText.Get("PanelOpenSubtitlesError"),
                isAuthentication: false);
            StatusMessage = string.Empty;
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
                StatusMessage = UiText.Format("PanelSubtitlesCustomFolder", DestinationFolder);
                DownloadSummary = SubtitleDownloadSummary.None;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Subtitle destination selection failed");
            StatusMessage = UiText.Get("PanelDestinationPickerError");
        }
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadSelectedAsync()
    {
        if (_downloadService is null) return;

        var selected = Results
            .Where(result => result.IsSelected)
            .ToList();
        if (selected.Count == 0)
        {
            StatusMessage = UiText.Get("PanelNoSubtitlesSelected");
            return;
        }

        var batch = selected
            .Select(result => new SubtitleDownloadRequest(
                result.Descriptor,
                TryGetDestinationFolder(result, out var destination)
                    ? destination
                    : string.Empty))
            .ToArray();
        if (batch.Any(item => string.IsNullOrWhiteSpace(item.DestinationFolder)))
        {
            StatusMessage = UiText.Get("PanelChooseDestinations");
            return;
        }

        var operationId = BeginOperation();
        var cancellationToken = _operationCancellation!.Token;
        ResetOperationFeedback();
        foreach (var sub in selected)
        {
            sub.OutputPath = string.Empty;
            sub.DownloadState = SubtitleDownloadState.NotStarted;
        }

        StatusMessage = UiText.Format("PanelDownloadingSubtitles", selected.Count);
        IsSearching = false;
        IsDownloading = true;
        using var failureScope = _failureDiagnostics?.BeginScope();
        try
        {
            await foreach (var item in SubtitleDownloadBatch.DownloadAsync(_downloadService, batch, cancellationToken))
            {
                if (!IsCurrentOperation(operationId, cancellationToken))
                    return;
                var sub = selected[item.Index];
                if (item.OutputPath is not null)
                {
                    sub.OutputPath = item.OutputPath;
                    sub.DownloadState = SubtitleDownloadState.Success;
                }
                else
                {
                    _logger.LogWarning(item.Error, "Subtitle download failed for {Subtitle}", sub.Title);
                    sub.OutputPath = UiText.Get("PanelDownloadError");
                    sub.DownloadState = SubtitleDownloadState.Error;
                }
            }

            if (!IsCurrentOperation(operationId, cancellationToken))
                return;

            var succeeded = selected.Count(item => item.DownloadState == SubtitleDownloadState.Success);
            var failure = failureScope?.Failures.FirstOrDefault();
            if (failure is not null)
            {
                SetSearchFailure(
                    FormatProviderFailure(failure),
                    failure.Kind == ProviderFailureKind.Authentication);
            }
            else if (succeeded < selected.Count)
            {
                SetSearchFailure(
                    UiText.Format("PanelDownloadsIncomplete", succeeded, selected.Count),
                    isAuthentication: false);
            }

            StatusMessage = HasSearchFailure
                ? string.Empty
                : AppendDownloadQuota(FormatDownloadSuccess(batch, succeeded));
            DownloadSummary = succeeded switch
            {
                0 => SubtitleDownloadSummary.Error,
                var count when count == selected.Count => SubtitleDownloadSummary.Success,
                _ => SubtitleDownloadSummary.Warning
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            if (operationId == _operationId)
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
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        _sourceVideoPaths = paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(comparer)
            .ToArray();
        SourceVideoPath = _sourceVideoPaths.FirstOrDefault() ?? string.Empty;
        OnPropertyChanged(nameof(DestinationDisplayText));
        if (!_usesCustomDestination)
            SetDefaultDestination();
        else
            NotifyDownloadStateChanged();
    }

    private int BeginOperation()
    {
        _operationCancellation?.Cancel();
        _operationCancellation?.Dispose();
        _operationCancellation = new CancellationTokenSource();
        return Interlocked.Increment(ref _operationId);
    }

    private bool IsCurrentOperation(
        int operationId,
        CancellationToken cancellationToken) =>
        operationId == _operationId &&
        !cancellationToken.IsCancellationRequested;

    private static string FormatProviderFailure(ProviderFailure failure) => failure.Kind switch
    {
        ProviderFailureKind.Authentication when failure.HttpStatusCode is { } code && failure.ConfigurationKey is not null =>
            UiText.Format("PanelProviderAuthentication", failure.ProviderName, (int)code, failure.ConfigurationKey),
        ProviderFailureKind.Throttled => UiText.Format("PanelProviderThrottled", failure.ProviderName),
        ProviderFailureKind.QuotaExceeded => UiText.Format("PanelProviderDailyLimit", failure.ProviderName),
        ProviderFailureKind.ReplyTooLarge => UiText.Format("PanelProviderReplyTooLarge", failure.ProviderName),
        ProviderFailureKind.ServerError when failure.HttpStatusCode is { } code =>
            UiText.Format("PanelProviderServerError", failure.ProviderName, (int)code),
        ProviderFailureKind.RequestError when failure.HttpStatusCode is { } code =>
            UiText.Format("PanelProviderRequestError", failure.ProviderName, (int)code),
        ProviderFailureKind.RequestError => UiText.Format("PanelProviderConnectionError", failure.ProviderName),
        ProviderFailureKind.NotConfigured => UiText.Format("PanelProviderNotConfigured", failure.ProviderName),
        ProviderFailureKind.Unavailable => UiText.Format("PanelProviderUnavailable", failure.ProviderName),
        _ => failure.Message
    };

    private void SetSearchFailure(
        string message,
        bool isAuthentication)
    {
        NeedsLogin = false;
        SearchFailureIsAuthentication = isAuthentication;
        SearchFailureMessage = message;
    }

    [RelayCommand(CanExecute = nameof(HasSourceVideo))]
    private void UseSourceFolder()
    {
        if (_sourceVideoPaths.Count == 0)
            return;

        _usesCustomDestination = false;
        SetDefaultDestination();
        DownloadSummary = SubtitleDownloadSummary.None;
        var folders = GetSourceFolders();
        StatusMessage = folders.Count == 1
            ? UiText.Format("PanelSubtitlesSourceFolder", folders[0])
            : UiText.Format("PanelSubtitlesSourceFolders", folders.Count);
    }

    private void NotifyDownloadStateChanged()
    {
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(DownloadHint));
        DownloadSelectedCommand.NotifyCanExecuteChanged();
    }

    private void ResetOperationFeedback()
    {
        NeedsLogin = false;
        SearchFailureMessage = string.Empty;
        SearchFailureIsAuthentication = false;
        DownloadSummary = SubtitleDownloadSummary.None;
    }

    private bool TryGetDestinationFolder(
        SubtitleResultViewModel result,
        out string destinationFolder)
    {
        if (_usesCustomDestination)
        {
            destinationFolder = DestinationFolder;
            return !string.IsNullOrWhiteSpace(destinationFolder);
        }

        if (!string.IsNullOrWhiteSpace(result.SourceVideoPath))
        {
            destinationFolder = Path.GetDirectoryName(result.SourceVideoPath) ?? string.Empty;
            return !string.IsNullOrWhiteSpace(destinationFolder);
        }

        destinationFolder = DestinationFolder;
        return !string.IsNullOrWhiteSpace(destinationFolder);
    }

    private IReadOnlyList<string> GetSourceFolders()
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        return _sourceVideoPaths
            .Select(Path.GetDirectoryName)
            .OfType<string>()
            .Distinct(comparer)
            .ToArray();
    }

    private void SetDefaultDestination()
    {
        var sourceFolders = GetSourceFolders();
        _settingDefaultDestination = true;
        try
        {
            DestinationFolder = sourceFolders.Count == 1
                ? sourceFolders[0]
                : string.Empty;
        }
        finally
        {
            _settingDefaultDestination = false;
        }
        NotifyDownloadStateChanged();
    }

    private string AppendDownloadQuota(string message) =>
        _subtitleProvider is ISubtitleDownloadQuotaSource { LastDownloadQuota: { } quota }
            ? $"{message} {UiText.Format("PanelDownloadsRemaining", _subtitleProvider.Name, quota.Remaining)}"
            : message;

    private static string FormatDownloadSuccess(
        IReadOnlyList<SubtitleDownloadRequest> batch,
        int succeeded)
    {
        var destinationFolders = batch
            .Select(item => item.DestinationFolder)
            .Distinct(
                OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal)
            .ToArray();
        return destinationFolders.Length == 1
            ? UiText.Format("PanelDownloadedToFolder", succeeded, destinationFolders[0])
            : UiText.Format("PanelDownloadedToFolders", succeeded);
    }

    private sealed record SubtitleSearchRequest(
        string Query,
        string? SourceVideoPath,
        bool MatchFile = true);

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
    [NotifyPropertyChangedFor(nameof(HasStateLabel))]
    public partial SubtitleDownloadState DownloadState { get; set; } =
        SubtitleDownloadState.NotStarted;

    /// <summary>Gets or sets the saved output path or error detail.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutputPath))]
    public partial string OutputPath { get; set; } = string.Empty;

    /// <summary>Gets whether there is a saved path or error to show, so an empty line takes no space.</summary>
    public bool HasOutputPath => !string.IsNullOrWhiteSpace(OutputPath);

    /// <summary>Gets or sets the underlying subtitle descriptor from the provider.</summary>
    public SubtitleDescriptor Descriptor { get; set; } = null!;

    /// <summary>Gets or sets the source video associated with this search result.</summary>
    public string SourceVideoPath { get; init; } = string.Empty;

    /// <summary>Gets whether the subtitle was made for the source video file itself.</summary>
    public bool IsExactMatch => Descriptor is { IsExactMatch: true };

    /// <summary>Gets the accessible name for selecting this result.</summary>
    public string SelectionAutomationName
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(SourceVideoPath)
                ? UiText.Format("PanelSelectSubtitleName", Title, Language)
                : UiText.Format("PanelSelectSourceSubtitleName", Title, Language, SourceVideoPath);
            return IsExactMatch ? $"{name}. {UiText.Get("PanelExactMatch")}" : name;
        }
    }

    /// <summary>Gets the visible source-video association for this result.</summary>
    public string SourceLabel =>
        string.IsNullOrWhiteSpace(SourceVideoPath)
            ? string.Empty
            : UiText.Format("PanelSourceVideo", SourceVideoPath);

    /// <summary>Gets whether the result came from a source video, so a name search shows no empty line.</summary>
    public bool HasSourceLabel => !string.IsNullOrWhiteSpace(SourceVideoPath);

    /// <summary>Gets a visible label for the per-item download outcome.</summary>
    public string StateLabel => DownloadState switch
    {
        SubtitleDownloadState.Success => UiText.Get("PanelDownloaded"),
        SubtitleDownloadState.Error => UiText.Get("PanelError"),
        _ => string.Empty
    };

    /// <summary>Gets whether a download outcome is shown under the language.</summary>
    public bool HasStateLabel => DownloadState != SubtitleDownloadState.NotStarted;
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
