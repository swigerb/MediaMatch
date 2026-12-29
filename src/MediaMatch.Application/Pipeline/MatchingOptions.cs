using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Pipeline;

/// <summary>Per-operation inputs that control matching without changing global settings.</summary>
public sealed record MatchingOptions
{
    public MatchingOptions(
        MediaType? mediaType = null,
        MatchSelection? selection = null,
        string? datasource = null,
        ParsedMetadataTransformOptions? parsedMetadata = null,
        int? maxCandidates = null,
        EpisodeSeriesContext? episodeSeriesContext = null)
    {
        MediaType = mediaType;
        Selection = selection;
        Datasource = datasource;
        ParsedMetadata = parsedMetadata ?? ParsedMetadataTransformOptions.None;
        MaxCandidates = maxCandidates;
        EpisodeSeriesContext = episodeSeriesContext;
    }

    /// <summary>Gets the requested movie or episode lookup domain.</summary>
    public MediaType? MediaType { get; init; }

    /// <summary>The caller resolves destinations and expands companion units across the full batch.</summary>
    public bool DeferCompanionExpansion { get; init; }

    /// <summary>Gets an optional reviewed provider, candidate, or exact ID selection.</summary>
    public MatchSelection? Selection { get; init; }

    /// <summary>Gets an optional automatic-matching datasource restriction.</summary>
    public string? Datasource { get; init; }

    /// <summary>Gets transformations applied to parsed public metadata.</summary>
    public ParsedMetadataTransformOptions ParsedMetadata { get; init; }

    /// <summary>Gets the maximum number of candidates retained for review or output.</summary>
    public int? MaxCandidates { get; init; }

    /// <summary>Gets the batch that this preview belongs to, for progress and for a limit shared with other calls.</summary>
    public PreviewBatch? PreviewBatch { get; init; }

    /// <summary>Gets preloaded provider data for one explicitly reviewed episode-series selection.</summary>
    public EpisodeSeriesContext? EpisodeSeriesContext { get; init; }
}

/// <summary>
/// Preloaded episode metadata supplied by an explicit UI review. An assigned episode wins over
/// the episode that the file name describes.
/// </summary>
public sealed record EpisodeSeriesContext(
    string ProviderName,
    SearchResult Series,
    SeriesInfo SeriesInfo,
    IReadOnlyList<Episode> Episodes,
    Episode? AssignedEpisode = null);

/// <summary>Matches files through one coherent operation-options contract.</summary>
public interface IOptionsMatchingPipeline
{
    /// <summary>Matches one file with operation-scoped selection and parsed metadata.</summary>
    Task<MatchResult> ProcessAsync(
        string filePath,
        MatchingOptions options,
        CancellationToken ct = default);

    /// <summary>Matches a batch with operation-scoped selection and parsed metadata.</summary>
    Task<IReadOnlyList<MatchResult>> ProcessBatchAsync(
        IReadOnlyList<string> filePaths,
        MatchingOptions options,
        CancellationToken ct = default);
}
