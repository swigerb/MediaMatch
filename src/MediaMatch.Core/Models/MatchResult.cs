using MediaMatch.Core.Enums;

namespace MediaMatch.Core.Models;

/// <summary>
/// Represents the result of matching a file against metadata providers.
/// Contains detected media info, confidence, and provider attribution.
/// </summary>
/// <param name="MediaType">The detected media type.</param>
/// <param name="Confidence">The match confidence score between 0 and 1.</param>
/// <param name="ProviderSource">The name of the provider that produced this match.</param>
/// <param name="Episode">The matched episode metadata, if applicable.</param>
/// <param name="Movie">The matched movie metadata, if applicable.</param>
/// <param name="SeriesInfo">The matched series metadata, if applicable.</param>
/// <param name="MovieInfo">The matched detailed movie metadata, if applicable.</param>
/// <param name="EndEpisode">The last episode in a matched multi-episode range, if applicable.</param>
/// <param name="Candidates">The retained top-confidence identities, including all tied candidates.</param>
/// <param name="Music">The song, from its tags or its sound, if applicable.</param>
/// <param name="Explanation">Why no better match was possible and what the user can do about it, if known.</param>
public sealed record MatchResult(
    MediaType MediaType,
    float Confidence,
    string ProviderSource,
    Episode? Episode = null,
    Movie? Movie = null,
    SeriesInfo? SeriesInfo = null,
    MovieInfo? MovieInfo = null,
    int? EndEpisode = null,
    IReadOnlyList<MatchIdentity>? Candidates = null,
    IReadOnlyList<ExternalIdConflict>? ExternalIdConflicts = null,
    MetadataResolutionStatus? ResolutionStatus = null,
    string? ResolutionProviderId = null,
    string? ProviderKey = null,
    MusicTrack? Music = null,
    string? Explanation = null)
{
    /// <summary>Gets a value indicating whether a match was found.</summary>
    public bool IsMatch => Confidence > 0f;

    /// <summary>Gets whether multiple top-confidence identities require manual selection.</summary>
    public bool IsAmbiguous => Candidates is { Count: > 1 };

    /// <summary>Gets whether the result has enough reviewed identity evidence for an automatic rename plan.</summary>
    public bool IsApplyReady => IsMatch &&
        !IsAmbiguous &&
        Confidence >= 0.85f &&
        (Movie is not null ||
         Episode is not null ||
         Music is not null);

    /// <summary>Creates a <see cref="MatchResult"/> representing no match for the specified media type.</summary>
    /// <param name="mediaType">The media type that failed to match.</param>
    /// <returns>A <see cref="MatchResult"/> with zero confidence.</returns>
    public static MatchResult NoMatch(
        MediaType mediaType,
        MetadataResolutionStatus? resolutionStatus = null,
        string? resolutionProviderId = null) =>
        new(
            mediaType,
            0f,
            resolutionProviderId ?? "none",
            ResolutionStatus: resolutionStatus,
            ResolutionProviderId: resolutionProviderId,
            ProviderKey: resolutionProviderId);
}
