using FluentAssertions;
using MediaMatch.Application.Metadata;
using MediaMatch.Commands;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;

namespace MediaMatch.Commands.Tests;

public sealed class ProviderCatalogTests
{
    [Fact]
    public void RegisteredCatalog_RegistryProviderKinds_MatchUnifiedCatalog()
    {
        var movie = new CatalogProvider(
            "wikidata",
            "Wikidata",
            MediaKinds.Movie);
        var episode = new CatalogProvider(
            "tvmaze",
            "TVmaze",
            MediaKinds.TvEpisode | MediaKinds.Anime);
        var registry = new MediaProviderRegistry([movie, episode]);

        var catalog = new RegisteredDataSourceCatalog([], [], registry);

        catalog.MovieProviders.Should().Equal("Wikidata");
        catalog.EpisodeProviders.Should().Equal("TVmaze");
        catalog.AnimeProviders.Should().Equal("TVmaze");
        catalog.TryResolveMovie("wikidata", out var resolvedMovie)
            .Should().BeTrue();
        resolvedMovie.Should().Be("Wikidata");
        catalog.TryResolveEpisode("tvmaze", out var resolvedEpisode)
            .Should().BeTrue();
        resolvedEpisode.Should().Be("TVmaze");
        catalog.TryResolveAnime("tvmaze", out var resolvedAnime)
            .Should().BeTrue();
        resolvedAnime.Should().Be("TVmaze");
        catalog.TryResolveEpisode("TVMaze", out var legacyAlias)
            .Should().BeTrue();
        legacyAlias.Should().Be("TVmaze");
    }

    private sealed class CatalogProvider(
        string id,
        string displayName,
        MediaKinds kinds) :
        IMediaMetadataProvider
    {
        public string Id { get; } = id;

        public string DisplayName { get; } = displayName;

        public MediaKinds SupportedKinds { get; } = kinds;

        public ProviderAuthMode AuthMode => ProviderAuthMode.Keyless;

        public bool IsConfigured => true;

        public string? AttributionText => null;

        public string? AttributionUrl => null;

        public Task<IReadOnlyList<MediaCandidate>> SearchAsync(
            MediaSearchQuery query,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MediaCandidate>>([]);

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
