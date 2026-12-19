using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Core.Enums;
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
public partial class FilterPanelViewModel : ViewModelBase, IHomePanelStatusProvider
{
    private const string MissingValue = "\u2014";
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private static readonly Regex PartNumberRegex = new(
        @"(?:^|[ ._-])(part|pt|cd|disc|disk)[ ._-]*(?<part>\d+)(?:[ ._-]*of[ ._-]*(?<total>\d+))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ArchiveVolumeRegex = new(
        @"\.(?:r|z)?(?<part>\d{2,3})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly IMediaAnalysisService? _analysisService;
    private readonly ILogger<FilterPanelViewModel> _logger;
    private readonly Dictionary<string, Task<MediaAnalysisResult>> _analysisTasks =
        new(PathComparer);
    private int _selectionVersion;
    private int _fileSetVersion;
    private int _pendingAnalysisCount;
    private MediaAnalysisResult? _selectedAnalysis;

    /// <summary>Gets all files loaded for filtering and analysis.</summary>
    public ObservableCollection<FilterFileItemViewModel> Files { get; } = [];

    /// <summary>Gets the files that satisfy the active search and media-type filters.</summary>
    public ObservableCollection<FilterFileItemViewModel> FilteredFiles { get; } = [];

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

    /// <summary>Gets or sets the current filename or folder search text.</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>Gets or sets whether movie files are included by the active type filter.</summary>
    [ObservableProperty]
    public partial bool IncludeMovies { get; set; }

    /// <summary>Gets or sets whether TV series files are included by the active type filter.</summary>
    [ObservableProperty]
    public partial bool IncludeTvSeries { get; set; }

    /// <summary>Gets or sets whether anime files are included by the active type filter.</summary>
    [ObservableProperty]
    public partial bool IncludeAnime { get; set; }

    /// <summary>Gets or sets whether music files are included by the active type filter.</summary>
    [ObservableProperty]
    public partial bool IncludeMusic { get; set; }

    /// <summary>Gets or sets whether subtitle files are included by the active type filter.</summary>
    [ObservableProperty]
    public partial bool IncludeSubtitles { get; set; }

    /// <summary>Gets or sets whether unidentified files are included by the active type filter.</summary>
    [ObservableProperty]
    public partial bool IncludeUnknown { get; set; }

    /// <summary>Gets or sets the status message displayed in the panel.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    /// <summary>Gets or sets the explanatory message for the selected detail view.</summary>
    [ObservableProperty]
    public partial string DetailMessage { get; set; } = "Select a file to view details.";

    /// <summary>Gets the available tab labels for the detail view.</summary>
    public string[] TabOptions { get; } = ["Archives", "Types", "Parts", "Attributes", "Parsed Filename"];

    private Dictionary<MediaType, int> _counts = [];
    public string MoviesLabel => $"Movies ({_counts.GetValueOrDefault(MediaType.Movie)})";
    public string TvSeriesLabel => $"TV series ({_counts.GetValueOrDefault(MediaType.TvSeries)})";
    public string AnimeLabel => $"Anime ({_counts.GetValueOrDefault(MediaType.Anime)})";
    public string MusicLabel => $"Music ({_counts.GetValueOrDefault(MediaType.Music)})";
    public string SubtitlesLabel => $"Subtitles ({_counts.GetValueOrDefault(MediaType.Subtitle)})";
    public string UnknownLabel => $"Unknown ({_counts.GetValueOrDefault(MediaType.Unknown)})";

    /// <summary>Gets a value indicating whether any files are loaded.</summary>
    public bool HasFiles => Files.Count > 0;

    /// <summary>Gets a value indicating whether the current filters contain a file.</summary>
    public bool HasFilteredFiles => FilteredFiles.Count > 0;

    /// <summary>Gets the summary shown above the Filter file list.</summary>
    public string FileListSummary => Files.Count == 0
        ? "No files loaded"
        : $"{FilteredFiles.Count} of {Files.Count} files";

    public string ShellStatusMessage =>
        string.IsNullOrWhiteSpace(StatusMessage)
            ? Files.Count == 0
                ? "Load files to inspect and filter them."
                : DetailMessage
            : StatusMessage;

    public string ShellStatusMetrics
    {
        get
        {
            var tab = SelectedTabIndex >= 0 && SelectedTabIndex < TabOptions.Length
                ? TabOptions[SelectedTabIndex]
                : TabOptions[0];
            return $"{FileListSummary} | {tab}";
        }
    }

    public bool ShellIsBusy => _pendingAnalysisCount > 0;

    public bool ShellHasLoadedItems => Files.Count > 0;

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
    }

