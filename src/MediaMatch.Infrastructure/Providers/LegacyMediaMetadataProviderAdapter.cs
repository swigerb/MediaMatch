using System.Globalization;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Adapts an existing kind-specific provider to the unified metadata contract.</summary>
public sealed class LegacyMediaMetadataProviderAdapter : IMediaMetadataProvider
{
    private const int DefaultSeriesCacheCapacity = 256;
    private readonly IMovieProvider? _movieProvider;
    private readonly IEpisodeProvider? _episodeProvider;
    private readonly ExternalIdType? _movieNativeIdType;
    private readonly ExternalIdType? _episodeNativeIdType;
    private readonly BoundedLruCache<string, SearchResult> _seriesById =
        new(DefaultSeriesCacheCapacity, StringComparer.Ordinal);

    public LegacyMediaMetadataProviderAdapter(
        string id,
        string displayName,
        IMovieProvider? movieProvider,
        IEpisodeProvider? episodeProvider,
        ProviderAuthMode authMode,
        string? attributionText = null,
        string? attributionUrl = null,
        ExternalIdType? movieNativeIdType = null,
        ExternalIdType? episodeNativeIdType = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        if (movieProvider is null && episodeProvider is null)
            throw new ArgumentException("At least one legacy provider is required.");

        Id = id;
        DisplayName = displayName;
        _movieProvider = movieProvider;
        _episodeProvider = episodeProvider;
        AuthMode = authMode;
        AttributionText = attributionText;
        AttributionUrl = attributionUrl;
        _movieNativeIdType = movieNativeIdType;
        _episodeNativeIdType = episodeNativeIdType;
        SupportedKinds =
            (movieProvider is null ? MediaKinds.None : MediaKinds.Movie) |
            (episodeProvider is null
                ? MediaKinds.None
                : id == "anidb"
                    ? MediaKinds.Anime
                    : MediaKinds.TvEpisode | MediaKinds.Anime);
    }

    internal LegacyMediaMetadataProviderAdapter(
        string id,
        string displayName,
        IMovieProvider? movieProvider,
        IEpisodeProvider? episodeProvider,
        ProviderAuthMode authMode,
        int seriesCacheCapacity,
        string? attributionText = null,
        string? attributionUrl = null,
        ExternalIdType? movieNativeIdType = null,
        ExternalIdType? episodeNativeIdType = null)
        : this(
            id,
            displayName,
            movieProvider,
            episodeProvider,
            authMode,
            attributionText,
            attributionUrl,
            movieNativeIdType,
            episodeNativeIdType)
    {
        _seriesById = new BoundedLruCache<string, SearchResult>(
            seriesCacheCapacity,
            StringComparer.Ordinal);
    }

    internal int SeriesCacheCount => _seriesById.Count;

    public string Id { get; }

    public string DisplayName { get; }

    public MediaKinds SupportedKinds { get; }

    public ProviderAuthMode AuthMode { get; }

    public bool IsConfigured =>
        IsLegacyConfigured(_movieProvider) && _movieProvider is not null ||
        IsLegacyConfigured(_episodeProvider) && _episodeProvider is not null;

    public string? AttributionText { get; }

    public string? AttributionUrl { get; }

    public async Task<IReadOnlyList<MediaCandidate>> SearchAsync(
        MediaSearchQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Kind == MediaKinds.Movie && _movieProvider is not null)
            return await SearchMoviesAsync(query, ct).ConfigureAwait(false);

        if ((query.Kind & (MediaKinds.TvEpisode | MediaKinds.Anime)) != 0 &&
            _episodeProvider is not null)
        {
            return await SearchSeriesAsync(query, ct).ConfigureAwait(false);
        }

