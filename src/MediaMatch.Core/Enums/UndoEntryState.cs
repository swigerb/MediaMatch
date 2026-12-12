namespace MediaMatch.Core.Enums;

/// <summary>Describes the durability state of an undo journal entry.</summary>
public enum UndoEntryState
{
    /// <summary>The entry was written before a mutation but has not been committed.</summary>
    Pending = 0,

    /// <summary>The destination mutation completed and can be considered for undo.</summary>
    Committed = 1,

    /// <summary>The pending mutation was not completed or cannot be safely undone.</summary>
    Failed = 2,

    /// <summary>The mutation was rolled back after a later batch failure.</summary>
    RolledBack = 3
}
