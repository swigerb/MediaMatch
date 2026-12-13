using MediaMatch.Core.Models;

namespace MediaMatch.Application.Services;

/// <summary>
/// Discovers companion files belonging to one primary media artifact.
/// Discovery is side-effect free; apply/rollback is owned by the organization executor.
/// </summary>
public static class CompanionFileMatcher
{
    private static readonly HashSet<string> _subtitleExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".srt", ".sub", ".ssa", ".ass", ".idx", ".vtt" };

    private static readonly HashSet<string> _sidecarExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".nfo", ".xml", ".jpg", ".jpeg", ".png", ".webp"
        };

    /// <summary>Finds exact companions adjacent to the primary video path.</summary>
    public static IReadOnlyList<string> Find(
        string primaryPath,
        bool includeSubtitles,
        bool includeSidecars)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(primaryPath);
        var fullPath = Path.GetFullPath(primaryPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return [];

        var baseName = Path.GetFileNameWithoutExtension(fullPath);
        var companions = new List<string>();
        foreach (var candidate in Directory.EnumerateFiles(directory))
        {
            var candidateName = Path.GetFileName(candidate);
            if (string.Equals(
                    candidate,
                    fullPath,
                    OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal))
            {
                continue;
            }

            var extension = Path.GetExtension(candidate);
            var matchesType =
                (includeSubtitles && _subtitleExtensions.Contains(extension)) ||
                (includeSidecars && _sidecarExtensions.Contains(extension));
            if (!matchesType)
                continue;

            var candidateBase = Path.GetFileNameWithoutExtension(candidate);
            if (BelongsToPrimary(candidateBase, baseName))
                companions.Add(candidate);
            else if (includeSidecars && IsArtworkForPrimary(candidateName, baseName))
                companions.Add(candidate);
        }

        return companions
            .Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    private static bool BelongsToPrimary(string candidateBase, string primaryBase)
    {
        if (string.Equals(candidateBase, primaryBase, StringComparison.OrdinalIgnoreCase))
            return true;

        return candidateBase.StartsWith(
                primaryBase + ".",
                StringComparison.OrdinalIgnoreCase) ||
            candidateBase.StartsWith(
                primaryBase + "-",
                StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsArtworkForPrimary(string candidateName, string primaryBase) =>
        candidateName.StartsWith(
            primaryBase + "-",
            StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Expands reviewed primary results into one plan-level companion unit.
/// </summary>
public static class CompanionPlanBuilder
{
    /// <summary>
    /// Adds adjacent companion operations whose destinations preserve language,
    /// forced flags, and artwork suffixes from each reviewed source.
    /// </summary>
    public static IReadOnlyList<FileOrganizationResult> Expand(
        IReadOnlyList<FileOrganizationResult> primaryItems,
        bool includeSubtitles,
        bool includeSidecars)
    {
        ArgumentNullException.ThrowIfNull(primaryItems);
        var items = new List<FileOrganizationResult>(primaryItems);
        var plannedSources = new HashSet<string>(
            primaryItems.Select(item => Normalize(item.OriginalPath)),
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);

        foreach (var primary in primaryItems)
        {
            if (!primary.Success || string.IsNullOrWhiteSpace(primary.NewPath))
                continue;

            var sourceBase = Path.GetFileNameWithoutExtension(primary.OriginalPath);
            var destinationDirectory = Path.GetDirectoryName(primary.NewPath);
            var destinationBase = Path.GetFileNameWithoutExtension(primary.NewPath);
            if (string.IsNullOrEmpty(destinationDirectory))
                continue;

            foreach (var companion in CompanionFileMatcher.Find(
                         primary.OriginalPath,
                         includeSubtitles,
                         includeSidecars))
            {
                var normalizedSource = Normalize(companion);
                if (!plannedSources.Add(normalizedSource))
                    continue;

                var companionBase = Path.GetFileNameWithoutExtension(companion);
                var suffix = companionBase.Length >= sourceBase.Length
                    ? companionBase[sourceBase.Length..]
                    : string.Empty;
                var destination = Path.Combine(
                    destinationDirectory,
                    destinationBase + suffix + Path.GetExtension(companion));
                items.Add(new FileOrganizationResult(
                    companion,
                    destination,
                    primary.MatchConfidence,
                    primary.MediaType,
                    [.. primary.Warnings],
                    Success: true,
                    primary.Identity));
            }
        }

        return items;
    }

    private static string Normalize(string path) => Path.GetFullPath(path);
}
