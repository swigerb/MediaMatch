using FluentAssertions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.Application.Tests.Metadata;

public sealed class TieredMetadataResolverTests
{
    public static TheoryData<MediaKinds, string[]> KindFallbackOrders =>
        new()
        {
            {
                MediaKinds.TvEpisode,
                ["tmdb", "tvdb", "tvmaze"]
            },
            {
                MediaKinds.Movie,
                ["tmdb", "omdb", "imdb-local", "wikidata"]
            },
            {
                MediaKinds.Anime,
                ["anidb", "tmdb", "tvdb", "anilist", "jikan"]
            }
        };

    [Theory]
    [MemberData(nameof(KindFallbackOrders))]
    public async Task ResolveAsync_ProvidersMiss_FollowsKindTierOrder(
        MediaKinds kind,
        string[] expectedOrder)
    {
        var calls = new List<string>();
        var providers = expectedOrder
            .Select(id =>
                new RecordingProvider(
                    id,
                    kind,
                    ProviderAuthMode.ApiKey,
                    calls))
            .ToList();
        providers[^1].Results =
            [new MediaCandidate(
                "resolved",
                "Example",
                kind,
                ProviderSource: providers[^1].Id)];
        var cache = new RecordingCache();
        var resolver = CreateResolver(providers, cache);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Example", kind));

        result.IsSuccess.Should().BeTrue();
        calls.Should().Equal(expectedOrder);
        result.ProviderId.Should().Be(expectedOrder[^1]);
    }

    [Fact]
    public async Task ResolveAsync_ValidSidecar_UsesTierZeroBeforeCacheOrProviders()
    {
        var local = new RecordingLocal(
            movies:
            [
                new Movie(
                    "Local Movie",
                    2024,
                    ExternalIds: ExternalIds.Create(ExternalIdType.Imdb, "1234567"))
            ]);
        var cache = new RecordingCache();
        var calls = new List<string>();
        var online = new RecordingProvider(
            "tmdb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            calls);
        var resolver = CreateResolver([online], cache, [local]);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Local Movie", MediaKinds.Movie),
            new MetadataResolutionOptions(FilePath: @"C:\media\movie.mkv"));

        result.Tier.Should().Be(MetadataResolutionTier.Sidecar);
        result.Candidates.Should().ContainSingle();
        result.Candidates[0].ProviderSource.Should().Be("local");
        result.Candidates[0].ExternalIds.ImdbId.Should().Be("tt1234567");
        cache.GetCount.Should().Be(0);
        calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_MismatchedSidecarEpisode_DoesNotAcceptStaleIdentity()
    {
        var local = new RecordingLocal(
            episode: new Episode("Example", 1, 2, "Second"));
        var resolver = CreateResolver([], new RecordingCache(), [local]);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery(
                "Example",
                MediaKinds.TvEpisode,
                Season: 1,
                Episode: 1),
            new MetadataResolutionOptions(FilePath: @"C:\media\Show.S01E01.mkv"));

        result.Status.Should().Be(MetadataResolutionStatus.NoMatch);
    }

    [Fact]
    public async Task ResolveAsync_PinnedLocalProvider_UsesOnlyMatchingSidecar()
    {
        var local = new RecordingLocal(
            movies: [new Movie("Local Movie", 2024)]);
        var pinned = new RecordingProvider(
            "local",
            MediaKinds.Movie,
            ProviderAuthMode.LocalIndex,
            []);
        var resolver = CreateResolver([pinned], new RecordingCache(), [local]);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Local Movie", MediaKinds.Movie),
            new MetadataResolutionOptions(
                "local",
                @"C:\media\movie.mkv"));

