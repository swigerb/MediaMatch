using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Services;

public static class FileOrganizationNoOp
{
    public const string Message = "Already organized. Nothing to apply.";

    public static bool IsSameFileDestination(
        string source,
        string? destination,
        RenameAction action)
    {
        if (string.IsNullOrWhiteSpace(destination))
            return false;

        if (DestinationPathSafety.PathsAreOrdinallyIdentical(source, destination))
            return true;

        return action is RenameAction.Copy
                or RenameAction.Hardlink
                or RenameAction.Symlink
                or RenameAction.Reflink
                or RenameAction.Clone &&
            DestinationPathSafety.PathsReferToSameLocation(source, destination);
    }

    public static bool IsSameFileDestination(
        FileOrganizationResult result,
        RenameAction action) =>
        result.Success &&
        IsSameFileDestination(result.OriginalPath, result.NewPath, action);

    public static bool HasAlreadyOrganizedMessage(FileOrganizationResult result) =>
        result.Warnings.Any(warning =>
            warning.Contains(
                Message,
                StringComparison.OrdinalIgnoreCase));

    public static FileOrganizationResult MarkAlreadyOrganized(
        FileOrganizationResult result,
        RenameAction action)
    {
        if (!IsSameFileDestination(result, action) ||
            HasAlreadyOrganizedMessage(result))
        {
            return result;
        }

        return result with
        {
            Warnings = [.. result.Warnings, Message]
        };
    }

    public static FileOrganizationPlan MarkAlreadyOrganized(
        FileOrganizationPlan plan) =>
        plan with
        {
            Items = plan.Items
                .Select(item => MarkAlreadyOrganized(item, plan.Action))
                .ToArray()
        };
}
