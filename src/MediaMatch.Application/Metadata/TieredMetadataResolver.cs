using System.Diagnostics;
using System.Globalization;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Metadata;

/// <summary>Optional context for one tiered metadata resolution.</summary>
public sealed record MetadataResolutionOptions(
    string? PinnedProviderId = null,
    string? FilePath = null);

/// <summary>The resolution stage that produced an outcome.</summary>
public enum MetadataResolutionTier
{
    Pinned = -1,
    None = 0,
    Sidecar = 1,
    Cache = 2,
    ExplicitOrByok = 3,
    Keyless = 4
}

/// <summary>Complete metadata resolution result without losing provider or conflict identity.</summary>
public sealed record MetadataResolutionResult(
    MetadataResolutionStatus Status,
    MetadataResolutionTier Tier,
    string? ProviderId,
    IReadOnlyList<MediaCandidate> Candidates,
    IReadOnlyList<ExternalIdConflict>? Conflicts = null)
{
    public bool IsSuccess =>
        Status == MetadataResolutionStatus.Success && Candidates.Count > 0;
}

/// <summary>Deterministic Tier 0-3 resolver shared by every application host.</summary>
public sealed class TieredMetadataResolver
{
    private readonly IMediaProviderRegistry _registry;
    private readonly IResolvedIdentityCache _cache;
    private readonly IReadOnlyList<ILocalMetadataProvider> _localProviders;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;
    private readonly ILogger<TieredMetadataResolver> _logger;

    public TieredMetadataResolver(
        IMediaProviderRegistry registry,
        IResolvedIdentityCache cache,
        IEnumerable<ILocalMetadataProvider> localProviders,
        ILogger<TieredMetadataResolver>? logger = null,
        IProviderFailureDiagnostics? failureDiagnostics = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        ArgumentNullException.ThrowIfNull(localProviders);
        _localProviders = localProviders.ToList();
        _logger = logger ?? NullLogger<TieredMetadataResolver>.Instance;
        _failureDiagnostics = failureDiagnostics;
    }

    public Task<MetadataResolutionResult> ResolveAsync(
        MediaSearchQuery query,
        string? pinnedProviderId = null,
        CancellationToken ct = default) =>
        ResolveAsync(
            query,
            new MetadataResolutionOptions(pinnedProviderId),
            ct);

    public async Task<MetadataResolutionResult> ResolveAsync(
        MediaSearchQuery query,
        MetadataResolutionOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Title);
        using var activity = MediaMatchTelemetry.Source.StartActivity("mediamatch.metadata.resolve");
        MediaMatchTelemetry.SetTag(activity, "media.kind", GetMediaKind(query.Kind));

        if (!string.IsNullOrWhiteSpace(options.PinnedProviderId))
        {
            var result = await ResolvePinnedAsync(
                    query,
                    options.PinnedProviderId,
                    options.FilePath,
                    ct)
                .ConfigureAwait(false);
            if (ProviderFailure.FromResolution(result.ProviderId ?? options.PinnedProviderId, result.Status) is { } failure)
                _failureDiagnostics?.Record(failure);
            return result;
        }

        if (!string.IsNullOrWhiteSpace(options.FilePath))
        {
            RecordTransition(activity, MetadataResolutionTier.Sidecar);
            var sidecar = await ResolveSidecarAsync(query, options.FilePath, ct)
                .ConfigureAwait(false);
            if (sidecar.IsSuccess)
                return sidecar;
        }

        var cacheKey = CreateCacheKey(query, null);
        RecordTransition(activity, MetadataResolutionTier.Cache);
        var cached = await _cache.GetAsync(cacheKey, ct).ConfigureAwait(false);
        if (cached is { Count: > 0 })
        {
            return Success(
                MetadataResolutionTier.Cache,
                cached[0].ProviderSource,
                cached);
        }

