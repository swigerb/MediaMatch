using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Services;

/// <summary>Generates an exact rename preview for one explicitly reviewed match.</summary>
public interface IMatchSelectionPreviewService
{
    /// <summary>
    /// Builds one preview from an explicit provider selection without performing the
    /// ordinary unattended matching pass.
    /// </summary>
    Task<FileOrganizationResult> PreviewSelectedAsync(
        string filePath,
        MatchSelection selection,
        string renamePattern,
        string outputRoot,
        CancellationToken ct = default);
}

/// <summary>Generates rename previews through one operation-options contract.</summary>
public interface IOptionsRenamePreviewService
{
    /// <summary>Builds previews with operation-scoped matching and parsed metadata.</summary>
    Task<FileOrganizationPlan> PreviewPlanAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        string outputRoot,
        RenameAction action,
        MatchingOptions options,
        CancellationToken ct = default);
}
