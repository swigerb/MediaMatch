using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class EpisodesPanelProductionTests
{
    [Theory]
    [InlineData("TMDb", 0)]
    [InlineData("TVDb", 1)]
    public async Task ProductionFactory_SelectedDatasource_UsesThatProviderAndOrder(
        string selectedProviderName,
        int selectedIndex)
    {
        var tmdb = CreateProvider("TMDb");
        var tvdb = CreateProvider("TVDb");
        using var services = CreateServices(
            [tmdb.Object, tvdb.Object],
            tmdbKey: "tmdb-key",
            tvdbKey: "tvdb-key");
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        vm.SearchQuery = "Dune";
        vm.SelectedDatasourceIndex = selectedIndex;
        vm.SelectedOrderIndex = (int)SortOrder.DvdOrder;

        await vm.FindCommand.ExecuteAsync(null);

        vm.DatasourceOptions.Should().Equal("TheMovieDB", "TheTVDB");
        vm.Episodes.Should().ContainSingle();
        var selected = selectedProviderName == "TMDb" ? tmdb : tvdb;
        var other = selectedProviderName == "TMDb" ? tvdb : tmdb;
        selected.Verify(
            provider => provider.SearchAsync(
                "Dune",
                It.IsAny<CancellationToken>()),
            Times.Once);
        selected.Verify(
            provider => provider.GetEpisodesAsync(
                It.Is<SearchResult>(result => result.Name == "Dune"),
                SortOrder.DvdOrder,
                It.IsAny<CancellationToken>()),
            Times.Once);
        other.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        other.Verify(
            provider => provider.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProductionFactory_UnsupportedAndUnconfiguredProviders_MakeNoRequest()
    {
        var tmdb = CreateProvider("TMDb");
        var unsupported = CreateProvider("Other");
        using var services = CreateServices(
            [tmdb.Object, unsupported.Object],
            tmdbKey: string.Empty,
            tvdbKey: string.Empty);
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        vm.SearchQuery = "Dune";
        vm.SelectedDatasourceIndex = 0;

        await vm.FindCommand.ExecuteAsync(null);

        vm.DatasourceOptions.Should().BeEmpty();
        vm.StatusMessage.Should().Contain("supported, configured");
        tmdb.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        unsupported.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProductionFactory_TvMazeWithoutCredentials_IsAvailable()
    {
        var tvMaze = CreateProvider("TVMaze");
        tvMaze.As<IConfiguredMetadataProvider>()
            .SetupGet(provider => provider.IsConfigured)
            .Returns(true);
        tvMaze
            .Setup(candidate => candidate.GetEpisodesAsync(
                It.Is<SearchResult>(result => result.Name == "Dune"),
                SortOrder.Airdate,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([Episode("Dune", 1, 1)]);
        using var services = CreateServices([tvMaze.Object]);
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        vm.SearchQuery = "Dune";

        await vm.FindCommand.ExecuteAsync(null);

        vm.DatasourceOptions.Should().Equal("TVmaze");
        vm.SelectedDatasourceIndex.Should().Be(0);
        vm.SelectedSeasonIndex.Should().Be(0);
        vm.SelectedOrderIndex.Should().Be(0);
        vm.SelectedLanguageIndex.Should().Be(0);
        vm.Episodes.Should().ContainSingle();
        tvMaze.Verify(
            provider => provider.SearchAsync(
                "Dune",
                It.IsAny<CancellationToken>()),
            Times.Once);
        tvMaze.Verify(
            provider => provider.GetEpisodesAsync(
                It.Is<SearchResult>(result => result.Name == "Dune"),
                SortOrder.Airdate,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public void ProductionFactory_SelectorChoices_SurviveBindingRefresh()
    {
        var tvMaze = CreateProvider("TVMaze");
        tvMaze.As<IConfiguredMetadataProvider>()
            .SetupGet(provider => provider.IsConfigured)
            .Returns(true);
        using var services = CreateServices([tvMaze.Object]);
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        vm.SelectedDatasourceIndex = 0;
        vm.SelectedSeasonIndex = 2;
        vm.SelectedOrderIndex = 1;
        vm.SelectedLanguageIndex = 3;
        var selections = vm.CaptureSelections();

        vm.SelectedDatasourceIndex = -1;
        vm.SelectedSeasonIndex = -1;
        vm.SelectedOrderIndex = -1;
        vm.SelectedLanguageIndex = -1;
        vm.RestoreSelections(selections);

        vm.SelectedDatasourceIndex.Should().Be(0);
        vm.SelectedSeasonIndex.Should().Be(2);
        vm.SelectedOrderIndex.Should().Be(1);
        vm.SelectedLanguageIndex.Should().Be(3);
    }

    [Fact]
    public async Task FindAsync_AmbiguousResults_DoesNotSelectFirstResult()
    {
        var provider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        provider
            .Setup(candidate => candidate.SearchAsync(
                "Dune",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new SearchResult("Dune", 1),
                new SearchResult("Dune Prophecy", 2)
            ]);
        using var services = CreateServices(
            [provider.Object],
            tmdbKey: "tmdb-key");
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        vm.SearchQuery = "Dune";

        await vm.FindCommand.ExecuteAsync(null);

        vm.Episodes.Should().BeEmpty();
        vm.StatusMessage.Should().Contain("no ambiguous result");
        provider.Verify(
            candidate => candidate.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task FindAsync_ConfiguredAniDbId_UsesIdLookupWithoutTitleSearch()
    {
        var aniDb = new Mock<IAniDbProvider>(MockBehavior.Strict);
        aniDb.SetupGet(provider => provider.Name).Returns("AniDB");
        aniDb
            .Setup(provider => provider.GetAnimeEpisodesAsync(
                123,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([Episode("Anime", 1, 1)]);
        using var services = CreateServices(
            [aniDb.Object],
            aniDbClientName: "configured-client");
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        vm.SearchQuery = "123";

        await vm.FindCommand.ExecuteAsync(null);

        vm.Episodes.Should().ContainSingle();
        aniDb.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        aniDb.Verify(
            provider => provider.SearchAnimeAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task FindAsync_AniDbTitle_MakesNoTitleSearchRequest()
    {
        var aniDb = new Mock<IAniDbProvider>(MockBehavior.Strict);
        aniDb.SetupGet(provider => provider.Name).Returns("AniDB");
        using var services = CreateServices(
            [aniDb.Object],
            aniDbClientName: "configured-client");
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        vm.SearchQuery = "Cowboy Bebop";

        await vm.FindCommand.ExecuteAsync(null);

        vm.Episodes.Should().BeEmpty();
        vm.StatusMessage.Should().Contain("AniDB title search is unavailable");
        aniDb.Verify(
            provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        aniDb.Verify(
            provider => provider.GetAnimeEpisodesAsync(
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private static Mock<IEpisodeProvider> CreateProvider(string name)
    {
        var provider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns(name);
        provider
            .Setup(candidate => candidate.SearchAsync(
                "Dune",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SearchResult("Dune", 1)]);
        provider
            .Setup(candidate => candidate.GetEpisodesAsync(
                It.Is<SearchResult>(result => result.Name == "Dune"),
                SortOrder.DvdOrder,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([Episode("Dune", 1, 1)]);
        return provider;
    }

    private static ServiceProvider CreateServices(
        IReadOnlyList<IEpisodeProvider> providers,
        string tmdbKey = "",
        string tvdbKey = "",
        string aniDbClientName = "")
    {
        var configuration = new ProviderConfiguration(
            new ApiConfiguration
            {
                TmdbApiKey = tmdbKey,
                TvdbApiKey = tvdbKey
            },
            new ApiKeySettings
            {
                TmdbApiKey = tmdbKey,
                TvdbApiKey = tvdbKey
            });
        var liveConfiguration = new Mock<ILiveProviderConfiguration>();
        liveConfiguration
            .SetupGet(candidate => candidate.Current)
            .Returns(configuration);
        var services = new ServiceCollection();
        foreach (var provider in providers)
            services.AddSingleton(provider);
        services.AddSingleton(liveConfiguration.Object);
        services.AddSingleton(new AniDbConfiguration { ClientName = aniDbClientName });
        services.AddSingleton<ILogger<EpisodesPanelViewModel>>(
            NullLogger<EpisodesPanelViewModel>.Instance);
        services.AddTransient<EpisodesPanelViewModel>(EpisodesPanelViewModel.Create);
        return services.BuildServiceProvider();
    }

    private static Episode Episode(string series, int season, int episode) =>
        new(series, season, episode, "Episode");
}
