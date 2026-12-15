using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.Metadata;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class Meta07BSelectableDatasourceRegressionTests
{
    [Fact]
    public void MenuAndPresetRows_ExposeExactSelectableKindScopedEntries()
    {
        var registry = CreateRegistry();
        var catalog = new DatasourceMenuCatalog(registry);

        var expectedMenuRows = new[]
        {
                ("tvmaze", MediaKinds.TvEpisode, "tvmaze", "MatchWithTvMazeMenuItem"),
                ("tmdb", MediaKinds.TvEpisode, "tmdb_tv", "DatasourceTmdbTvMenuItem"),
                ("tvdb", MediaKinds.TvEpisode, "tvdb", "DatasourceTvDbMenuItem"),
                ("omdb", MediaKinds.TvEpisode, "omdb_tv", "DatasourceOmdbTvMenuItem"),
                ("imdb-local", MediaKinds.Movie, "imdb-local", "DatasourceImdbLocalMenuItem"),
                ("wikidata", MediaKinds.Movie, "wikidata", "MatchWithWikidataMenuItem"),
                ("tmdb", MediaKinds.Movie, "tmdb", "DatasourceTmdbMovieMenuItem"),
                ("omdb", MediaKinds.Movie, "omdb", "DatasourceOmdbMovieMenuItem"),
                ("anilist", MediaKinds.Anime, "anilist", "DatasourceAniListMenuItem"),
                ("jikan", MediaKinds.Anime, "jikan", "DatasourceJikanMenuItem")
        };
        catalog.Items
            .Select(item => (
                item.ProviderId,
                item.RequiredKind,
                item.SelectionValue,
                item.AutomationId))
            .Should()
            .BeEquivalentTo(expectedMenuRows);

        var expectedPresetRows = new[]
        {
                ("imdb-local", MediaKinds.Movie, "imdb-local", "DatasourceImdbLocalMenuItem"),
                ("omdb", MediaKinds.Movie, "omdb", "DatasourceOmdbMovieMenuItem"),
                ("tmdb", MediaKinds.Movie, "tmdb", "DatasourceTmdbMovieMenuItem"),
                ("tvmaze", MediaKinds.TvEpisode, "tvmaze", "MatchWithTvMazeMenuItem"),
                ("tvdb", MediaKinds.TvEpisode, "tvdb", "DatasourceTvDbMenuItem"),
                ("tmdb", MediaKinds.TvEpisode, "tmdb_tv", "DatasourceTmdbTvMenuItem"),
                ("omdb", MediaKinds.TvEpisode, "omdb_tv", "DatasourceOmdbTvMenuItem"),
                ("anilist", MediaKinds.Anime, "anilist", "DatasourceAniListMenuItem"),
                ("jikan", MediaKinds.Anime, "jikan", "DatasourceJikanMenuItem"),
                ("wikidata", MediaKinds.Movie, "wikidata", "MatchWithWikidataMenuItem")
        };
        catalog.PresetItems
            .Select(item => (
                item.ProviderId,
                item.RequiredKind,
                item.SelectionValue,
                item.AutomationId))
            .Should()
            .BeEquivalentTo(expectedPresetRows);

        var tmdbTv = catalog.Items.Single(item => item.SelectionValue == "tmdb_tv");
        var tmdbMovie = catalog.Items.Single(item => item.SelectionValue == "tmdb");
        tmdbTv.Label.Should().NotBe(tmdbMovie.Label);
        tmdbTv.Label.Should().Contain("TMDB").And.Contain("TV");
        tmdbMovie.Label.Should().Contain("TMDB").And.Contain("Movies");

        var omdbTv = catalog.Items.Single(item => item.SelectionValue == "omdb_tv");
        var omdbMovie = catalog.Items.Single(item => item.SelectionValue == "omdb");
        omdbTv.Label.Should().NotBe(omdbMovie.Label);
        omdbTv.Label.Should().Contain("OMDb").And.Contain("TV");
        omdbMovie.Label.Should().Contain("OMDb").And.Contain("Movies");
    }

    [Theory]
    [InlineData("tmdb_tv", "tmdb_tv")]
    [InlineData("tmdb", "tmdb")]
    [InlineData("omdb_tv", "omdb_tv")]
    [InlineData("omdb", "omdb")]
    public void PresetEditor_RoundTripsKindScopedDatasource(
        string datasource,
        string expected)
    {
        var registry = CreateRegistry();
        var vm = new PresetEditorViewModel(null, null, null, registry);

        vm.LoadFromPreset(new PresetDefinitionSettings
        {
            Name = "Kind scoped",
            Datasource = datasource
        });

        vm.ToPreset().Datasource.Should().Be(expected);
    }

    private static MediaProviderRegistry CreateRegistry()
    {
        var providers = new[]
        {
            CreateProvider("tvmaze", "TVmaze", MediaKinds.TvEpisode, ProviderAuthMode.Keyless),
            CreateProvider("tmdb", "TMDB", MediaKinds.Movie | MediaKinds.TvEpisode, ProviderAuthMode.ApiKey),
            CreateProvider("tvdb", "TheTVDB", MediaKinds.TvEpisode, ProviderAuthMode.SubscriberPin),
            CreateProvider("omdb", "OMDb", MediaKinds.Movie | MediaKinds.TvEpisode, ProviderAuthMode.ApiKey),
            CreateProvider("imdb-local", "Local IMDb Index", MediaKinds.Movie, ProviderAuthMode.LocalIndex),
            CreateProvider("wikidata", "Wikidata", MediaKinds.Movie, ProviderAuthMode.Keyless),
            CreateProvider("anilist", "AniList", MediaKinds.Anime, ProviderAuthMode.Keyless),
            CreateProvider("jikan", "Jikan", MediaKinds.Anime, ProviderAuthMode.Keyless)
        };
        return new MediaProviderRegistry(providers);
    }

    private static IMediaMetadataProvider CreateProvider(
        string id,
        string displayName,
        MediaKinds kinds,
        ProviderAuthMode authMode)
    {
        var provider = new Mock<IMediaMetadataProvider>();
        provider.SetupGet(candidate => candidate.Id).Returns(id);
        provider.SetupGet(candidate => candidate.DisplayName).Returns(displayName);
        provider.SetupGet(candidate => candidate.SupportedKinds).Returns(kinds);
        provider.SetupGet(candidate => candidate.AuthMode).Returns(authMode);
        provider.SetupGet(candidate => candidate.IsConfigured).Returns(true);
        return provider.Object;
    }
}
