using MediaMatch.Core.Providers;

namespace MediaMatch.Core.Models;

/// <summary>Provider-neutral candidate metadata used by GUI and CLI disambiguation.</summary>
public sealed record MediaCandidate(
    string ProviderId,
    string Title,
    MediaKinds Kind,
    string? ProviderSeriesId = null,
    int? PremiereYear = null,
    string? Country = null,
    string? NetworkOrStudio = null,
    string? Status = null,
    string? ShortOverview = null,
    float ConfidenceScore = 0,
    ExternalIds? Ids = null,
    IReadOnlyList<string>? Aliases = null,
    int? Season = null,
    int? EpisodeNumber = null,
    string? EpisodeTitle = null,
    int? EndEpisode = null,
    IReadOnlyList<ExternalIdConflict>? IdConflicts = null,
    string? ProviderSource = null)
{
    public ExternalIds ExternalIds =>
        Ids ?? global::MediaMatch.Core.Models.ExternalIds.Empty;
}
