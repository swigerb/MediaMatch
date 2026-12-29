using System.Text.Json;
using System.Security.Cryptography;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;

namespace MediaMatch.Commands;

public sealed class UndoCommandHandler
{
    private static readonly JsonSerializerOptions ItemSerializerOptions =
        new(JsonSerializerDefaults.Web);
    private readonly IUndoService _undoService;
    private readonly IFileSystem _fileSystem;

    public UndoCommandHandler(
        IUndoService undoService,
        IFileSystem? fileSystem = null)
    {
        ArgumentNullException.ThrowIfNull(undoService);
        _undoService = undoService;
        _fileSystem = fileSystem ?? new PhysicalFileSystem();
    }

    /// <summary>Gets the audit log that receives one <c>undo</c> line per applied undo, if any.</summary>
    public IRenameAuditLog? AuditLog { get; init; }

    /// <summary>Gets the host name recorded in audit lines.</summary>
    public string AuditHost { get; init; } = RenameAuditHosts.Cli;

    /// <summary>Gets the product version recorded in audit lines.</summary>
    public string HostVersion { get; init; } = "unknown";

    /// <summary>
    /// Gets whether a non-interactive undo without <c>--yes</c> is refused with exit 2
    /// (opt-in <c>require_confirm_noninteractive</c>) instead of previewing.
    /// </summary>
    public bool RequireConfirmNonInteractive { get; init; }

    /// <summary>Gets whether an interactive host asks to apply after the preview.</summary>
    public bool PromptToApply { get; init; }

    public async Task<CommandExecutionResult> ExecuteAsync(
        UndoRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var journal = await _undoService.GetJournalAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (request.List)
        {
            var listItems = journal.Select(CommandUndoItem.PreviewEntry).ToArray();
            await WriteDiffsAsync(listItems, context, cancellationToken).ConfigureAwait(false);
            return CommandExecutionResult.SuccessWithItems(
                request.Command,
                listItems,
                FormatJournalSummary(listItems.Length));
        }

        var selected = SelectEntries(request, journal);
        if (selected.Count == 0)
        {
            if (request is { Last: true, Confirmed: true } &&
                await _undoService.IsLastOperationUndoneAsync(cancellationToken).ConfigureAwait(false))
            {
                return CommandExecutionResult.SuccessWithItems(
                    request.Command, Array.Empty<CommandUndoItem>(), "Last operation is already undone; nothing to do.");
            }

            if (request.SessionId is { } sessionId &&
                await _undoService.IsSessionUndoneAsync(sessionId, cancellationToken).ConfigureAwait(false))
            {
                return CommandExecutionResult.SuccessWithItems(
                    request.Command,
                    Array.Empty<CommandUndoItem>(),
                    $"Session '{sessionId}' is already undone; nothing to do.");
            }

            var message = request.SessionId.HasValue
                ? $"No undoable entries found for session '{request.SessionId.Value}'."
                : "No undoable operations are available.";
            return CommandExecutionResult.Failure(
                request.Command,
                message,
                MediaMatchExitCodes.OperationalFailure);
        }

        if (!request.Confirmed)
        {
            if (RequireConfirmNonInteractive && !context.Interaction.CanPrompt)
            {
                return CommandExecutionResult.Failure(
                    request.Command,
                    "require_confirm_noninteractive is enabled: re-run with --yes (or --confirm) to apply this undo; nothing was changed.",
                    MediaMatchExitCodes.UsageOrConfiguration);
            }

            var previewItems = selected
                .Select(CommandUndoItem.PreviewEntry)
                .ToArray();
            await WriteDiffsAsync(previewItems, context, cancellationToken).ConfigureAwait(false);
            var apply = PromptToApply &&
                context.Interaction.CanPrompt &&
                await context.Interaction
                    .ConfirmAsync(
                        $"Apply {previewItems.Length} undo operation(s)?",
                        defaultValue: false,
                        cancellationToken)
                    .ConfigureAwait(false);
            if (!apply)
            {
                return CommandExecutionResult.SuccessWithItems(
                    request.Command,
                    previewItems,
                    $"Previewed {previewItems.Length} undo operation(s). Re-run with --yes to apply.");
            }
        }

        var result = request.Last
            ? await ApplyLastAsync(request, selected[0], context, cancellationToken)
                .ConfigureAwait(false)
            : await ApplySessionAsync(request, selected, context, cancellationToken)
                .ConfigureAwait(false);
        await AuditAsync(selected, result, context).ConfigureAwait(false);
        return result;
    }

