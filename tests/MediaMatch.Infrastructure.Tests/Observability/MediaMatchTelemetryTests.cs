using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FluentAssertions;
using MediaMatch.Application.Metadata;
using MediaMatch.Core.Models;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Time.Testing;

namespace MediaMatch.Infrastructure.Tests.Observability;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TelemetryTestCollection
{
    public const string Name = "MediaMatch telemetry";
}

[Collection(TelemetryTestCollection.Name)]
public sealed class MediaMatchTelemetryTests
{
    private static readonly HashSet<string> AllowedTags =
    [
        "provider.id",
        "media.kind",
        "cache.hit",
        "http.status_code",
        "ratelimit.wait_ms",
        "result.count"
    ];

    [Fact]
    public async Task SharedBoundaries_EmitOnlyAllowlistedSafeSpans()
    {
        const string secret = "marker-secret-do-not-export";
        const string title = "Marker Title Private";
        const string path = @"C:\private\marker-secret-path\episode.mkv";
        var stopped = new ConcurrentBag<ActivitySnapshot>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source =>
                source.Name == MediaMatchTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) =>
                ActivitySamplingResult.AllData,
            ActivityStopped = activity => stopped.Add(new ActivitySnapshot(
                activity.OperationName,
                activity.DisplayName,
                activity.Source.Version,
                activity.TagObjects
                    .ToDictionary(tag => tag.Key, tag => tag.Value?.ToString() ?? string.Empty)))
        };
        ActivitySource.AddActivityListener(listener);

        var temporaryDirectory = Path.Combine(
            Path.GetTempPath(),
            $"mediamatch-telemetry-{Guid.NewGuid():N}");
        try
        {
            var provider = new RecordingProvider(title);
            var registry = new MediaProviderRegistry([provider]);
            var resolver = new TieredMetadataResolver(
                registry,
                new EmptyIdentityCache(),
                []);
            var query = new MediaSearchQuery(title, MediaKinds.TvEpisode);
            var resolved = await resolver.ResolveAsync(
                query,
                new MetadataResolutionOptions("tmdb", path));
            await resolver.GetEpisodesAsync(resolved.Candidates[0]);

            using var memory = new MemoryCache(new MemoryCacheOptions());
            var cache = new MetadataCache(
                memory,
                persistentCacheDirectory: temporaryDirectory);
            var key = new MetadataCacheKey(
                "tmdb",
                "series-search",
                secret,
                "en",
                "1");
            var stringType = (JsonTypeInfo<string>)
                JsonSerializerOptions.Default.GetTypeInfo(typeof(string))!;
            await cache.GetOrCreateAsync(
                key,
                _ => Task.FromResult(secret),
                stringType);

            var time = new FakeTimeProvider();
            using var limiterRegistry = new ProviderRateLimiterRegistry(time);
            var limiter = limiterRegistry.Get(ProviderHttpClientNames.TvMaze)[0];
            for (var index = 0; index < 18; index++)
                (await limiter.AcquireAsync()).Dispose();
            using var handler = new ProviderRateLimitingHandler(
                ProviderHttpClientNames.TvMaze,
                limiterRegistry,
                time)
            {
                InnerHandler = new SuccessfulHandler()
            };
            using var client = new HttpMessageInvoker(handler);
            var requestTask = client.SendAsync(
                new HttpRequestMessage(
                    HttpMethod.Get,
                    $"https://example.invalid/{secret}"),
                CancellationToken.None);
            await Task.Yield();
            time.Advance(TimeSpan.FromSeconds(10));
            using var response = await requestTask;
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
                Directory.Delete(temporaryDirectory, recursive: true);
        }

        var required = new[]
        {
            MediaMatchTelemetry.ProviderSearch,
            MediaMatchTelemetry.ProviderEpisodes,
            MediaMatchTelemetry.CacheLookup,
            MediaMatchTelemetry.RateLimitWait
        };
        var captured = stopped
            .Where(activity => required.Contains(activity.OperationName))
            .ToArray();
        captured.Select(activity => activity.OperationName)
            .Should().Contain(required);
        captured.Single(activity =>
                activity.OperationName == MediaMatchTelemetry.ProviderSearch)
            .Tags.Should().ContainKeys("provider.id", "media.kind", "result.count");
        captured.Single(activity =>
                activity.OperationName == MediaMatchTelemetry.ProviderEpisodes)
            .Tags.Should().ContainKeys("provider.id", "media.kind", "result.count");
        captured.Single(activity =>
                activity.OperationName == MediaMatchTelemetry.CacheLookup)
            .Tags.Should().ContainKeys("provider.id", "media.kind", "cache.hit");
        captured.Single(activity =>
                activity.OperationName == MediaMatchTelemetry.RateLimitWait)
            .Tags.Should().ContainKeys("provider.id", "ratelimit.wait_ms");
        var productVersion = typeof(MediaMatchTelemetry).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];
        captured.Should().OnlyContain(activity => activity.SourceVersion == productVersion);
        captured.SelectMany(activity => activity.Tags.Keys)
            .Should().OnlyContain(tag => AllowedTags.Contains(tag));
        var exportedValues = captured
            .SelectMany(activity =>
                activity.Tags.Select(tag => $"{tag.Key}={tag.Value}")
                    .Prepend(activity.OperationName)
                    .Prepend(activity.DisplayName));
        exportedValues.Should().OnlyContain(value =>
            !value.Contains(secret, StringComparison.Ordinal) &&
            !value.Contains(title, StringComparison.Ordinal) &&
            !value.Contains(path, StringComparison.Ordinal));
    }

    private sealed record ActivitySnapshot(
        string OperationName,
        string DisplayName,
        string? SourceVersion,
        IReadOnlyDictionary<string, string> Tags);

    private sealed class RecordingProvider(string title) : IMediaMetadataProvider
    {
        public string Id => "tmdb";
        public string DisplayName => "TMDb";
        public MediaKinds SupportedKinds => MediaKinds.Movie | MediaKinds.TvEpisode;
        public ProviderAuthMode AuthMode => ProviderAuthMode.ApiKey;
        public bool IsConfigured => true;
        public string? AttributionText => null;
        public string? AttributionUrl => null;

        public Task<IReadOnlyList<MediaCandidate>> SearchAsync(
            MediaSearchQuery query,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MediaCandidate>>(
            [
                new MediaCandidate(
                    "42",
                    title,
                    query.Kind,
                    ProviderSeriesId: "42",
                    ConfidenceScore: 1f,
                    ProviderSource: Id)
            ]);

        public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
            string providerSeriesId,
            SortOrder order = SortOrder.Airdate,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Episode>>(
            [
                new Episode(title, 1, 1, title, SeriesId: providerSeriesId)
            ]);

        public Task<MediaCandidate?> LookupByExternalIdAsync(
            ExternalIdType idType,
            string externalId,
            CancellationToken ct = default) =>
            Task.FromResult<MediaCandidate?>(null);
    }

    private sealed class EmptyIdentityCache : IResolvedIdentityCache
    {
        public Task<IReadOnlyList<MediaCandidate>?> GetAsync(
            ResolvedIdentityCacheKey key,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MediaCandidate>?>(null);

        public Task SetAsync(
            ResolvedIdentityCacheKey key,
            IReadOnlyList<MediaCandidate> candidates,
            CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class SuccessfulHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
    }
}
