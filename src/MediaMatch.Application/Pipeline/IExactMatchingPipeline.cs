using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Pipeline;

/// <summary>Supports exact provider selection and discovers eligible providers.</summary>
public interface IExactMatchingPipeline
{
    /// <summary>Matches one file from an explicit provider candidate or provider ID.</summary>
    Task<MatchResult> ProcessAsync(
        string filePath,
        MatchSelection selection,
        CancellationToken ct = default);

    /// <summary>Gets configured providers that can resolve exact IDs for a media type.</summary>
    IReadOnlyList<string> GetExactIdProviderNames(MediaType mediaType);
}

/// <summary>Supports reviewed title searches while preserving the file's episode identity.</summary>
public interface IManualMatchSearchPipeline
{
    /// <summary>
    /// Searches providers by custom title without resolving or writing a selection.
    /// Returns an empty list after a successful search with no hits and throws when
    /// every attempted remote provider fails. Local sidecar and offline-index providers
    /// never count as a successful search.
    /// </summary>
    Task<IReadOnlyList<MatchIdentity>> SearchByTitleAsync(
        string filePath,
        string query,
        CancellationToken ct = default);
}

/// <summary>A title search with details that the file name can't provide or states wrongly.</summary>
/// <param name="Title">The movie or series title.</param>
/// <param name="MediaType">Whether to search movies or series.</param>
/// <param name="Year">The release year of a movie, which wins over the one in the file name.</param>
/// <param name="Episode">The episode, which counts only when the file name doesn't identify one.</param>
public sealed record SuggestedTitleSearch(
    string Title,
    MediaType MediaType,
    int? Year = null,
    SeasonEpisodeMatch? Episode = null);

/// <summary>Looks up a suggested title for a file whose name doesn't identify it.</summary>
public interface ISuggestedTitleSearchPipeline
{
    /// <summary>
    /// Searches like <see cref="IManualMatchSearchPipeline.SearchByTitleAsync"/>, with the type,
    /// year and episode of the suggestion.
    /// </summary>
    Task<IReadOnlyList<MatchIdentity>> SearchSuggestedTitleAsync(
        string filePath,
        SuggestedTitleSearch search,
        CancellationToken ct = default);
}
