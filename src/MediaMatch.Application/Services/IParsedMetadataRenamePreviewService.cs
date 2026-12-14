using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Services;

/// <summary>Creates rename previews with parsed metadata transformations.</summary>
public interface IParsedMetadataRenamePreviewService
{
    /// <summary>Previews an automatic rename using transformed parsed metadata.</summary>
    Task<FileOrganizationPlan> PreviewPlanAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        string outputRoot,
        RenameAction action,
        ParsedMetadataTransformOptions options,
        CancellationToken ct = default);

    /// <summary>Previews an exact provider selection using transformed parsed metadata.</summary>
    Task<FileOrganizationResult> PreviewSelectedAsync(
        string filePath,
        MatchSelection selection,
        string renamePattern,
        string outputRoot,
        ParsedMetadataTransformOptions options,
        CancellationToken ct = default);
}
