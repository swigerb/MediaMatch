using MediaMatch.Core.Models;

namespace MediaMatch.Core.Services;

/// <summary>
/// Maintains a journal of rename operations and supports undoing them.
/// </summary>
public interface IUndoService
{
    /// <summary>
    /// Record rename operations for future undo.
    /// </summary>
    /// <param name="entries">The undo entries to record.</param>
    Task RecordAsync(IReadOnlyList<UndoEntry> entries);

    /// <summary>Records entries as one stable undo session.</summary>
    /// <param name="entries">The entries to record.</param>
    /// <param name="sessionId">The stable identity of the batch.</param>
    /// <param name="ct">A cancellation token.</param>
    Task RecordAsync(
        IReadOnlyList<UndoEntry> entries,
        Guid sessionId,
        CancellationToken ct = default);

    /// <summary>
    /// Undo the last <paramref name="count"/> operations.
    /// </summary>
    /// <param name="count">The number of operations to undo.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The number of operations actually reversed.</returns>
    Task<int> UndoAsync(int count = 1, CancellationToken ct = default);

    /// <summary>Undoes only entries belonging to the specified session.</summary>
    /// <param name="sessionId">The stable session identity.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The number of entries reversed.</returns>
    Task<int> UndoAsync(Guid sessionId, CancellationToken ct = default);

    /// <summary>
    /// Undoes a selected session and returns a diagnostic result for every entry.
    /// </summary>
    Task<UndoSessionResult> UndoSessionAsync(
        Guid sessionId,
        CancellationToken ct = default);

    /// <summary>
    /// Undoes only the specified stable entries from one selected session.
    /// </summary>
    /// <param name="sessionId">The stable session identity.</param>
    /// <param name="entryIds">The stable identities of the files to revert.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The per-entry outcomes for the requested files.</returns>
    Task<UndoSessionResult> UndoSessionAsync(
        Guid sessionId,
        IReadOnlyCollection<Guid> entryIds,
        CancellationToken ct = default);

    /// <summary>Clears undo records without modifying any files.</summary>
    /// <param name="ct">A cancellation token.</param>
    Task ClearAsync(CancellationToken ct = default);

    /// <summary>
    /// Check if there are any operations that can be undone.
    /// </summary>
    /// <returns>A value indicating whether undo is possible.</returns>
    Task<bool> CanUndoAsync();

    /// <summary>
    /// Get the current undo journal entries (most recent first).
    /// </summary>
    /// <param name="includeUndone">Include reverted entries for history and export, not undo selection.</param>
    /// <returns>A read-only list of undo journal entries.</returns>
    Task<IReadOnlyList<UndoEntry>> GetJournalAsync(bool includeUndone = false);

    /// <summary>
    /// Returns whether every recorded entry of a session was already undone or rolled back, so a
    /// repeated undo of that session can be reported as a no-op rather than an unknown session.
    /// </summary>
    /// <param name="sessionId">The stable session identity.</param>
    /// <param name="ct">A cancellation token.</param>
    Task<bool> IsSessionUndoneAsync(Guid sessionId, CancellationToken ct = default) =>
        Task.FromResult(false);

    /// <summary>Distinguishes an already reversed last operation from an empty journal.</summary>
    Task<bool> IsLastOperationUndoneAsync(CancellationToken ct = default) => Task.FromResult(false);
}
