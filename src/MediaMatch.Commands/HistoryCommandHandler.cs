using System.Globalization;
using MediaMatch.Application.Services;

namespace MediaMatch.Commands;

/// <summary>Executes <c>history list|show|export|clear</c> over the shared rename history service.</summary>
public sealed class HistoryCommandHandler
{
    private readonly IRenameHistoryService _history;

    public HistoryCommandHandler(IRenameHistoryService history)
    {
        ArgumentNullException.ThrowIfNull(history);
        _history = history;
    }

    public Task<CommandExecutionResult> ExecuteAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken ct = default) =>
        request switch
        {
            HistoryListRequest list => ListAsync(list, context, ct),
            HistoryShowRequest show => ShowAsync(show, context, ct),
            HistoryExportRequest export => ExportAsync(export, context, ct),
            HistoryClearRequest clear => ClearAsync(clear, context, ct),
            _ => throw new ArgumentException($"Unsupported history request {request.GetType().Name}.", nameof(request))
        };

    private async Task<CommandExecutionResult> ListAsync(
        HistoryListRequest request,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        var batches = await _history.GetBatchesAsync(ct).ConfigureAwait(false);
        var items = batches
            .Take(request.Limit ?? int.MaxValue)
            .Select(batch => new
            {
                batchId = batch.HasStableIdentities ? batch.SessionId.ToString("D") : null,
                timestamp = batch.Timestamp,
                fileCount = batch.FileCount,
                undoableCount = batch.UndoableCount,
                mediaType = batch.MediaType.ToString().ToLowerInvariant(),
                actions = batch.Entries
                    .Select(entry => entry.Action.ToString().ToLowerInvariant())
                    .Distinct(StringComparer.Ordinal)
                    .ToArray()
            })
            .ToArray();
        if (IsTable(context))
        {
            var writer = new CommandEventWriter(context);
            foreach (var item in items)
            {
                await writer.WriteMessageAsync(
                    $"{item.timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}\t" +
                    $"{item.batchId ?? "(legacy, not addressable)"}\t{item.fileCount} file(s)\t" +
                    $"{item.undoableCount} undoable\t{item.mediaType}\t{string.Join(',', item.actions)}",
                    cancellationToken: ct).ConfigureAwait(false);
            }
        }

        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            items,
            items.Length == 0
                ? "No rename history."
                : items.Any(item => item.undoableCount > 0 && item.batchId is not null)
                    ? $"{items.Length} rename batch(es). Undo one with 'mediamatch undo <batch-id> --yes'."
                    : $"{items.Length} rename batch(es). No listed batches are available to undo.");
    }

    private async Task<CommandExecutionResult> ShowAsync(
        HistoryShowRequest request,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        var batch = await _history.FindAsync(request.SessionId, ct).ConfigureAwait(false);
        if (batch is null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                $"No rename batch found for '{request.SessionId:D}'. Use 'mediamatch history list' to find batch IDs.",
                MediaMatchExitCodes.OperationalFailure);
        }

        var items = batch.Entries
            .Select(entry => new
            {
                entryId = entry.EntryId == Guid.Empty ? null : entry.EntryId.ToString("D"),
                timestamp = entry.Timestamp,
                action = entry.Action.ToString().ToLowerInvariant(),
                state = entry.State.ToString().ToLowerInvariant(),
                mediaType = entry.MediaType.ToString().ToLowerInvariant(),
                originalPath = entry.OriginalPath,
                newPath = entry.NewPath
            })
            .ToArray();
        if (IsTable(context))
        {
            var writer = new CommandEventWriter(context);
            foreach (var item in items)
            {
                await writer.WriteMessageAsync(
                    $"{item.state}\t{item.action}\t{item.originalPath} -> {item.newPath}",
                    cancellationToken: ct).ConfigureAwait(false);
            }
        }

        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            items,
            $"Batch {batch.SessionId:D}: {batch.FileCount} file(s), {batch.UndoableCount} undoable.");
    }

    private async Task<CommandExecutionResult> ExportAsync(
        HistoryExportRequest request,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        var format = request.ExportFormat.Equals("csv", StringComparison.OrdinalIgnoreCase)
            ? RenameHistoryExportFormat.Csv
            : RenameHistoryExportFormat.Json;
        var content = await _history.ExportAsync(format, ct).ConfigureAwait(false);
        var formatName = format.ToString().ToLowerInvariant();
        if (request.Destination is null)
        {
            if (IsTable(context))
            {
                await new CommandEventWriter(context)
                    .WriteMessageAsync(content.TrimEnd('\r', '\n'), cancellationToken: ct)
                    .ConfigureAwait(false);
                return new CommandExecutionResult(
                    request.Command,
                    "success",
                    MediaMatchExitCodes.Success,
                    Errors: []);
            }

            return CommandExecutionResult.SuccessWithItems(
                request.Command,
                new { format = formatName, content });
        }

        var path = Path.GetFullPath(request.Destination, context.WorkingDirectory);
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
            await using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false));
            await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
        }
        catch (IOException) when (File.Exists(path))
        {
            return CommandExecutionResult.Failure(
                request.Command,
                $"Export destination already exists; choose a new file: {path}",
                MediaMatchExitCodes.OperationalFailure);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                $"Could not write the export ({ex.GetType().Name}): {path}",
                MediaMatchExitCodes.OperationalFailure);
        }

        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            new { format = formatName, path },
            $"Exported rename history to {path}.");
    }

    private async Task<CommandExecutionResult> ClearAsync(
        HistoryClearRequest request,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        if (!request.Confirmed)
        {
            if (request.Output.Batch || request.Output.Format == CommandOutputFormat.Json || !context.Interaction.CanPrompt)
            {
                return CommandExecutionResult.Failure(
                    request.Command,
                    "history clear removes the ability to undo; re-run with --yes (or --confirm) in non-interactive mode.",
                    MediaMatchExitCodes.UsageOrConfiguration);
            }

            var confirmed = await context.Interaction
                .ConfirmAsync(
                    "Clear all rename history? Cleared batches can no longer be undone.",
                    defaultValue: false,
                    ct)
                .ConfigureAwait(false);
            if (!confirmed)
            {
                return CommandExecutionResult.Failure(
                    request.Command,
                    "History clear cancelled; nothing was changed.",
                    MediaMatchExitCodes.Cancelled);
            }
        }

        var count = (await _history.GetBatchesAsync(ct).ConfigureAwait(false)).Count;
        await _history.ClearAsync(ct).ConfigureAwait(false);
        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            new { clearedBatches = count },
            $"Cleared {count} rename batch(es). No files were changed.");
    }

    private static bool IsTable(CommandExecutionContext context) =>
        context.OutputOptions.Format == CommandOutputFormat.Table && !context.OutputOptions.Quiet;
}
