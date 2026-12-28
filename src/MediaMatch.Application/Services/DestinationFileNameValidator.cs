using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Services;

/// <summary>Validates edited destination basenames against path and plan safety rules.</summary>
public static class DestinationFileNameValidator
{
    /// <summary>Returns an actionable error, or an empty string when the destination is safe.</summary>
    public static string Validate(
        FileOrganizationPlan plan,
        FileOrganizationResult item,
        string fileName,
        string folder)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(fileName))
            return "Enter a destination filename.";
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
            fileName.Contains('/') ||
            fileName.Contains('\\'))
        {
            return "Use only a filename, not a path.";
        }

        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
            return "Choose a valid destination folder.";

        if (!DestinationPathSafety.TryCreateDestination(
                folder,
                fileName,
                out var destination,
                out var error) ||
            !DestinationPathSafety.TryValidateDestination(
                plan.RootFor(item),
                destination,
                out error))
        {
            return error;
        }

        var conflict = plan.Items.FirstOrDefault(other =>
            !ReferenceEquals(other, item) &&
            !string.IsNullOrWhiteSpace(other.NewPath) &&
            DestinationPathSafety.PathsReferToSameLocation(other.NewPath, destination));
        if (conflict is not null)
            return $"This filename is already used by another planned destination: {destination}";

        if (Directory.Exists(destination))
            return $"A directory already uses this destination name: {Path.GetFileName(destination)}";

        if (File.Exists(destination) &&
            !DestinationPathSafety.PathsReferToSameLocation(item.OriginalPath, destination))
        {
            return $"This filename already exists: {Path.GetFileName(destination)}";
        }

        return string.Empty;
    }
}
