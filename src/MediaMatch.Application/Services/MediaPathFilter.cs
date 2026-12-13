using System.Text.RegularExpressions;

namespace MediaMatch.Application.Services;

/// <summary>
/// Filters candidate paths using bounded include/exclude glob semantics.
/// </summary>
public sealed class MediaPathFilter
{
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
        if (options.ExcludeDirectories.Any(directory =>
                ContainsExactDirectorySegment(fullPath, directory)))
        {
            return false;
        }

        var relativeName = Path.GetRelativePath(options.RootPath, fullPath);
        if (options.ExcludePatterns.Any(pattern => MatchesPattern(relativeName, pattern)))
            return false;

        return options.IncludePatterns.Count == 0 ||
            options.IncludePatterns.Any(pattern => MatchesPattern(relativeName, pattern));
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

    private static bool MatchesPattern(string path, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;

        var regex = "^" + Regex.Escape(pattern.Trim())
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
        if (!string.Equals(pattern, normalizedPattern, StringComparison.Ordinal))
        {
            regex = "^" + Regex.Escape(normalizedPattern.Trim())
                .Replace("\\*\\*", ".*", StringComparison.Ordinal)
                .Replace("\\*", "[^/]*", StringComparison.Ordinal)
                .Replace("\\?", "[^/]", StringComparison.Ordinal) + "$";
        }

        return Regex.IsMatch(normalizedPath, regex, options, TimeSpan.FromSeconds(1));
    }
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
    bool IncludeSidecars);