        RecordTransition(activity, MetadataResolutionTier.ExplicitOrByok);
        var primary = await ResolveProvidersAsync(
                query,
                GetPrimaryProviderIds(query.Kind),
                MetadataResolutionTier.ExplicitOrByok,
                ct)
            .ConfigureAwait(false);
        if (primary.IsSuccess)
        {
            await _cache.SetAsync(cacheKey, primary.Candidates, ct).ConfigureAwait(false);
            return primary;
        }

        RecordTransition(activity, MetadataResolutionTier.Keyless);
        var keyless = await ResolveProvidersAsync(
                query,
                GetKeylessProviderIds(query.Kind),
                MetadataResolutionTier.Keyless,
                ct)
            .ConfigureAwait(false);
        if (keyless.IsSuccess)
        {
            await _cache.SetAsync(cacheKey, keyless.Candidates, ct).ConfigureAwait(false);
            return keyless;
        }

        var currentAnime = query.Kind == MediaKinds.Anime
            ? await ResolveProvidersAsync(
                    query,
                    ["tvmaze"],
                    MetadataResolutionTier.Keyless,
                    ct)
                .ConfigureAwait(false)
            : Failure(
                MetadataResolutionStatus.NoMatch,
                MetadataResolutionTier.Keyless);
        if (currentAnime.IsSuccess)
        {
            await _cache.SetAsync(cacheKey, currentAnime.Candidates, ct)
                .ConfigureAwait(false);
            return currentAnime;
        }

