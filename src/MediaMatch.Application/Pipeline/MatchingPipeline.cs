using System.Diagnostics;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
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
    IParsedMetadataMatchingPipeline,
    IOptionsMatchingPipeline
{
    private static readonly ActivitySource Activity = new("MediaMatch", "0.1.0");

    private readonly MediaDetector _detector;
    private readonly ReleaseInfoParser _releaseParser;
    private readonly IReadOnlyList<IEpisodeProvider> _episodeProviders;
    private readonly IReadOnlyList<IMovieProvider> _movieProviders;
    private readonly OpportunisticMatcher _opportunisticMatcher;
    private readonly bool _enableOpportunisticMode;
    private readonly AppSettings? _appSettings;
    private readonly IMediaProviderRegistry? _providerRegistry;
    private readonly TieredMetadataResolver? _tieredResolver;
    private readonly ILogger<MatchingPipeline> _logger;

    /// <summary>Confidence threshold above which we short-circuit and stop searching.</summary>
    private const float HighConfidenceThreshold = 0.85f;

    /// <summary>Most recent opportunistic suggestions from the last ProcessAsync call.</summary>
    public IReadOnlyList<MatchSuggestion> LastSuggestions { get; private set; } = Array.Empty<MatchSuggestion>();

    /// <summary>
    /// Initializes a new instance of the <see cref="MatchingPipeline"/> class.
    /// </summary>
    /// <param name="episodeProviders">The episode metadata providers to query.</param>
    /// <param name="movieProviders">The movie metadata providers to query.</param>
    /// <param name="logger">Optional logger for diagnostic output.</param>
    /// <param name="appSettings">Optional application settings controlling pipeline behavior.</param>
    public MatchingPipeline(
        IEnumerable<IEpisodeProvider> episodeProviders,
        IEnumerable<IMovieProvider> movieProviders,
        ILogger<MatchingPipeline>? logger = null,
        AppSettings? appSettings = null,
        IMediaProviderRegistry? providerRegistry = null,
        TieredMetadataResolver? tieredResolver = null)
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
        ILogger<MatchingPipeline>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(detector);
        ArgumentNullException.ThrowIfNull(releaseParser);
        ArgumentNullException.ThrowIfNull(episodeMatcher);
        _detector = detector;
        _releaseParser = releaseParser;
        _episodeProviders = episodeProviders.ToList();
        _movieProviders = movieProviders.ToList();
        _logger = logger ?? NullLogger<MatchingPipeline>.Instance;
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
                        provider.Name.Equals(
                            selection.ProviderName,
                            StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                episodeProviders = episodeProviders
                    .Where(provider =>
                        requestedMediaType != MediaType.Movie &&
                        provider.Name.Equals(
                            selection.ProviderName,
                            StringComparison.OrdinalIgnoreCase))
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
            episodeProviders);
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
                PosterUrl: selected.Info?.PosterUrl);
            return new MatchResult(
                MediaType.Movie,
                1f,
                selected.ProviderName,
                Movie: selected.Movie,
                MovieInfo: selected.Info,
                Candidates: [movieIdentity]);
        }

        var fileIdentity = releaseInfo.SeasonEpisode;
        if (mediaType is not (MediaType.TvSeries or MediaType.Anime) ||
            (fileIdentity is null && !episodeHint.HasIdentity))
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
                context.Episodes);
        }
        else
        {
            selectedSeries = await selectionService
                .SelectSeriesAsync(query, selection, ct)
                .ConfigureAwait(false);
        }
        if (selectedSeries is null)
            return MatchResult.NoMatch(mediaType);

        var selectedEpisode = fileIdentity is not null
            ? MetadataProviderChain.FindEpisodeRange(
                fileIdentity,
                selectedSeries.Episodes)
            : episodeHint.Match(selectedSeries.Episodes);
        if (selectedEpisode is null)
            return MatchResult.NoMatch(mediaType);

        if (string.IsNullOrWhiteSpace(selectedEpisode.SeriesId))
            selectedEpisode = selectedEpisode with { SeriesId = selectedSeries.Series.Id.ToString() };
        var endEpisode = fileIdentity?.EndEpisode ?? selectedEpisode.EndEpisode;
        var seriesIdentity = new MatchIdentity(
            mediaType,
            selectedEpisode.SeriesName,
            selectedSeries.Info.StartDate?.Year,
            selectedEpisode.Season,
            selectedEpisode.EpisodeNumber,
            selectedEpisode.Title,
            selectedSeries.ProviderName,
            selectedSeries.Series.Id.ToString(),
            endEpisode,
            1f,
            selectedSeries.Info.Network,
            selectedSeries.Info.Country,
            selectedSeries.Info.Overview,
            selectedSeries.Info.PosterUrl);
        return new MatchResult(
            mediaType,
            1f,
            selectedSeries.ProviderName,
            Episode: selectedEpisode,
            SeriesInfo: selectedSeries.Info,
            EndEpisode: endEpisode,
            Candidates: [seriesIdentity]);
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> GetExactIdProviderNames(MediaType mediaType)
    {
        var providers = mediaType switch
        {
            MediaType.Movie => _movieProviders
                .Where(CanResolveExactId)
                .Select(provider => provider.Name),
            MediaType.TvSeries or MediaType.Anime => _episodeProviders
                .Where(CanResolveExactId)
                .Select(provider => provider.Name),
            _ => []
        };

        return providers
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Gets the unified provider IDs addressable by automatic datasource selection.</summary>
    public IReadOnlyList<string> GetDatasourceProviderIds(MediaKinds kind)
    {
        if (_providerRegistry is not null)
        {
            return _providerRegistry
                .GetProviders(kind)
                .Select(provider => provider.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        return ((kind & MediaKinds.Movie) != 0
                ? _movieProviders.Select(provider => provider.Name)
                : [])
            .Concat((kind & (MediaKinds.TvEpisode | MediaKinds.Anime)) != 0
                ? _episodeProviders.Select(provider => provider.Name)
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

        using var activity = Activity.StartActivity("mediamatch.match");
        activity?.SetTag("mediamatch.file_name", Path.GetFileName(filePath));

        // Stage 1: Detect media type
        var (detection, episodeHint) = DetectWithEpisodeIdentity(filePath, options);

        activity?.SetTag("mediamatch.media_type", detection.MediaType.ToString());
        _logger.LogDebug("Detected {MediaType} for {FileName} (confidence={Confidence:F2})",
            detection.MediaType, Path.GetFileName(filePath), detection.Confidence);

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

        activity?.SetTag("mediamatch.confidence", result.Confidence);
        activity?.SetTag("mediamatch.provider", result.ProviderSource);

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
                    candidate.PosterUrl))
                .ToList();
            activity?.SetTag("mediamatch.ambiguous_candidates", LastSuggestions.Count);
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
            activity?.SetTag("mediamatch.opportunistic_suggestions", LastSuggestions.Count);
        }
        else
        {
            LastSuggestions = Array.Empty<MatchSuggestion>();
        }

        return result;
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

        var results = new MatchResult[filePaths.Count];
        for (int i = 0; i < filePaths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            results[i] = await ProcessAsync(filePaths[i], ct).ConfigureAwait(false);
        }

        return results;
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

        var results = new MatchResult[filePaths.Count];
        for (int i = 0; i < filePaths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            results[i] = await ProcessAsync(
                filePaths[i],
                options,
                ct).ConfigureAwait(false);
        }

        return results;
    }

    private (IReadOnlyList<IEpisodeProvider> Episode, IReadOnlyList<IMovieProvider> Movie)
        SelectProviders(string? datasource)
    {
        if (string.IsNullOrWhiteSpace(datasource) ||
            string.Equals(datasource, "auto", StringComparison.OrdinalIgnoreCase))
            return (_episodeProviders, _movieProviders);

        var normalized = datasource
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("::", "_", StringComparison.Ordinal)
            .ToLowerInvariant();
        if (_providerRegistry is not null)
        {
            var tvOnlyAlias = normalized is
                "tmdb_tv" or "tmdbtv" or "themoviedb_tv" or "themoviedbtv";
            var registeredProvider = _providerRegistry.Find(
                tvOnlyAlias ? "tmdb" : normalized);
            var useMovies = !tvOnlyAlias &&
                registeredProvider is not null &&
                (registeredProvider.SupportedKinds & MediaKinds.Movie) != 0;
            var useEpisodes = registeredProvider is not null &&
                (registeredProvider.SupportedKinds &
                    (MediaKinds.TvEpisode | MediaKinds.Anime)) != 0;
            if (registeredProvider is null ||
                (!useMovies && !useEpisodes))
            {
                throw new NotSupportedException(
                    $"Datasource '{datasource}' is not supported by automatic matching.");
            }

            var registeredEpisodes = useEpisodes
                ? _episodeProviders
                    .Where(provider => string.Equals(
                        provider.Name,
                        registeredProvider.DisplayName,
                        StringComparison.OrdinalIgnoreCase))
                    .Where(IsConfigured)
                    .ToList()
                : [];
            var registeredMovies = useMovies
                ? _movieProviders
                    .Where(provider => string.Equals(
                        provider.Name,
                        registeredProvider.DisplayName,
                        StringComparison.OrdinalIgnoreCase))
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

        (string ProviderId, bool UseMovies, bool UseEpisodes)? selection = normalized switch
        {
            "tvmaze" => ("tvmaze", UseMovies: false, UseEpisodes: true),
            "tvdb" or "thetvdb" => ("tvdb", UseMovies: false, UseEpisodes: true),
            "tmdb_tv" or "tmdbtv" or "themoviedb_tv" or "themoviedbtv" =>
                ("tmdb", UseMovies: false, UseEpisodes: true),
            "tmdb" or "themoviedb" => ("tmdb", UseMovies: true, UseEpisodes: false),
            "omdb" => ("omdb", UseMovies: true, UseEpisodes: false),
            "wikidata" => ("wikidata", UseMovies: true, UseEpisodes: false),
            "anidb" => throw new NotSupportedException(
                "AniDB title matching is unavailable; select a verified AniDB anime ID in the Episodes panel."),
            _ => null
        };
        if (!selection.HasValue)
            throw new NotSupportedException(
                $"Datasource '{datasource}' is not supported by automatic matching.");

        var providerSelection = selection.Value;
        var registered = _providerRegistry?.Find(providerSelection.ProviderId);
        var providerName = registered?.DisplayName ?? providerSelection.ProviderId;
        var episodeProviders = providerSelection.UseEpisodes
            ? _episodeProviders
                .Where(provider => string.Equals(
                    provider.Name,
                    providerName,
                    StringComparison.OrdinalIgnoreCase))
                .Where(IsConfigured)
                .ToList()
            : [];
        var movieProviders = providerSelection.UseMovies
            ? _movieProviders
                .Where(provider => string.Equals(
                    provider.Name,
                    providerName,
                    StringComparison.OrdinalIgnoreCase))
                .Where(IsConfigured)
                .ToList()
            : [];

        if (episodeProviders.Count == 0 && movieProviders.Count == 0)
        {
            throw new InvalidOperationException(
                $"Datasource '{providerName}' is not configured for this media type.");
        }

        return (
            episodeProviders,
            movieProviders);
    }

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

        var normalized = options.Datasource
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("::", "_", StringComparison.Ordinal)
            .ToLowerInvariant();
        var id = normalized switch
        {
            "tvmaze" => "tvmaze",
            "tvdb" or "thetvdb" => "tvdb",
            "tmdb_tv" or "tmdbtv" or "themoviedb_tv" or "themoviedbtv" or
                "tmdb" or "themoviedb" => "tmdb",
            "omdb" => "omdb",
            "wikidata" => "wikidata",
            "nfo" => "nfo",
            "xml" => "xml",
            "anidb" => "anidb",
            _ => _providerRegistry?.Find(options.Datasource)?.Id
        };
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
                    episodeContext.Series.Id.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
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

}
