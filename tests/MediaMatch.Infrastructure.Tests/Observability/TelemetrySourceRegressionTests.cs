using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using FluentAssertions;
using MediaMatch.Application.Metadata;
using MediaMatch.Core.Models;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Time.Testing;

namespace MediaMatch.Infrastructure.Tests.Observability;

[Collection(TelemetryTestCollection.Name)]
public sealed class TelemetrySourceRegressionTests
{
    [Fact]
    public void SetTagCalls_AllLiteralNames_AreProductionAllowlisted()
    {
        var root = FindRepositoryRoot();
        var sourceFiles = Directory.GetFiles(
            Path.Combine(root, "src"),
            "*.cs",
            SearchOption.AllDirectories);

        var names = sourceFiles
            .SelectMany(file => Regex.Matches(
                File.ReadAllText(file),
                @"MediaMatchTelemetry\s*\.\s*SetTag\s*\(\s*[^,]+,\s*""(?<name>[^""]+)""",
                RegexOptions.Singleline)
                .Cast<Match>()
                .Select(match => match.Groups["name"].Value))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        names.Should().NotBeEmpty();
        names.Should().OnlyContain(name => MediaMatchTelemetry.IsTagAllowed(name));
    }

    [Fact]
    public void SetTag_UnknownName_DoesNotThrowOrAddTag()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MediaMatchTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllData
        };
        ActivitySource.AddActivityListener(listener);
        using var activity = MediaMatchTelemetry.Source.StartActivity(
            "mediamatch.test.unknown-tag");
        activity.Should().NotBeNull();

        var action = () => MediaMatchTelemetry.SetTag(
            activity,
            "telemetry.test.unknown",
            "should-not-export");

        try
        {
            action();
        }
        catch (Exception exception)
        {
            exception.GetType().FullName.Should().Be(
                "Microsoft.VisualStudio.TestPlatform.TestHost.DebugAssertException",
                "the fixed implementation may surface only the test host Debug.Assert adapter");
        }
        activity!.TagObjects.Should().NotContain(tag =>
            tag.Key == "telemetry.test.unknown");
    }

    [Fact]
    public async Task EveryCapturedSpan_PrivateMarkersAreAbsent()
    {
        const string secret = "marker-api-key-private";
        const string title = "Marker Private Title";
        const string path = @"C:\private\marker-private-path\episode.mkv";

        var stopped = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MediaMatchTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) =>
                ActivitySamplingResult.AllData,
            ActivityStopped = stopped.Add
        };
        ActivitySource.AddActivityListener(listener);

        using var root = MediaMatchTelemetry.Source.StartActivity(
            "telemetry.privacy.root");
        root.Should().NotBeNull();

        try
        {
            using var directory = new TemporaryDirectory();
            using var memory = new Microsoft.Extensions.Caching.Memory.MemoryCache(
                new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
            var cache = new MetadataCache(
                memory,
                persistentCacheDirectory: directory.Path);
            var key = new MetadataCacheKey(
                "tmdb",
                "series-search",
                secret,
                "en",
                "1");
            var type = (System.Text.Json.Serialization.Metadata.JsonTypeInfo<string>)
                System.Text.Json.JsonSerializerOptions.Default.GetTypeInfo(typeof(string))!;
            await cache.GetOrCreateAsync(
                key,
                _ => Task.FromResult(title),
                type);
            await cache.GetOrCreateAsync(
                key,
                _ => Task.FromResult(title),
                type);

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
                    $"https://example.invalid/{secret}?api_key={secret}"),
                CancellationToken.None);
            await Task.Yield();
            time.Advance(TimeSpan.FromSeconds(10));
            using var response = await requestTask;
        }
        finally
        {
            listener.Dispose();
        }

        var traceId = root!.TraceId;
        var activities = stopped
            .Where(activity => activity.TraceId == traceId)
            .ToArray();

        activities.Should().NotBeEmpty();
        foreach (var activity in activities)
        {
            var visibleText = new[]
            {
                activity.OperationName,
                activity.DisplayName,
                activity.StatusDescription ?? string.Empty
            };
            visibleText.Should().OnlyContain(text =>
                !text.Contains(secret, StringComparison.Ordinal) &&
                !text.Contains(title, StringComparison.Ordinal) &&
                !text.Contains(path, StringComparison.Ordinal));

            activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}")
                .Concat(activity.Events.SelectMany(eventData =>
                    new[]
                    {
                        eventData.Name
                    }.Concat(eventData.Tags.Select(tag => $"{tag.Key}={tag.Value}"))))
                .Should().OnlyContain(text =>
                    !text.Contains(secret, StringComparison.Ordinal) &&
                    !text.Contains(title, StringComparison.Ordinal) &&
                    !text.Contains(path, StringComparison.Ordinal));
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src")) &&
                Directory.Exists(Path.Combine(directory.FullName, "tests")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"MediaMatch-Telemetry-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }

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
            Task.FromResult<IReadOnlyList<MediaCandidate>>([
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
            Task.FromResult<IReadOnlyList<Episode>>([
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
