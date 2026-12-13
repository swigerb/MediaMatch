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
