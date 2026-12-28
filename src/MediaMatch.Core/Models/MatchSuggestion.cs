namespace MediaMatch.Core.Models;

/// <summary>
/// Represents a candidate match suggestion returned by opportunistic matching
/// when strict matching (≥0.85 confidence) fails.
/// </summary>
/// <param name="ProviderName">The name of the metadata provider that produced this suggestion.</param>
/// <param name="Confidence">The match confidence score between 0 and 1.</param>
/// <param name="Title">The suggested title from the provider.</param>
/// <param name="Year">The release year, or <c>null</c> if unavailable.</param>
/// <param name="MetadataSummary">A brief summary of the matched metadata for display.</param>
/// <param name="ProviderId">The provider-specific identifier for the suggested match.</param>
/// <param name="Network">The original network or streaming service, when available.</param>
/// <param name="Country">The primary origin country, when available.</param>
/// <param name="Synopsis">The short series or movie synopsis, when available.</param>
/// <param name="PosterUrl">The provider artwork URL, when available.</param>
/// <param name="Status">The provider's release or airing status, when available.</param>
/// <param name="EpisodeTitle">The matched episode title, when available.</param>
/// <param name="Identity">
/// The complete match, set when its type or episode doesn't come from the file name.
/// </param>
public sealed record MatchSuggestion(
    string ProviderName,
    double Confidence,
    string Title,
    int? Year,
    string? MetadataSummary,
    string? ProviderId,
    string? Network = null,
    string? Country = null,
    string? Synopsis = null,
    string? PosterUrl = null,
    string? ProviderKey = null,
    string? Status = null,
    string? EpisodeTitle = null,
    MatchIdentity? Identity = null);
