using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Pipeline;

/// <summary>Matches files using transformed parsed metadata.</summary>
public interface IParsedMetadataMatchingPipeline
{
    /// <summary>Runs automatic matching with parsed metadata transformations.</summary>
    Task<MatchResult> ProcessAsync(
        string filePath,
        ParsedMetadataTransformOptions options,
        CancellationToken ct = default);

    /// <summary>Runs explicitly selected matching with parsed metadata transformations.</summary>
    Task<MatchResult> ProcessAsync(
        string filePath,
        MatchSelection selection,
        ParsedMetadataTransformOptions options,
        CancellationToken ct = default);
}