        return Failure(
            MetadataResolutionStatus.NoMatch,
            MetadataResolutionTier.Keyless);
    }

    private async Task<MetadataResolutionResult> ResolvePinnedAsync(
        MediaSearchQuery query,
        string providerId,
        string? filePath,
        CancellationToken ct)
    {
        var provider = _registry.Find(providerId);
        if (provider is null ||
            (provider.SupportedKinds & query.Kind) == 0)
        {
            return Failure(
                MetadataResolutionStatus.ProviderUnavailable,
                MetadataResolutionTier.Pinned,
                providerId);
        }

        if (!provider.IsConfigured)
        {
            return Failure(
                MetadataResolutionStatus.NotConfigured,
                MetadataResolutionTier.Pinned,
                provider.Id);
        }

        var isSidecarProvider = provider.AuthMode == ProviderAuthMode.LocalIndex &&
            _localProviders.Any(local =>
                GetProviderId(local).Equals(
                    provider.Id,
                    StringComparison.OrdinalIgnoreCase));
        if (isSidecarProvider)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return Failure(
                    MetadataResolutionStatus.NoMatch,
                    MetadataResolutionTier.Pinned,
                    provider.Id);
            }

            var localResult = await ResolveSidecarAsync(
                    query,
                    filePath,
                    provider.Id,
                    ct)
                .ConfigureAwait(false);
            return localResult with
            {
                Tier = MetadataResolutionTier.Pinned,
                ProviderId = provider.Id
            };
        }

        var candidates = await SearchAsync(provider, query, ct).ConfigureAwait(false);
        return candidates.Count == 0
            ? Failure(
                MetadataResolutionStatus.NoMatch,
                MetadataResolutionTier.Pinned,
                provider.Id)
            : Success(MetadataResolutionTier.Pinned, provider.Id, candidates);
    }

    private async Task<MetadataResolutionResult> ResolveSidecarAsync(
        MediaSearchQuery query,
        string filePath,
        CancellationToken ct) =>
        await ResolveSidecarAsync(query, filePath, null, ct).ConfigureAwait(false);

    private async Task<MetadataResolutionResult> ResolveSidecarAsync(
        MediaSearchQuery query,
        string filePath,
        string? providerPin,
        CancellationToken ct)
    {
        foreach (var local in _localProviders)
        {
            ct.ThrowIfCancellationRequested();
            if (providerPin is not null &&
                !GetProviderId(local).Equals(
                    providerPin,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                if (query.Kind == MediaKinds.Movie)
                {
                    var movies = await local.SearchByFileAsync(filePath, ct)
                        .ConfigureAwait(false);
                    var movie = movies.FirstOrDefault(candidate =>
                        !string.IsNullOrWhiteSpace(candidate.Name));
                    if (movie is null)
                        continue;

                    var info = await local.GetMovieInfoByFileAsync(filePath, ct)
                        .ConfigureAwait(false);
                    var (ids, conflicts) = (info?.ExternalIds ?? ExternalIds.Empty)
                        .Merge(movie.ExternalIds);
                    var localCandidate = new MediaCandidate(
                        movie.ProviderId ??
                            movie.ImdbId ??
                            movie.TmdbId?.ToString(CultureInfo.InvariantCulture) ??
                            Path.GetFileNameWithoutExtension(filePath),
                        movie.Name,
                        MediaKinds.Movie,
                        PremiereYear: movie.Year > 0 ? movie.Year : null,
                        ShortOverview: info?.Overview,
                        ConfidenceScore: 0.95f,
                        Ids: ids,
                        IdConflicts: conflicts,
                        ProviderSource: GetProviderId(local));
                    var crossResolved = providerPin is null
                        ? await LookupAsync(query, localCandidate, ct)
                            .ConfigureAwait(false)
                        : localCandidate;
                    return Success(
                        MetadataResolutionTier.Sidecar,
                        crossResolved.ProviderSource ?? GetProviderId(local),
                        [crossResolved]);
                }

                var episode = await local.SearchEpisodeByFileAsync(filePath, ct)
                    .ConfigureAwait(false);
                if (episode is null || !MatchesEpisodeQuery(query, episode))
                    continue;

                var seriesInfo = await local.GetSeriesInfoByFileAsync(filePath, ct)
                    .ConfigureAwait(false);
                var firstMerge = (seriesInfo?.ExternalIds ?? ExternalIds.Empty)
                    .Merge(episode.ExternalIds);
                var episodeCandidate = new MediaCandidate(
                    seriesInfo?.Id ??
                        episode.SeriesId ??
                        $"{episode.Season}x{episode.EpisodeNumber}",
                    episode.SeriesName,
                    query.Kind,
                    ProviderSeriesId: seriesInfo?.Id ?? episode.SeriesId,
                    PremiereYear: seriesInfo?.StartDate?.Year,
                    Country: seriesInfo?.Country,
                    NetworkOrStudio: seriesInfo?.Network,
                    Status: seriesInfo?.Status,
                    ShortOverview: seriesInfo?.Overview,
                    ConfidenceScore: 0.95f,
                    Ids: firstMerge.Ids,
                    Season: episode.Season,
                    EpisodeNumber: episode.EpisodeNumber,
                    EpisodeTitle: episode.Title,
                    EndEpisode: episode.EndEpisode,
                    IdConflicts: firstMerge.Conflicts,
                    ProviderSource: GetProviderId(local));
                var resolvedEpisode = providerPin is null
                    ? await LookupAsync(query, episodeCandidate, ct)
                        .ConfigureAwait(false)
                    : episodeCandidate;
                return Success(
                    MetadataResolutionTier.Sidecar,
                    resolvedEpisode.ProviderSource ?? GetProviderId(local),
                    [resolvedEpisode]);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Sidecar metadata provider failed: {Provider}",
                    GetProviderId(local));
            }
        }

        return Failure(
            MetadataResolutionStatus.NoMatch,
            MetadataResolutionTier.Sidecar);
    }

    private async Task<MediaCandidate> LookupAsync(
        MediaSearchQuery query,
        MediaCandidate localCandidate,
        CancellationToken ct)
    {
        foreach (var idType in Enum.GetValues<ExternalIdType>())
        {
            var externalId = localCandidate.ExternalIds.Get(idType);
            if (externalId is null)
                continue;

            foreach (var provider in _registry.GetProviders(query.Kind)
                         .Where(candidate => candidate.IsConfigured)
                         .Where(candidate =>
                             candidate.AuthMode is not ProviderAuthMode.LocalIndex))
            {
                try
                {
                    var resolved = await provider
                        .LookupByExternalIdAsync(idType, externalId, ct)
                        .ConfigureAwait(false);
                    if (resolved is null)
                        continue;

                    var merge = localCandidate.ExternalIds.Merge(resolved.ExternalIds);
                    return resolved with
                    {
                        ConfidenceScore = 0.95f,
                        Ids = merge.Ids,
                        Season = localCandidate.Season,
                        EpisodeNumber = localCandidate.EpisodeNumber,
                        EpisodeTitle = localCandidate.EpisodeTitle,
                        EndEpisode = localCandidate.EndEpisode,
                        IdConflicts = (localCandidate.IdConflicts ?? [])
                            .Concat(resolved.IdConflicts ?? [])
                            .Concat(merge.Conflicts)
                            .Distinct()
                            .ToList()
                    };
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(
                        ex,
                        "Sidecar external-ID enrichment failed for {Provider}",
                        provider.Id);
                }
            }
        }

        return localCandidate;
    }

    private async Task<MetadataResolutionResult> ResolveProvidersAsync(
        MediaSearchQuery query,
        IReadOnlyList<string> providerIds,
        MetadataResolutionTier tier,
        CancellationToken ct)
    {
        foreach (var providerId in providerIds)
        {
            ct.ThrowIfCancellationRequested();
            var provider = _registry.Find(providerId);
            if (provider is null ||
                (provider.SupportedKinds & query.Kind) == 0 ||
                !provider.IsConfigured)
            {
                continue;
            }

            var candidates = await SearchAsync(provider, query, ct).ConfigureAwait(false);
            if (candidates.Count > 0)
                return Success(tier, provider.Id, candidates);
        }

        return Failure(MetadataResolutionStatus.NoMatch, tier);
    }

    public async Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        MediaCandidate candidate,
        SortOrder order = SortOrder.Airdate,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var provider = _registry.Find(candidate.ProviderSource ?? string.Empty);
        if (provider is null || !provider.IsConfigured)
            return [];

        using var activity = MediaMatchTelemetry.Source.StartActivity(
            MediaMatchTelemetry.ProviderEpisodes);
        MediaMatchTelemetry.SetTag(activity, "provider.id", provider.Id);
        MediaMatchTelemetry.SetTag(activity, "media.kind", GetMediaKind(candidate.Kind));
        var episodes = await provider
            .GetEpisodesAsync(candidate, order, ct)
            .ConfigureAwait(false);
        MediaMatchTelemetry.SetTag(activity, "result.count", episodes.Count);
        return episodes;
    }

    public string GetProviderDisplayName(string? providerId) =>
        string.IsNullOrWhiteSpace(providerId)
            ? "unknown"
            : _registry.Find(providerId)?.DisplayName ?? providerId;

    private async Task<IReadOnlyList<MediaCandidate>> SearchAsync(
        IMediaMetadataProvider provider,
        MediaSearchQuery query,
        CancellationToken ct)
    {
        try
        {
            using var activity = MediaMatchTelemetry.Source.StartActivity(
                MediaMatchTelemetry.ProviderSearch);
            MediaMatchTelemetry.SetTag(activity, "provider.id", provider.Id);
            MediaMatchTelemetry.SetTag(activity, "media.kind", GetMediaKind(query.Kind));
            var results = await provider.SearchAsync(query, ct).ConfigureAwait(false);
            var candidates = results
                .Select(candidate => candidate with
                {
                    ProviderSource = candidate.ProviderSource ?? provider.Id,
                    ConfidenceScore = ScoreWithMatchEvidence(query, candidate)
                })
                .Where(candidate => candidate.ConfidenceScore >= 0.85f)
                .OrderByDescending(candidate => candidate.ConfidenceScore)
                .ToList()
                .AsReadOnly();
            MediaMatchTelemetry.SetTag(activity, "result.count", candidates.Count);
            return candidates;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Metadata provider {Provider} failed during tiered resolution",
                provider.Id);
            return [];
        }
    }

    private static float ScoreWithMatchEvidence(
        MediaSearchQuery query,
        MediaCandidate candidate)
    {
        if (query.Kind == MediaKinds.Movie)
        {
            var releaseInfo = new ReleaseInfo(
                query.Title,
                query.Title,
                null,
                query.Year,
                VideoQuality.Unknown,
                null,
                null,
                null,
                null,
                null);
            return MatchEvidence.MovieConfidence(
                releaseInfo,
                new Movie(candidate.Title, candidate.PremiereYear ?? 0));
        }

        var series = new SearchResult(
            candidate.Title,
            0,
            candidate.Aliases);
        return MatchEvidence.SeriesTitleMatches(query.Title, series)
            ? 0.95f
            : 0f;
    }

    private static bool MatchesEpisodeQuery(
        MediaSearchQuery query,
        Episode episode)
    {
        if (query.Season.HasValue && episode.Season != query.Season.Value)
            return false;
        if (query.Episode.HasValue && episode.EpisodeNumber != query.Episode.Value)
            return false;
        if (query.AbsoluteEpisode.HasValue)
            return episode.AbsoluteNumber == query.AbsoluteEpisode.Value;

        return true;
    }

    private static ResolvedIdentityCacheKey CreateCacheKey(
        MediaSearchQuery query,
        string? pin) =>
        new(
            query.Kind,
            NormalizeTitle(query.Title),
            query.Year,
            query.Season,
            query.Episode,
            query.AbsoluteEpisode,
            pin);

    private static string NormalizeTitle(string value) =>
        Normalization.NormalizeName(value).ToUpperInvariant();

    private static IReadOnlyList<string> GetPrimaryProviderIds(MediaKinds kind) =>
        ProviderResolutionOrder.Tier3Providers(kind);

    private static IReadOnlyList<string> GetKeylessProviderIds(MediaKinds kind) =>
        kind switch
        {
            MediaKinds.TvEpisode => ["tvmaze"],
            MediaKinds.Movie => ["imdb-local", "wikidata"],
            MediaKinds.Anime => ["anilist", "jikan"],
            _ => []
        };

    private static string GetProviderId(ILocalMetadataProvider provider) =>
        provider switch
        {
            IMovieProvider { Name: { } name } => name.ToLowerInvariant(),
            IEpisodeProvider { Name: { } name } => name.ToLowerInvariant(),
            _ => "local"
        };

    private static string GetMediaKind(MediaKinds kind) =>
        kind switch
        {
            MediaKinds.Movie => "movie",
            MediaKinds.TvEpisode => "tv",
            MediaKinds.Anime => "anime",
            _ => "unknown"
        };

    private static MetadataResolutionResult Success(
        MetadataResolutionTier tier,
        string? providerId,
        IReadOnlyList<MediaCandidate> candidates) =>
        new(
            MetadataResolutionStatus.Success,
            tier,
            providerId,
            candidates,
            candidates.SelectMany(candidate => candidate.IdConflicts ?? []).ToList());

    private static MetadataResolutionResult Failure(
        MetadataResolutionStatus status,
        MetadataResolutionTier tier,
        string? providerId = null) =>
        new(status, tier, providerId, [], []);

    private void RecordTransition(Activity? activity, MetadataResolutionTier tier)
    {
        _logger.LogDebug("Resolving metadata in tier {Tier}", tier);
        activity?.AddEvent(new ActivityEvent($"metadata.{tier.ToString().ToLowerInvariant()}"));
    }
}
