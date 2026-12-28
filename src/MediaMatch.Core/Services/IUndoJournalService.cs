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
        CancellationToken ct = default,
        DateTime? destinationCreationTimeUtc = null,
        IReadOnlyList<string>? createdDirectories = null);

    /// <summary>Records the empty source folders that were removed after a committed move.</summary>
    Task RecordRemovedDirectoriesAsync(
        Guid entryId,
        IReadOnlyList<string> removedDirectories,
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

    /// <summary>Durably records that an undo is about to mutate the filesystem.</summary>
    Task MarkUndoingAsync(
        Guid entryId,
        CancellationToken ct = default);

    /// <summary>Durably records that an undo mutation completed.</summary>
    Task MarkUndoneAsync(
        Guid entryId,
        CancellationToken ct = default);

    /// <summary>Durably records that rollback is about to mutate the filesystem.</summary>
    Task MarkRollbackPendingAsync(
        Guid entryId,
        CancellationToken ct = default);

    /// <summary>Records a rollback refusal or failure while retaining a recoverable entry.</summary>
    Task MarkRollbackFailedAsync(
        Guid entryId,
        string reason,
        CancellationToken ct = default);
}
