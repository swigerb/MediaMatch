using MediaMatch.Core.Models;

namespace MediaMatch.Application.Services;

public static class RenamePlanDestinationNormalizer
{
    public static FileOrganizationPlan ExpandReviewedUnits(FileOrganizationPlan plan, bool inPlace) =>
        CompanionPlanBuilder.Expand(
            Normalize(plan, inPlace),
            includeSubtitles: true,
            includeSidecars: true);

    public static FileOrganizationPlan Normalize(
        FileOrganizationPlan plan,
        bool inPlace)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!inPlace)
            return plan;

        var items = plan.Items
            .Select(item => NormalizeInPlace(plan.OutputRoot, item))
            .ToArray();
        return plan with { Items = items };
    }

    public static FileOrganizationResult NormalizeInPlace(
        string outputRoot,
        FileOrganizationResult preview)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);
        ArgumentNullException.ThrowIfNull(preview);
        if (!preview.Success || string.IsNullOrWhiteSpace(preview.NewPath))
            return preview;

        var source = Path.GetFullPath(preview.OriginalPath);
        var sourceFolder = Path.GetDirectoryName(source)
            ?? throw new InvalidOperationException(
                $"Cannot determine the source folder for {preview.OriginalPath}.");
        var fileName = Path.GetFileName(preview.NewPath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return preview with
            {
                Success = false,
                Warnings = [.. preview.Warnings, "Pattern produced an empty destination filename."]
            };
        }

        var destination = Path.GetFullPath(Path.Combine(sourceFolder, fileName));
        if (DestinationPathSafety.TryValidateDestination(outputRoot, destination, out var error))
            return preview with { NewPath = destination };

        return preview with
        {
            NewPath = destination,
            Success = false,
            Warnings = [.. preview.Warnings, error]
        };
    }

    public static string GetCommonSourceRoot(IEnumerable<string> sourcePaths)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        var folders = sourcePaths
            .Select(path => Path.GetDirectoryName(Path.GetFullPath(path)))
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(folder => Path.TrimEndingDirectorySeparator(folder!))
            .Distinct(PathComparer)
            .ToArray();
        if (folders.Length == 0)
            throw new InvalidOperationException("Cannot determine an output root.");

        var common = folders[0];
        foreach (var folder in folders.Skip(1))
        {
            while (!IsAtOrBelow(common, folder))
            {
                var parent = Path.GetDirectoryName(common);
                if (string.IsNullOrEmpty(parent))
                {
                    throw new InvalidOperationException(
                        "In-place rename cannot combine files from different volumes. " +
                        "Process each volume separately.");
                }

                common = Path.TrimEndingDirectorySeparator(parent);
            }
        }

        return common;
    }

    private static bool IsAtOrBelow(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) &&
            (relative == "." ||
             (!relative.Equals("..", StringComparison.Ordinal) &&
              !relative.StartsWith(
                  $"..{Path.DirectorySeparatorChar}",
                  PathComparison)));
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
}