    private async Task AuditAsync(
        IReadOnlyList<UndoEntry> selected,
        CommandExecutionResult result,
        CommandExecutionContext context)
    {
        if (AuditLog is null)
            return;
        var outcomes = (result.Items is { ValueKind: JsonValueKind.Array } items
                ? items.Deserialize<CommandUndoItem[]>(ItemSerializerOptions) ?? []
                : [])
            .GroupBy(outcome => outcome.EntryId)
            .ToDictionary(group => group.Key, group => group.First());
        var auditItems = selected
            .Select(entry =>
            {
                outcomes.TryGetValue(entry.EntryId, out var outcome);
                var state = outcome switch
                {
                    { Succeeded: true } => "undone",
                    { Applied: false } => "refused",
                    _ => "failed"
                };
                return new RenameAuditItem(
                    entry.NewPath,
                    entry.OriginalPath,
                    entry.GetActionName().ToLowerInvariant(),
                    state);
            })
            .ToArray();
        try
        {
            await AuditLog
                .AppendAsync(
                    new RenameAuditRecord(
                        DateTimeOffset.UtcNow,
                        selected[0].SessionId,
                        RenameAuditEvents.Undo,
                        AuditHost,
                        HostVersion,
                        auditItems,
                        result.ExitCode),
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            await new CommandEventWriter(context).WriteMessageAsync(
                "Could not write the rename audit log. Check folder permissions.",
                CommandMessageSeverity.Warning).ConfigureAwait(false);
        }
    }

    private async Task<CommandExecutionResult> ApplyLastAsync(
        UndoRequest request,
        UndoEntry selected,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        var error = ValidateEntry(selected);
        if (error is not null)
        {
            var failedItem = CommandUndoItem.PreflightFailure(selected, error);
            await WriteDiffsAsync([failedItem], context, cancellationToken).ConfigureAwait(false);
            return FailureWithItems(
                request.Command,
                [failedItem],
                "Undo preflight failed; no files were changed.");
        }

        var count = await _undoService
            .UndoAsync(1, cancellationToken)
            .ConfigureAwait(false);
        var succeeded = count == 1;
        var item = CommandUndoItem.AppliedEntry(
            selected,
            succeeded,
            succeeded
                ? "Undo completed."
                : "The selected operation could not be undone.");
        await WriteDiffsAsync([item], context, cancellationToken).ConfigureAwait(false);
        return succeeded
            ? CommandExecutionResult.SuccessWithItems(
                request.Command,
                new[] { item },
                "Reverted 1 operation.")
            : FailureWithItems(
                request.Command,
                [item],
                item.Message!);
    }

    private async Task<CommandExecutionResult> ApplySessionAsync(
        UndoRequest request,
        IReadOnlyList<UndoEntry> selected,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        var preflight = selected
            .Select(entry => new UndoPreflightResult(
                entry,
                ValidateEntry(entry)))
            .ToArray();
        if (preflight.Any(result => result.Error is not null))
        {
            var failedItems = preflight
                .Select(result => CommandUndoItem.PreflightFailure(
                    result.Entry,
                    result.Error ??
                    "Session preflight failed; this entry was not applied."))
                .ToArray();
            await WriteDiffsAsync(
                failedItems,
                context,
                cancellationToken).ConfigureAwait(false);
            return FailureWithItems(
                request.Command,
                failedItems,
                "Undo preflight failed; no files were changed.");
        }

        var result = await _undoService
            .UndoSessionAsync(request.SessionId!.Value, cancellationToken)
            .ConfigureAwait(false);
        var resultsByEntry = result.Entries.ToDictionary(entry => entry.EntryId);
        var items = selected
            .Select(entry => resultsByEntry.TryGetValue(entry.EntryId, out var entryResult)
                ? CommandUndoItem.AppliedEntry(entry, entryResult)
                : CommandUndoItem.AppliedEntry(
                    entry,
                    false,
                    "The selected operation was not processed."))
            .ToArray();
        await WriteDiffsAsync(items, context, cancellationToken).ConfigureAwait(false);
        if (items.All(item => item.Succeeded == true))
        {
            return CommandExecutionResult.SuccessWithItems(
                request.Command,
                items,
                $"Reverted {result.SucceededCount} operation(s).");
        }

        return FailureWithItems(
            request.Command,
            items,
            $"Session undo partially applied: reverted {result.SucceededCount} " +
            $"operation(s); {items.Count(item => item.Succeeded != true)} not undone. " +
            "Review the per-entry results before retrying.");
    }

    private string? ValidateEntry(UndoEntry entry)
    {
        if (entry.Action is not (
            RenameAction.Move or
            RenameAction.Copy or
            RenameAction.Hardlink or
            RenameAction.Symlink or
            RenameAction.Reflink or
            RenameAction.Clone))
        {
            return $"Action '{entry.Action}' is not undoable.";
        }

        // Undoing an added file never touches its video, which may be a link itself.
        var originalReparse = entry.IsAddedFile ? null : FindReparsePoint(entry.OriginalPath);
        if (originalReparse is not null)
            return $"Original path traverses a symbolic link or reparse point: {originalReparse}";

        var destinationReparse = FindReparsePoint(
            entry.NewPath,
            includeFinalSegment: entry.Action != RenameAction.Symlink);
        if (destinationReparse is not null)
            return $"Destination path traverses a symbolic link or reparse point: {destinationReparse}";

        if (entry.DisplacedPath is not null)
        {
            var recoveryReparse = FindReparsePoint(
                entry.DisplacedPath,
                includeFinalSegment: true);
            if (recoveryReparse is not null)
                return $"Displaced recovery path traverses a symbolic link or reparse point: {recoveryReparse}";

            var replacementError = ValidateReplacementEvidence(entry);
            if (replacementError is not null)
                return replacementError;
        }

        if (entry.Action == RenameAction.Symlink)
        {
            try
            {
                var link = new FileInfo(entry.NewPath);
                if (link.LinkTarget is null)
                    return "Destination is not a symbolic link.";

                var target = link.ResolveLinkTarget(returnFinalTarget: true);
                if (target is null ||
                    !string.Equals(
                        target.FullName,
                        Path.GetFullPath(entry.OriginalPath),
                        OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal))
                {
                    return "Destination symbolic link no longer targets the original path.";
                }
            }
            catch (Exception ex) when (ex is
                ArgumentException or
                IOException or
                NotSupportedException or
                PathTooLongException or
                UnauthorizedAccessException)
            {
                return $"Destination symbolic link could not be validated safely ({ex.GetType().Name}).";
            }
        }

        if (!_fileSystem.FileExists(entry.NewPath))
            return "Destination is missing.";

        if (entry.DestinationLength is null ||
            entry.DestinationLastWriteTimeUtc is null)
        {
            return "Destination identity was not recorded; unsafe to undo.";
        }

        var destinationIdentity = _fileSystem.GetFileArtifactIdentity(entry.NewPath);
        if (destinationIdentity is null ||
            destinationIdentity.Length != entry.DestinationLength ||
            destinationIdentity.LastWriteTimeUtc != entry.DestinationLastWriteTimeUtc ||
            entry.DestinationCreationTimeUtc is not null &&
                destinationIdentity.CreationTimeUtc != entry.DestinationCreationTimeUtc)
        {
            return "Destination changed after it was created.";
        }

        if (entry.Action == RenameAction.Move)
        {
            if (_fileSystem.FileExists(entry.OriginalPath))
            {
                var originalIdentity =
                    _fileSystem.GetFileArtifactIdentity(entry.OriginalPath);
                var pathsReferToSameLocation =
                    string.Equals(
                        Path.GetFullPath(entry.OriginalPath),
                        Path.GetFullPath(entry.NewPath),
                        OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal);
                if (entry.DisplacedPath is not null ||
                    !pathsReferToSameLocation ||
                    originalIdentity != destinationIdentity)
                    return "Original path is no longer free.";
            }

            return null;
        }

        if (!entry.IsAddedFile && !_fileSystem.FileExists(entry.OriginalPath))
            return "Original source is missing; unsafe to delete the destination.";

        return null;
    }

    private string? ValidateReplacementEvidence(UndoEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.DisplacedPath) ||
            string.IsNullOrWhiteSpace(entry.DisplacedSha256) ||
            string.IsNullOrWhiteSpace(entry.CreatedContentSha256))
        {
            return "Replacement recovery evidence is incomplete; unsafe to undo.";
        }
        if (string.Equals(
                Path.GetFullPath(entry.NewPath),
                Path.GetFullPath(entry.DisplacedPath),
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal))
        {
            return "Destination and displaced recovery paths are the same location.";
        }
        if (!_fileSystem.FileExists(entry.DisplacedPath))
            return "Displaced content is missing; unsafe to undo.";

