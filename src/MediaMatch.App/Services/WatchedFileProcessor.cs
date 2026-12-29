using MediaMatch.App.ViewModels;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;

namespace MediaMatch.App.Services;

/// <summary>What happened to one new file from the watched folder.</summary>
public enum WatchedFileResult
{
    /// <summary>It has a confident match that waits for a review.</summary>
    Matched,

    /// <summary>It has no confident match, or its new name is taken.</summary>
    NeedsReview,

    /// <summary>It was renamed automatically.</summary>
    Renamed,

    /// <summary>It already has the right name and place.</summary>
    NothingToDo,

    /// <summary>It has no match, but a metadata service didn't answer, so a later try may succeed.</summary>
    ServiceUnavailable,

    /// <summary>The file or its subtitle is still changing.</summary>
    NotFinished
}

/// <summary>Matches new files from the watched folder, and renames confident matches if that is on.</summary>
public interface IWatchedFileProcessor
{
    /// <summary>Handles finished files and returns one result for each, in the same order.</summary>
    Task<IReadOnlyList<WatchedFileResult>> ProcessAsync(
        IReadOnlyList<WatchedFile> files,
        FolderWatcher watcher,
        AppSettings settings,
        CancellationToken ct);
}

/// <inheritdoc />
internal sealed class WatchedFileProcessor(
    IOptionsRenamePreviewService preview,
    IRenameRequestPlanner planner,
    IBatchOperationService batch,
    PostProcessPipeline postProcess,
    IMediaServerRefresher mediaServers,
    IRenameAuditLog audit,
    ILogger<WatchedFileProcessor> logger,
    IProviderFailureDiagnostics? diagnostics = null) : IWatchedFileProcessor
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public async Task<IReadOnlyList<WatchedFileResult>> ProcessAsync(
        IReadOnlyList<WatchedFile> files,
        FolderWatcher watcher,
        AppSettings settings,
        CancellationToken ct)
    {
        using var failures = diagnostics?.BeginScope(captureUnavailable: true);
        var plan = await PreviewAsync(files, settings, ct).ConfigureAwait(false);
        var serviceFailed = failures is not null &&
            (failures.Failures.Count > 0 || failures.SkippedProviders.Count > 0);

        var results = new List<WatchedFileResult>(files.Count);
        var renamed = new List<FileOrganizationResult>();
        try
        {
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                results.Add(await HandleAsync(file).ConfigureAwait(false));
            }
        }
        finally
        {
            if (renamed.Count > 0)
                await RefreshLibrariesAsync(renamed).ConfigureAwait(false);
        }

        return results;

        async Task<WatchedFileResult> HandleAsync(WatchedFile file)
        {
            var item = plan.Items.FirstOrDefault(item => PathComparer.Equals(item.OriginalPath, file.Path));
            if (item is null)
                return WatchedFileResult.NeedsReview;
            var unit = item.UnitId == Guid.Empty
                ? [item]
                : plan.Items.Where(other => other.UnitId == item.UnitId).ToArray();
            if (unit.All(member =>
                    FileOrganizationNoOp.IsSameFileDestination(member, plan.Action) ||
                    FileOrganizationNoOp.HasAlreadyOrganizedMessage(member)))
                return WatchedFileResult.NothingToDo;
            if (serviceFailed && item is { Success: false, Candidates: null or { Count: 0 } })
                return WatchedFileResult.ServiceUnavailable;
            if (!unit.All(IsReadyToRename))
                return WatchedFileResult.NeedsReview;
            if (!settings.FolderWatch.RenameAutomatically || file.NeedsReview)
                return WatchedFileResult.Matched;
            if (!FolderWatcher.IsStillFinished(file) ||
                !unit.All(member => ReferenceEquals(member, item) || watcher.IsCompanionFinished(member.OriginalPath)))
                return WatchedFileResult.NotFinished;

            return await RenameAsync(plan with { Id = Guid.NewGuid(), Items = unit }, settings, renamed, ct)
                .ConfigureAwait(false)
                ? WatchedFileResult.Renamed
                : WatchedFileResult.NeedsReview;
        }

        bool IsReadyToRename(FileOrganizationResult item) =>
            HomeWorkflowState.IsSafeForInitialSelection(item) &&
            !string.IsNullOrWhiteSpace(item.NewPath) &&
            (PathComparer.Equals(item.OriginalPath, item.NewPath) || !File.Exists(item.NewPath)) &&
            plan.Items.Count(other => PathComparer.Equals(other.NewPath, item.NewPath)) == 1;
    }

    // The same steps as the Rename page, without a preset or a person who chooses between candidates.
    private async Task<FileOrganizationPlan> PreviewAsync(
        IReadOnlyList<WatchedFile> files, AppSettings settings, CancellationToken ct)
    {
        var paths = files.Select(file => file.Path).ToArray();
        var action = settings.FolderWatch.Action is RenameAction.Copy or RenameAction.Hardlink
            ? settings.FolderWatch.Action
            : RenameAction.Move;
        var request = planner.Plan(settings, paths, new RenameRequestOptions());
        var destinations = request.CreateDestinations();
        var previewBatch = new PreviewBatch();
        var plans = await PreviewBatch.PreviewGroupsAsync(
            paths.GroupBy(path => (request.Targets[path].Pattern, Root: destinations.RootFor(path))),
            (group, token) => preview.PreviewPlanAsync(
                group.ToArray(),
                group.Key.Pattern,
                group.Key.Root,
                action,
                new MatchingOptions { DeferCompanionExpansion = true, PreviewBatch = previewBatch },
                token),
            ct).ConfigureAwait(false);
        var plan = new FileOrganizationPlan(
            Guid.NewGuid(),
            destinations.OutputRoot,
            action,
            plans.SelectMany(group => group.Items).Select(destinations.Resolve).ToArray(),
            settings.RemoveEmptySourceFolders ? new[] { Path.GetFullPath(settings.FolderWatch.Folder) } : null);
        return CompanionPlanBuilder.Expand(plan, settings.RenameCompanionFiles, settings.RenameCompanionFiles);
    }

    // One plan for each video, because a failure takes back everything in its plan.
    private async Task<bool> RenameAsync(
        FileOrganizationPlan plan, AppSettings settings, List<FileOrganizationResult> renamed, CancellationToken ct)
    {
        BatchJob? job = null;
        try
        {
            job = await batch.ExecuteAsync(plan, progress: null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "An automatic rename failed");
        }

        await GuiRenameAudit.AppendApplyAsync(audit, logger, plan, job).ConfigureAwait(false);
        if (job is not { Status: BatchStatus.Completed, FailedCount: 0, CompletedCount: > 0 })
            return false;

        var completed = job.Files
            .Where(file => file.Status == BatchFileStatus.Success && file.NewPath is not null)
            .Join(plan.Items, file => file.FilePath, item => item.OriginalPath,
                (file, item) => item with { NewPath = file.NewPath }, PathComparer)
            .ToArray();
        renamed.AddRange(completed);
        await SaveChosenFilesAsync(completed, settings, ct).ConfigureAwait(false);
        return true;
    }

    private async Task SaveChosenFilesAsync(
        IReadOnlyList<FileOrganizationResult> completed, AppSettings settings, CancellationToken ct)
    {
        var actions = settings.SavedFiles.GetActionNames();
        if (actions.Count == 0)
            return;

        try
        {
            foreach (var item in completed)
                await postProcess.ExecuteAsync(item, actions, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The rename itself is done, so nothing here may make it look failed.
            logger.LogWarning(ex, "Could not save files beside an automatically renamed video");
        }
    }

    private async Task RefreshLibrariesAsync(IReadOnlyList<FileOrganizationResult> renamed)
    {
        try
        {
            await mediaServers.RefreshAsync(renamed).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Library refresh after automatic renames failed");
        }
    }
}
