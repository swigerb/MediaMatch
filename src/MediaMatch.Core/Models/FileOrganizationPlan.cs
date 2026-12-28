using MediaMatch.Core.Enums;

namespace MediaMatch.Core.Models;

/// <summary>
/// An immutable set of reviewed rename destinations and the action selected for them.
/// </summary>
/// <param name="Id">The stable identity of this plan.</param>
/// <param name="OutputRoot">The output root permitted for destinations of items that do not name their own.</param>
/// <param name="Action">The selected file action.</param>
/// <param name="Items">The reviewed preview items, in application order.</param>
/// <param name="CleanupRoots">
/// The chosen source folders below which a Move may remove folders it left empty, or <c>null</c> to
/// remove none. The listed folders themselves always stay.
/// </param>
public sealed record FileOrganizationPlan(
    Guid Id,
    string OutputRoot,
    RenameAction Action,
    IReadOnlyList<FileOrganizationResult> Items,
    IReadOnlyList<string>? CleanupRoots = null)
{
    /// <summary>Returns the only output root permitted for one plan item.</summary>
    /// <param name="item">The plan item.</param>
    /// <returns>The item's own output root, or the plan's root when it has none.</returns>
    public string RootFor(FileOrganizationResult item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.OutputRoot ?? OutputRoot;
    }
}
