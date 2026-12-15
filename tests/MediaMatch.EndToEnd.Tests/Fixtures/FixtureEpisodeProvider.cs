using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;

namespace MediaMatch.EndToEnd.Tests.Fixtures;

/// <summary>Deterministic offline episode provider for production-pipeline tests.</summary>
public sealed class FixtureEpisodeProvider(
    string seriesName,
    int seriesId,
    IReadOnlyList<Episode> episodes) : IEpisodeProvider, IMetadataProviderIdentity
{
    private readonly List<string> _queries = [];

    public string Name => "Fixture TV";

    public string ProviderId => "fixture-tv";

    public IReadOnlyList<string> SearchQueries => _queries;

    public Task<IReadOnlyList<SearchResult>> SearchAsync(
        string query,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _queries.Add(query);
        IReadOnlyList<SearchResult> results = string.Equals(
            query,
            seriesName,
            StringComparison.OrdinalIgnoreCase)
            ? [new SearchResult(seriesName, seriesId)]
            : [];
        return Task.FromResult(results);
    }

    public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        SearchResult series,
        SortOrder sortOrder = SortOrder.Airdate,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(episodes);
    }

    public Task<SeriesInfo> GetSeriesInfoAsync(
        SearchResult series,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new SeriesInfo(
            seriesName,
            seriesId.ToString(),
            null,
            null,
            null,
            null,
            null,
            []));
    }
}