        result.Status.Should().Be(MetadataResolutionStatus.Success);
        result.Tier.Should().Be(MetadataResolutionTier.Pinned);
        result.ProviderId.Should().Be("local");
    }

    [Fact]
    public async Task ResolveAsync_CacheHit_BypassesTierTwoAndThree()
    {
        var cached = new MediaCandidate(
            "cached",
            "Cached Movie",
            MediaKinds.Movie,
            ProviderSource: "wikidata");
        var cache = new RecordingCache
        {
            Value = [cached]
        };
        var calls = new List<string>();
        var provider = new RecordingProvider(
            "tmdb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            calls);
        var resolver = CreateResolver([provider], cache);

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Cached Movie", MediaKinds.Movie));

        result.Tier.Should().Be(MetadataResolutionTier.Cache);
        result.Candidates.Should().ContainSingle().Which.Should().Be(cached);
        calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_UnconfiguredPin_ReturnsTypedFailureWithoutFallback()
    {
        var calls = new List<string>();
        var pinned = new RecordingProvider(
            "tmdb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            calls)
        {
            IsConfigured = false
        };
        var fallback = new RecordingProvider(
            "wikidata",
            MediaKinds.Movie,
            ProviderAuthMode.Keyless,
            calls);
        var resolver = CreateResolver([pinned, fallback], new RecordingCache());

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Example", MediaKinds.Movie),
            "tmdb");

        result.Status.Should().Be(MetadataResolutionStatus.NotConfigured);
        result.Tier.Should().Be(MetadataResolutionTier.Pinned);
        calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_PinnedNoMatch_DoesNotCallFallbackProvider()
    {
        var calls = new List<string>();
        var pinned = new RecordingProvider(
            "tmdb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            calls);
        var fallback = new RecordingProvider(
            "wikidata",
            MediaKinds.Movie,
            ProviderAuthMode.Keyless,
            calls)
        {
            Results =
            [
                new MediaCandidate(
                    "fallback",
                    "Example",
                    MediaKinds.Movie,
                    ProviderSource: "wikidata")
            ]
        };
        var resolver = CreateResolver([pinned, fallback], new RecordingCache());

        var result = await resolver.ResolveAsync(
            new MediaSearchQuery("Example", MediaKinds.Movie),
            "tmdb");

        result.Status.Should().Be(MetadataResolutionStatus.NoMatch);
        calls.Should().Equal("tmdb");
    }

    [Fact]
    public async Task MatchingPipeline_ProviderOnlySelection_PassesPinToTieredResolver()
    {
        var calls = new List<string>();
        var providers = new[]
        {
            new RecordingProvider(
                "tmdb",
                MediaKinds.Movie,
                ProviderAuthMode.ApiKey,
                calls),
            new RecordingProvider(
                "wikidata",
                MediaKinds.Movie,
                ProviderAuthMode.Keyless,
                calls)
            {
                Results =
                [
                    new MediaCandidate(
                        "fallback",
                        "Example",
                        MediaKinds.Movie,
                        PremiereYear: 2024,
                        ProviderSource: "wikidata")
                ]
            }
        };
        var registry = new MediaProviderRegistry(providers);
        var resolver = new TieredMetadataResolver(
            registry,
            new RecordingCache(),
            []);
        var pipeline = new MatchingPipeline(
            [],
            [],
            providerRegistry: registry,
            tieredResolver: resolver);

        var result = await pipeline.ProcessAsync(
            @"C:\media\Example.2024.mkv",
            MatchSelection.ForProvider("tmdb", MediaType.Movie));

        result.IsMatch.Should().BeFalse();
        calls.Should().Equal("tmdb");
    }

    private static TieredMetadataResolver CreateResolver(
        IReadOnlyList<RecordingProvider> providers,
        RecordingCache cache,
        IReadOnlyList<RecordingLocal>? localProviders = null) =>
        new(
            new MediaProviderRegistry(providers),
            cache,
            localProviders ?? []);

    private sealed class RecordingCache : IResolvedIdentityCache
    {
        public IReadOnlyList<MediaCandidate>? Value { get; set; }

        public int GetCount { get; private set; }

        public int SetCount { get; private set; }

        public Task<IReadOnlyList<MediaCandidate>?> GetAsync(
            ResolvedIdentityCacheKey key,
            CancellationToken ct = default)
        {
            GetCount++;
            return Task.FromResult(Value);
        }

        public Task SetAsync(
            ResolvedIdentityCacheKey key,
            IReadOnlyList<MediaCandidate> candidates,
            CancellationToken ct = default)
        {
            SetCount++;
            Value = candidates;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLocal(
        IReadOnlyList<Movie>? movies = null,
        Episode? episode = null) :
        ILocalMetadataProvider, IMovieProvider
    {
        public string Name => "Local";

        public Task<IReadOnlyList<Movie>> SearchAsync(
            string query,
            int? year = null,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Movie>>([]);

        public Task<MovieInfo> GetMovieInfoAsync(
            Movie movie,
            CancellationToken ct = default) =>
            Task.FromResult(new MovieInfo(
                movie.Name,
                movie.Year,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                []));

        public Task<IReadOnlyList<Movie>> SearchByFileAsync(
            string filePath,
            CancellationToken ct = default) =>
            Task.FromResult(movies ?? []);

        public Task<Episode?> SearchEpisodeByFileAsync(
            string filePath,
            CancellationToken ct = default) =>
            Task.FromResult(episode);

        public Task<MovieInfo?> GetMovieInfoByFileAsync(
            string filePath,
            CancellationToken ct = default) =>
            Task.FromResult<MovieInfo?>(movies is { Count: > 0 }
                ? new MovieInfo(
                    movies[0].Name,
                    movies[0].Year,
                    movies[0].TmdbId,
                    movies[0].ImdbId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    [],
                    [],
                    [],
                    ExternalIds: movies[0].ExternalIds)
                : null);

        public Task<SeriesInfo?> GetSeriesInfoByFileAsync(
            string filePath,
            CancellationToken ct = default) =>
            Task.FromResult<SeriesInfo?>(episode is null
                ? null
                : new SeriesInfo(
                    episode.SeriesName,
                    episode.SeriesId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    [],
                    ExternalIds: episode.ExternalIds));
    }

    private sealed class RecordingProvider(
        string id,
        MediaKinds kinds,
        ProviderAuthMode authMode,
        IList<string> calls) :
        IMediaMetadataProvider
    {
        public IReadOnlyList<MediaCandidate> Results { get; set; } = [];

        public string Id { get; } = id;

        public string DisplayName => Id;

        public MediaKinds SupportedKinds { get; } = kinds;

        public ProviderAuthMode AuthMode { get; } = authMode;

        public bool IsConfigured { get; set; } = true;

        public string? AttributionText => null;

        public string? AttributionUrl => null;

        public Task<IReadOnlyList<MediaCandidate>> SearchAsync(
            MediaSearchQuery query,
            CancellationToken ct = default)
        {
            calls.Add(Id);
            return Task.FromResult(Results);
        }

        public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
            string providerSeriesId,
            SortOrder order = SortOrder.Airdate,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Episode>>([]);

        public Task<MediaCandidate?> LookupByExternalIdAsync(
            ExternalIdType idType,
            string externalId,
            CancellationToken ct = default) =>
            Task.FromResult<MediaCandidate?>(null);
    }
}
