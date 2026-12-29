using System.Diagnostics;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Application.Services;
using MediaMatch.Application.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Pipeline;

/// <summary>
/// Coordinates: Detect media type → Match against providers → Apply rename template.
/// Configurable pipeline with short-circuit on high-confidence match.
/// Falls back to opportunistic matching when strict matching fails.
/// </summary>
public sealed class MatchingPipeline :
    IMatchingPipeline,
    IExactMatchingPipeline,
    IManualMatchSearchPipeline,
    ISuggestedTitleSearchPipeline,
    IParsedMetadataMatchingPipeline,
    IOptionsMatchingPipeline
{
    private readonly MediaDetector _detector;
    private readonly ReleaseInfoParser _releaseParser;
    private readonly IReadOnlyList<IEpisodeProvider> _episodeProviders;
    private readonly IReadOnlyList<IMovieProvider> _movieProviders;
    private readonly OpportunisticMatcher _opportunisticMatcher;
    private readonly bool _enableOpportunisticMode;
    private readonly AppSettings? _appSettings;
    private readonly IMediaProviderRegistry? _providerRegistry;
    private readonly TieredMetadataResolver? _tieredResolver;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;
    private readonly IMusicIdentifier? _musicIdentifier;
    private readonly MusicDetector _musicDetector = new();
    private readonly ILogger<MatchingPipeline> _logger;

    /// <summary>Confidence threshold above which we short-circuit and stop searching.</summary>
    private const float HighConfidenceThreshold = 0.85f;

    /// <summary>
    /// Opportunistic suggestions from the ProcessAsync call that ended last. A batch matches several
    /// files at once, so this belongs to a known file only after matching a single file.
    /// </summary>
    public IReadOnlyList<MatchSuggestion> LastSuggestions { get; private set; } = Array.Empty<MatchSuggestion>();

    /// <summary>
    /// Initializes a new instance of the <see cref="MatchingPipeline"/> class.
    /// </summary>
    /// <param name="episodeProviders">The episode metadata providers to query.</param>
    /// <param name="movieProviders">The movie metadata providers to query.</param>
    /// <param name="logger">Optional logger for diagnostic output.</param>
    /// <param name="appSettings">Optional application settings controlling pipeline behavior.</param>
    /// <param name="musicIdentifier">Identifies songs without complete tags by their sound.</param>
    public MatchingPipeline(
        IEnumerable<IEpisodeProvider> episodeProviders,
        IEnumerable<IMovieProvider> movieProviders,
        ILogger<MatchingPipeline>? logger = null,
        AppSettings? appSettings = null,
        IMediaProviderRegistry? providerRegistry = null,
        TieredMetadataResolver? tieredResolver = null,
        IProviderFailureDiagnostics? failureDiagnostics = null,
        IMusicIdentifier? musicIdentifier = null)
    {
        ArgumentNullException.ThrowIfNull(episodeProviders);
        ArgumentNullException.ThrowIfNull(movieProviders);

        _releaseParser = new ReleaseInfoParser();
        _detector = new MediaDetector(_releaseParser);
        _episodeProviders = episodeProviders.ToList();
        _movieProviders = movieProviders.ToList();
        _logger = logger ?? NullLogger<MatchingPipeline>.Instance;
        _enableOpportunisticMode = appSettings?.EnableOpportunisticMode ?? true;
        _appSettings = appSettings;
        _providerRegistry = providerRegistry;
        _tieredResolver = tieredResolver;
        _musicIdentifier = musicIdentifier;
        _failureDiagnostics = failureDiagnostics;
        _opportunisticMatcher = new OpportunisticMatcher(_episodeProviders, _movieProviders, logger: null);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MatchingPipeline"/> class with explicit dependencies for testing.
    /// </summary>
    /// <param name="detector">The media type detector.</param>
    /// <param name="releaseParser">The release info parser.</param>
    /// <param name="episodeMatcher">The episode matching engine.</param>
    /// <param name="episodeProviders">The episode metadata providers to query.</param>
    /// <param name="movieProviders">The movie metadata providers to query.</param>
    /// <param name="logger">Optional logger for diagnostic output.</param>
    public MatchingPipeline(
        MediaDetector detector,
        ReleaseInfoParser releaseParser,
        EpisodeMatcher episodeMatcher,
        IEnumerable<IEpisodeProvider> episodeProviders,
        IEnumerable<IMovieProvider> movieProviders,
        ILogger<MatchingPipeline>? logger = null,
        IProviderFailureDiagnostics? failureDiagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(detector);
        ArgumentNullException.ThrowIfNull(releaseParser);
        ArgumentNullException.ThrowIfNull(episodeMatcher);
        _detector = detector;
        _releaseParser = releaseParser;
        _episodeProviders = episodeProviders.ToList();
        _movieProviders = movieProviders.ToList();
        _logger = logger ?? NullLogger<MatchingPipeline>.Instance;
        _failureDiagnostics = failureDiagnostics;
        _enableOpportunisticMode = true;
        _opportunisticMatcher = new OpportunisticMatcher(_episodeProviders, _movieProviders, logger: null);
    }

    /// <inheritdoc/>
    public async Task<MatchResult> ProcessAsync(string filePath, CancellationToken ct = default)
        => await ProcessAsync(
            filePath,
            new MatchingOptions(),
            ct).ConfigureAwait(false);

    /// <inheritdoc/>
    public async Task<MatchResult> ProcessAsync(
        string filePath,
        ParsedMetadataTransformOptions options,
        CancellationToken ct = default)
        => await ProcessAsync(
            filePath,
            new MatchingOptions(parsedMetadata: options),
            ct).ConfigureAwait(false);

    /// <summary>Matches one file from an explicit provider candidate or provider ID.</summary>
    public async Task<MatchResult> ProcessAsync(
        string filePath,
        MatchSelection selection,
        CancellationToken ct = default) =>
        await ProcessAsync(
            filePath,
            new MatchingOptions(selection: selection),
            ct).ConfigureAwait(false);

    /// <inheritdoc/>
    public async Task<MatchResult> ProcessAsync(
        string filePath,
        MatchSelection selection,
        ParsedMetadataTransformOptions options,
        CancellationToken ct = default)
    {
        return await ProcessAsync(
                filePath,
                new MatchingOptions(selection: selection, parsedMetadata: options),
                ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<MatchResult> ProcessAsync(
        string filePath,
        MatchingOptions options,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);
        var selection = options.Selection;
        if ((GetRequestedMediaType(options) ?? _detector.DetectMediaType(filePath)) is MediaType.Music)
            return await MatchMusicAsync(filePath, selection, ct).ConfigureAwait(false);

        var resolverPin = GetResolverProviderPin(options, selection);
        var (episodeProviders, movieProviders) =
            resolverPin is not null && _tieredResolver is not null ||
            options.Datasource is null
                ? (_episodeProviders, _movieProviders)
                : SelectProviders(options.Datasource);
        var requestedMediaType = GetRequestedMediaType(options);
        if (requestedMediaType is MediaType.Movie)
        {
            episodeProviders = [];
        }
        else if (requestedMediaType is MediaType.TvSeries or MediaType.Anime)
        {
            movieProviders = [];
        }

        if (selection is { IsProviderOnly: true })
        {
            if (resolverPin is null || _tieredResolver is null)
            {
                movieProviders = movieProviders
                    .Where(provider =>
                        requestedMediaType != MediaType.TvSeries &&
                        requestedMediaType != MediaType.Anime &&
                        ProviderMatchesId(provider, selection.ProviderName))
                    .ToArray();
                episodeProviders = episodeProviders
                    .Where(provider =>
                        requestedMediaType != MediaType.Movie &&
                        ProviderMatchesId(provider, selection.ProviderName))
                    .ToArray();
            }
            selection = null;
        }

        var opportunisticMatcher =
            episodeProviders.SequenceEqual(_episodeProviders) &&
            movieProviders.SequenceEqual(_movieProviders)
                ? _opportunisticMatcher
                : new OpportunisticMatcher(episodeProviders, movieProviders, logger: null);
        if (selection is null)
        {
            return await ProcessAsync(
                    filePath,
                    episodeProviders,
                    movieProviders,
                    opportunisticMatcher,
                    options,
                    resolverPin,
                    ct)
                .ConfigureAwait(false);
        }

        var (detection, episodeHint) = DetectWithEpisodeIdentity(filePath, options);
        var releaseInfo = detection.ReleaseInfo;
        var mediaType = detection.MediaType;
        var selectionService = new ProviderSelectionService(
            movieProviders,
            episodeProviders,
            _providerRegistry);
        var query = episodeHint.SeriesTitle ?? releaseInfo.CleanTitle;
        if (string.IsNullOrWhiteSpace(query))
            query = selection.Title ?? Path.GetFileNameWithoutExtension(filePath);

        if (mediaType == MediaType.Movie)
        {
            var selected = await selectionService
                .SelectMovieAsync(query, releaseInfo.Year, selection, ct)
                .ConfigureAwait(false);
            if (selected is null)
                return MatchResult.NoMatch(MediaType.Movie);

            var movieIdentity = new MatchIdentity(
                MediaType.Movie,
                selected.Movie.Name,
                selected.Movie.Year,
                null,
                null,
                null,
                selected.ProviderName,
                selected.Movie.ProviderId ??
                    selected.Movie.TmdbId?.ToString() ??
                    selected.Movie.ImdbId,
                Confidence: 1f,
                Synopsis: selected.Info?.Overview,
                PosterUrl: selected.Info?.PosterUrl,
                ProviderKey: selected.ProviderKey);
            return new MatchResult(
                MediaType.Movie,
                1f,
                selected.ProviderName,
                Movie: selected.Movie,
                MovieInfo: selected.Info,
                Candidates: [movieIdentity],
                ProviderKey: selected.ProviderKey);
        }

        var fileIdentity = releaseInfo.SeasonEpisode ??
            (episodeHint.HasIdentity ? null : selection.FallbackEpisode);
        var assignedEpisode = options.EpisodeSeriesContext?.AssignedEpisode;
        if (mediaType is not (MediaType.TvSeries or MediaType.Anime) ||
            (assignedEpisode is null && fileIdentity is null && !episodeHint.HasIdentity))
        {
            return MatchResult.NoMatch(mediaType);
        }

        SelectedSeries? selectedSeries;
        if (options.EpisodeSeriesContext is { } context)
        {
            selectedSeries = new SelectedSeries(
                context.ProviderName,
                context.Series,
                context.SeriesInfo,
                context.Episodes,
                MediaProviderCatalog.Canonicalize(selection.ProviderName));
        }
        else
        {
            selectedSeries = await selectionService
                .SelectSeriesAsync(query, selection, ct)
                .ConfigureAwait(false);
        }
        if (selectedSeries is null)
            return MatchResult.NoMatch(mediaType);

        var selectedEpisode = assignedEpisode ?? (fileIdentity is not null
            ? MetadataProviderChain.FindEpisodeRange(
                fileIdentity,
                selectedSeries.Episodes)
            : episodeHint.Match(selectedSeries.Episodes));
        if (selectedEpisode is null)
            return MatchResult.NoMatch(mediaType);

        if (string.IsNullOrWhiteSpace(selectedEpisode.SeriesId))
            selectedEpisode = selectedEpisode with { SeriesId = selectedSeries.Series.StableId };
        var endEpisode = assignedEpisode is null
            ? fileIdentity?.EndEpisode ?? selectedEpisode.EndEpisode
            : assignedEpisode.EndEpisode;
        var mergedSeriesIds = (selectedSeries.Series.ExternalIds ?? ExternalIds.Empty)
            .Merge(selectedSeries.Info.ExternalIds)
            .Ids;
        var mergedSeriesInfo =
            selectedSeries.Series.ExternalIds is null &&
            selectedSeries.Info.ExternalIds is null
                ? selectedSeries.Info
                : selectedSeries.Info with
                {
                    ExternalIds = mergedSeriesIds
                };
        var seriesIdentity = new MatchIdentity(
            mediaType,
            selectedEpisode.SeriesName,
            mergedSeriesInfo.StartDate?.Year,
            selectedEpisode.Season,
            selectedEpisode.EpisodeNumber,
            selectedEpisode.Title,
            selectedSeries.ProviderName,
            selectedSeries.Series.StableId,
            endEpisode,
            1f,
            mergedSeriesInfo.Network,
            mergedSeriesInfo.Country,
            mergedSeriesInfo.Overview,
            mergedSeriesInfo.PosterUrl,
            mergedSeriesInfo.StartDate?.Year,
            mergedSeriesInfo.Status,
            ExternalIds: mergedSeriesInfo.ExternalIds,
            ProviderKey: selectedSeries.ProviderKey);
        return new MatchResult(
            mediaType,
            1f,
            selectedSeries.ProviderName,
            Episode: selectedEpisode,
            SeriesInfo: mergedSeriesInfo,
            EndEpisode: endEpisode,
            Candidates: [seriesIdentity],
            ProviderKey: selectedSeries.ProviderKey);
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> GetExactIdProviderNames(MediaType mediaType)
    {
        var providers = mediaType switch
        {
            MediaType.Movie => _movieProviders
                .Where(CanResolveExactId)
                .Select(GetProviderId)
                .Where(id => id is not null)
                .Select(id => id!),
            MediaType.TvSeries or MediaType.Anime => _episodeProviders
                .Where(CanResolveExactId)
                .Select(GetProviderId)
                .Where(id => id is not null)
                .Select(id => id!),
            _ => []
        };

        return providers
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<MatchIdentity>> SearchByTitleAsync(
        string filePath,
        string query,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var (detection, episodeHint) =
            DetectWithEpisodeIdentity(filePath, new MatchingOptions());
        return await SearchByTitleAsync(query, detection, episodeHint, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<MatchIdentity>> SearchSuggestedTitleAsync(
        string filePath,
        SuggestedTitleSearch search,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(search);
        ArgumentException.ThrowIfNullOrWhiteSpace(search.Title);
        var (detection, episodeHint) =
            DetectWithEpisodeIdentity(filePath, new MatchingOptions(mediaType: search.MediaType));
        detection = detection with
        {
            ReleaseInfo = detection.ReleaseInfo with
            {
                Year = search.Year ?? detection.ReleaseInfo.Year,
                SeasonEpisode = detection.ReleaseInfo.SeasonEpisode ??
                    (episodeHint.HasIdentity ? null : search.Episode)
            }
        };
        return await SearchByTitleAsync(search.Title, detection, episodeHint, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<MatchIdentity>> SearchByTitleAsync(
        string query,
        DetectionResult detection,
        EpisodeIdentityHint episodeHint,
        CancellationToken ct)
    {
        if (detection.MediaType is not (MediaType.Movie or MediaType.TvSeries or MediaType.Anime))
            return [];

        var candidates = new List<MatchIdentity>();
        using var failureScope = _failureDiagnostics?.BeginScope(
            captureUnavailable: true);
        var attemptedProviders = 0;
        var successfulProviders = 0;
        var registeredProviders = _providerRegistry?.GetProviders(
                detection.MediaType == MediaType.Movie
                    ? MediaKinds.Movie
                    : detection.MediaType == MediaType.Anime
                        ? MediaKinds.Anime
                        : MediaKinds.TvEpisode)
            .Where(provider => provider.IsConfigured)
            .ToArray() ?? [];
        var legacyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (detection.MediaType == MediaType.Movie)
        {
            foreach (var provider in _movieProviders.Where(IsConfigured))
            {
                ct.ThrowIfCancellationRequested();
                var key = GetProviderId(provider);
                if (!string.IsNullOrWhiteSpace(key))
                    legacyKeys.Add(key);
                if (!CanSearchByTitle(provider))
                    continue;

                attemptedProviders++;
                var failuresBefore = failureScope?.Failures.Count ?? 0;
                try
                {
                    var movies = await provider
                        .SearchAsync(query.Trim(), detection.ReleaseInfo.Year, ct)
                        .ConfigureAwait(false);
                    foreach (var movie in movies.Take(10))
                    {
                        ct.ThrowIfCancellationRequested();
                        MovieInfo? info = null;
                        try
                        {
                            info = await provider
                                .GetMovieInfoAsync(movie, ct)
                                .ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger.LogWarning(
                                ex,
                                "Movie provider {Provider} could not enrich manual search result",
                                provider.Name);
                        }

                        candidates.Add(new MatchIdentity(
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
                            Confidence: 1f,
                            Synopsis: info?.Overview,
                            PosterUrl: info?.PosterUrl,
                            PremiereYear: movie.Year,
                            ProviderKey: key));
                    }
                    if (failureScope is null ||
                        failureScope.Failures.Count == failuresBefore)
                    {
                        successfulProviders++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(
                        ex,
                        "Movie provider {Provider} failed manual title search",
                        provider.Name);
                }
            }
        }
        else if (detection.ReleaseInfo.SeasonEpisode is { } fileIdentity ||
                 episodeHint.HasIdentity)
        {
            foreach (var provider in _episodeProviders.Where(IsConfigured))
            {
                ct.ThrowIfCancellationRequested();
                var key = GetProviderId(provider);
                if (!string.IsNullOrWhiteSpace(key))
                    legacyKeys.Add(key);
                if (!CanSearchByTitle(provider))
                    continue;

                attemptedProviders++;
                var failuresBefore = failureScope?.Failures.Count ?? 0;
                try
                {
                    var seriesResults = await provider
                        .SearchAsync(query.Trim(), ct)
                        .ConfigureAwait(false);
                    foreach (var series in seriesResults.Take(10))
                    {
                        ct.ThrowIfCancellationRequested();
                        var episodes = await provider
                            .GetEpisodesAsync(series, ct: ct)
                            .ConfigureAwait(false);
                        var episode = detection.ReleaseInfo.SeasonEpisode is { } parsedIdentity
                            ? MetadataProviderChain.FindEpisodeRange(parsedIdentity, episodes)
                            : episodeHint.Match(episodes);
                        if (episode is null)
                            continue;

                        SeriesInfo? info = null;
                        try
                        {
                            info = await provider
                                .GetSeriesInfoAsync(series, ct)
                                .ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger.LogWarning(
                                ex,
                                "Episode provider {Provider} could not enrich manual search result",
                                provider.Name);
                        }

                        candidates.Add(new MatchIdentity(
                            detection.MediaType,
                            series.Name,
                            info?.StartDate?.Year,
                            episode.Season,
                            episode.EpisodeNumber,
                            episode.Title,
                            provider.Name,
                            series.StableId,
                            episode.EndEpisode,
                            1f,
                            info?.Network,
                            info?.Country,
                            info?.Overview,
                            info?.PosterUrl,
                            info?.StartDate?.Year,
                            info?.Status,
                            ProviderKey: key));
                    }
                    if (failureScope is null ||
                        failureScope.Failures.Count == failuresBefore)
                    {
                        successfulProviders++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(
                        ex,
                        "Episode provider {Provider} failed manual title search",
                        provider.Name);
                }
            }
        }

        foreach (var provider in registeredProviders.Where(provider =>
                     !legacyKeys.Contains(provider.Id)))
        {
            ct.ThrowIfCancellationRequested();
            // Offline indexes may contribute hits, but an empty local answer must not
            // hide an outage of every remote provider.
            var isRemoteSearch = provider.AuthMode != ProviderAuthMode.LocalIndex;
            if (isRemoteSearch)
                attemptedProviders++;
            var failuresBefore = failureScope?.Failures.Count ?? 0;
            try
            {
                var kind = detection.MediaType == MediaType.Movie
                    ? MediaKinds.Movie
                    : detection.MediaType == MediaType.Anime
                        ? MediaKinds.Anime
                        : MediaKinds.TvEpisode;
                var results = await provider
                    .SearchAsync(
                        new MediaSearchQuery(
                            query.Trim(),
                            kind,
                            detection.ReleaseInfo.Year,
                            detection.ReleaseInfo.SeasonEpisode?.Season,
                            detection.ReleaseInfo.SeasonEpisode?.Episode),
                        ct)
                    .ConfigureAwait(false);
                foreach (var candidate in results.Take(10))
                {
                    ct.ThrowIfCancellationRequested();
                    if (detection.MediaType == MediaType.Movie)
                    {
                        candidates.Add(new MatchIdentity(
                            MediaType.Movie,
                            candidate.Title,
                            candidate.PremiereYear,
                            null,
                            null,
                            candidate.EpisodeTitle,
                            provider.DisplayName,
                            candidate.ProviderId,
                            Confidence: 1f,
                            Network: candidate.NetworkOrStudio,
                            Country: candidate.Country,
                            Synopsis: candidate.ShortOverview,
                            PremiereYear: candidate.PremiereYear,
                            Status: candidate.Status,
                            ExternalIds: candidate.Ids,
                            ProviderKey: provider.Id));
                        continue;
                    }

                    if (detection.ReleaseInfo.SeasonEpisode is null &&
                        !episodeHint.HasIdentity)
                    {
                        continue;
                    }

                    var episodes = await provider
                        .GetEpisodesAsync(candidate, ct: ct)
                        .ConfigureAwait(false);
                    var episode = detection.ReleaseInfo.SeasonEpisode is { } parsedIdentity
                        ? MetadataProviderChain.FindEpisodeRange(parsedIdentity, episodes)
                        : episodeHint.Match(episodes);
                    if (episode is null)
                        continue;

                    candidates.Add(new MatchIdentity(
                        detection.MediaType,
                        candidate.Title,
                        candidate.PremiereYear,
                        episode.Season,
                        episode.EpisodeNumber,
                        episode.Title,
                        provider.DisplayName,
                        candidate.ProviderSeriesId ?? candidate.ProviderId,
                        episode.EndEpisode,
                        1f,
                        candidate.NetworkOrStudio,
                        candidate.Country,
                        candidate.ShortOverview,
                        PremiereYear: candidate.PremiereYear,
                        Status: candidate.Status,
                        ExternalIds: candidate.Ids,
                        ProviderKey: provider.Id));
                }
                if (isRemoteSearch &&
                    (failureScope is null ||
                     failureScope.Failures.Count == failuresBefore))
                {
                    successfulProviders++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Unified provider {Provider} failed manual title search",
                    provider.DisplayName);
            }
        }

        if (attemptedProviders > 0 &&
            successfulProviders == 0 &&
            candidates.Count == 0)
        {
            throw new InvalidOperationException(
                "All configured remote metadata providers failed the manual title search.");
        }

        return candidates
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate.ProviderId))
            .GroupBy(candidate => string.Join(
                    '\u001f',
                    candidate.ProviderKey ?? candidate.ProviderSource,
                    candidate.ProviderId,
                    candidate.Title),
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Take(25)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>Gets the unified provider IDs addressable by automatic datasource selection.</summary>
    public IReadOnlyList<string> GetDatasourceProviderIds(MediaKinds kind)
    {
        if (_providerRegistry is not null)
        {
            return new MediaProviderCatalog(_providerRegistry)
                .GetProviders(kind)
                .Select(provider => provider.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        return ((kind & MediaKinds.Movie) != 0
                ? _movieProviders.Select(GetProviderId).OfType<string>()
                : [])
            .Concat((kind & (MediaKinds.TvEpisode | MediaKinds.Anime)) != 0
                ? _episodeProviders.Select(GetProviderId).OfType<string>()
                : [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private async Task<MatchResult> ProcessAsync(
        string filePath,
        IReadOnlyList<IEpisodeProvider> episodeProviders,
        IReadOnlyList<IMovieProvider> movieProviders,
        OpportunisticMatcher opportunisticMatcher,
        MatchingOptions options,
        string? resolverPin,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        using var activity = MediaMatchTelemetry.Source.StartActivity("mediamatch.match");

        // Stage 1: Detect media type
        var (detection, episodeHint) = DetectWithEpisodeIdentity(filePath, options);

        MediaMatchTelemetry.SetTag(
            activity,
            "media.kind",
            detection.MediaType.ToString().ToLowerInvariant());
        _logger.LogDebug("Detected {MediaType} for {FileName} (confidence={Confidence:F2})",
            detection.MediaType, Path.GetFileName(filePath), detection.Confidence);

        if (!DatasourceSupportsMediaType(options.Datasource, detection.MediaType))
            return MatchResult.NoMatch(detection.MediaType);

        // Stage 2: Match against providers based on detected type
        var providerChain = new MetadataProviderChain(
            movieProviders,
            episodeProviders,
            _appSettings,
            logger: null,
            tieredResolver: _tieredResolver,
            pinnedProviderId: resolverPin);
        var result = detection.MediaType switch
        {
            MediaType.TvSeries or MediaType.Anime =>
                await providerChain.MatchEpisodeAsync(
                    filePath,
                    detection.ReleaseInfo,
                    episodeHint,
                    detection.Confidence,
                    detection.MediaType,
                    ct).ConfigureAwait(false),
            MediaType.Movie =>
                await providerChain.MatchMovieAsync(
                    filePath,
                    detection.ReleaseInfo,
                    detection.Confidence,
                    ct).ConfigureAwait(false),
            _ =>
                MatchResult.NoMatch(detection.MediaType)
        };

        MediaMatchTelemetry.SetTag(
            activity,
            "provider.id",
            result.ProviderSource?.ToLowerInvariant());

        if (result.IsAmbiguous)
        {
            LastSuggestions = result.Candidates!
                .Select(candidate => new MatchSuggestion(
                    candidate.ProviderSource,
                    candidate.Confidence ?? result.Confidence,
                    candidate.Title,
                    candidate.Year,
                    candidate.DisplayText,
                    candidate.ProviderId,
                    candidate.Network,
                    candidate.Country,
                    candidate.Synopsis,
                    candidate.PosterUrl,
                    candidate.ProviderKey))
                .ToList();
            MediaMatchTelemetry.SetTag(activity, "result.count", LastSuggestions.Count);
        }
        else if (result.Confidence < HighConfidenceThreshold &&
                 resolverPin is null &&
                 _enableOpportunisticMode &&
                 (GetRequestedMediaType(options) is not (MediaType.TvSeries or MediaType.Anime) ||
                  detection.ReleaseInfo.SeasonEpisode is not null ||
                  episodeHint.HasIdentity))
        {
            // Opportunistic fallback when strict matching fails.
            _logger.LogInformation("Strict matching below threshold ({Confidence:F2}), trying opportunistic mode",
                result.Confidence);
            LastSuggestions = await opportunisticMatcher
                .SuggestAsync(filePath, detection, ct)
                .ConfigureAwait(false);
            MediaMatchTelemetry.SetTag(activity, "result.count", LastSuggestions.Count);
        }
        else
        {
            LastSuggestions = Array.Empty<MatchSuggestion>();
        }

        return result;
    }

    /// <summary>
    /// Names a song from its own tags, without going online, or from its sound when the tags are incomplete.
    /// </summary>
    private async Task<MatchResult> MatchMusicAsync(
        string filePath,
        MatchSelection? selection,
        CancellationToken ct)
    {
        using var activity = MediaMatchTelemetry.Source.StartActivity("mediamatch.match");
        MediaMatchTelemetry.SetTag(activity, "media.kind", "music");
        LastSuggestions = [];

        if (selection is { IsProviderOnly: false })
            return await MatchSelectedMusicAsync(filePath, selection, ct).ConfigureAwait(false);

        var tags = _musicDetector.ReadTags(filePath);
        if (tags is { Album: not null } || _musicIdentifier is null)
            return FromTags(tags, explanation: null);
        if (!MusicDetector.IsMusicFile(filePath))
            return MatchResult.NoMatch(MediaType.Music);

        var found = await _musicIdentifier
            .IdentifyAsync(filePath, _musicDetector.GetHint(filePath), ct)
            .ConfigureAwait(false);
        if (found.Candidates.Count == 0)
            return FromTags(tags, MusicMatchExplanation.For(found.Status));

        MediaMatchTelemetry.SetTag(activity, "provider.id", "acoustid");
        MediaMatchTelemetry.SetTag(activity, "result.count", found.Candidates.Count);
        return new MatchResult(
            MediaType.Music,
            found.Candidates[0].Score,
            "AcoustID",
            Candidates: found.Candidates
                .Select(candidate => MatchIdentity.From(
                    candidate.Track, "AcoustID", MusicProviderKey, candidate.Score))
                .ToArray(),
            ProviderKey: MusicProviderKey,
            Music: found.Candidates.Count == 1 ? found.Candidates[0].Track : null);
    }

    private const string MusicProviderKey = "musicbrainz";

    private static MatchResult FromTags(MusicTrack? tags, string? explanation) =>
        tags is null
            ? MatchResult.NoMatch(MediaType.Music) with { Explanation = explanation }
            : new MatchResult(MediaType.Music, 1f, "Tags", Music: tags, Explanation: explanation);

    private async Task<MatchResult> MatchSelectedMusicAsync(
        string filePath,
        MatchSelection selection,
        CancellationToken ct)
    {
        if (_musicIdentifier is null ||
            selection.ProviderId is null ||
            !selection.ProviderName.Equals(MusicProviderKey, StringComparison.OrdinalIgnoreCase))
        {
            return MatchResult.NoMatch(MediaType.Music);
        }

        var track = await _musicIdentifier
            .GetTrackAsync(selection.ProviderId, filePath, _musicDetector.GetHint(filePath), ct)
            .ConfigureAwait(false);
        return track is null
            ? MatchResult.NoMatch(MediaType.Music) with { Explanation = MusicMatchExplanation.Unavailable }
            : new MatchResult(
                MediaType.Music,
                1f,
                "MusicBrainz",
                Candidates: [MatchIdentity.From(track, "MusicBrainz", MusicProviderKey, 1f)],
                ProviderKey: MusicProviderKey,
                Music: track);
    }

    private static bool DatasourceSupportsMediaType(
        string? datasource,
        MediaType mediaType)
    {
        var selection = DatasourceSelectionCatalog.Find(datasource);
        if (selection is null)
            return true;

        return mediaType switch
        {
            MediaType.Movie => (selection.RequiredKind & MediaKinds.Movie) != 0,
            MediaType.TvSeries =>
                (selection.RequiredKind & MediaKinds.TvEpisode) != 0,
            MediaType.Anime => (selection.RequiredKind & MediaKinds.Anime) != 0,
            _ => true
        };
    }

    private (DetectionResult Detection, EpisodeIdentityHint EpisodeHint)
        DetectWithEpisodeIdentity(
            string filePath,
            MatchingOptions options)
    {
        var detection = _detector.Detect(filePath);
        var episodeHint = EpisodeIdentityHint.Parse(filePath);
        var requestedMediaType = GetRequestedMediaType(options);
        if (requestedMediaType is MediaType.Movie)
        {
            detection = detection with { MediaType = MediaType.Movie };
        }
        else if (requestedMediaType is MediaType.TvSeries or MediaType.Anime)
        {
            var animeIdentity = requestedMediaType == MediaType.Anime
                ? _releaseParser.ParseAnimeSeasonEpisode(Path.GetFileName(filePath))
                : null;
            detection = detection with
            {
                MediaType = detection.MediaType == MediaType.Anime
                    ? MediaType.Anime
                    : requestedMediaType == MediaType.Anime
                        ? MediaType.Anime
                        : MediaType.TvSeries,
                ReleaseInfo = animeIdentity is null
                    ? detection.ReleaseInfo
                    : detection.ReleaseInfo with
                    {
                        CleanTitle = _releaseParser.CleanAnimeTitle(
                            Path.GetFileName(filePath)),
                        SeasonEpisode = animeIdentity
                    }
            };
            if (animeIdentity is not null)
            {
                episodeHint = new EpisodeIdentityHint(
                    detection.ReleaseInfo.CleanTitle,
                    animeIdentity.Season,
                    animeIdentity.Episode,
                    null,
                    IsExplicitFilenameIdentity: true);
            }
        }
        else if (requestedMediaType == MediaType.Music)
        {
            detection = detection with { MediaType = MediaType.Music };
        }
        else if (detection.MediaType == MediaType.Movie && episodeHint.HasIdentity)
        {
            detection = detection with
            {
                MediaType = MediaType.TvSeries,
                ReleaseInfo = detection.ReleaseInfo with
                {
                    CleanTitle = episodeHint.SeriesTitle ??
                        detection.ReleaseInfo.CleanTitle
                }
            };
        }

        return (
            ParsedMetadataTransformer.Apply(detection, options.ParsedMetadata),
            ParsedMetadataTransformer.Apply(episodeHint, options.ParsedMetadata));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<MatchResult>> ProcessBatchAsync(
        IReadOnlyList<string> filePaths,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        return await new PreviewBatch().RunAsync(
                filePaths,
                (filePath, token) => ProcessAsync(filePath, token),
                ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<MatchResult>> ProcessBatchAsync(
        IReadOnlyList<string> filePaths,
        string datasource,
        CancellationToken ct = default)
        => await ProcessBatchAsync(
                filePaths,
                new MatchingOptions(datasource: datasource),
                ct)
            .ConfigureAwait(false);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<MatchResult>> ProcessBatchAsync(
        IReadOnlyList<string> filePaths,
        MatchingOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        return await new PreviewBatch().RunAsync(
                filePaths,
                (filePath, token) => ProcessAsync(filePath, options, token),
                ct)
            .ConfigureAwait(false);
    }

    private (IReadOnlyList<IEpisodeProvider> Episode, IReadOnlyList<IMovieProvider> Movie)
        SelectProviders(string? datasource)
    {
        if (string.IsNullOrWhiteSpace(datasource) ||
            string.Equals(datasource, "auto", StringComparison.OrdinalIgnoreCase))
            return (_episodeProviders, _movieProviders);

        var selection = DatasourceSelectionCatalog.Find(datasource);
        var providerId = selection?.ProviderId ??
            MediaProviderCatalog.Canonicalize(datasource);
        var requestedKinds = selection?.RequiredKind;
        if (providerId.Equals("anidb", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                "AniDB title matching is unavailable; select a verified AniDB anime ID in the Episodes panel.");
        }

        if (_providerRegistry is not null)
        {
            var registeredProvider = _providerRegistry.Find(providerId);
            var supportedKinds = requestedKinds.HasValue
                ? registeredProvider?.SupportedKinds & requestedKinds.Value
                : registeredProvider?.SupportedKinds;
            var useMovies = registeredProvider is not null &&
                (supportedKinds & MediaKinds.Movie) != 0;
            var useEpisodes = registeredProvider is not null &&
                (supportedKinds &
                    (MediaKinds.TvEpisode | MediaKinds.Anime)) != 0;
            if (registeredProvider is null ||
                (!useMovies && !useEpisodes))
            {
                throw new NotSupportedException(
                    $"Datasource '{datasource}' is not supported by automatic matching.");
            }

            var registeredEpisodes = useEpisodes
                ? _episodeProviders
                    .Where(provider =>
                        ProviderMatchesId(provider, registeredProvider.Id))
                    .Where(IsConfigured)
                    .ToList()
                : [];
            var registeredMovies = useMovies
                ? _movieProviders
                    .Where(provider =>
                        ProviderMatchesId(provider, registeredProvider.Id))
                    .Where(IsConfigured)
                    .ToList()
                : [];
            if (registeredEpisodes.Count == 0 && registeredMovies.Count == 0)
            {
                throw new InvalidOperationException(
                    $"Datasource '{registeredProvider.DisplayName}' is not configured for this media type.");
            }

            return (registeredEpisodes, registeredMovies);
        }

        var useMoviesWithoutRegistry = !requestedKinds.HasValue ||
            (requestedKinds.Value & MediaKinds.Movie) != 0;
        var useEpisodesWithoutRegistry = !requestedKinds.HasValue ||
            (requestedKinds.Value & (MediaKinds.TvEpisode | MediaKinds.Anime)) != 0;
        var matchingEpisodeProviders = _episodeProviders
            .Where(provider => useEpisodesWithoutRegistry &&
                ProviderMatchesId(provider, providerId))
            .ToList();
        var matchingMovieProviders = _movieProviders
            .Where(provider => useMoviesWithoutRegistry &&
                ProviderMatchesId(provider, providerId))
            .ToList();
        if (matchingEpisodeProviders.Count == 0 && matchingMovieProviders.Count == 0)
        {
            throw new NotSupportedException(
                $"Datasource '{datasource}' is not supported by automatic matching.");
        }

        var episodeProviders = matchingEpisodeProviders.Where(IsConfigured).ToList();
        var movieProviders = matchingMovieProviders.Where(IsConfigured).ToList();
        if (episodeProviders.Count == 0 && movieProviders.Count == 0)
        {
            throw new InvalidOperationException(
                $"Datasource '{datasource}' is not configured for this media type.");
        }

        return (
            episodeProviders,
            movieProviders);
    }

    private static bool ProviderMatchesId(object provider, string providerId) =>
        provider is IProviderIdentity identity &&
        MediaProviderCatalog.Canonicalize(identity.ProviderId).Equals(
            MediaProviderCatalog.Canonicalize(providerId),
            StringComparison.OrdinalIgnoreCase);

    private static string? GetProviderId(object provider) =>
        provider is IProviderIdentity identity
            ? identity.ProviderId
            : null;

    private string? GetResolverProviderPin(
        MatchingOptions options,
        MatchSelection? selection)
    {
        if (selection is { IsProviderOnly: true })
            return _providerRegistry?.Find(selection.ProviderName)?.Id;

        if (string.IsNullOrWhiteSpace(options.Datasource) ||
            options.Datasource.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (MediaProviderCatalog.Canonicalize(options.Datasource)
            .Equals("anidb", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                "AniDB title matching is unavailable; select a verified AniDB anime ID in the Episodes panel.");
        }

        var id = _providerRegistry?.Find(options.Datasource)?.Id;
        return id is not null && _providerRegistry?.Find(id) is not null
            ? id
            : null;
    }

    private static void ValidateOptions(MatchingOptions options)
    {
        if (options.Selection is not null && options.Datasource is not null)
        {
            throw new ArgumentException(
                "An explicit provider selection cannot be combined with a datasource restriction.",
                nameof(options));
        }

        if (options.EpisodeSeriesContext is { } episodeContext)
        {
            if (options.Selection is null)
            {
                throw new ArgumentException(
                    "Preloaded episode metadata requires an explicit provider selection.",
                    nameof(options));
            }

            if (!string.Equals(
                    episodeContext.ProviderName,
                    options.Selection.ProviderName,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(
                    episodeContext.Series.StableId,
                    options.Selection.ProviderId,
                    StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "The preloaded episode metadata does not match the explicit provider selection.",
                    nameof(options));
            }
        }

        if (options.MediaType is not null and not MediaType.Unknown &&
            options.Selection?.MediaType is not null &&
            NormalizeDomain(options.MediaType.Value) !=
            NormalizeDomain(options.Selection.MediaType.Value))
        {
            throw new ArgumentException(
                $"--media {options.MediaType} conflicts with the provider or ID domain {options.Selection.MediaType}.",
                nameof(options));
        }
    }

    private static MediaType NormalizeDomain(MediaType mediaType) =>
        mediaType is MediaType.TvSeries or MediaType.Anime
            ? MediaType.TvSeries
            : mediaType;

    private static MediaType? GetRequestedMediaType(MatchingOptions options)
    {
        var requested = options.MediaType is not null and not MediaType.Unknown
            ? options.MediaType
            : null;
        var selected = options.Selection?.MediaType is not null and not MediaType.Unknown
            ? options.Selection.MediaType
            : null;
        return requested ?? selected;
    }

    private static bool IsConfigured(object provider) =>
        provider is not IConfiguredMetadataProvider configured ||
        configured.IsConfigured;

    private static bool CanResolveExactId(object provider) =>
        provider is IExactIdMetadataProvider && IsConfigured(provider);

    // Sidecar providers read metadata only from files next to the media file;
    // their free-text search is a no-op, so it is neither an attempt nor a success.
    private static bool CanSearchByTitle(object provider) =>
        provider is not ILocalMetadataProvider;

}
