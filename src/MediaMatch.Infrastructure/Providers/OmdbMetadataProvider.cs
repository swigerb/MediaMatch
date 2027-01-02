using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Unified OMDb movie and television metadata provider.</summary>
public sealed class OmdbMetadataProvider :
    OmdbMovieProvider,
    IMediaMetadataProvider,
    IEpisodeProvider,
    IExactIdMetadataProvider,
    IProviderStringIdEpisodeProvider
{
    public OmdbMetadataProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        ApiConfiguration config,
        ILogger<OmdbMovieProvider> logger,
        ILiveProviderConfiguration? liveConfiguration = null,
        IProviderFailureDiagnostics? failureDiagnostics = null)
        : base(http, cache, config, logger, liveConfiguration, failureDiagnostics)
    {
    }

    string IMediaMetadataProvider.Id => "omdb";

    string IMediaMetadataProvider.DisplayName => "OMDb";

    MediaKinds IMediaMetadataProvider.SupportedKinds =>
        MediaKinds.Movie | MediaKinds.TvEpisode;

    ProviderAuthMode IMediaMetadataProvider.AuthMode =>
        ProviderAuthMode.ApiKey;

    bool IMediaMetadataProvider.IsConfigured => IsConfigured;

    string? IMediaMetadataProvider.AttributionText =>
        "Optional BYOK provider: OMDb API.";

    string? IMediaMetadataProvider.AttributionUrl =>
        "https://www.omdbapi.com/";

    async Task<IReadOnlyList<MediaCandidate>> IMediaMetadataProvider.SearchAsync(
        MediaSearchQuery query,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Kind == MediaKinds.Movie)
        {
            var movies = await SearchAsync(query.Title, query.Year, ct).ConfigureAwait(false);
            return movies
                .Select(movie => new MediaCandidate(
                    movie.ImdbId ?? string.Empty,
                    movie.Name,
                    MediaKinds.Movie,
                    PremiereYear: movie.Year > 0 ? movie.Year : null,
                    Ids: ExternalIds.Create(ExternalIdType.Imdb, movie.ImdbId),
                    ProviderSource: "omdb"))
                .ToList()
                .AsReadOnly();
        }

        if ((query.Kind & (MediaKinds.TvEpisode | MediaKinds.Anime)) == 0)
            return [];

        var series = await SearchSeriesAsync(query.Title, ct).ConfigureAwait(false);
        return series
            .Select(match => new MediaCandidate(
                match.ImdbId,
                match.Title,
                query.Kind,
                ProviderSeriesId: match.ImdbId,
                PremiereYear: match.Year > 0 ? match.Year : null,
                Ids: ExternalIds.Create(ExternalIdType.Imdb, match.ImdbId),
                ProviderSource: "omdb"))
            .ToList()
            .AsReadOnly();
    }

    Task<IReadOnlyList<Episode>> IMediaMetadataProvider.GetEpisodesAsync(
        string providerSeriesId,
        SortOrder order,
        CancellationToken ct) =>
        GetEpisodesAsync(providerSeriesId, order, ct);

    async Task<IReadOnlyList<SearchResult>> IEpisodeProvider.SearchAsync(
        string query,
        CancellationToken ct)
    {
        var matches = await SearchSeriesAsync(query, ct).ConfigureAwait(false);
        return matches
            .Select(match => new SearchResult(
                match.Title,
                0,
                ExternalIds: ExternalIds.Create(
                    ExternalIdType.Imdb,
                    match.ImdbId),
                ProviderId: match.ImdbId,
                YearRange: match.YearRange,
                MediaType: match.MediaType,
                PosterUrl: match.PosterUrl))
            .ToList()
            .AsReadOnly();
    }

    async Task<IReadOnlyList<Episode>> IEpisodeProvider.GetEpisodesAsync(
        SearchResult series,
        SortOrder sortOrder,
        CancellationToken ct)
    {
        if (!TryGetSeriesImdbId(series, out var imdbId))
            return [];

        return await GetEpisodesAsync(imdbId, sortOrder, ct).ConfigureAwait(false);
    }

    async Task<SeriesInfo> IEpisodeProvider.GetSeriesInfoAsync(
        SearchResult series,
        CancellationToken ct)
    {
        var imdbId = TryGetSeriesImdbId(series, out var resolvedId)
            ? resolvedId
            : string.Empty;
        var info = string.IsNullOrEmpty(imdbId)
            ? null
            : await GetSeriesInfoAsync(imdbId, ct).ConfigureAwait(false);
        return info ?? new SeriesInfo(
            series.Name,
            imdbId,
            null,
            null,
            null,
            null,
            null,
            [],
            PosterUrl: series.PosterUrl,
            AliasNames: series.AliasNames ?? [],
            ExternalIds: series.ExternalIds,
            YearRange: series.YearRange,
            MediaType: series.MediaType);
    }

    public bool TryCreateSeriesFromId(
        string query,
        string providerId,
        out SearchResult series)
    {
        if (!ImdbProviderId.IsWellFormed(providerId))
        {
            series = null!;
            return false;
        }

        var canonicalId = ImdbProviderId.Normalize(providerId);
        series = new SearchResult(
            query,
            0,
            ExternalIds: ExternalIds.Create(
                ExternalIdType.Imdb,
                canonicalId),
            ProviderId: canonicalId);
        return true;
    }

    async Task<MediaCandidate?> IMediaMetadataProvider.LookupByExternalIdAsync(
        ExternalIdType idType,
        string externalId,
        CancellationToken ct)
    {
        if (idType != ExternalIdType.Imdb ||
            !TryCreateMovieFromId(externalId, null, externalId, out var movie))
        {
            return null;
        }

        var info = await GetMovieInfoAsync(movie, ct).ConfigureAwait(false);
        return new MediaCandidate(
            info.ImdbId ?? externalId,
            info.Name,
            MediaKinds.Movie,
            PremiereYear: info.Year > 0 ? info.Year : null,
            ShortOverview: info.Overview,
            Ids: ExternalIds.Create(
                ExternalIdType.Imdb,
                info.ImdbId ?? externalId),
            ProviderSource: "omdb");
    }

    private static bool TryGetSeriesImdbId(
        SearchResult series,
        out string imdbId)
    {
        imdbId = series.ProviderId ?? series.ExternalIds?.ImdbId ?? string.Empty;
        if (!ImdbProviderId.IsWellFormed(imdbId))
        {
            imdbId = string.Empty;
            return false;
        }

        imdbId = ImdbProviderId.Normalize(imdbId);
        return true;
    }
}
