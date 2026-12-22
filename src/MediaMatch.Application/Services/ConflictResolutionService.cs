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
