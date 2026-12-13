using MediaMatch.Application.Matching;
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
