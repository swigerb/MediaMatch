using MediaMatch.Core.Models;

namespace MediaMatch.Core.Services;

/// <summary>Persists individual file mutations using write-ahead journal transitions.</summary>
public interface IUndoJournalService
{
    /// <summary>Durably records an entry before its filesystem mutation.</summary>
    Task<Guid> RecordPendingAsync(
        UndoEntry entry,
        Guid sessionId,
        CancellationToken ct = default);

    /// <summary>Marks a pending entry committed after its mutation completes.</summary>
    Task CommitAsync(
        Guid entryId,
        long? destinationLength,
        DateTime? destinationLastWriteTimeUtc,
        CancellationToken ct = default);

    /// <summary>Marks a pending entry as failed without removing its audit record.</summary>
    Task MarkFailedAsync(
        Guid entryId,
        string reason,
        CancellationToken ct = default);

    /// <summary>Marks a committed entry rolled back after a later batch failure.</summary>
    Task MarkRolledBackAsync(
        Guid entryId,
        CancellationToken ct = default);
}
