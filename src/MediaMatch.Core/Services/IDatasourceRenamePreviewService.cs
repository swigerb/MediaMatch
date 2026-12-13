using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Core.Services;

/// <summary>
/// Generates rename previews through an explicitly selected metadata datasource.
/// </summary>
public interface IDatasourceRenamePreviewService
{
    /// <summary>Builds an immutable plan using only the selected datasource.</summary>
    Task<FileOrganizationPlan> PreviewPlanAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        string outputRoot,
        RenameAction action,
        string datasource,
        CancellationToken ct = default);
}
