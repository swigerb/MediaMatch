using MediaMatch.Application.Detection;
using MediaMatch.Core.Enums;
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

    private static readonly HashSet<string> _artworkExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp" };

    private static readonly HashSet<string> _sidecarExtensions =
        new(_artworkExtensions, StringComparer.OrdinalIgnoreCase) { ".nfo", ".xml" };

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

            if (BelongsToPrimary(candidate, baseName))
                companions.Add(candidate);
        }

        return companions
            .Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Resolves the input primary that owns an adjacent subtitle or sidecar. Returns <c>null</c>
    /// when no primary owns it, or when several videos with the same name could.
    /// </summary>
    public static string? FindOwningPrimary(
        string companionPath,
        IEnumerable<string> inputPaths)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(companionPath);
        ArgumentNullException.ThrowIfNull(inputPaths);
        if (!IsCompanionPath(companionPath))
            return companionPath;

        var fullCompanion = Path.GetFullPath(companionPath);
        var companionDirectory = Path.GetDirectoryName(fullCompanion);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var owners = inputPaths
            .Select(Path.GetFullPath)
            .Where(path =>
                !IsCompanionPath(path) &&
                string.Equals(
                    Path.GetDirectoryName(path),
                    companionDirectory,
                    comparison) &&
                BelongsToPrimary(fullCompanion, Path.GetFileNameWithoutExtension(path)))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .OrderByDescending(path =>
                Path.GetFileNameWithoutExtension(path).Length)
            .Take(2)
            .ToArray();
        return owners.Length switch
        {
            0 => null,
            1 => owners[0],
            _ => Path.GetFileNameWithoutExtension(owners[0]).Length >
                 Path.GetFileNameWithoutExtension(owners[1]).Length
                ? owners[0]
                : null
        };
    }

    private static bool BelongsToPrimary(string companionPath, string primaryBase)
    {
        var companionBase = Path.GetFileNameWithoutExtension(companionPath);
        if (!companionBase.StartsWith(primaryBase, StringComparison.OrdinalIgnoreCase))
            return false;
        if (companionBase.Length == primaryBase.Length)
            return true;

        var suffix = companionBase.AsSpan(primaryBase.Length);
        if (suffix[0] is not ('.' or '-'))
            return false;

        var extension = Path.GetExtension(companionPath);
        return _subtitleExtensions.Contains(extension)
            ? CompanionSuffix.IsSubtitleQualifier(suffix)
            : _artworkExtensions.Contains(extension) && CompanionSuffix.IsArtworkQualifier(suffix);
    }

    internal static bool IsCompanionPath(string path)
    {
        var extension = Path.GetExtension(path);
        return _subtitleExtensions.Contains(extension) ||
            _sidecarExtensions.Contains(extension);
    }
}

/// <summary>
/// Expands reviewed primary results into one plan-level companion unit.
/// </summary>
public static class CompanionPlanBuilder
{
    public static (FileOrganizationPlan Plan, IReadOnlySet<string> ResetPaths) ReplaceReviewedUnit(
        FileOrganizationPlan plan,
        FileOrganizationResult primary,
        FileOrganizationResult exactPreview,
        bool includeAdjacent = true)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var primaryPath = Path.GetFullPath(primary.OriginalPath);
        var allPaths = plan.Items.Select(item => item.OriginalPath).ToArray();
        var resetPaths = plan.Items
            .Where(item => primary.UnitId != Guid.Empty
                ? item.UnitId == primary.UnitId
                : comparer.Equals(Path.GetFullPath(item.OriginalPath), primaryPath) ||
                  comparer.Equals(CompanionFileMatcher.FindOwningPrimary(item.OriginalPath, allPaths), primaryPath))
            .Select(item => item.OriginalPath)
            .ToHashSet(comparer);
        var retained = plan.Items.ToList();
        var index = retained.FindIndex(item => resetPaths.Contains(item.OriginalPath));
        if (index < 0)
            throw new InvalidOperationException("The reviewed unit is no longer in the plan.");
        retained.RemoveAll(item => resetPaths.Contains(item.OriginalPath));
        retained.Insert(index, exactPreview);

