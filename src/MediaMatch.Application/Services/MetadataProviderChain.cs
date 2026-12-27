using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Services;

/// <summary>
/// Ordered metadata provider chain. Valid local sidecars are checked first, then
/// online candidates are accepted only when filename identity evidence agrees.
/// </summary>
public sealed class MetadataProviderChain
{

    private static readonly HashSet<string> LocalProviderIds =
        new(StringComparer.OrdinalIgnoreCase) { "NFO", "XML" };

    private readonly ReleaseInfoParser _releaseParser = new();
    private readonly IReadOnlyList<IMovieProvider> _movieProviders;
    private readonly IReadOnlyList<IEpisodeProvider> _episodeProviders;
    private readonly ILogger<MetadataProviderChain> _logger;
    private readonly TieredMetadataResolver? _tieredResolver;
    private readonly string? _pinnedProviderId;
    private readonly ConcurrentDictionary<string, byte> _missingLegacyProviderWarnings =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Initializes a provider chain with optional local-first ordering.</summary>
    public MetadataProviderChain(
        IEnumerable<IMovieProvider> movieProviders,
        IEnumerable<IEpisodeProvider> episodeProviders,
        AppSettings? appSettings = null,
        ILogger<MetadataProviderChain>? logger = null,
        TieredMetadataResolver? tieredResolver = null,
        string? pinnedProviderId = null)
    {
        ArgumentNullException.ThrowIfNull(movieProviders);
        ArgumentNullException.ThrowIfNull(episodeProviders);

        _logger = logger ?? NullLogger<MetadataProviderChain>.Instance;
        _tieredResolver = tieredResolver;
        _pinnedProviderId = pinnedProviderId;
        var preferLocal = appSettings?.PreferLocalMetadata ?? true;
        var movies = movieProviders.ToList();
        var episodes = episodeProviders.ToList();

        _movieProviders = preferLocal ? OrderProviders(movies) : movies;
        _episodeProviders = preferLocal ? OrderProviders(episodes) : episodes;
    }

    /// <summary>All movie providers in priority order.</summary>
    public IReadOnlyList<IMovieProvider> MovieProviders => _movieProviders;

    /// <summary>All episode providers in priority order.</summary>
    public IReadOnlyList<IEpisodeProvider> EpisodeProviders => _episodeProviders;

    /// <summary>Matches a movie using file-local metadata or identity-checked online results.</summary>
    public async Task<MatchResult> MatchMovieAsync(
        string filePath,
        float baseConfidence,
        CancellationToken ct = default)
        => await MatchMovieAsync(
                filePath,
                _releaseParser.Parse(Path.GetFileName(filePath)),
                baseConfidence,
                ct)
            .ConfigureAwait(false);

