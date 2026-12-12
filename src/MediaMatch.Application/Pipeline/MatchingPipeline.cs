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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Pipeline;

/// <summary>
/// Coordinates: Detect media type → Match against providers → Apply rename template.
/// Configurable pipeline with short-circuit on high-confidence match.
/// Falls back to opportunistic matching when strict matching fails.
/// </summary>
public sealed class MatchingPipeline : IMatchingPipeline
{
    private static readonly ActivitySource Activity = new("MediaMatch", "0.1.0");

    private readonly MediaDetector _detector;
    private readonly ReleaseInfoParser _releaseParser;
    private readonly IReadOnlyList<IEpisodeProvider> _episodeProviders;
    private readonly IReadOnlyList<IMovieProvider> _movieProviders;
    private readonly EpisodeMatcher _episodeMatcher;
    private readonly OpportunisticMatcher _opportunisticMatcher;
    private readonly bool _enableOpportunisticMode;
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
        AppSettings? appSettings = null)
    {
        ArgumentNullException.ThrowIfNull(episodeProviders);
        ArgumentNullException.ThrowIfNull(movieProviders);

        _releaseParser = new ReleaseInfoParser();
        _detector = new MediaDetector(_releaseParser);
        _episodeProviders = episodeProviders.ToList();
        _movieProviders = movieProviders.ToList();
        _episodeMatcher = new EpisodeMatcher();
        _logger = logger ?? NullLogger<MatchingPipeline>.Instance;
        _enableOpportunisticMode = appSettings?.EnableOpportunisticMode ?? true;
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
        _detector = detector;
        _releaseParser = releaseParser;
        _episodeMatcher = episodeMatcher;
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
            _episodeProviders,
            _movieProviders,
            _opportunisticMatcher,
            ct).ConfigureAwait(false);

    private async Task<MatchResult> ProcessAsync(
        string filePath,
        IReadOnlyList<IEpisodeProvider> episodeProviders,
        IReadOnlyList<IMovieProvider> movieProviders,
        OpportunisticMatcher opportunisticMatcher,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        using var activity = Activity.StartActivity("mediamatch.match");
        activity?.SetTag("mediamatch.file_name", Path.GetFileName(filePath));

        // Stage 1: Detect media type
        var detection = _detector.Detect(filePath);
        activity?.SetTag("mediamatch.media_type", detection.MediaType.ToString());
        _logger.LogDebug("Detected {MediaType} for {FileName} (confidence={Confidence:F2})",
            detection.MediaType, Path.GetFileName(filePath), detection.Confidence);

        // Stage 2: Match against providers based on detected type
        var result = detection.MediaType switch
        {
            MediaType.TvSeries or MediaType.Anime =>
                await MatchEpisodeAsync(
                    filePath,
                    detection,
                    episodeProviders,
                    ct).ConfigureAwait(false),
            MediaType.Movie =>
                await MatchMovieAsync(
                    filePath,
                    detection,
                    movieProviders,
                    ct).ConfigureAwait(false),
            _ =>
                MatchResult.NoMatch(detection.MediaType)
        };

        activity?.SetTag("mediamatch.confidence", result.Confidence);
        activity?.SetTag("mediamatch.provider", result.ProviderSource);

        // Opportunistic fallback when strict matching fails
        if (result.Confidence < HighConfidenceThreshold && _enableOpportunisticMode)
        {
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
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var (episodeProviders, movieProviders) = SelectProviders(datasource);
        var opportunisticMatcher = episodeProviders.SequenceEqual(_episodeProviders) &&
            movieProviders.SequenceEqual(_movieProviders)
                ? _opportunisticMatcher
                : new OpportunisticMatcher(episodeProviders, movieProviders);
        _logger.LogInformation(
            "Batch match with datasource: {Datasource} ({EpisodeProviders} episode, {MovieProviders} movie)",
            datasource,
            episodeProviders.Count,
            movieProviders.Count);

        var results = new MatchResult[filePaths.Count];
        for (int i = 0; i < filePaths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            results[i] = await ProcessAsync(
                filePaths[i],
                episodeProviders,
                movieProviders,
                opportunisticMatcher,
                ct).ConfigureAwait(false);
        }

        return results;
    }

    private async Task<MatchResult> MatchEpisodeAsync(
        string filePath,
        DetectionResult detection,
        IReadOnlyList<IEpisodeProvider> providers,
        CancellationToken ct)
    {
        var releaseInfo = detection.ReleaseInfo;
        var searchQuery = releaseInfo.CleanTitle;

        if (string.IsNullOrWhiteSpace(searchQuery))
            return MatchResult.NoMatch(detection.MediaType);

        MatchResult? bestResult = null;

        foreach (var provider in providers)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var searchResults = await provider.SearchAsync(searchQuery, ct).ConfigureAwait(false);
                if (searchResults.Count == 0)
                    continue;

                var series = searchResults[0];
                var episodes = await provider.GetEpisodesAsync(series, ct: ct).ConfigureAwait(false);

                // Use the existing EpisodeMatcher to find the best match
                var matches = _episodeMatcher.MatchFiles([filePath], episodes);

                if (matches.Count > 0)
                {
                    var match = matches[0];
                    var seriesInfo = await provider.GetSeriesInfoAsync(series, ct).ConfigureAwait(false);
                    var confidence = match.Score * detection.Confidence;

                    var result = new MatchResult(
                        detection.MediaType,
                        confidence,
                        provider.Name,
                        Episode: match.Candidate,
                        SeriesInfo: seriesInfo);

                    if (bestResult is null || confidence > bestResult.Confidence)
                        bestResult = result;

                    // Short-circuit on high confidence
                    if (confidence >= HighConfidenceThreshold)
                        return result;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Episode provider {Provider} failed for query '{Query}'",
                    provider.Name, searchQuery);
                // Provider failure — continue to next provider
            }
        }

        return bestResult ?? MatchResult.NoMatch(detection.MediaType);
    }

    private async Task<MatchResult> MatchMovieAsync(
        string filePath,
        DetectionResult detection,
        IReadOnlyList<IMovieProvider> providers,
        CancellationToken ct)
    {
        var releaseInfo = detection.ReleaseInfo;
        var searchQuery = releaseInfo.CleanTitle;

        if (string.IsNullOrWhiteSpace(searchQuery))
            return MatchResult.NoMatch(MediaType.Movie);

        MatchResult? bestResult = null;

        foreach (var provider in providers)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var movies = await provider.SearchAsync(searchQuery, releaseInfo.Year, ct).ConfigureAwait(false);
                if (movies.Count == 0)
                    continue;

                var movie = movies[0];
                var movieInfo = await provider.GetMovieInfoAsync(movie, ct).ConfigureAwait(false);
                var confidence = ComputeMovieConfidence(detection, movie);

                var result = new MatchResult(
                    MediaType.Movie,
                    confidence,
                    provider.Name,
                    Movie: movie,
                    MovieInfo: movieInfo);

                if (bestResult is null || confidence > bestResult.Confidence)
                    bestResult = result;

                if (confidence >= HighConfidenceThreshold)
                    return result;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Movie provider {Provider} failed for query '{Query}'",
                    provider.Name, searchQuery);
                // Provider failure — continue to next
            }
        }

        return bestResult ?? MatchResult.NoMatch(MediaType.Movie);
    }

    private (IReadOnlyList<IEpisodeProvider> Episode, IReadOnlyList<IMovieProvider> Movie)
        SelectProviders(string? datasource)
    {
        if (string.IsNullOrWhiteSpace(datasource) ||
            string.Equals(datasource, "auto", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(datasource, "xattr", StringComparison.OrdinalIgnoreCase))
            return (_episodeProviders, _movieProviders);

        var normalized = datasource
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("::", "_", StringComparison.Ordinal)
            .ToLowerInvariant();
        var providerName = normalized switch
        {
            "tvdb" => "TVDb",
            "thetvdb" => "TVDb",
            "tmdb_tv" => "TMDb",
            "tmdbtv" => "TMDb",
            "themoviedb_tv" => "TMDb",
            "themoviedbtv" => "TMDb",
            "tmdb" => "TMDb",
            "themoviedb" => "TMDb",
            "anidb" => "AniDB",
            "omdb" => "OMDb",
            "tvmaze" => "TVmaze",
            _ => datasource
        };

        return (
            _episodeProviders
                .Where(provider => string.Equals(
                    provider.Name,
                    providerName,
                    StringComparison.OrdinalIgnoreCase))
                .ToList(),
            _movieProviders
                .Where(provider => string.Equals(
                    provider.Name,
                    providerName,
                    StringComparison.OrdinalIgnoreCase))
                .ToList());
    }

    private static float ComputeMovieConfidence(DetectionResult detection, Movie movie)
    {
        float confidence = detection.Confidence;
        var releaseInfo = detection.ReleaseInfo;

        // Boost confidence when year matches
        if (releaseInfo.Year.HasValue && releaseInfo.Year.Value == movie.Year)
            confidence = Math.Min(confidence + 0.15f, 1.0f);

        // Boost on title similarity
        var cleanDetected = Matching.Normalization.NormalizeName(releaseInfo.CleanTitle);
        var cleanMovie = Matching.Normalization.NormalizeName(movie.Name);
        if (string.Equals(cleanDetected, cleanMovie, StringComparison.OrdinalIgnoreCase))
            confidence = Math.Min(confidence + 0.2f, 1.0f);

        return confidence;
    }
}
