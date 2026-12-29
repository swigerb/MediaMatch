using CommunityToolkit.Mvvm.ComponentModel;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.App.ViewModels;

/// <summary>Provides display-friendly details for one rename history entry.</summary>
public sealed partial class HistoryEntryViewModel : ObservableObject
{
    /// <summary>Gets the stable identity of the rename operation.</summary>
    public Guid EntryId { get; }

    /// <summary>Gets whether this journal record can be safely retried.</summary>
    public bool IsRevertible { get; }

    public bool IsReverted { get; }

    /// <summary>Gets whether the journal shows the operation never changed the original file.</summary>
    public bool IsNotApplied { get; }

    public string OperationLabel { get; }
    public string StatusLabel => IsReverted ? $"{OperationLabel} · {UiText.Get("ReviewReverted")}" : OperationLabel;
    public string StatusWithMediaType => $"{StatusLabel} · {MediaType}";
    public string AccessibleName => UiText.Format("ReviewEntryName", StatusLabel, OriginalFileName, NewFileName);
    public string FileNamePair => $"{OriginalFileName} → {NewFileName}";
    public string RevealPath => IsReverted || IsNotApplied ? OriginalPath : NewPath;
    public string RevealFileName => Path.GetFileName(RevealPath);
    internal string? RevertEffect { get; }

    /// <summary>Gets whether reverting this file also restores the file it replaced at the target.</summary>
    public bool RestoresReplacement { get; }

    /// <summary>Gets the per-file note naming the replaced target that a revert restores.</summary>
    public string ReplacementNote =>
        RestoresReplacement ? UiText.Format("ReviewRestoresReplaced", NewFileName) : string.Empty;

    /// <summary>Gets the accessible name used when this file is listed for revert confirmation.</summary>
    public string ConfirmationAccessibleName =>
        RestoresReplacement ? $"{AccessibleName} {ReplacementNote}" : AccessibleName;

    /// <summary>Gets the identity shared by a video and its companion files.</summary>
    internal Guid UnitId { get; }

    /// <summary>Gets whether this file was added beside the video at <see cref="OriginalPath"/>.</summary>
    internal bool IsAddedFile { get; }

    /// <summary>Gets the note about empty source folders that the move removed, one per line.</summary>
    public string RemovedFoldersNote { get; }

    /// <summary>Gets whether the move removed empty source folders.</summary>
    public bool HasRemovedFolders => RemovedFoldersNote.Length > 0;

    /// <summary>Gets the original file name.</summary>
    public string OriginalFileName { get; }

    /// <summary>Gets the current file name.</summary>
    public string NewFileName { get; }

    /// <summary>Gets the original full path.</summary>
    public string OriginalPath { get; }

    /// <summary>Gets the current full path.</summary>
    public string NewPath { get; }

    /// <summary>Gets the shared directory for paths in the entry.</summary>
    public string Directory { get; }

    /// <summary>Gets a display label for the entry directory.</summary>
    public string DirectoryLabel => string.IsNullOrEmpty(Directory) ? UiText.Get("ReviewDifferentFolders") : Directory;

    /// <summary>Gets a friendly media type label.</summary>
    public string MediaType { get; }

    /// <summary>Gets the complete original and current paths for a tooltip.</summary>
    public string FullPathTooltip => $"{OriginalPath}{Environment.NewLine}→{Environment.NewLine}{NewPath}";

    /// <summary>Gets or sets whether this file is checked for a scoped revert.</summary>
    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    /// <summary>Gets an accessible label for the scoped revert checkbox.</summary>
    public string SelectionAutomationName => UiText.Format("ReviewRevertFile", NewFileName);

    /// <summary>Initializes display details for an undo entry.</summary>
    public HistoryEntryViewModel(UndoEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        EntryId = entry.EntryId;
        OriginalPath = entry.OriginalPath;
        NewPath = entry.NewPath;
        var operation = AppliedOperation.From(entry);
        IsReverted = entry.State == UndoEntryState.Undone;
        IsNotApplied = entry.State == UndoEntryState.RolledBack ||
            entry.State == UndoEntryState.Failed && IsVerifiedNotApplied(entry.StateReason);
        IsRevertible = operation.RevertEffect is not null &&
            entry.State is UndoEntryState.Committed or UndoEntryState.RollbackFailed;
        OperationLabel = entry.State switch
        {
            _ when IsNotApplied => UiText.Get("ReviewNotApplied"),
            UndoEntryState.Failed => UiText.Get("ReviewOutcomeUncertain"),
            UndoEntryState.Pending or UndoEntryState.Undoing or UndoEntryState.RollbackPending => UiText.Get("ReviewPending"),
            _ => operation.Label
        };
        RevertEffect = operation.RevertEffect;
        RestoresReplacement = entry.DisplacedPath is not null;
        UnitId = entry.UnitId;
        IsAddedFile = entry.IsAddedFile;
        RemovedFoldersNote = IsReverted
            ? string.Empty
            : string.Join(
                Environment.NewLine,
                (entry.RemovedDirectories ?? []).Select(folder => UiText.Format("ReviewRemovedFolder", folder)));
        OriginalFileName = Path.GetFileName(entry.OriginalPath);
        NewFileName = Path.GetFileName(entry.NewPath);
        Directory = GetSharedDirectory(entry.OriginalPath, entry.NewPath);
        MediaType = FormatMediaType(entry.MediaType);
    }

    // Failed also records interrupted recoveries that may have left files at either path. Only
    // reasons proving the original stayed untouched and no target was created read as not applied.
    private static bool IsVerifiedNotApplied(string? reason) =>
        reason is "Mutation was cancelled before completion."
            or "Mutation was not observed after interruption."
            or "Interrupted case-only rename was restored to the original path."
            or "Interrupted replacement was restored before the new destination was created." ||
        reason?.StartsWith("Mutation failed before completion: ", StringComparison.Ordinal) == true;

    internal static string FormatMediaType(MediaType mediaType) =>
        mediaType switch
        {
            MediaMatch.Core.Enums.MediaType.Movie => UiText.Get("ReviewMovie"),
            MediaMatch.Core.Enums.MediaType.TvSeries => UiText.Get("ReviewTvSeries"),
            MediaMatch.Core.Enums.MediaType.Anime => UiText.Get("ReviewAnime"),
            MediaMatch.Core.Enums.MediaType.Music => UiText.Get("ReviewMusic"),
            MediaMatch.Core.Enums.MediaType.Subtitle => UiText.Get("ReviewSubtitle"),
            _ => UiText.Get("ReviewUnknown")
        };

    internal static string GetSharedDirectory(string originalPath, string newPath)
    {
        var originalDirectory = Path.GetDirectoryName(originalPath) ?? string.Empty;
        var newDirectory = Path.GetDirectoryName(newPath) ?? string.Empty;
        if (originalDirectory.Equals(newDirectory, StringComparison.OrdinalIgnoreCase))
            return originalDirectory;

        var originalParts = originalDirectory.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        var newParts = newDirectory.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        var count = Math.Min(originalParts.Length, newParts.Length);
        var sharedCount = 0;
        while (sharedCount < count
            && originalParts[sharedCount].Equals(newParts[sharedCount], StringComparison.OrdinalIgnoreCase))
        {
            sharedCount++;
        }

        if (sharedCount == 0)
            return string.Empty;

        var prefix = string.Join(Path.DirectorySeparatorChar, originalParts.Take(sharedCount));
        return Path.IsPathRooted(originalDirectory)
            ? $@"{prefix}{Path.DirectorySeparatorChar}"
            : prefix;
    }
}
