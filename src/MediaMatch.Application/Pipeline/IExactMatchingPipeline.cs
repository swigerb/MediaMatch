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
