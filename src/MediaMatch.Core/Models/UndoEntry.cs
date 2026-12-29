using MediaMatch.Core.Enums;

namespace MediaMatch.Core.Models;

/// <summary>
/// Records a single rename operation for undo support.
/// </summary>
/// <param name="OriginalPath">The file path before the rename.</param>
/// <param name="NewPath">The file path after the rename.</param>
/// <param name="Timestamp">The time when the rename was performed.</param>
/// <param name="MediaType">The media type of the renamed file.</param>
/// <param name="EntryId">The stable identity of this rename operation.</param>
/// <param name="SessionId">The stable identity of the batch containing this rename.</param>
/// <param name="Action">The action that created the destination.</param>
/// <param name="DestinationLength">The destination length captured after the operation.</param>
/// <param name="DestinationCreationTimeUtc">The destination creation time captured after the operation.</param>
/// <param name="DestinationLastWriteTimeUtc">The destination write time captured after the operation.</param>
/// <param name="State">The durability state of the entry.</param>
/// <param name="StateReason">Diagnostic context for non-committed entries.</param>
/// <param name="MutationLeaseId">The live owner lease for an in-progress mutation.</param>
/// <param name="CreatedDirectories">Directories created for the mutation and safe to remove when empty.</param>
/// <param name="DisplacedPath">The durable path holding content displaced by an approved replacement.</param>
/// <param name="DisplacedSha256">The expected SHA-256 of the displaced content.</param>
/// <param name="CreatedContentSha256">The expected SHA-256 of the replacement artifact.</param>
/// <param name="UnitId">The unit that a video shares with its companion files, if any.</param>
/// <param name="RemovedDirectories">Empty source folders removed after the move; undo recreates them.</param>
/// <param name="IsAddedFile">
/// Whether <paramref name="NewPath"/> is a new file, such as a thumbnail, that was added beside the video
/// at <paramref name="OriginalPath"/>. Undo deletes it and never needs or changes the video.
/// </param>
public sealed record UndoEntry(
    string OriginalPath,
    string NewPath,
    DateTimeOffset Timestamp,
    MediaType MediaType,
    Guid EntryId = default,
    Guid SessionId = default,
    RenameAction Action = RenameAction.Move,
    long? DestinationLength = null,
    DateTime? DestinationCreationTimeUtc = null,
    DateTime? DestinationLastWriteTimeUtc = null,
    UndoEntryState State = UndoEntryState.Committed,
    string? StateReason = null,
    Guid? MutationLeaseId = null,
    IReadOnlyList<string>? CreatedDirectories = null,
    string? DisplacedPath = null,
    string? DisplacedSha256 = null,
    string? CreatedContentSha256 = null,
    Guid UnitId = default,
    IReadOnlyList<string>? RemovedDirectories = null,
    bool IsAddedFile = false)
{
    /// <summary>Returns the name that lists, exports and audit logs show for this operation.</summary>
    public string GetActionName() => IsAddedFile ? "Added" : Action.ToString();
}
