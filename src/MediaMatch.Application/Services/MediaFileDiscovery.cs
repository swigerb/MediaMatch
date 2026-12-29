namespace MediaMatch.Application.Services;

/// <summary>
/// Discovers production media inputs and applies explicit path filter options.
/// </summary>
public sealed class MediaFileDiscovery
{
    private static readonly HashSet<string> MediaExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".mkv", ".mp4", ".avi", ".wmv", ".flv", ".mov", ".m4v",
            ".mpg", ".mpeg", ".ts", ".m2ts", ".vob", ".webm", ".ogv",
            ".srt", ".sub", ".ssa", ".ass", ".idx", ".vtt",
            ".mp3", ".flac", ".m4a", ".ogg", ".wav", ".wma", ".aac", ".opus",
        };

    private static readonly HashSet<string> VideoExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".mkv", ".mp4", ".avi", ".wmv", ".flv", ".mov", ".m4v",
            ".mpg", ".mpeg", ".ts", ".m2ts", ".vob", ".webm", ".ogv",
        };

    private readonly MediaPathFilter _filter;

    /// <summary>Initializes media discovery with the shared path filter.</summary>
    public MediaFileDiscovery(MediaPathFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        _filter = filter;
    }

    /// <summary>Scans one file or directory.</summary>
    public IReadOnlyList<string> Scan(
        string path,
        bool recursive,
        MediaPathFilterOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var fullPath = Path.GetFullPath(path);
        var effectiveOptions = options ??
            ProductionWorkflowSettings.CreateFilterOptions(
                File.Exists(fullPath) ? Path.GetDirectoryName(fullPath)! : fullPath);
        if (File.Exists(fullPath))
        {
            return IsIncluded(fullPath, effectiveOptions)
                ? [fullPath]
                : [];
        }

        if (!Directory.Exists(fullPath))
            return [];

        var searchOption = recursive
            ? SearchOption.AllDirectories
            : SearchOption.TopDirectoryOnly;
        return EnumerateFiles(fullPath, searchOption, effectiveOptions)
            .Where(file => IsIncluded(file, effectiveOptions))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Scans multiple roots and returns distinct media paths.</summary>
    public IReadOnlyList<string> ScanMany(
        IEnumerable<string> paths,
        bool recursive,
        Func<string, MediaPathFilterOptions?>? optionsFactory = null)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        return paths
            .Select(Path.GetFullPath)
            .SelectMany(path => Scan(path, recursive, optionsFactory?.Invoke(path)))
            .Distinct(comparer)
            .OrderBy(path => path, comparer)
            .ToArray();
    }

    /// <summary>Gets whether a path has the extension of a video or a song, not of a subtitle.</summary>
    internal static bool IsVideoOrMusic(string path) =>
        MediaExtensions.Contains(Path.GetExtension(path)) &&
        !CompanionFileMatcher.IsCompanionPath(path);

    /// <summary>Gets whether a path has a supported video extension.</summary>
    public static bool IsSupportedVideo(string path) =>
        !string.IsNullOrWhiteSpace(path) &&
        VideoExtensions.Contains(Path.GetExtension(path));

    private bool IsIncluded(string filePath, MediaPathFilterOptions options) =>
        MediaExtensions.Contains(Path.GetExtension(filePath)) &&
        _filter.IsIncluded(filePath, options);

    private IEnumerable<string> EnumerateFiles(
        string rootPath,
        SearchOption searchOption,
        MediaPathFilterOptions options)
    {
        var directories = new Stack<string>();
        directories.Push(rootPath);
        while (directories.Count > 0)
        {
            var directory = directories.Pop();
            if (_filter.IsDirectoryExcluded(directory, options))
                continue;

            foreach (var file in Directory.EnumerateFiles(
                         directory,
                         "*.*",
                         SearchOption.TopDirectoryOnly))
            {
                yield return file;
            }

            if (searchOption == SearchOption.TopDirectoryOnly)
                continue;

            foreach (var child in Directory.EnumerateDirectories(directory))
                directories.Push(child);
        }
    }
}