        var expanded = plan with
        {
            Items = Expand(retained, includeAdjacent, includeAdjacent, resetPaths)
        };
        resetPaths.Add(exactPreview.OriginalPath);
        var replacement = expanded.Items.First(item => comparer.Equals(item.OriginalPath, exactPreview.OriginalPath));
        if (replacement.UnitId != Guid.Empty)
        {
            resetPaths.UnionWith(expanded.Items
                .Where(item => item.UnitId == replacement.UnitId)
                .Select(item => item.OriginalPath));
        }
        return (expanded, resetPaths);
    }

    /// <summary>
    /// Adds adjacent companion operations whose destinations preserve language,
    /// forced flags, and artwork suffixes from each reviewed source. A companion that is already
    /// an item always follows its video; the include options only control which others are added.
    /// </summary>
    public static IReadOnlyList<FileOrganizationResult> Expand(
        IReadOnlyList<FileOrganizationResult> primaryItems,
        bool includeSubtitles,
        bool includeSidecars) =>
        Expand(primaryItems, includeSubtitles, includeSidecars, requestedPaths: null);

    private static IReadOnlyList<FileOrganizationResult> Expand(
        IReadOnlyList<FileOrganizationResult> primaryItems,
        bool includeSubtitles,
        bool includeSidecars,
        IReadOnlySet<string>? requestedPaths)
    {
        ArgumentNullException.ThrowIfNull(primaryItems);
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var items = new List<FileOrganizationResult>();
        foreach (var item in primaryItems)
        {
            var existingIndex = IndexOfSource(items, item.OriginalPath, comparer);
            if (existingIndex < 0)
            {
                items.Add(item);
            }
            else if (!items[existingIndex].Success && item.Success)
            {
                items[existingIndex] = item;
            }
        }

        var primaryPaths = GetOwningPrimaryPaths(items, comparer);
        var claimedCompanions = new HashSet<string>(comparer);

        foreach (var primary in items.ToList())
        {
            if (!primary.Success ||
                string.IsNullOrWhiteSpace(primary.NewPath) ||
                IsCompanionPath(primary.OriginalPath))
                continue;

            var unitId = primary.UnitId == Guid.Empty ? Guid.NewGuid() : primary.UnitId;
            var primaryIndex = IndexOfSource(items, primary.OriginalPath, comparer);
            if (primaryIndex >= 0)
                items[primaryIndex] = items[primaryIndex] with { UnitId = unitId };

            var sourceBase = Path.GetFileNameWithoutExtension(primary.OriginalPath);
            var destinationDirectory = Path.GetDirectoryName(primary.NewPath);
            var destinationBase = Path.GetFileNameWithoutExtension(primary.NewPath);
            if (string.IsNullOrEmpty(destinationDirectory))
                continue;

            var adjacent = CompanionFileMatcher
                .Find(primary.OriginalPath, includeSubtitles, includeSidecars)
                .ToHashSet(comparer);
            foreach (var companion in CompanionFileMatcher.Find(
                         primary.OriginalPath,
                         includeSubtitles: true,
                         includeSidecars: true))
            {
                if (!adjacent.Contains(companion) &&
                    requestedPaths?.Contains(companion) != true &&
                    IndexOfSource(items, companion, comparer) < 0)
                {
                    continue;
                }

                var normalizedSource = Path.GetFullPath(companion);
                var owningPrimary = CompanionFileMatcher.FindOwningPrimary(
                    normalizedSource,
                    primaryPaths);
                if (owningPrimary is null ||
                    !comparer.Equals(
                        Path.GetFullPath(owningPrimary),
                        Path.GetFullPath(primary.OriginalPath)))
                {
                    continue;
                }

                if (!claimedCompanions.Add(normalizedSource))
                    continue;

                var companionBase = Path.GetFileNameWithoutExtension(companion);
                var suffix = companionBase.Length >= sourceBase.Length
                    ? companionBase[sourceBase.Length..]
                    : string.Empty;
                var destination = Path.Combine(
                    destinationDirectory,
                    destinationBase + suffix + Path.GetExtension(companion));
                var companionItem = new FileOrganizationResult(
                    companion,
                    destination,
                    primary.MatchConfidence,
                    primary.MediaType,
                    [.. primary.Warnings],
                    Success: true,
                    primary.Identity,
                    UnitId: unitId,
                    OutputRoot: primary.OutputRoot);
                var existingIndex = IndexOfSource(items, companion, comparer);
                if (existingIndex >= 0)
                    items[existingIndex] = companionItem;
                else
                    items.Add(companionItem);
            }
        }

        return items;
    }

    private static string[] GetOwningPrimaryPaths(
        IReadOnlyList<FileOrganizationResult> items,
        StringComparer comparer)
    {
        var paths = items
            .Where(item => !IsCompanionPath(item.OriginalPath))
            .Select(item => Path.GetFullPath(item.OriginalPath))
            .ToHashSet(comparer);
        var detector = new MediaDetector();
        var sourceDirectories = paths
            .Select(Path.GetDirectoryName)
            .Where(directory => !string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            .Distinct(comparer)
            .ToArray();
        foreach (var directory in sourceDirectories)
        {
            foreach (var sibling in Directory.EnumerateFiles(directory!))
            {
                if (detector.DetectMediaType(sibling) is
                    MediaType.Movie or MediaType.TvSeries or MediaType.Anime)
                {
                    paths.Add(Path.GetFullPath(sibling));
                }
            }
        }

        return paths.ToArray();
    }

    /// <summary>
    /// Expands all reviewed items in a plan while preserving plan identity and action.
    /// </summary>
    public static FileOrganizationPlan Expand(
        FileOrganizationPlan plan,
        bool includeSubtitles,
        bool includeSidecars)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan with
        {
            Items = Expand(plan.Items, includeSubtitles, includeSidecars)
        };
    }

    /// <summary>
    /// Selects every stored plan member belonging to a selected unit.
    /// </summary>
    public static IReadOnlyList<FileOrganizationResult> SelectUnits(
        IReadOnlyList<FileOrganizationResult> items,
        IReadOnlySet<string> selectedPaths)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(selectedPaths);
        var selectedItems = items
            .Where(item => selectedPaths.Contains(item.OriginalPath))
            .ToList();
        var selectedUnitIds = selectedItems
            .Select(item => item.UnitId)
            .Where(unitId => unitId != Guid.Empty)
            .ToHashSet();

        return items
            .Where(item =>
                selectedPaths.Contains(item.OriginalPath) ||
                item.UnitId != Guid.Empty && selectedUnitIds.Contains(item.UnitId))
            .ToList();
    }

    private static int IndexOfSource(
        IReadOnlyList<FileOrganizationResult> items,
        string source,
        StringComparer comparer)
    {
        for (var index = 0; index < items.Count; index++)
        {
            if (comparer.Equals(
                    Path.GetFullPath(items[index].OriginalPath),
                    Path.GetFullPath(source)))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool IsCompanionPath(string path) =>
        CompanionFileMatcher.IsCompanionPath(path);
}
