using MediaMatch.Core.Models;

namespace MediaMatch.Core.Providers;

/// <summary>Unified metadata-provider contract shared by all application hosts.</summary>
public interface IMediaMetadataProvider : IMetadataProviderIdentity
{
    string IMetadataProviderIdentity.ProviderId => Id;

    string Id { get; }

    string DisplayName { get; }

    MediaKinds SupportedKinds { get; }

    ProviderAuthMode AuthMode { get; }

    bool IsConfigured { get; }

    string? AttributionText { get; }

    string? AttributionUrl { get; }

    Task<IReadOnlyList<MediaCandidate>> SearchAsync(
        MediaSearchQuery query,
        CancellationToken ct = default);

    Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        string providerSeriesId,
        SortOrder order = SortOrder.Airdate,
        CancellationToken ct = default);

    Task<MediaCandidate?> LookupByExternalIdAsync(
        ExternalIdType idType,
        string externalId,
        CancellationToken ct = default);
}
