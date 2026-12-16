using System.Text.Json;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;

namespace MediaMatch.Commands;

public sealed class UndoCommandHandler
{
    private static readonly JsonSerializerOptions ItemSerializerOptions =
        new(JsonSerializerDefaults.Web);
    private readonly IUndoService _undoService;

    public UndoCommandHandler(IUndoService undoService)
    {
        ArgumentNullException.ThrowIfNull(undoService);
        _undoService = undoService;
    }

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
            var previewItems = selected
                .Select(CommandUndoItem.PreviewEntry)
                .ToArray();
            await WriteDiffsAsync(previewItems, context, cancellationToken).ConfigureAwait(false);
            return CommandExecutionResult.SuccessWithItems(
                request.Command,
                previewItems,
                $"Previewed {previewItems.Length} undo operation(s). Re-run with --yes to apply.");
        }

        return request.Last
            ? await ApplyLastAsync(request, selected[0], context, cancellationToken)
                .ConfigureAwait(false)
            : await ApplySessionAsync(request, selected, context, cancellationToken)
                .ConfigureAwait(false);
    }

    private async Task<CommandExecutionResult> ApplyLastAsync(
        UndoRequest request,
        UndoEntry selected,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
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
            $"Reverted {result.SucceededCount} operation(s); " +
            $"{items.Count(item => item.Succeeded != true)} not undone.");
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
            var state = item.Applied
                ? item.Succeeded == true
                    ? CommandItemState.Succeeded
                    : CommandItemState.Failed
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

    private static string FormatJournalSummary(int count) =>
        count == 0
            ? "No undo journal entries found."
            : $"{count} undo journal entr{(count == 1 ? "y" : "ies")} found.";
}
