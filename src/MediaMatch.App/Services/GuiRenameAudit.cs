using MediaMatch.App.ViewModels;
using MediaMatch.Application.Services;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;

namespace MediaMatch.App.Services;

internal static class GuiRenameAudit
{
    internal const string Warning = "Could not write the rename audit log. Check folder permissions.";

    internal static Task<bool> AppendApplyAsync(
        IRenameAuditLog audit, ILogger logger, FileOrganizationPlan plan, BatchJob? job)
    {
        var exitCode = job switch
        {
            { Status: BatchStatus.Completed, FailedCount: 0 } => 0,
            { Status: BatchStatus.Cancelled } => 130,
            _ => 1
        };
        var action = plan.Action.ToString().ToLowerInvariant();
        var items = job is null
            ? plan.Items.Select(item => new RenameAuditItem(
                item.OriginalPath, item.NewPath, action, "failed"))
            : job.Files.Select(item => new RenameAuditItem(
                item.FilePath, item.NewPath, action, item.Status switch
                {
                    BatchFileStatus.Success => "applied",
                    BatchFileStatus.Failed => "failed",
                    _ => "refused"
                }));
        return AppendAsync(audit, logger, plan.Id, RenameAuditEvents.Apply, items, exitCode);
    }

    internal static Task<bool> AppendUndoAsync(
        IRenameAuditLog audit, ILogger logger, HistorySessionViewModel session, UndoSessionResult result)
    {
        var actions = session.Entries.ToLookup(entry => entry.EntryId, entry => entry.Action.ToString().ToLowerInvariant());
        return AppendAsync(audit, logger, session.SessionId, RenameAuditEvents.Undo,
            result.Entries.Select(entry => new RenameAuditItem(
                entry.NewPath, entry.OriginalPath, actions[entry.EntryId].FirstOrDefault() ?? "undo",
                entry.Success ? "undone" : "refused")),
            result.NotUndoneCount == 0 ? 0 : 1);
    }

    private static async Task<bool> AppendAsync(
        IRenameAuditLog audit, ILogger logger, Guid id, string operation, IEnumerable<RenameAuditItem> items, int exitCode)
    {
        try
        {
            await audit.AppendAsync(new RenameAuditRecord(
                DateTimeOffset.UtcNow, id, operation, RenameAuditHosts.Gui,
                AppVersionFormatter.GetInformationalVersion(typeof(GuiRenameAudit).Assembly),
                items.ToArray(), exitCode), CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            // A completed mutation must not look like a failed file operation on a log write error.
            logger.LogWarning(ex, "Could not audit {Operation} for batch {BatchId}", operation, id);
            return false;
        }
    }
}