    /// <summary>Adds existing files to the Filter panel without duplicating paths.</summary>
    /// <param name="filePaths">The paths to add.</param>
    /// <returns>The number of files newly loaded.</returns>
    public int AddFiles(IEnumerable<string> filePaths)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var existingPaths = Files
            .Select(file => file.FilePath)
            .ToHashSet(PathComparer);
        var added = new List<FilterFileItemViewModel>();
        foreach (var path in filePaths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;

            var fileInfo = new FileInfo(path);
            if (!fileInfo.Exists || !existingPaths.Add(fileInfo.FullName))
                continue;

            var item = new FilterFileItemViewModel
            {
                FileName = fileInfo.Name,
                FilePath = fileInfo.FullName,
                FolderName = fileInfo.Directory?.Name ?? string.Empty,
                MediaType = InferBasicMediaType(fileInfo.Extension)
            };
            Files.Add(item);
            added.Add(item);
        }

        if (added.Count > 0)
        {
            var fileSetVersion = _fileSetVersion;
            foreach (var item in added)
                _ = AnalyzeLoadedFileAsync(item, fileSetVersion);
        }

        RefreshFilteredFiles();
        OnPropertyChanged(nameof(HasFiles));
        return added.Count;
    }

    /// <summary>Loads the files already present in Rename without mutating that collection.</summary>
    /// <param name="renameFilePaths">The current Rename file paths.</param>
    /// <returns>The number of files newly loaded.</returns>
    public int UseLoadedRenameFiles(IEnumerable<string> renameFilePaths)
    {
        var added = AddFiles(renameFilePaths);
        StatusMessage = added == 0
            ? "No new Rename files were available."
            : $"Loaded {added} file{(added == 1 ? string.Empty : "s")} from Rename.";
        return added;
    }

    /// <summary>Gets a stable snapshot of the paths currently visible in Filter.</summary>
    public IReadOnlyList<string> GetFilteredFilePaths() =>
        FilteredFiles.Select(file => file.FilePath).ToArray();

    partial void OnSelectedFileChanged(FilterFileItemViewModel? value)
    {
        var selectionVersion = ++_selectionVersion;
        _selectedAnalysis = null;
        MediaInfoEntries.Clear();
        StatusMessage = string.Empty;
        RefreshSelectedDetails();

        if (value is not null)
            _ = AnalyzeSelectedFileAsync(value.FilePath, selectionVersion);
    }

    partial void OnSelectedTabIndexChanged(int value) => RefreshSelectedDetails();
    partial void OnSearchTextChanged(string value) => RefreshFilteredFiles();
    partial void OnIncludeMoviesChanged(bool value) => RefreshFilteredFiles();
    partial void OnIncludeTvSeriesChanged(bool value) => RefreshFilteredFiles();
    partial void OnIncludeAnimeChanged(bool value) => RefreshFilteredFiles();
    partial void OnIncludeMusicChanged(bool value) => RefreshFilteredFiles();
    partial void OnIncludeSubtitlesChanged(bool value) => RefreshFilteredFiles();
    partial void OnIncludeUnknownChanged(bool value) => RefreshFilteredFiles();

    private void RefreshFilteredFiles()
    {
        // Count before applying the chips so unselected categories remain discoverable.
        var searchResults = Files.Where(MatchesSearch).ToArray();
        _counts = searchResults.CountBy(file => file.MediaType).ToDictionary();
        OnPropertyChanged(nameof(MoviesLabel));
        OnPropertyChanged(nameof(TvSeriesLabel));
        OnPropertyChanged(nameof(AnimeLabel));
        OnPropertyChanged(nameof(MusicLabel));
        OnPropertyChanged(nameof(SubtitlesLabel));
        OnPropertyChanged(nameof(UnknownLabel));
        var matchingFiles = searchResults.Where(MatchesMediaType).ToArray();

        for (var index = FilteredFiles.Count - 1; index >= 0; index--)
        {
            if (!matchingFiles.Contains(FilteredFiles[index]))
                FilteredFiles.RemoveAt(index);
        }

        for (var index = 0; index < matchingFiles.Length; index++)
        {
            var expected = matchingFiles[index];
            if (index < FilteredFiles.Count && ReferenceEquals(FilteredFiles[index], expected))
                continue;

            var currentIndex = FilteredFiles.IndexOf(expected);
            if (currentIndex >= 0)
                FilteredFiles.Move(currentIndex, index);
            else
                FilteredFiles.Insert(index, expected);
        }

        if (SelectedFile is not null &&
            !matchingFiles.Contains(SelectedFile))
        {
            SelectedFile = null;
        }

        OnPropertyChanged(nameof(HasFilteredFiles));
        OnPropertyChanged(nameof(FileListSummary));
    }

    private bool MatchesSearch(FilterFileItemViewModel file)
    {
        if (string.IsNullOrWhiteSpace(SearchText))
            return true;

        return file.FileName.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
            || file.FolderName.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
            || file.FilePath.Contains(SearchText, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesMediaType(FilterFileItemViewModel file)
    {
        var hasTypeFilter = IncludeMovies
            || IncludeTvSeries
            || IncludeAnime
            || IncludeMusic
            || IncludeSubtitles
            || IncludeUnknown;
        if (!hasTypeFilter)
            return true;

        return file.MediaType switch
        {
            MediaType.Movie => IncludeMovies,
            MediaType.TvSeries => IncludeTvSeries,
            MediaType.Anime => IncludeAnime,
            MediaType.Music => IncludeMusic,
            MediaType.Subtitle => IncludeSubtitles,
            _ => IncludeUnknown
        };
    }

    private void RefreshSelectedDetails()
    {
        DetailEntries.Clear();
        var selectedFile = SelectedFile;
        if (selectedFile is null)
        {
            DetailMessage = "Select a file to view details.";
            PopulateUnavailableMediaInfo();
            return;
        }

        switch (SelectedTabIndex)
        {
            case 0:
                PopulateArchiveDetails(selectedFile);
                break;
            case 1:
                PopulateTypeDetails(selectedFile);
                break;
            case 2:
                PopulatePartDetails(selectedFile);
                break;
            case 3:
                PopulateFileAttributes(selectedFile);
                break;
            case 4:
                DetailMessage = string.Empty;
                PopulateMediaInfo(selectedFile);
                break;
            default:
                DetailMessage = "This detail view is unavailable.";
                break;
        }
    }

    private void PopulateArchiveDetails(FilterFileItemViewModel selectedFile)
    {
        var archiveType = GetArchiveType(selectedFile.FilePath);
        var fileInfo = new FileInfo(selectedFile.FilePath);
        AddFileIdentityEntries(selectedFile);
        DetailEntries.Add(new MediaInfoEntry(
            "Archive",
            archiveType ?? "Not an archive file"));
        DetailEntries.Add(new MediaInfoEntry(
            "Size",
            fileInfo.Exists ? FormatFileSize(fileInfo.Length) : "Unavailable"));
        DetailEntries.Add(new MediaInfoEntry(
            "Contents",
            archiveType is null ? "Not applicable" : "Not inspected; archives are never extracted"));
        DetailMessage = archiveType is null
            ? "Archive status is based on the file type and disk metadata."
            : "Archive contents are intentionally not extracted.";
    }

    private void PopulateTypeDetails(FilterFileItemViewModel selectedFile)
    {
        AddFileIdentityEntries(selectedFile);
        DetailEntries.Add(new MediaInfoEntry(
            "File type",
            GetFriendlyFileType(selectedFile.FilePath)));
        DetailEntries.Add(new MediaInfoEntry(
            "Media type",
            _selectedAnalysis is null
                ? selectedFile.MediaTypeLabel
                : FormatMediaType(_selectedAnalysis.MediaType)));
        DetailEntries.Add(new MediaInfoEntry(
            "Size",
            GetFileSize(selectedFile.FilePath)));
        DetailMessage = _selectedAnalysis is null && _analysisService is not null
            ? "Media type analysis is in progress."
            : string.Empty;
    }

    private void PopulatePartDetails(FilterFileItemViewModel selectedFile)
    {
        AddFileIdentityEntries(selectedFile);
        if (!TryGetPartInfo(selectedFile.FilePath, out var partInfo))
        {
            DetailEntries.Add(new MediaInfoEntry("Multipart", "No"));
            DetailEntries.Add(new MediaInfoEntry("Reason", "No part marker was found in the filename."));
            DetailMessage = "This is not identified as part of a multipart set.";
            return;
        }

        DetailEntries.Add(new MediaInfoEntry("Multipart", "Yes"));
        DetailEntries.Add(new MediaInfoEntry("Part", partInfo.Number.ToString()));
        DetailEntries.Add(new MediaInfoEntry(
            "Total parts",
            partInfo.Total?.ToString() ?? MissingValue));
        DetailEntries.Add(new MediaInfoEntry("Part marker", partInfo.Marker));
        DetailMessage = "Part information is read from the filename and neighboring files.";
    }

    private void PopulateFileAttributes(FilterFileItemViewModel selectedFile)
    {
        AddFileIdentityEntries(selectedFile);
        DetailEntries.Add(new MediaInfoEntry("Folder", selectedFile.FolderName));
        DetailEntries.Add(new MediaInfoEntry("Path", selectedFile.FilePath));

        var fileInfo = new FileInfo(selectedFile.FilePath);
        if (!fileInfo.Exists)
        {
            DetailEntries.Add(new MediaInfoEntry("Status", "Unavailable"));
            DetailMessage = "The selected file is no longer available on disk.";
            return;
        }

        DetailEntries.Add(new MediaInfoEntry("Size", FormatFileSize(fileInfo.Length)));
        DetailEntries.Add(new MediaInfoEntry(
            "Modified",
            fileInfo.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")));
        DetailEntries.Add(new MediaInfoEntry(
            "Attributes",
            FormatFileAttributes(fileInfo.Attributes)));
        DetailMessage = string.Empty;
    }

    private void AddFileIdentityEntries(FilterFileItemViewModel selectedFile) =>
        DetailEntries.Add(new MediaInfoEntry("File", selectedFile.FileName));

    private void PopulateMediaInfo(FilterFileItemViewModel selectedFile)
    {
        MediaInfoEntries.Clear();
        MediaInfoEntries.Add(new MediaInfoEntry("File", selectedFile.FileName));
        if (_selectedAnalysis is null)
        {
            MediaInfoEntries.Add(new MediaInfoEntry(
                "Analysis",
                _analysisService is null ? "Unavailable" : "Analyzing"));
            return;
        }

        MediaInfoEntries.Add(new MediaInfoEntry(
            "Media type",
            FormatMediaType(_selectedAnalysis.MediaType)));
        MediaInfoEntries.Add(new MediaInfoEntry(
            "Quality",
            FormatVideoQuality(_selectedAnalysis.VideoQuality)));
        MediaInfoEntries.Add(new MediaInfoEntry(
            "Year",
            _selectedAnalysis.Year?.ToString() ?? MissingValue));
        MediaInfoEntries.Add(new MediaInfoEntry(
            "Release group",
            DisplayOrDash(_selectedAnalysis.ReleaseGroup)));
        MediaInfoEntries.Add(new MediaInfoEntry(
            "Source",
            DisplayOrDash(_selectedAnalysis.VideoSource)));
        MediaInfoEntries.Add(new MediaInfoEntry(
            "Clean title",
            DisplayOrDash(_selectedAnalysis.CleanTitle)));
    }

    private void PopulateUnavailableMediaInfo()
    {
        MediaInfoEntries.Clear();
    }

    [RelayCommand]
    private Task LoadMediaInfoAsync(string filePath) =>
        AnalyzeSelectedFileAsync(filePath, ++_selectionVersion);

    private async Task AnalyzeLoadedFileAsync(
        FilterFileItemViewModel file,
        int fileSetVersion)
    {
        if (_analysisService is null)
            return;

        BeginAnalysis();
        try
        {
            var result = await GetAnalysisAsync(file.FilePath);
            if (fileSetVersion != _fileSetVersion || !Files.Contains(file))
                return;

            file.MediaType = result.MediaType;
            file.IsAnalyzed = true;
            RefreshFilteredFiles();
        }
        catch (Exception ex)
        {
            if (fileSetVersion == _fileSetVersion && Files.Contains(file))
            {
                file.IsAnalyzed = true;
                _logger.LogWarning(ex, "Failed to classify Filter file {File}", file.FilePath);
                RefreshFilteredFiles();
            }
        }
        finally
        {
            EndAnalysis();
        }
    }

    private async Task AnalyzeSelectedFileAsync(string filePath, int selectionVersion)
    {
        if (_analysisService is null)
        {
            PopulateMediaInfo(SelectedFile ?? CreateUnavailableFile(filePath));
            StatusMessage = "Media analysis service not available.";
            RefreshSelectedDetails();
            return;
        }

        BeginAnalysis();
        try
        {
            var result = await GetAnalysisAsync(filePath);
            if (selectionVersion != _selectionVersion ||
                SelectedFile is null ||
                !PathComparer.Equals(SelectedFile.FilePath, filePath))
            {
                return;
            }

            _selectedAnalysis = result;
            StatusMessage = string.Empty;
            PopulateMediaInfo(SelectedFile);
            RefreshSelectedDetails();
        }
        catch (Exception ex)
        {
            if (selectionVersion != _selectionVersion)
                return;

            _logger.LogWarning(ex, "Failed to analyze {File}", filePath);
            StatusMessage = $"Analysis error: {ex.Message}";
            RefreshSelectedDetails();
        }
        finally
        {
            EndAnalysis();
        }
    }

    private void BeginAnalysis()
    {
        _pendingAnalysisCount++;
        OnPropertyChanged(nameof(ShellIsBusy));
    }

    private void EndAnalysis()
    {
        _pendingAnalysisCount = Math.Max(0, _pendingAnalysisCount - 1);
        OnPropertyChanged(nameof(ShellIsBusy));
    }

    private Task<MediaAnalysisResult> GetAnalysisAsync(string filePath)
    {
        if (_analysisTasks.TryGetValue(filePath, out var existing))
            return existing;

        var task = _analysisService!.AnalyzeAsync(filePath);
        _analysisTasks[filePath] = task;
        return task;
    }

    private static FilterFileItemViewModel CreateUnavailableFile(string filePath) =>
        new()
        {
            FileName = Path.GetFileName(filePath),
            FilePath = filePath,
            FolderName = Path.GetFileName(Path.GetDirectoryName(filePath)) ?? string.Empty
        };

    [RelayCommand]
    private void Clear()
    {
        _fileSetVersion++;
        _selectionVersion++;
        _analysisTasks.Clear();
        Files.Clear();
        FilteredFiles.Clear();
        MediaInfoEntries.Clear();
        DetailEntries.Clear();
        SelectedFile = null;
        SearchText = string.Empty;
        IncludeMovies = false;
        IncludeTvSeries = false;
        IncludeAnime = false;
        IncludeMusic = false;
        IncludeSubtitles = false;
        IncludeUnknown = false;
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(HasFiles));
        RefreshFilteredFiles();
    }

    private static MediaType InferBasicMediaType(string extension) =>
        extension.ToLowerInvariant() switch
        {
            ".srt" or ".sub" or ".idx" or ".ssa" or ".ass" or ".vtt" => MediaType.Subtitle,
            ".mp3" or ".flac" or ".m4a" or ".aac" or ".ogg" or ".wav" => MediaType.Music,
            _ => MediaType.Unknown
        };

    private static string FormatMediaType(MediaType mediaType) => mediaType switch
    {
        MediaType.Movie => "Movie",
        MediaType.TvSeries => "TV Series",
        MediaType.Anime => "Anime",
        MediaType.Music => "Music",
        MediaType.Subtitle => "Subtitle",
        _ => "Unknown"
    };

    internal static string FormatVideoQuality(string? quality)
    {
        if (string.IsNullOrWhiteSpace(quality))
            return MissingValue;

        return quality.Trim().ToLowerInvariant() switch
        {
            "unknown" => MissingValue,
            "sd" or "480p" => "Standard definition",
            "hd720p" or "720p" => "720p HD",
            "hd1080p" or "1080p" => "1080p HD",
            "uhd4k" or "2160p" or "4k" or "uhd" => "4K UHD",
            "uhd8k" or "8k" => "8K UHD",
            _ => quality.Trim()
        };
    }

    private static string GetFriendlyFileType(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return extension switch
        {
            "mkv" => "Matroska video",
            "mp4" => "MPEG-4 video",
            "avi" => "AVI video",
            "mov" => "QuickTime video",
            "m4v" => "MPEG-4 video",
            "mp3" => "MP3 audio",
            "flac" => "FLAC audio",
            "m4a" => "MPEG-4 audio",
            "srt" => "SubRip subtitle",
            "ass" or "ssa" => "SubStation Alpha subtitle",
            "vtt" => "WebVTT subtitle",
            _ when extension.Length > 0 => $"{extension.ToUpperInvariant()} file",
            _ => "File"
        };
    }

    private static string? GetArchiveType(string path)
    {
        var fileName = Path.GetFileName(path);
        var extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        return extension switch
        {
            "zip" => "ZIP archive",
            "rar" => "RAR archive",
            "7z" => "7-Zip archive",
            "tar" => "TAR archive",
            "gz" or "tgz" => "GZIP archive",
            "bz2" => "BZIP2 archive",
            "xz" => "XZ archive",
            _ when IsSplitArchiveVolume(fileName) => "Split archive volume",
            _ => null
        };
    }

    private static bool TryGetPartInfo(string path, out PartInfo info)
    {
        var fileName = Path.GetFileName(path);
        var partMatch = PartNumberRegex.Match(fileName);
        if (partMatch.Success &&
            int.TryParse(partMatch.Groups["part"].Value, out var partNumber))
        {
            int? explicitTotal = null;
            if (int.TryParse(partMatch.Groups["total"].Value, out var parsedTotal))
                explicitTotal = parsedTotal;

            info = new PartInfo(
                partNumber,
                explicitTotal ?? CountMatchingParts(path, PartNumberRegex, partMatch),
                partMatch.Value.Trim(' ', '.', '_', '-'));
            return true;
        }

        var volumeMatch = ArchiveVolumeRegex.Match(fileName);
        if (volumeMatch.Success &&
            int.TryParse(volumeMatch.Groups["part"].Value, out var volumeNumber))
        {
            info = new PartInfo(
                volumeNumber,
                CountMatchingParts(path, ArchiveVolumeRegex, volumeMatch),
                $".{volumeMatch.Groups["part"].Value}");
            return true;
        }

        info = default;
        return false;
    }

    private static int? CountMatchingParts(
        string path,
        Regex matcher,
        Match selectedMatch)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return null;

        var selectedSet = NormalizePartName(Path.GetFileName(path), matcher, selectedMatch);
        var count = 0;
        try
        {
            foreach (var sibling in Directory.EnumerateFiles(directory))
            {
                var siblingName = Path.GetFileName(sibling);
                var siblingMatch = matcher.Match(siblingName);
                if (siblingMatch.Success &&
                    PathComparer.Equals(
                        selectedSet,
                        NormalizePartName(siblingName, matcher, siblingMatch)))
                {
                    count++;
                }
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return count > 0 ? count : null;
    }

    private static string NormalizePartName(
        string fileName,
        Regex matcher,
        Match match) =>
        matcher.Replace(
            fileName,
            string.Empty,
            1,
            match.Index);

    private static bool IsSplitArchiveVolume(string fileName)
    {
        var archiveExtensions = new[] { ".rar", ".zip", ".7z" };
        var withoutVolume = fileName;
        var match = ArchiveVolumeRegex.Match(fileName);
        if (match.Success)
            withoutVolume = fileName[..match.Index];

        return archiveExtensions.Any(
            extension => withoutVolume.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
    }

    private static string GetFileSize(string path)
    {
        var fileInfo = new FileInfo(path);
        return fileInfo.Exists ? FormatFileSize(fileInfo.Length) : "Unavailable";
    }

    private static string FormatFileSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
    };

    private static string FormatFileAttributes(FileAttributes attributes)
    {
        var values = new List<string>();
        if ((attributes & FileAttributes.ReadOnly) != 0)
            values.Add("Read-only");
        if ((attributes & FileAttributes.Hidden) != 0)
            values.Add("Hidden");
        if ((attributes & FileAttributes.System) != 0)
            values.Add("System");
        if ((attributes & FileAttributes.Archive) != 0)
            values.Add("Ready for backup");
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            values.Add("Link or reparse point");
        if ((attributes & FileAttributes.Encrypted) != 0)
            values.Add("Encrypted");
        if ((attributes & FileAttributes.Compressed) != 0)
            values.Add("Compressed");
        return values.Count == 0 ? "None" : string.Join(", ", values);
    }

    private static string DisplayOrDash(string? value) =>
        string.IsNullOrWhiteSpace(value) ? MissingValue : value;

#if WINDOWS
    [RelayCommand]
    private async Task LoadFilesAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.VideosLibrary
        };
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0)
            return;

        var added = AddFiles(files.Select(file => file.Path));
        StatusMessage = $"Loaded {added} file{(added == 1 ? string.Empty : "s")}.";
    }
#endif

    private readonly record struct PartInfo(int Number, int? Total, string Marker);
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

    /// <summary>Gets or sets the classified media type.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MediaTypeLabel))]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    public partial MediaType MediaType { get; set; }

    /// <summary>Gets or sets whether media analysis has completed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    public partial bool IsAnalyzed { get; set; }

    /// <summary>Gets a friendly media type label.</summary>
    public string MediaTypeLabel => MediaType switch
    {
        MediaType.Movie => "Movie",
        MediaType.TvSeries => "TV Series",
        MediaType.Anime => "Anime",
        MediaType.Music => "Music",
        MediaType.Subtitle => "Subtitle",
        _ => "Unknown"
    };

    /// <summary>Gets the screen-reader name for a Filter file row.</summary>
    public string AutomationName =>
        $"{FileName}, {MediaTypeLabel}, {FolderName}";

    /// <summary>Gets or sets a value indicating whether this item is selected.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>
/// A key-value pair for media info display.
/// </summary>
/// <param name="Key">The property key.</param>
/// <param name="Value">The property value.</param>
public sealed record MediaInfoEntry(string Key, string Value)
{
    public override string ToString() => $"{Key}: {Value}";
}