        if (!PathHashMatches(entry.NewPath, entry.CreatedContentSha256))
            return "Created destination content changed; unsafe to undo.";
        if (!PathHashMatches(entry.DisplacedPath, entry.DisplacedSha256))
            return "Displaced content changed; unsafe to undo.";

        return null;
    }

    private static bool PathHashMatches(string path, string expected)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            return string.Equals(
                Convert.ToHexString(SHA256.HashData(stream)),
                expected,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is
            IOException or
            UnauthorizedAccessException or
            NotSupportedException)
        {
            return false;
        }
    }

    private static string? FindReparsePoint(
        string path,
        bool includeFinalSegment = true)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root))
                return "Path has no root.";

            var current = root;
            var remainder = fullPath[root.Length..];
            var segments = remainder.Split(
                         Path.DirectorySeparatorChar,
                         Path.AltDirectorySeparatorChar);
            var segmentCount = segments.Count(segment => !string.IsNullOrWhiteSpace(segment));
            var visited = 0;
            foreach (var segment in segments)
            {
                if (string.IsNullOrWhiteSpace(segment))
                    continue;

                current = Path.Combine(current, segment);
                visited++;
                if (!includeFinalSegment && visited == segmentCount)
                    break;
                if (!File.Exists(current) && !Directory.Exists(current))
                    continue;

                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return current;
            }

            return null;
        }
        catch (Exception ex) when (ex is
            ArgumentException or
            IOException or
            NotSupportedException or
            PathTooLongException or
            UnauthorizedAccessException)
        {
            return $"Path could not be validated safely ({ex.GetType().Name}).";
        }
    }

    private static IReadOnlyList<UndoEntry> SelectEntries(
        UndoRequest request,
        IReadOnlyList<UndoEntry> journal)
    {
        var undoable = journal
            .Where(entry => IsUndoable(entry.State))
            .ToArray();
        if (request.Last)
            return undoable.Take(1).ToArray();
        return undoable
            .Where(entry => entry.SessionId == request.SessionId)
            .ToArray();
    }

    private static bool IsUndoable(UndoEntryState state) =>
        state is UndoEntryState.Committed or UndoEntryState.RollbackFailed;

    private static async Task WriteDiffsAsync(
        IReadOnlyList<CommandUndoItem> items,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (context.OutputOptions.Format != CommandOutputFormat.Table ||
            context.OutputOptions.Quiet)
        {
            return;
        }

        var writer = new CommandEventWriter(context);
        foreach (var item in items)
        {
            var state = item.Succeeded == false
                ? CommandItemState.Failed
                : item.Applied
                    ? CommandItemState.Succeeded
                    : CommandItemState.Pending;
            await writer.WriteDiffAsync(
                item.NewPath,
                item.Original,
                state,
                messages: item.Message is null ? null : [item.Message],
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private static CommandExecutionResult FailureWithItems(
        string command,
        IReadOnlyList<CommandUndoItem> items,
        string message) =>
        new(
            command,
            "error",
            MediaMatchExitCodes.OperationalFailure,
            JsonSerializer.SerializeToElement(items, ItemSerializerOptions),
            [message],
            message);

    private sealed record UndoPreflightResult(
        UndoEntry Entry,
        string? Error);

    private static string FormatJournalSummary(int count) =>
        count == 0
            ? "No undo journal entries found."
            : $"{count} undo journal entr{(count == 1 ? "y" : "ies")} found.";
}