    internal async Task<MatchResult> MatchMovieAsync(
        string filePath,
        ReleaseInfo releaseInfo,
        float baseConfidence,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(releaseInfo);
        using var activity = MediaMatchTelemetry.Source.StartActivity("mediamatch.chain.movie");
        if (_tieredResolver is not null)
        {
            return await MatchMovieWithResolverAsync(
                    filePath,
                    releaseInfo,
                    ct)
                .ConfigureAwait(false);
        }

        foreach (var provider in _movieProviders)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                if (provider is ILocalMetadataProvider local)
                {
                    var localMovies = await local.SearchByFileAsync(filePath, ct).ConfigureAwait(false);
                    var localMovie = localMovies.FirstOrDefault(movie =>
                        !string.IsNullOrWhiteSpace(movie.Name) && movie.Year >= 0);
                    if (localMovie is null)
                        continue;

                    var localInfo = await local.GetMovieInfoByFileAsync(filePath, ct).ConfigureAwait(false);
                    return new MatchResult(
                        MediaType.Movie,
                        0.95f,
                        provider.Name,
                        Movie: localMovie,
                        MovieInfo: localInfo);
                }

                if (string.IsNullOrWhiteSpace(releaseInfo.CleanTitle))
                    continue;

                var movies = await provider
                    .SearchAsync(releaseInfo.CleanTitle, releaseInfo.Year, ct)
                    .ConfigureAwait(false);
                var rankedCandidates = movies
                    .Select(movie => (Movie: (Movie?)movie, Confidence: MatchEvidence.MovieConfidence(releaseInfo, movie)))
                    .Where(candidate => candidate.Confidence >= 0.85f)
                    .OrderByDescending(candidate => candidate.Confidence)
                    .ToList();
                if (rankedCandidates.Count == 0)
                    continue;

                var matches = new List<MovieCandidate>();
                var topConfidence = rankedCandidates[0].Confidence;
                foreach (var candidate in rankedCandidates
                    .Where(candidate => ScoresEqual(candidate.Confidence, topConfidence)))
                {
                    var movie = candidate.Movie!;
                    var movieInfo = await provider.GetMovieInfoAsync(movie, ct).ConfigureAwait(false);
                    matches.Add(new MovieCandidate(
                        new MatchIdentity(
                            MediaType.Movie,
                            movie.Name,
                            movie.Year,
                            null,
                            null,
                            null,
                            provider.Name,
                            movie.ProviderId ??
                                movie.TmdbId?.ToString() ??
                                movie.ImdbId,
                            Confidence: candidate.Confidence,
                            Synopsis: movieInfo?.Overview,
                            PosterUrl: movieInfo?.PosterUrl,
                            ProviderKey: GetProviderKey(provider)),
                        candidate.Confidence,
                        provider.Name,
                        movie,
                        movieInfo));
                }

                return CreateMovieResult(matches);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Movie provider {Provider} failed in chain", provider.Name);
            }
        }

        return MatchResult.NoMatch(MediaType.Movie);
    }

    /// <summary>Matches an episode using file-local metadata and exact filename or bounded folder identity.</summary>
    public async Task<MatchResult> MatchEpisodeAsync(
        string filePath,
        float baseConfidence,
        MediaType mediaType,
        CancellationToken ct = default)
    {
        var releaseInfo = _releaseParser.Parse(Path.GetFileName(filePath));
        return await MatchEpisodeAsync(
                filePath,
                releaseInfo,
                EpisodeIdentityHint.Parse(filePath),
                baseConfidence,
                mediaType,
                ct)
            .ConfigureAwait(false);
    }

    internal async Task<MatchResult> MatchEpisodeAsync(
        string filePath,
        ReleaseInfo releaseInfo,
        EpisodeIdentityHint hint,
        float baseConfidence,
        MediaType mediaType,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(releaseInfo);
        ArgumentNullException.ThrowIfNull(hint);
        using var activity = MediaMatchTelemetry.Source.StartActivity("mediamatch.chain.episode");
        var fileIdentity = releaseInfo.SeasonEpisode;
        var hasParsedIdentity = fileIdentity is not null || hint.HasIdentity;
        if (_tieredResolver is not null)
        {
            return await MatchEpisodeWithResolverAsync(
                    filePath,
                    releaseInfo,
                    hint,
                    mediaType,
                    fileIdentity,
                    ct)
                .ConfigureAwait(false);
        }

        var seriesTitle = hint.SeriesTitle ?? releaseInfo.CleanTitle;
        foreach (var provider in _episodeProviders)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                if (provider is ILocalMetadataProvider local)
                {
                    var localEpisode = await local.SearchEpisodeByFileAsync(filePath, ct).ConfigureAwait(false);
                    if (localEpisode is null ||
                        (!hasParsedIdentity && !HasCanonicalLocalEpisodeIdentity(localEpisode)) ||
                        (hasParsedIdentity &&
                            !MatchesEpisodeHint(fileIdentity, hint, localEpisode)) ||
                        (hasParsedIdentity &&
                            fileIdentity is null &&
                            MatchEvidence.TitleSimilarity(seriesTitle, localEpisode.SeriesName) < 1f))
                    {
                        continue;
                    }

                    var localSeries = await local
                        .GetSeriesInfoByFileAsync(filePath, ct)
                        .ConfigureAwait(false);
                    return new MatchResult(
                        mediaType,
                        0.95f,
                        provider.Name,
                        Episode: localEpisode,
                        SeriesInfo: localSeries,
                        EndEpisode: fileIdentity?.EndEpisode ?? localEpisode.EndEpisode);
                }

                if (!hasParsedIdentity || string.IsNullOrWhiteSpace(seriesTitle))
                    continue;

                var searchResults = await provider
                    .SearchAsync(seriesTitle, ct)
                    .ConfigureAwait(false);
                var matches = new List<EpisodeCandidate>();

                foreach (var series in searchResults)
                {
                    if (!MatchEvidence.SeriesTitleMatches(seriesTitle, series))
                        continue;

                    var episodes = await provider
                        .GetEpisodesAsync(series, ct: ct)
                        .ConfigureAwait(false);
                    var match = fileIdentity is not null
                        ? FindEpisodeRange(fileIdentity, episodes)
                        : hint.Match(episodes);
                    if (match is null)
                        continue;

                    var seriesInfo = await provider.GetSeriesInfoAsync(series, ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(match.SeriesId))
                        match = match with { SeriesId = series.StableId };

                    const float confidence = 0.95f;
                    matches.Add(new EpisodeCandidate(
                        new MatchIdentity(
                            mediaType,
                            match.SeriesName,
                            seriesInfo?.StartDate?.Year,
                            match.Season,
                            match.EpisodeNumber,
                            match.Title,
                            provider.Name,
                            series.StableId,
                            fileIdentity?.EndEpisode ?? match.EndEpisode,
                            confidence,
                            seriesInfo?.Network,
                            seriesInfo?.Country,
                            seriesInfo?.Overview,
                            seriesInfo?.PosterUrl,
                            seriesInfo?.StartDate?.Year,
                            seriesInfo?.Status,
                            ProviderKey: GetProviderKey(provider)),
                        confidence,
                        provider.Name,
                        match,
                        seriesInfo,
                        fileIdentity?.EndEpisode ?? match.EndEpisode));
                }

                if (matches.Count > 0)
                    return CreateEpisodeResult(mediaType, matches);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Episode provider {Provider} failed in chain", provider.Name);
            }
        }

        return MatchResult.NoMatch(mediaType);
    }

    private async Task<MatchResult> MatchMovieWithResolverAsync(
        string filePath,
        ReleaseInfo releaseInfo,
        CancellationToken ct)
    {
        var result = await _tieredResolver!
            .ResolveAsync(
                new MediaSearchQuery(
                    releaseInfo.CleanTitle,
                    MediaKinds.Movie,
                    releaseInfo.Year),
                new MetadataResolutionOptions(
                    _pinnedProviderId,
                    filePath),
                ct)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
            return MatchResult.NoMatch(
                MediaType.Movie,
                result.Status,
                result.ProviderId);

        var rankedCandidates = result.Candidates
            .Select(candidate =>
            {
                var movie = CreateMovie(candidate);
                var confidence = IsLocalResolution(
                        result,
                        candidate)
                    ? 0.95f
                    : MatchEvidence.MovieConfidence(releaseInfo, movie);
                return (Candidate: candidate, Movie: movie, Confidence: confidence);
            })
            .Where(candidate => candidate.Confidence >= 0.85f)
            .OrderByDescending(candidate => candidate.Confidence)
            .ToList();
        if (rankedCandidates.Count == 0)
            return MatchResult.NoMatch(MediaType.Movie);

        var topConfidence = rankedCandidates[0].Confidence;
        var matches = new List<MovieCandidate>();
        foreach (var ranked in rankedCandidates
                     .Where(candidate => ScoresEqual(candidate.Confidence, topConfidence)))
        {
            var candidate = ranked.Candidate;
            var provider = FindMovieProvider(candidate.ProviderSource ?? result.ProviderId);
            MovieInfo? info = null;
            if (provider is not null && !IsLocalResolution(result, candidate))
            {
                try
                {
                    info = await provider
                        .GetMovieInfoAsync(ranked.Movie, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(
                        ex,
                        "Movie provider {Provider} failed to enrich accepted candidate",
                        provider.Name);
                }
            }

            var idMerge = candidate.ExternalIds.Merge(info?.ExternalIds);
            var ids = idMerge.Ids;
            var conflicts = (candidate.IdConflicts ?? [])
                .Concat(idMerge.Conflicts)
                .Distinct()
                .ToList();
            var movie = ranked.Movie with { ExternalIds = ids };
            info = info is null
                ? CreateMovieInfo(candidate, ids)
                : info with { ExternalIds = ids };
            var identity = new MatchIdentity(
                MediaType.Movie,
                candidate.Title,
                candidate.PremiereYear,
                null,
                null,
                null,
                _tieredResolver.GetProviderDisplayName(
                    candidate.ProviderSource ?? result.ProviderId),
                candidate.ProviderId,
                Confidence: ranked.Confidence,
                Network: candidate.NetworkOrStudio,
                Country: candidate.Country,
                Synopsis: candidate.ShortOverview ?? info.Overview,
                PosterUrl: info.PosterUrl,
                PremiereYear: candidate.PremiereYear ?? (info.Year > 0 ? info.Year : null),
                Status: candidate.Status,
                ExternalIds: ids,
                ProviderKey: candidate.ProviderSource ?? result.ProviderId);
            matches.Add(new MovieCandidate(
                identity,
                ranked.Confidence,
                identity.ProviderSource,
                movie,
                info,
                conflicts));
        }

        return CreateMovieResult(matches);
    }

    private async Task<MatchResult> MatchEpisodeWithResolverAsync(
        string filePath,
        ReleaseInfo releaseInfo,
        EpisodeIdentityHint hint,
        MediaType mediaType,
        SeasonEpisodeMatch? fileIdentity,
        CancellationToken ct)
    {
        var result = await _tieredResolver!
            .ResolveAsync(
                new MediaSearchQuery(
                    hint.SeriesTitle ?? releaseInfo.CleanTitle,
                    mediaType == MediaType.Anime
                        ? MediaKinds.Anime
                        : MediaKinds.TvEpisode,
                    Season: fileIdentity?.Season,
                    Episode: fileIdentity?.Episode,
                    AbsoluteEpisode: fileIdentity?.AbsoluteNumber),
                new MetadataResolutionOptions(
                    _pinnedProviderId,
                    filePath),
                ct)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
            return MatchResult.NoMatch(
                mediaType,
                result.Status,
                result.ProviderId);

        var matches = new List<EpisodeCandidate>();
        foreach (var candidate in result.Candidates)
        {
            ct.ThrowIfCancellationRequested();
            var series = new SearchResult(
                candidate.Title,
                int.TryParse(
                    candidate.ProviderSeriesId ?? candidate.ProviderId,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var parsedSeriesId)
                    ? parsedSeriesId
                    : 0,
                candidate.Aliases,
                candidate.ExternalIds,
                candidate.Status);
            if (!IsLocalResolution(result, candidate) &&
                !MatchEvidence.SeriesTitleMatches(
                    hint.SeriesTitle ?? releaseInfo.CleanTitle,
                    series))
            {
                continue;
            }

            Episode? episode = null;
            if (candidate.Season.HasValue && candidate.EpisodeNumber.HasValue)
            {
                episode = new Episode(
                    candidate.Title,
                    candidate.Season.Value,
                    candidate.EpisodeNumber.Value,
                    candidate.EpisodeTitle ?? string.Empty,
                    SeriesId: candidate.ProviderSeriesId ?? candidate.ProviderId,
                    EndEpisode: candidate.EndEpisode);
            }
            else
            {
                var episodes = await _tieredResolver
                    .GetEpisodesAsync(candidate, SortOrder.Airdate, ct)
                    .ConfigureAwait(false);
                episode = fileIdentity is not null
                    ? FindEpisodeRange(fileIdentity, episodes)
                    : hint.Match(episodes);
            }

            if (episode is null)
                continue;

            if (string.IsNullOrWhiteSpace(episode.SeriesName) ||
                episode.SeriesName.Equals(
                    candidate.ProviderId,
                    StringComparison.Ordinal))
            {
                episode = episode with
                {
                    SeriesName = candidate.Title,
                    SeriesId = candidate.ProviderSeriesId ?? candidate.ProviderId
                };
            }

            var provider = FindEpisodeProvider(candidate.ProviderSource ?? result.ProviderId);
            SeriesInfo? seriesInfo = null;
            if (provider is not null && !IsLocalResolution(result, candidate))
            {
                try
                {
                    seriesInfo = await provider
                        .GetSeriesInfoAsync(series, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(
                        ex,
                        "Episode provider {Provider} failed to enrich accepted candidate",
                        provider.Name);
                }
            }

            var idMerge = candidate.ExternalIds.Merge(seriesInfo?.ExternalIds);
            var conflicts = (candidate.IdConflicts ?? [])
                .Concat(idMerge.Conflicts)
                .Distinct()
                .ToList();
            var ids = idMerge.Ids;
            var endEpisode = fileIdentity?.EndEpisode ?? episode.EndEpisode;
            seriesInfo = seriesInfo is null
                ? CreateSeriesInfo(candidate, ids)
                : seriesInfo with { ExternalIds = ids };
            var identity = new MatchIdentity(
                mediaType,
                candidate.Title,
                candidate.PremiereYear,
                episode.Season,
                episode.EpisodeNumber,
                episode.Title,
                _tieredResolver.GetProviderDisplayName(
                    candidate.ProviderSource ?? result.ProviderId),
                candidate.ProviderId,
                endEpisode,
                0.95f,
                candidate.NetworkOrStudio ?? seriesInfo.Network,
                candidate.Country ?? seriesInfo.Country,
                candidate.ShortOverview ?? seriesInfo.Overview,
                seriesInfo.PosterUrl,
                candidate.PremiereYear ?? seriesInfo.StartDate?.Year,
                candidate.Status ?? seriesInfo.Status,
                ExternalIds: ids,
                ProviderKey: candidate.ProviderSource ?? result.ProviderId);
            matches.Add(new EpisodeCandidate(
                identity,
                0.95f,
                identity.ProviderSource,
                episode,
                seriesInfo,
                endEpisode,
                conflicts));
        }

        return CreateEpisodeResult(mediaType, matches);
    }

    private static MatchResult CreateMovieResult(IReadOnlyList<MovieCandidate> matches)
    {
        var topMatches = SelectTopMatches(matches, match => match.Confidence, match => match.Identity);
        if (topMatches.Count == 0)
            return MatchResult.NoMatch(MediaType.Movie);

        var identities = topMatches.Select(match => match.Identity).ToList();
        if (topMatches.Count > 1)
        {
            return new MatchResult(
                MediaType.Movie,
                topMatches[0].Confidence,
                GetProviderSource(identities),
                Candidates: identities,
                ExternalIdConflicts: CollectConflicts(topMatches));
        }

        var selected = topMatches[0];
        return new MatchResult(
            MediaType.Movie,
            selected.Confidence,
            selected.ProviderSource,
            Movie: selected.Movie,
            MovieInfo: selected.MovieInfo,
            Candidates: identities,
            ExternalIdConflicts: selected.Conflicts,
            ProviderKey: selected.Identity.ProviderKey);
    }

    private static MatchResult CreateEpisodeResult(
        MediaType mediaType,
        IReadOnlyList<EpisodeCandidate> matches)
    {
        var topMatches = SelectTopMatches(matches, match => match.Confidence, match => match.Identity);
        if (topMatches.Count == 0)
            return MatchResult.NoMatch(mediaType);

        var identities = topMatches.Select(match => match.Identity).ToList();
        if (topMatches.Count > 1)
        {
            return new MatchResult(
                mediaType,
                topMatches[0].Confidence,
                GetProviderSource(identities),
                Candidates: identities,
                ExternalIdConflicts: CollectConflicts(topMatches));
        }

        var selected = topMatches[0];
        return new MatchResult(
            mediaType,
            selected.Confidence,
            selected.ProviderSource,
            Episode: selected.Episode,
            SeriesInfo: selected.SeriesInfo,
            EndEpisode: selected.EndEpisode,
            Candidates: identities,
            ExternalIdConflicts: selected.Conflicts,
            ProviderKey: selected.Identity.ProviderKey);
    }

    private static IReadOnlyList<ExternalIdConflict> CollectConflicts(
        IEnumerable<MovieCandidate> matches) =>
        matches.SelectMany(match => match.Conflicts ?? []).Distinct().ToList();

    private static IReadOnlyList<ExternalIdConflict> CollectConflicts(
        IEnumerable<EpisodeCandidate> matches) =>
        matches.SelectMany(match => match.Conflicts ?? []).Distinct().ToList();

    private static bool IsLocalResolution(
        MetadataResolutionResult result,
        MediaCandidate candidate) =>
        result.Tier == MetadataResolutionTier.Sidecar ||
        IsLocalProvider(candidate.ProviderSource ?? result.ProviderId ?? string.Empty);

    internal static Movie CreateMovie(MediaCandidate candidate)
    {
        var tmdbId = int.TryParse(
            candidate.ExternalIds.TmdbId,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var parsedTmdb)
            ? parsedTmdb
            : (int?)null;
        return new Movie(
            candidate.Title,
            candidate.PremiereYear ?? 0,
            TmdbId: tmdbId,
            ImdbId: candidate.ExternalIds.ImdbId,
            ProviderId: candidate.ProviderId,
            ExternalIds: candidate.ExternalIds);
    }

    internal static MovieInfo CreateMovieInfo(
        MediaCandidate candidate,
        ExternalIds ids)
    {
        var tmdbId = int.TryParse(
            ids.TmdbId,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var parsedTmdb)
            ? parsedTmdb
            : (int?)null;
        return new MovieInfo(
            candidate.Title,
            candidate.PremiereYear ?? 0,
            tmdbId,
            ids.ImdbId,
            candidate.ShortOverview,
            null,
            null,
            null,
            null,
            null,
            [],
            [],
            [],
            ProviderId: candidate.ProviderId,
            ExternalIds: ids);
    }

    private static SeriesInfo CreateSeriesInfo(
        MediaCandidate candidate,
        ExternalIds ids) =>
        new(
            candidate.Title,
            candidate.ProviderSeriesId ?? candidate.ProviderId,
            candidate.ShortOverview,
            candidate.NetworkOrStudio,
            candidate.Status,
            null,
            null,
            [],
            StartDate: candidate.PremiereYear.HasValue
                ? new SimpleDate(candidate.PremiereYear.Value, 1, 1)
                : null,
            ImdbId: ids.ImdbId,
            TmdbId: int.TryParse(
                ids.TmdbId,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsedTmdb)
                ? parsedTmdb
                : null,
            AliasNames: candidate.Aliases,
            Country: candidate.Country,
            ExternalIds: ids);

    private IMovieProvider? FindMovieProvider(string? providerId) =>
        FindLegacyProvider(_movieProviders, providerId);

    private IEpisodeProvider? FindEpisodeProvider(string? providerId) =>
        FindLegacyProvider(_episodeProviders, providerId);

    private T? FindLegacyProvider<T>(
        IEnumerable<T> providers,
        string? providerId)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(providerId))
            return null;

        var match = providers.FirstOrDefault(provider =>
            provider is IProviderIdentity identity &&
            identity.ProviderId.Equals(providerId, StringComparison.OrdinalIgnoreCase));
        if (match is null &&
            _missingLegacyProviderWarnings.TryAdd(providerId, 0))
        {
            _logger.LogWarning(
                "Registry metadata provider {ProviderId} has no matching legacy provider",
                providerId);
        }

        return match;
    }

    private static IReadOnlyList<T> SelectTopMatches<T>(
        IReadOnlyList<T> matches,
        Func<T, float> confidenceSelector,
        Func<T, MatchIdentity> identitySelector)
    {
        if (matches.Count == 0)
            return [];

        var topConfidence = matches.Max(confidenceSelector);
        return matches
            .Where(match => ScoresEqual(confidenceSelector(match), topConfidence))
            .DistinctBy(match =>
            {
                var identity = identitySelector(match);
                return string.Join(
                    "|",
                    identity.ProviderKey ?? identity.ProviderSource,
                    identity.ProviderId,
                    identity.Title,
                    identity.Year,
                    identity.Season,
                    identity.EpisodeNumber,
                    identity.EndEpisode);
            }, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string GetProviderSource(IReadOnlyList<MatchIdentity> identities)
    {
        var providers = identities
            .Select(identity => identity.ProviderSource)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return providers.Count == 1 ? providers[0] : "multiple";
    }

    private static bool ScoresEqual(float left, float right) =>
        Math.Abs(left - right) < 0.0001f;

    private static bool MatchesEpisodeHint(
        SeasonEpisodeMatch? fileIdentity,
        EpisodeIdentityHint hint,
        Episode episode) =>
        fileIdentity is not null
            ? MatchesIdentity(fileIdentity, episode)
            : hint.Match([episode]) is not null;

    private static bool HasCanonicalLocalEpisodeIdentity(Episode episode) =>
        !string.IsNullOrWhiteSpace(episode.SeriesName) &&
        episode.EpisodeNumber > 0 &&
        (episode.Season >= 0 || episode.AirDate is not null);

    private static bool MatchesIdentity(SeasonEpisodeMatch identity, Episode episode)
    {
        if (string.IsNullOrWhiteSpace(episode.SeriesName) || episode.EpisodeNumber < 1)
            return false;

        if (identity.HasInvalidRange)
            return false;

        if (identity.IsMultiEpisode &&
            (!episode.EndEpisode.HasValue || episode.EndEpisode.Value < identity.EndEpisode!.Value))
        {
            return false;
        }

        if (identity.AbsoluteNumber.HasValue && episode.AbsoluteNumber.HasValue)
            return episode.AbsoluteNumber.Value == identity.AbsoluteNumber.Value;

        return identity.Season == episode.Season &&
            identity.Episode == episode.EpisodeNumber;
    }

    internal static Episode? FindEpisodeRange(
        SeasonEpisodeMatch identity,
        IReadOnlyList<Episode> episodes)
    {
        if (identity.HasInvalidRange)
            return null;

        Episode? start = null;
        var matches = new List<Episode>();

        foreach (var episode in episodes)
        {
            var identityNumber = identity.AbsoluteNumber.HasValue
                ? episode.AbsoluteNumber
                : episode.EpisodeNumber;
            var expectedStart = identity.AbsoluteNumber ?? identity.Episode;
            var expectedEnd = identity.EndEpisode ?? identity.Episode;

            if (identityNumber.HasValue &&
                identityNumber.Value >= expectedStart &&
                identityNumber.Value <= expectedEnd &&
                (identity.AbsoluteNumber.HasValue || episode.Season == identity.Season))
            {
                matches.Add(episode);
                if (identityNumber.Value == expectedStart)
                    start = episode;
            }
        }

        if (start is null)
            return null;

        var expectedCount = (identity.EndEpisode ?? identity.Episode) - identity.Episode + 1;
        if (matches.Count != expectedCount ||
            matches.Select(episode => identity.AbsoluteNumber.HasValue
                ? episode.AbsoluteNumber!.Value
                : episode.EpisodeNumber)
            .Distinct()
            .Count() != expectedCount)
        {
            return null;
        }

        var endEpisode = identity.EndEpisode;
        if (endEpisode is null)
            return start;

        var mergedTitle = string.Join(
            " & ",
            matches
                .Where(episode => !string.IsNullOrWhiteSpace(episode.Title))
                .OrderBy(episode => identity.AbsoluteNumber.HasValue
                    ? episode.AbsoluteNumber
                    : episode.EpisodeNumber)
                .Select(episode => episode.Title));

        return start with
        {
            Title = string.IsNullOrWhiteSpace(mergedTitle) ? start.Title : mergedTitle,
            EndEpisode = endEpisode
        };
    }

    private static bool IsLocalProvider(string providerId) =>
        LocalProviderIds.Contains(providerId);

    private static string? GetProviderKey(object provider) =>
        provider is IProviderIdentity identity
            ? identity.ProviderId
            : null;

    private static List<T> OrderProviders<T>(List<T> providers) where T : class
    {
        return providers
            .OrderByDescending(provider => provider switch
            {
                IProviderIdentity identity =>
                    IsLocalProvider(identity.ProviderId),
                _ => false
            })
            .ToList();
    }

    private sealed record MovieCandidate(
        MatchIdentity Identity,
        float Confidence,
        string ProviderSource,
        Movie Movie,
        MovieInfo? MovieInfo,
        IReadOnlyList<ExternalIdConflict>? Conflicts = null);

    private sealed record EpisodeCandidate(
        MatchIdentity Identity,
        float Confidence,
        string ProviderSource,
        Episode Episode,
        SeriesInfo? SeriesInfo,
        int? EndEpisode,
        IReadOnlyList<ExternalIdConflict>? Conflicts = null);
}
