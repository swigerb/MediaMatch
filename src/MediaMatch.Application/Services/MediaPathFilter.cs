using System.Text.RegularExpressions;

namespace MediaMatch.Application.Services;

/// <summary>
/// Filters candidate paths using bounded include/exclude glob semantics.
/// </summary>
public sealed class MediaPathFilter
{
    private static readonly HashSet<string> SubtitleExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".srt", ".sub", ".ssa", ".ass", ".idx", ".vtt",
        };

    private static readonly HashSet<string> SidecarExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".nfo", ".xml", ".jpg", ".jpeg", ".png", ".webp",
        };

    /// <summary>
    /// Gets whether a path is included by the explicit filter options.
    /// </summary>
    public bool IsIncluded(
        string filePath,
        MediaPathFilterOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(options);

        var fullPath = Path.GetFullPath(filePath);
        if (IsDirectoryExcluded(fullPath, options))
            return false;

        var extension = Path.GetExtension(fullPath);
        if (!options.IncludeSubtitles && SubtitleExtensions.Contains(extension))
            return false;
        if (!options.IncludeSidecars && SidecarExtensions.Contains(extension))
            return false;

        var relativeName = Path.GetRelativePath(options.RootPath, fullPath);
        if (options.ExcludePatterns.Any(pattern => MatchesPattern(relativeName, pattern)) ||
            (options.ExcludeRegexPatterns?.Any(pattern => MatchesRegex(relativeName, pattern)) ?? false))
            return false;

        return options.IncludePatterns.Count == 0 ||
            options.IncludePatterns.Any(pattern => MatchesPattern(relativeName, pattern));
    }

    /// <summary>
    /// Gets whether a directory path contains an explicitly excluded segment.
    /// </summary>
    public bool IsDirectoryExcluded(
        string directoryPath,
        MediaPathFilterOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        ArgumentNullException.ThrowIfNull(options);

        var fullPath = Path.GetFullPath(directoryPath);
        var relativePath = Path.GetRelativePath(
            Path.GetFullPath(options.RootPath),
            fullPath);
        if (IsOutsideRoot(relativePath))
            return false;

        return options.ExcludeDirectories.Any(directory =>
            ContainsExactDirectorySegment(relativePath, directory));
    }

    private static bool ContainsExactDirectorySegment(string path, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return false;

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
        return path.Split(separators, StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => string.Equals(segment, directory.Trim(), comparison));
    }

    private static bool IsOutsideRoot(string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
            return true;
        if (string.Equals(relativePath, "..", StringComparison.Ordinal))
            return true;

        return relativePath.StartsWith(
                $"..{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal) ||
            relativePath.StartsWith(
                $"..{Path.AltDirectorySeparatorChar}",
                StringComparison.Ordinal);
    }

    private static bool MatchesPattern(string path, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;

        var trimmedPattern = pattern.Trim();
        var regex = "^" + Regex.Escape(trimmedPattern)
            .Replace("\\*\\*", ".*", StringComparison.Ordinal)
            .Replace("\\*", "[^/\\\\\\\\]*", StringComparison.Ordinal)
            .Replace("\\?", "[^/\\\\\\\\]", StringComparison.Ordinal) + "$";
        var options = OperatingSystem.IsWindows()
            ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            : RegexOptions.CultureInvariant;
        var normalizedPath = path.Replace(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        var normalizedPattern = pattern.Replace(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        var targetPath = trimmedPattern.IndexOfAny(['/', '\\']) < 0
            ? Path.GetFileName(path)
            : normalizedPath;
        if (!string.Equals(pattern, normalizedPattern, StringComparison.Ordinal))
        {
            regex = "^" + Regex.Escape(normalizedPattern.Trim())
                .Replace("\\*\\*", ".*", StringComparison.Ordinal)
                .Replace("\\*", "[^/]*", StringComparison.Ordinal)
                .Replace("\\?", "[^/]", StringComparison.Ordinal) + "$";
        }

        return Regex.IsMatch(targetPath, regex, options, TimeSpan.FromSeconds(1));
    }

    private static bool MatchesRegex(string path, string pattern) =>
        Regex.IsMatch(
            path,
            pattern,
            OperatingSystem.IsWindows()
                ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
                : RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
}

/// <summary>
/// Explicit filter choices for one scan or reviewed plan.
/// </summary>
public sealed record MediaPathFilterOptions(
    string RootPath,
    IReadOnlyList<string> IncludePatterns,
    IReadOnlyList<string> ExcludePatterns,
    IReadOnlyList<string> ExcludeDirectories,
    bool IncludeSubtitles,
    bool IncludeSidecars,
    IReadOnlyList<string>? ExcludeRegexPatterns = null);
