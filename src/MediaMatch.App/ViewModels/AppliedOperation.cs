using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.App.ViewModels;

internal readonly record struct AppliedOperation(string Label, string? RevertEffect)
{
    public static AppliedOperation From(UndoEntry entry) => entry.IsAddedFile
        ? new(UiText.Get("ReviewAdded"), UiText.Get("ReviewUndoAdded"))
        : From(entry.Action, entry.OriginalPath, entry.NewPath);

    public static AppliedOperation From(RenameAction? action, string originalPath, string targetPath) =>
        action switch
        {
            RenameAction.Move when string.Equals(Path.GetDirectoryName(originalPath),
                Path.GetDirectoryName(targetPath), StringComparison.OrdinalIgnoreCase) =>
                new(UiText.Get("ReviewRenamed"), UiText.Get("ReviewUndoRename")),
            RenameAction.Move => new(UiText.Get("ReviewMoved"), UiText.Get("ReviewUndoMove")),
            RenameAction.Copy => new(UiText.Get("ReviewCopied"), UiText.Get("ReviewUndoCopy")),
            RenameAction.Hardlink => new(UiText.Get("ReviewHardlinked"), UiText.Get("ReviewUndoHardlink")),
            RenameAction.Symlink => new(UiText.Get("ReviewSymlinked"), UiText.Get("ReviewUndoSymlink")),
            RenameAction.Clone or RenameAction.Reflink =>
                new(UiText.Get("ReviewCloned"), UiText.Get("ReviewUndoClone")),
            _ => new(UiText.Get("ReviewUnknown"), null)
        };

    public static string Summarize(IEnumerable<string> labels) =>
        string.Join(" · ", labels.GroupBy(label => label).Select(group => group.Count() == 1
            ? UiText.Format("ReviewActionOne", group.Key, group.Count())
            : UiText.Format("ReviewActionMany", group.Key, group.Count())));
}
