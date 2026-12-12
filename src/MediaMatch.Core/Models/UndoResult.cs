namespace MediaMatch.Core.Models;

/// <summary>The per-entry outcome of a history undo request.</summary>
/// <param name="EntryId">The stable journal entry identity.</param>
/// <param name="OriginalPath">The original source path.</param>
/// <param name="NewPath">The created destination path.</param>
/// <param name="Success">Whether the entry was safely reversed.</param>
/// <param name="Reason">A diagnostic reason for a successful skip or failure.</param>
public sealed record UndoEntryResult(
    Guid EntryId,
    string OriginalPath,
    string NewPath,
    bool Success,
    string Reason);

/// <summary>The per-entry outcomes for one selected history session.</summary>
public sealed record UndoSessionResult(IReadOnlyList<UndoEntryResult> Entries)
{
    /// <summary>Gets the number of safely reversed entries.</summary>
    public int SucceededCount => Entries.Count(entry => entry.Success);

    /// <summary>Gets the number of entries that could not be safely reversed.</summary>
    public int NotUndoneCount => Entries.Count - SucceededCount;
}
