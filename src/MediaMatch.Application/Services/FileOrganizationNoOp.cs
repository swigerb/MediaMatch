using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Application.Services;

public static class FileOrganizationNoOp
{
    public const string Message = "Already organized. Nothing to apply.";

    public static bool IsSameFileDestination(
        string source,
        string? destination,
        RenameAction action,
        IFileIdentityProvider? fileIdentityProvider = null,
        ILogger? logger = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(destination))
                return false;

            if (DestinationPathSafety.PathsAreOrdinallyIdentical(source, destination))
                return true;

            if (UsesIdentityForNoOp(action) &&
                fileIdentityProvider is not null &&
                File.Exists(source) &&
                File.Exists(destination))
            {
                try
                {
                    var sameIdentity =
                        fileIdentityProvider.AreSameFile(source, destination);
                    if (sameIdentity.HasValue)
                    {
                        if (!sameIdentity.Value)
                            return false;

                        if (!CaseSafeFileMove.IsCaseOnlyRename(source, destination))
                            return true;
                    }
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(
                        ex,
                        "File identity comparison failed for {SourcePath} and {DestinationPath}; path comparison will be used",
                        source,
                        destination);
                }
            }

            return action is RenameAction.Copy
                    or RenameAction.Hardlink
                    or RenameAction.Symlink
                    or RenameAction.Reflink
                    or RenameAction.Clone &&
                DestinationPathSafety.PathsReferToSameLocation(source, destination);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(
                ex,
                "Could not safely compare {SourcePath} and {DestinationPath}; paths will be treated as different",
                source,
                destination);
            return false;
        }
    }

    public static bool IsSameFileDestination(
        FileOrganizationResult result,
        RenameAction action,
        IFileIdentityProvider? fileIdentityProvider = null,
        ILogger? logger = null) =>
        result.Success &&
        IsSameFileDestination(
            result.OriginalPath,
            result.NewPath,
            action,
            fileIdentityProvider,
            logger);

    public static bool HasAlreadyOrganizedMessage(FileOrganizationResult result) =>
        result.Warnings.Any(warning =>
            warning.Contains(
                Message,
                StringComparison.OrdinalIgnoreCase));

    private static bool UsesIdentityForNoOp(RenameAction action) =>
        action is not (RenameAction.Hardlink or RenameAction.Symlink);

    public static FileOrganizationResult MarkAlreadyOrganized(
        FileOrganizationResult result,
        RenameAction action,
        IFileIdentityProvider? fileIdentityProvider = null,
        ILogger? logger = null)
    {
        if (!IsSameFileDestination(
                result,
                action,
                fileIdentityProvider,
                logger) ||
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
        FileOrganizationPlan plan,
        IFileIdentityProvider? fileIdentityProvider = null,
        ILogger? logger = null) =>
        plan with
        {
            Items = plan.Items
                .Select(item => MarkAlreadyOrganized(
                    item,
                    plan.Action,
                    fileIdentityProvider,
                    logger))
                .ToArray()
        };
}
