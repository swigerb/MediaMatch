using System.Collections.Concurrent;
using FluentAssertions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Providers;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class LegacyMediaMetadataProviderAdapterCacheTests
{
    [Fact]
    public async Task GetEpisodesAsync_EvictedSeries_UsesBareSeriesAndStillReturnsEpisodes()
    {
        var provider = new RecordingEpisodeProvider();
        var adapter = CreateAdapter(provider, capacity: 1);
        await adapter.SearchAsync(CreateQuery(1));
        await adapter.SearchAsync(CreateQuery(2));
        provider.ClearEpisodeRequests();

        var episodes = await adapter.GetEpisodesAsync("1");

        episodes.Should().ContainSingle();
        provider.EpisodeRequests.Should().ContainSingle()
            .Which.Should().Be(new SearchResult("1", 1));
    }

    [Fact]
    public void SearchAsync_ConcurrentWrites_RespectsSeriesCacheCapacity()
    {
        const int capacity = 32;
        var provider = new RecordingEpisodeProvider();
        var adapter = CreateAdapter(provider, capacity);

        Parallel.For(
            1,
            1_001,
            id => adapter.SearchAsync(CreateQuery(id)).GetAwaiter().GetResult());

        adapter.SeriesCacheCount.Should().Be(capacity);
    }

    [Fact]
    public async Task SearchAsync_RecentlyUsedSeries_SurvivesLaterEviction()
    {
        var provider = new RecordingEpisodeProvider();
        var adapter = CreateAdapter(provider, capacity: 2);
        await adapter.SearchAsync(CreateQuery(1));
        await adapter.SearchAsync(CreateQuery(2));
        await adapter.GetEpisodesAsync("1");
        await adapter.SearchAsync(CreateQuery(3));
        provider.ClearEpisodeRequests();

        await adapter.GetEpisodesAsync("1");
        await adapter.GetEpisodesAsync("2");

        provider.EpisodeRequests.Should().HaveCount(2);
        provider.EpisodeRequests[0].Should()
            .BeEquivalentTo(RecordingEpisodeProvider.CreateResult(1));
        provider.EpisodeRequests[1].Should().Be(new SearchResult("2", 2));
    }

    private static LegacyMediaMetadataProviderAdapter CreateAdapter(
        IEpisodeProvider provider,
        int capacity) =>
        new(
            "test",
            "Test",
            null,
            provider,
            ProviderAuthMode.Keyless,
            capacity);

    private static MediaSearchQuery CreateQuery(int id) =>
        new(id.ToString(System.Globalization.CultureInfo.InvariantCulture), MediaKinds.TvEpisode);

    private sealed class RecordingEpisodeProvider : IEpisodeProvider
    {
        private readonly ConcurrentQueue<SearchResult> _episodeRequests = new();

        public string Name => "Recording";

        public IReadOnlyList<SearchResult> EpisodeRequests => [.. _episodeRequests];

        public Task<IReadOnlyList<SearchResult>> SearchAsync(
            string query,
            CancellationToken ct = default)
        {
            var id = int.Parse(query, System.Globalization.CultureInfo.InvariantCulture);
            return Task.FromResult<IReadOnlyList<SearchResult>>([CreateResult(id)]);
        }

        public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
            SearchResult series,
            SortOrder sortOrder = SortOrder.Airdate,
            CancellationToken ct = default)
        {
            _episodeRequests.Enqueue(series);
            return Task.FromResult<IReadOnlyList<Episode>>(
            [
                new Episode(series.Name, 1, 1, "Episode 1", SeriesId: series.StableId)
            ]);
        }

        public Task<SeriesInfo> GetSeriesInfoAsync(
            SearchResult series,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void ClearEpisodeRequests() => _episodeRequests.Clear();

        public static SearchResult CreateResult(int id) =>
            new(
                $"Series {id}",
                id,
                [$"Alias {id}"],
                new ExternalIds(TvMazeId: id.ToString(
                    System.Globalization.CultureInfo.InvariantCulture)),
                "Continuing");
    }
}
