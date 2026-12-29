using MediaMatch.Application.Detection;
using MediaMatch.Core.Enums;

namespace MediaMatch.Application.Matching;

/// <summary>
/// Selects a provider search restriction, candidate, or direct provider ID.
/// </summary>
public sealed record MatchSelection
{
    private MatchSelection(
        string providerName,
        string? providerId,
        int? candidateIndex,
        string? title,
        int? year,
        MediaType? mediaType,
        bool allowProviderOnly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        if (!allowProviderOnly &&
            string.IsNullOrWhiteSpace(providerId) &&
            !candidateIndex.HasValue)
        {
            throw new ArgumentException(
                "A provider ID or candidate index is required.",
                nameof(providerId));
        }

        ProviderName = providerName.Trim();
        ProviderId = string.IsNullOrWhiteSpace(providerId) ? null : providerId.Trim();
        CandidateIndex = candidateIndex;
        Title = title;
        Year = year;
        MediaType = mediaType;
    }

    /// <summary>Initializes an explicit provider match selection.</summary>
    public MatchSelection(
        string providerName,
        string? providerId = null,
        int? candidateIndex = null,
        string? title = null,
        int? year = null,
        MediaType? mediaType = null)
        : this(
            providerName,
            providerId,
            candidateIndex,
            title,
            year,
            mediaType,
            allowProviderOnly: false)
    {
        if (candidateIndex < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(candidateIndex),
                "Candidate indexes are one-based.");
        }
    }

    /// <summary>Creates a provider-only restriction that preserves normal search ambiguity.</summary>
    public static MatchSelection ForProvider(
        string providerName,
        MediaType? mediaType = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        return new MatchSelection(
            providerName,
            providerId: null,
            candidateIndex: null,
            title: null,
            year: null,
            mediaType,
            allowProviderOnly: true);
    }

    /// <summary>Gets the exact provider to use.</summary>
    public string ProviderName { get; }

    /// <summary>Gets the optional provider-specific ID that bypasses search.</summary>
    public string? ProviderId { get; }

    /// <summary>Gets the optional one-based candidate index.</summary>
    public int? CandidateIndex { get; }

    /// <summary>Gets an optional title for a direct-ID lookup.</summary>
    public string? Title { get; }

    /// <summary>Gets an optional year for a direct-ID lookup.</summary>
    public int? Year { get; }

    /// <summary>Gets an optional explicit media type for the exact lookup.</summary>
    public MediaType? MediaType { get; }

    /// <summary>Gets the episode to use when the file name doesn't identify one.</summary>
    public SeasonEpisodeMatch? FallbackEpisode { get; private init; }

    /// <summary>Gets whether this selection restricts normal search to one provider.</summary>
    public bool IsProviderOnly => ProviderId is null && CandidateIndex is null;

    /// <summary>Creates an exact direct-ID selection from reviewed candidate identity.</summary>
    public static MatchSelection FromIdentity(Core.Models.MatchIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (string.IsNullOrWhiteSpace(identity.ProviderId))
        {
            throw new ArgumentException(
                "The selected candidate does not have a provider ID.",
                nameof(identity));
        }

        return new MatchSelection(
            identity.ProviderKey ??
                throw new ArgumentException(
                    "The selected candidate does not identify its provider.",
                    nameof(identity)),
            identity.ProviderId,
            title: identity.Title,
            year: identity.Year,
            mediaType: identity.MediaType);
    }

    /// <summary>
    /// Creates a selection from a reviewed suggestion, whose episode counts when the file name has none.
    /// </summary>
    public static MatchSelection FromSuggestion(Core.Models.MatchIdentity identity)
    {
        var selection = FromIdentity(identity);
        return identity is { Season: { } season, EpisodeNumber: { } episode }
            ? selection with { FallbackEpisode = new SeasonEpisodeMatch(season, episode, identity.EndEpisode) }
            : selection;
    }
}

/// <summary>
/// Prevents ambiguous provider candidates from being accepted unattended.
/// </summary>
public static class MatchAmbiguityPolicy
{
    /// <summary>
    /// Returns the selected zero-based candidate index, or no candidate when
    /// ambiguity requires an explicit unattended-safe choice.
    /// </summary>
    public static int? ResolveIndex(int candidateCount, MatchSelection? selection)
    {
        if (candidateCount <= 0)
            return null;

        if (selection is null)
            return candidateCount == 1 ? 0 : null;

        if (selection.CandidateIndex is null)
            return null;

        var index = selection.CandidateIndex.Value - 1;
        return index < candidateCount ? index : null;
    }

    /// <summary>Gets whether provider results can be accepted without user input.</summary>
    public static bool IsUnattendedSafe(int candidateCount, MatchSelection? selection) =>
        ResolveIndex(candidateCount, selection).HasValue;
}
