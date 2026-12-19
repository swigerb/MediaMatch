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

        var folder = Path.GetDirectoryName(Path.GetFullPath(item.NewPath))
            ?? throw new InvalidOperationException("The destination has no parent folder.");
        var fileName = Path.GetFileName(item.NewPath);
        var extension = Path.GetExtension(fileName);
        var stem = extension.Length == 0 ? fileName : fileName[..^extension.Length];
        var reserved = plan.Items
            .Where(candidate => !ReferenceEquals(candidate, item) &&
                !string.IsNullOrWhiteSpace(candidate.NewPath))
            .Select(candidate => Path.GetFullPath(candidate.NewPath!))
            .ToHashSet(PathComparer);

        for (var number = 1; number < int.MaxValue; number++)
        {
            var candidate = Path.Combine(folder, $"{stem} ({number}){extension}");
            if (!File.Exists(candidate) && !reserved.Contains(Path.GetFullPath(candidate)))
                return candidate;
        }

        throw new IOException($"No auto-numbered destination is available for {fileName}.");
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