        return [];
    }

    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        string providerSeriesId,
        SortOrder order = SortOrder.Airdate,
        CancellationToken ct = default)
    {
        if (_episodeProvider is null ||
            !int.TryParse(
                providerSeriesId,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var id) ||
            id <= 0)
        {
            return [];
        }

        var series = _seriesById.GetOrAdd(
            providerSeriesId,
            _ => new SearchResult(providerSeriesId, id));
        return await _episodeProvider
            .GetEpisodesAsync(series, order, ct)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        MediaCandidate candidate,
        SortOrder order = SortOrder.Airdate,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (!int.TryParse(
                candidate.ProviderSeriesId ?? candidate.ProviderId,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var id) ||
            id <= 0)
        {
            return Task.FromResult<IReadOnlyList<Episode>>([]);
        }

        var series = new SearchResult(
            candidate.Title,
            id,
            candidate.Aliases,
            candidate.ExternalIds,
            candidate.Status);
        RememberSeries(candidate, series);
        return GetEpisodesAsync(
            candidate.ProviderSeriesId ?? candidate.ProviderId,
            order,
            ct);
    }

    public async Task<MediaCandidate?> LookupByExternalIdAsync(
        ExternalIdType idType,
        string externalId,
        CancellationToken ct = default)
    {
        if (!ExternalIds.TryNormalize(idType, externalId, out var normalized))
            return null;

        if (_movieProvider is not null && _movieNativeIdType == idType)
            return await LookupMovieAsync(idType, normalized, ct).ConfigureAwait(false);

        if (_episodeProvider is not null && _episodeNativeIdType == idType)
            return await LookupSeriesAsync(idType, normalized, ct).ConfigureAwait(false);

        return null;
    }

    private async Task<IReadOnlyList<MediaCandidate>> SearchMoviesAsync(
        MediaSearchQuery query,
        CancellationToken ct)
    {
        var movies = await _movieProvider!
            .SearchAsync(query.Title, query.Year, ct)
            .ConfigureAwait(false);
        return movies
            .Select(movie => CreateMovieCandidate(movie, null))
            .ToList()
            .AsReadOnly();
    }

    private async Task<IReadOnlyList<MediaCandidate>> SearchSeriesAsync(
        MediaSearchQuery query,
        CancellationToken ct)
    {
        var seriesResults = await _episodeProvider!
            .SearchAsync(query.Title, ct)
            .ConfigureAwait(false);
        var candidates = new List<MediaCandidate>(seriesResults.Count);
        foreach (var series in seriesResults)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = CreateSeriesCandidate(series, null, query);
            RememberSeries(candidate, series);
            candidates.Add(candidate);
        }

        return candidates;
    }

    private async Task<MediaCandidate?> LookupMovieAsync(
        ExternalIdType idType,
        string normalized,
        CancellationToken ct)
    {
        Movie movie;
        if (idType == ExternalIdType.Wikidata &&
            _movieProvider is IProviderStringIdMovieProvider stringIdProvider)
        {
            if (!stringIdProvider.TryCreateMovieFromId(normalized, null, normalized, out movie))
                return null;
        }
        else if (idType == ExternalIdType.Imdb &&
                 _movieProvider is IProviderStringIdMovieProvider imdbProvider)
        {
            if (!imdbProvider.TryCreateMovieFromId(normalized, null, normalized, out movie))
                return null;
        }
        else if (idType == ExternalIdType.Tmdb &&
                 int.TryParse(
                     normalized,
                     NumberStyles.None,
                     CultureInfo.InvariantCulture,
                     out var tmdbId))
        {
            movie = new Movie(
                normalized,
                0,
                TmdbId: tmdbId,
                ExternalIds: ExternalIds.Create(idType, normalized));
        }
        else
        {
            return null;
        }

        var info = await _movieProvider!.GetMovieInfoAsync(movie, ct).ConfigureAwait(false);
        return CreateMovieCandidate(movie, info);
    }

    private async Task<MediaCandidate?> LookupSeriesAsync(
        ExternalIdType idType,
        string normalized,
        CancellationToken ct)
    {
        if (!int.TryParse(
                normalized,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var id) ||
            id <= 0)
        {
            return null;
        }

        var placeholder = new SearchResult(
            normalized,
            id,
            ExternalIds: ExternalIds.Create(idType, normalized));
        var info = await _episodeProvider!.GetSeriesInfoAsync(placeholder, ct).ConfigureAwait(false);
        var resolvedSeries = new SearchResult(
            info.Name,
            id,
            info.AliasNames,
            info.ExternalIds,
            info.Status);
        var candidate = CreateSeriesCandidate(
            placeholder,
            info,
            new MediaSearchQuery(
                info.Name,
                idType == ExternalIdType.AniList || Id == "anidb"
                    ? MediaKinds.Anime
                    : MediaKinds.TvEpisode));
        RememberSeries(candidate, resolvedSeries);
        return candidate;
    }

    private MediaCandidate CreateMovieCandidate(Movie movie, MovieInfo? info)
    {
        var (ids, conflicts) = MergeIds(
            movie.ExternalIds,
            info?.ExternalIds,
            movie.ImdbId,
            movie.TmdbId,
            info?.ImdbId,
            info?.TmdbId,
            movie.ProviderId,
            info?.ProviderId,
            _movieNativeIdType);
        var providerId = info?.ProviderId ??
            movie.ProviderId ??
            movie.TmdbId?.ToString(CultureInfo.InvariantCulture) ??
            info?.TmdbId?.ToString(CultureInfo.InvariantCulture) ??
            info?.ImdbId ??
            movie.ImdbId ??
            string.Empty;
        return new MediaCandidate(
            providerId,
            info?.Name ?? movie.Name,
            MediaKinds.Movie,
            PremiereYear: info?.Year > 0 ? info.Year : movie.Year > 0 ? movie.Year : null,
            ShortOverview: info?.Overview,
            Ids: ids,
            IdConflicts: conflicts,
            ProviderSource: Id);
    }

    private MediaCandidate CreateSeriesCandidate(
        SearchResult series,
        SeriesInfo? info,
        MediaSearchQuery query)
    {
        var (ids, conflicts) = MergeIds(
            series.ExternalIds,
            info?.ExternalIds,
            info?.ImdbId,
            info?.TmdbId,
            null,
            null,
            series.Id.ToString(CultureInfo.InvariantCulture),
            info?.Id,
            _episodeNativeIdType);
        return new MediaCandidate(
            series.Id.ToString(CultureInfo.InvariantCulture),
            info?.Name ?? series.Name,
            query.Kind,
            ProviderSeriesId: info?.Id ?? series.Id.ToString(CultureInfo.InvariantCulture),
            PremiereYear: info?.StartDate?.Year,
            Country: info?.Country,
            NetworkOrStudio: info?.Network,
            Status: info?.Status ?? series.Status,
            ShortOverview: info?.Overview,
            Ids: ids,
            Aliases: info?.AliasNames ?? series.AliasNames,
            IdConflicts: conflicts,
            ProviderSource: Id);
    }

    private void RememberSeries(MediaCandidate candidate, SearchResult series)
    {
        var seriesId = candidate.ProviderSeriesId ?? candidate.ProviderId;
        if (!string.IsNullOrWhiteSpace(seriesId))
            _seriesById.Set(seriesId, series);
    }

    private static (ExternalIds Ids, IReadOnlyList<ExternalIdConflict> Conflicts) MergeIds(
        ExternalIds? first,
        ExternalIds? second,
        string? imdb,
        int? tmdb,
        string? secondImdb,
        int? secondTmdb,
        string? nativeFirst,
        string? nativeSecond,
        ExternalIdType? nativeType)
    {
        var conflicts = new List<ExternalIdConflict>();
        var ids = first?.Normalize() ?? ExternalIds.Empty;
        var values = new[]
        {
            second,
            ExternalIds.Create(ExternalIdType.Imdb, imdb),
            ExternalIds.Create(ExternalIdType.Tmdb, tmdb?.ToString(CultureInfo.InvariantCulture)),
            ExternalIds.Create(ExternalIdType.Imdb, secondImdb),
            ExternalIds.Create(ExternalIdType.Tmdb, secondTmdb?.ToString(CultureInfo.InvariantCulture)),
            nativeType.HasValue ? ExternalIds.Create(nativeType.Value, nativeFirst) : ExternalIds.Empty,
            nativeType.HasValue ? ExternalIds.Create(nativeType.Value, nativeSecond) : ExternalIds.Empty
        };
        foreach (var incoming in values)
        {
            var result = ids.Merge(incoming);
            ids = result.Ids;
            conflicts.AddRange(result.Conflicts);
        }

        return (ids, conflicts.Distinct().ToList());
    }

    private static bool IsLegacyConfigured(object? provider) =>
        provider is not IConfiguredMetadataProvider configured
            ? provider is not null
            : configured.IsConfigured;
}
