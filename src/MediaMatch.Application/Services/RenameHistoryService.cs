using System.Globalization;
using System.Text;
using System.Text.Json;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;

namespace MediaMatch.Application.Services;

/// <summary>Export formats supported by <see cref="IRenameHistoryService"/>.</summary>
public enum RenameHistoryExportFormat
{
    Json,
    Csv
}

/// <summary>A batch of rename operations grouped by stable session identity.</summary>
/// <param name="SessionId">The batch identity; <see cref="Guid.Empty"/> for legacy timestamp groups.</param>
/// <param name="Timestamp">The earliest entry timestamp in the batch.</param>
/// <param name="Entries">The journal entries in journal order.</param>
public sealed record RenameHistoryBatch(
    Guid SessionId,
    DateTimeOffset Timestamp,
    IReadOnlyList<UndoEntry> Entries)
{
    /// <summary>Gets the number of files in the batch.</summary>
    public int FileCount => Entries.Count;

    /// <summary>Gets the number of entries that are still undoable.</summary>
    public int UndoableCount => Entries.Count(entry => RenameHistoryService.IsUndoable(entry.State));

    /// <summary>Gets the most common media type in the batch.</summary>
    public MediaType MediaType => Entries
        .GroupBy(entry => entry.MediaType)
        .OrderByDescending(group => group.Count())
        .First()
        .Key;

    /// <summary>Gets whether the batch and its entries have unique stable identities.</summary>
    public bool HasStableIdentities =>
        SessionId != Guid.Empty &&
        Entries.All(entry => entry.EntryId != Guid.Empty) &&
        Entries.Select(entry => entry.EntryId).Distinct().Count() == Entries.Count;
}

/// <summary>Host-neutral rename history: batch grouping, export, and clear over the undo journal.</summary>
public interface IRenameHistoryService
{
    /// <summary>Returns all batches, newest first.</summary>
    Task<IReadOnlyList<RenameHistoryBatch>> GetBatchesAsync(CancellationToken ct = default);

    /// <summary>Returns the batch with the given stable identity, or null.</summary>
    Task<RenameHistoryBatch?> FindAsync(Guid sessionId, CancellationToken ct = default);

    /// <summary>Exports the complete journal in the requested format.</summary>
    Task<string> ExportAsync(RenameHistoryExportFormat format, CancellationToken ct = default);

    /// <summary>Clears all history. This also removes the ability to undo recorded batches.</summary>
    Task ClearAsync(CancellationToken ct = default);
}

/// <summary>Default <see cref="IRenameHistoryService"/> implementation over <see cref="IUndoService"/>.</summary>
public sealed class RenameHistoryService : IRenameHistoryService
{
    /// <summary>The timestamp gap that separates legacy entries without a session identity.</summary>
    public static readonly TimeSpan LegacySessionGap = TimeSpan.FromSeconds(60);

    // Identical to the GUI History export so the view model can adopt this service unchanged.
    private static readonly JsonSerializerOptions ExportJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IUndoService _undoService;

    public RenameHistoryService(IUndoService undoService)
    {
        ArgumentNullException.ThrowIfNull(undoService);
        _undoService = undoService;
    }

    public async Task<IReadOnlyList<RenameHistoryBatch>> GetBatchesAsync(CancellationToken ct = default)
    {
        var journal = await _undoService.GetJournalAsync(includeUndone: true).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return Group(journal);
    }

    public async Task<RenameHistoryBatch?> FindAsync(Guid sessionId, CancellationToken ct = default)
    {
        if (sessionId == Guid.Empty)
            return null;
        var batches = await GetBatchesAsync(ct).ConfigureAwait(false);
        return batches.FirstOrDefault(batch => batch.SessionId == sessionId);
    }

    public async Task<string> ExportAsync(
        RenameHistoryExportFormat format,
        CancellationToken ct = default)
    {
        var journal = await _undoService.GetJournalAsync(includeUndone: true).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return format switch
        {
            RenameHistoryExportFormat.Json => JsonSerializer.Serialize(journal, ExportJsonOptions),
            RenameHistoryExportFormat.Csv => ToCsv(journal),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null)
        };
    }

    public Task ClearAsync(CancellationToken ct = default) => _undoService.ClearAsync(ct);

    /// <summary>
    /// Groups journal entries by stable session identity, with timestamp grouping only for
    /// legacy records that have no identity. Batches are ordered newest first.
    /// </summary>
    public static IReadOnlyList<RenameHistoryBatch> Group(IReadOnlyList<UndoEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
            return [];

        var batches = entries
            .Where(entry => entry.SessionId != Guid.Empty)
            .GroupBy(entry => entry.SessionId)
            .Select(group => Create(group.ToList()))
            .ToList();
        batches.AddRange(GroupLegacy(entries.Where(entry => entry.SessionId == Guid.Empty).ToList()));
        return batches.OrderByDescending(batch => batch.Timestamp).ToList();
    }

    internal static bool IsUndoable(UndoEntryState state) =>
        state is UndoEntryState.Committed or UndoEntryState.RollbackFailed;

    private static RenameHistoryBatch Create(IReadOnlyList<UndoEntry> entries) =>
        new(entries[0].SessionId, entries.Min(entry => entry.Timestamp), entries);

    private static IEnumerable<RenameHistoryBatch> GroupLegacy(IReadOnlyList<UndoEntry> entries)
    {
        if (entries.Count == 0)
            yield break;

        var sorted = entries.OrderByDescending(entry => entry.Timestamp).ToList();
        var current = new List<UndoEntry> { sorted[0] };
        for (var index = 1; index < sorted.Count; index++)
        {
            if (current[^1].Timestamp - sorted[index].Timestamp <= LegacySessionGap)
            {
                current.Add(sorted[index]);
                continue;
            }

            yield return Create(current);
            current = [sorted[index]];
        }

        yield return Create(current);
    }

    private static string ToCsv(IReadOnlyList<UndoEntry> journal)
    {
        var builder = new StringBuilder();
        builder.Append("sessionId,entryId,timestamp,action,state,mediaType,originalPath,newPath\r\n");
        foreach (var entry in journal)
        {
            builder
                .Append(entry.SessionId.ToString("D")).Append(',')
                .Append(entry.EntryId.ToString("D")).Append(',')
                .Append(entry.Timestamp.ToString("O", CultureInfo.InvariantCulture)).Append(',')
                .Append(entry.Action.ToString().ToLowerInvariant()).Append(',')
                .Append(entry.State.ToString().ToLowerInvariant()).Append(',')
                .Append(entry.MediaType.ToString().ToLowerInvariant()).Append(',')
                .Append(Escape(entry.OriginalPath)).Append(',')
                .Append(Escape(entry.NewPath)).Append("\r\n");
        }

        return builder.ToString();
    }

    private static string Escape(string value)
    {
        // Neutralize spreadsheet formula injection before applying RFC 4180 quoting.
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }
}
