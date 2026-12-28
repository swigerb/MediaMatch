using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Services;

/// <summary>Resolves destination collisions without mutating the filesystem.</summary>
public static class ConflictResolutionService
{
    /// <summary>Finds the first available "(n)" path against disk and every planned destination.</summary>
    public static string FindAutoNumberedPath(
        FileOrganizationPlan plan,
        FileOrganizationResult item)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(item.NewPath))
            throw new ArgumentException("A destination is required.", nameof(item));

        var unit = item.UnitId == Guid.Empty
            ? [item]
            : plan.Items
                .Where(candidate => candidate.UnitId == item.UnitId)
                .ToList();
        if (unit.Count > 1)
        {
            return FindAutoNumberedUnitPaths(plan, unit, item)[item.OriginalPath];
        }

        var folder = GetDestinationFolder(item);
        var (stem, extension) = SplitAutoNumberedStem(item.NewPath);
        var reserved = plan.Items
            .Where(candidate => !ReferenceEquals(candidate, item) &&
                !string.IsNullOrWhiteSpace(candidate.NewPath))
            .Select(candidate => Path.GetFullPath(candidate.NewPath!))
            .ToHashSet(PathComparer);

        for (var number = 1; number < int.MaxValue; number++)
        {
            var candidate = Path.Combine(folder, $"{stem} ({number}){extension}");
            if (!File.Exists(candidate) &&
                !Directory.Exists(candidate) &&
                !reserved.Contains(Path.GetFullPath(candidate)))
                return candidate;
        }

        throw new IOException(
            $"No auto-numbered destination is available for {Path.GetFileName(item.NewPath)}.");
    }

    /// <summary>
    /// Suggests a free name for an edited destination whose name, or a companion's matching name, is
    /// already taken on disk or in the plan. Uses the same numbering as Auto-number and keeps the
    /// proposed extension. Returns null when nothing collides or no valid name can be formed.
    /// </summary>
    public static string? SuggestAvailableFileName(
        FileOrganizationPlan plan,
        FileOrganizationResult item,
        string fileName,
        string folder)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(fileName) ||
            string.IsNullOrWhiteSpace(item.NewPath) ||
            !DestinationPathSafety.TryCreateDestination(folder, fileName, out var destination, out _) ||
            !DestinationPathSafety.TryValidateDestination(plan.RootFor(item), destination, out _))
        {
            return null;
        }

        var extension = Path.GetExtension(item.NewPath);
        var stem = extension.Length > 0 && fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^extension.Length]
            : MediaFileDiscovery.IsSupportedVideo(fileName)
                ? Path.GetFileNameWithoutExtension(fileName)
                : fileName;
        var proposedStem = Path.GetFileNameWithoutExtension(item.NewPath);
        var unit = (item.UnitId == Guid.Empty
                ? [item]
                : plan.Items.Where(candidate =>
                    candidate.UnitId == item.UnitId && !string.IsNullOrWhiteSpace(candidate.NewPath)))
            .Select(member =>
            {
                // Companions follow the edited name under their own suffix.
                var name = Path.GetFileName(member.NewPath!);
                return ReferenceEquals(member, item)
                    ? member with { NewPath = Path.Combine(folder, stem + extension) }
                    : name.StartsWith(proposedStem, StringComparison.OrdinalIgnoreCase)
                        ? member with { NewPath = Path.Combine(GetDestinationFolder(member), stem + name[proposedStem.Length..]) }
                        : member;
            })
            .ToList();
        var edited = unit.Single(member => PathComparer.Equals(member.OriginalPath, item.OriginalPath));
        string suggestion;
        if (unit.Any(member => IsTaken(plan, unit, member)))
            suggestion = Path.GetFileName(FindAutoNumberedUnitPaths(plan, unit, edited)[item.OriginalPath]);
        else if (IsTaken(plan, unit, edited with { NewPath = destination }))
            suggestion = stem + extension;
        else
            return null;

        return DestinationFileNameValidator.Validate(plan, item, suggestion, folder).Length == 0
            ? suggestion
            : null;
    }

    private static bool IsTaken(
        FileOrganizationPlan plan,
        IReadOnlyList<FileOrganizationResult> unit,
        FileOrganizationResult member) =>
        (File.Exists(member.NewPath) || Directory.Exists(member.NewPath)) &&
            !DestinationPathSafety.PathsReferToSameLocation(member.OriginalPath, member.NewPath!) ||
        plan.Items.Any(other =>
            !string.IsNullOrWhiteSpace(other.NewPath) &&
            !unit.Any(own => PathComparer.Equals(own.OriginalPath, other.OriginalPath)) &&
            DestinationPathSafety.PathsReferToSameLocation(other.NewPath, member.NewPath!));

    /// <summary>Finds one shared auto-number for every item in a companion unit.</summary>
    public static IReadOnlyDictionary<string, string> FindAutoNumberedUnitPaths(
        FileOrganizationPlan plan,
        IReadOnlyList<FileOrganizationResult> unit,
        FileOrganizationResult primary)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(primary);
        if (unit.Count == 0 ||
            unit.Any(item => string.IsNullOrWhiteSpace(item.NewPath)))
        {
            throw new ArgumentException("Every unit member requires a destination.", nameof(unit));
        }

        var anchor = unit.FirstOrDefault(
            item => !CompanionFileMatcher.IsCompanionPath(item.OriginalPath));
        anchor ??= primary;
        var anchorStem = Path.GetFileNameWithoutExtension(anchor.NewPath!);
        var unitSources = unit
            .Select(item => Path.GetFullPath(item.OriginalPath))
            .ToHashSet(PathComparer);
        var reserved = plan.Items
            .Where(item =>
                !string.IsNullOrWhiteSpace(item.NewPath) &&
                !unitSources.Contains(Path.GetFullPath(item.OriginalPath)))
            .Select(item => Path.GetFullPath(item.NewPath!))
            .ToHashSet(PathComparer);
        var suffixes = unit.ToDictionary(
            item => item.OriginalPath,
            item =>
            {
                var stem = Path.GetFileNameWithoutExtension(item.NewPath!);
                return stem.StartsWith(anchorStem, StringComparison.OrdinalIgnoreCase)
                    ? stem[anchorStem.Length..]
                    : string.Empty;
            },
            PathComparer);

        for (var number = 1; number < int.MaxValue; number++)
        {
            var numberedStem = $"{anchorStem} ({number})";
            var candidates = unit.ToDictionary(
                item => item.OriginalPath,
                item => Path.Combine(
                    GetDestinationFolder(item),
                    numberedStem + suffixes[item.OriginalPath] + Path.GetExtension(item.NewPath!)),
                PathComparer);
            var candidatePaths = candidates.Values.Select(Path.GetFullPath).ToList();
            if (candidatePaths.Distinct(PathComparer).Count() != candidatePaths.Count ||
                candidates.Values.Any(path =>
                    File.Exists(path) ||
                    Directory.Exists(path) ||
                    reserved.Contains(Path.GetFullPath(path))))
            {
                continue;
            }

            return candidates;
        }

        throw new IOException(
            $"No shared auto-numbered destinations are available for {Path.GetFileName(anchor.NewPath)}.");
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string GetDestinationFolder(FileOrganizationResult item) =>
        Path.GetDirectoryName(Path.GetFullPath(item.NewPath!))
            ?? throw new InvalidOperationException("The destination has no parent folder.");

    private static (string Stem, string Extension) SplitAutoNumberedStem(string destination)
    {
        var fileName = Path.GetFileName(destination);
        var extension = Path.GetExtension(fileName);
        var stem = extension.Length == 0 ? fileName : fileName[..^extension.Length];
        if (!CompanionFileMatcher.IsCompanionPath(destination))
            return (stem, extension);

        var separator = stem.IndexOf('.');
        return separator > 0
            ? (stem[..separator], $"{stem[separator..]}{extension}")
            : (stem, extension);
    }
}
