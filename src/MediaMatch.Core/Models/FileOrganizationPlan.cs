using MediaMatch.Core.Enums;

namespace MediaMatch.Core.Models;

/// <summary>
/// An immutable set of reviewed rename destinations and the action selected for them.
/// </summary>
/// <param name="Id">The stable identity of this plan.</param>
/// <param name="OutputRoot">The only output root permitted for plan destinations.</param>
/// <param name="Action">The selected file action.</param>
/// <param name="Items">The reviewed preview items, in application order.</param>
public sealed record FileOrganizationPlan(
    Guid Id,
    string OutputRoot,
    RenameAction Action,
    IReadOnlyList<FileOrganizationResult> Items);
