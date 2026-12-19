using System.Runtime.CompilerServices;
using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.App.Services;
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
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("poster.jpg")]
    [InlineData("C:\\posters\\poster.jpg")]
    [InlineData("file:///C:/posters/poster.jpg")]
    [InlineData("ftp://cdn.example.com/poster.jpg")]
    [InlineData("https://")]
    public void ThumbnailUriPolicy_InvalidOrUnsafeValue_IsRejected(string? value)
    {
        ThumbnailUriPolicy.TryCreateHttpUri(value, out var uri).Should().BeFalse();
        uri.Should().BeNull();
    }

    [Theory]
    [InlineData("http://cdn.example.com/poster.jpg")]
    [InlineData("https://cdn.example.com/poster.jpg")]
    public void ThumbnailUriPolicy_AbsoluteHttpValue_IsAccepted(string value)
    {
        ThumbnailUriPolicy.TryCreateHttpUri(value, out var uri).Should().BeTrue();
        uri.Should().NotBeNull();
        uri!.IsAbsoluteUri.Should().BeTrue();
        uri.OriginalString.Should().Be(value);
    }

    [Fact]
    public void RootProvider_DetachedTransientViewModels_CanBeCollected()
    {
        using var services = CreateServices([]);
        var references = Enumerable.Range(0, 10)
            .Select(_ => ResolveAndDetach(services))
            .ToArray();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        GC.KeepAlive(services);

        references.Should().OnlyContain(reference => !reference.IsAlive);
    }

    [Fact]
    public void SeriesCandidate_AutomationIds_AreUniqueAndStableAcrossProviderKinds()
    {
        var results = new[]
        {
            new SearchResult("TMDb series", 101),
            new SearchResult("TVDb series", 202),
            new SearchResult("TVmaze series", 303),
            new SearchResult(
                "First OMDb series",
                0,
                ExternalIds: ExternalIds.Create(
                    ExternalIdType.Imdb,
                    "tt0903747"),
                ProviderId: "tt0903747"),
            new SearchResult(
                "Second OMDb series",
                0,
                ExternalIds: ExternalIds.Create(
                    ExternalIdType.Imdb,
                    "tt0944947"),
                ProviderId: "tt0944947"),
            new SearchResult("Fallback series", 404, ProviderId: string.Empty)
        };

        var candidates = results
            .Select(result => new SeriesCandidate(result, null))
            .ToArray();

        candidates.Select(candidate => candidate.AutomationId)
            .Should().OnlyHaveUniqueItems();
        candidates[^1].AutomationId.Should().Be("SeriesCandidate404");
        candidates.Select(candidate => candidate.AutomationId)
            .Should().OnlyContain(id =>
                id.All(character =>
                    char.IsLetterOrDigit(character) || character == '_'));
    }

    [Theory]
    [InlineData("tmdb", 0)]
    [InlineData("tvdb", 1)]
    public async Task ProductionFactory_SelectedDatasource_UsesThatProviderAndOrder(
        string selectedProviderId,
        int selectedIndex)
    {
        var tmdb = CreateProvider("tmdb", "TMDB");
        var tvdb = CreateProvider("tvdb", "TheTVDB");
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
        var selected = selectedProviderId == "tmdb" ? tmdb : tvdb;
        var other = selectedProviderId == "tmdb" ? tvdb : tmdb;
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
        var tmdb = CreateProvider("tmdb", "TMDB");
        var unsupported = CreateProvider("other", "Other");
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

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void ProductionFactory_OmdbConfiguration_ControlsDatasourceAvailability(
        bool isConfigured,
        int expectedCount)
    {
        var omdb = CreateProvider("omdb", "OMDb");
        omdb.As<IConfiguredMetadataProvider>()
            .SetupGet(provider => provider.IsConfigured)
            .Returns(isConfigured);
        using var services = CreateServices([omdb.Object]);

        var vm = services.GetRequiredService<EpisodesPanelViewModel>();

        vm.DatasourceOptions.Should().HaveCount(expectedCount);
        if (isConfigured)
            vm.DatasourceOptions.Should().ContainSingle().Which.Should().Be("OMDb");
    }

    [Fact]
    public void ConfigurationApplied_TracksOmdbConfigurationAndPreservesProviderSelection()
    {
        var omdb = CreateProvider("omdb", "OMDb");
        var omdbConfigured = false;
        omdb.As<IConfiguredMetadataProvider>()
            .SetupGet(provider => provider.IsConfigured)
            .Returns(() => omdbConfigured);
        var tvMaze = CreateProvider("tvmaze", "TVmaze");
        tvMaze.As<IConfiguredMetadataProvider>()
            .SetupGet(provider => provider.IsConfigured)
            .Returns(true);
        var liveConfiguration = new Mock<ILiveProviderConfiguration>();
        liveConfiguration
            .SetupGet(candidate => candidate.Current)
            .Returns(new ProviderConfiguration(
                new ApiConfiguration(),
                new ApiKeySettings()));
        var context = new RecordingSynchronizationContext();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var vm = new EpisodesPanelViewModel(
                [omdb.Object, tvMaze.Object],
                liveConfiguration.Object,
                null,
                NullLogger<EpisodesPanelViewModel>.Instance);
            var changes = new List<string>();
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is nameof(vm.DatasourceOptions) or
                    nameof(vm.SelectedDatasourceIndex))
                    changes.Add(args.PropertyName!);
            };

            vm.DatasourceOptions.Should().Equal("TVmaze");
            vm.SelectedDatasourceIndex.Should().Be(0);

            omdbConfigured = true;
            liveConfiguration.Raise(
                candidate => candidate.ConfigurationApplied += null,
                EventArgs.Empty);

            vm.DatasourceOptions.Should().ContainSingle()
                .Which.Should().Be(
                    "TVmaze",
                    "the live-settings event must be marshalled to the UI context");
            context.PendingCount.Should().Be(1);
            context.RunPending();
            vm.DatasourceOptions.Should().Equal("OMDb", "TVmaze");
            vm.SelectedDatasourceIndex.Should().Be(1);
            vm.DatasourceOptions[vm.SelectedDatasourceIndex].Should().Be("TVmaze");
            changes.Should().ContainInOrder(
                nameof(vm.DatasourceOptions),
                nameof(vm.SelectedDatasourceIndex));

            vm.SelectedDatasourceIndex = 0;
            changes.Clear();
            omdbConfigured = false;
            liveConfiguration.Raise(
                candidate => candidate.ConfigurationApplied += null,
                EventArgs.Empty);
            context.RunPending();

            vm.DatasourceOptions.Should().Equal("TVmaze");
            vm.SelectedDatasourceIndex.Should().Be(0);
            vm.DatasourceOptions[vm.SelectedDatasourceIndex].Should().Be("TVmaze");
            changes.Should().Equal(nameof(vm.DatasourceOptions));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    [Fact]
    public void LiveConfiguration_DetachUnsubscribesAndReattachSubscribesOnce()
    {
        var liveConfiguration = new Mock<ILiveProviderConfiguration>();
        liveConfiguration
            .SetupGet(candidate => candidate.Current)
            .Returns(new ProviderConfiguration(
                new ApiConfiguration(),
                new ApiKeySettings()));
        var vm = new EpisodesPanelViewModel(
            [],
            liveConfiguration.Object,
            null,
            NullLogger<EpisodesPanelViewModel>.Instance);

        liveConfiguration.VerifyAdd(
            candidate => candidate.ConfigurationApplied += It.IsAny<EventHandler>(),
            Times.Once);

        vm.DetachFromLiveConfiguration();
        vm.DetachFromLiveConfiguration();

        liveConfiguration.VerifyRemove(
            candidate => candidate.ConfigurationApplied -= It.IsAny<EventHandler>(),
            Times.Once);
        liveConfiguration.Invocations.Clear();

        vm.AttachToLiveConfiguration();
        vm.AttachToLiveConfiguration();

        liveConfiguration.VerifyAdd(
            candidate => candidate.ConfigurationApplied += It.IsAny<EventHandler>(),
            Times.Once);
    }

    [Fact]
    public async Task ProductionFactory_TvMazeWithoutCredentials_IsAvailable()
    {
        var tvMaze = CreateProvider("tvmaze", "TVmaze");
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
        var tvMaze = CreateProvider("tvmaze", "TVmaze");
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
        var provider = CreateProvider("tmdb", "TMDB");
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
        vm.Candidates.Should().HaveCount(2);
        vm.StatusMessage.Should().Contain("Select a series");
        provider.Verify(
            candidate => candidate.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task FindAsync_SeveranceCandidates_UsesOnlyProviderSuppliedMetadata()
    {
        var provider = CreateProvider("tmdb", "TMDB");
        var severance = new SearchResult("Severance", 101);
        var severancePay = new SearchResult("Severance: The Pay", 202);
        provider
            .Setup(candidate => candidate.SearchAsync(
                "Severance",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([severance, severancePay]);
        provider
            .Setup(candidate => candidate.GetSeriesInfoAsync(
                severance,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "Severance",
                "101",
                null,
                "Apple TV+",
                "Returning Series",
                null,
                null,
                [],
                StartDate: new SimpleDate(2022, 2, 18),
                Country: "US",
                EpisodeCount: 19));
        provider
            .Setup(candidate => candidate.GetSeriesInfoAsync(
                severancePay,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "Severance: The Pay",
                "202",
                null,
                null,
                null,
                null,
                null,
                []));
        using var services = CreateServices([provider.Object], tmdbKey: "tmdb-key");
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        vm.SearchQuery = "Severance";

        await vm.FindCommand.ExecuteAsync(null);

        vm.Candidates.Should().HaveCount(2);
        vm.Candidates[0].MetadataSummary.Should()
            .Be("2022 | Apple TV+ | US | Returning Series | 19 episode(s)");
        vm.Candidates[1].MetadataSummary.Should().BeEmpty();
        vm.Candidates[1].AutomationName.Should().Be(
            "Load episodes for Severance: The Pay");
    }

    [Fact]
    public async Task SelectSeriesAsync_LoadsOnlyChosenCandidateAndGroupsEpisodes()
    {
        var provider = CreateProvider("tmdb", "TMDB");
        var first = new SearchResult("Severance", 101);
        var second = new SearchResult("Severance UK", 202);
        provider
            .Setup(candidate => candidate.SearchAsync(
                "Severance",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([first, second]);
        provider
            .Setup(candidate => candidate.GetSeriesInfoAsync(
                first,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Series(first));
        provider
            .Setup(candidate => candidate.GetSeriesInfoAsync(
                second,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Series(second));
        provider
            .Setup(candidate => candidate.GetEpisodesAsync(
                second,
                SortOrder.Airdate,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new Episode(
                    "Severance UK",
                    2,
                    1,
                    "Return",
                    AirDate: new SimpleDate(2025, 1, 17)),
                new Episode("Severance UK", 1, 1, "Pilot"),
                new Episode("Severance UK", 1, 2, "Half Loop")
            ]);
        using var services = CreateServices([provider.Object], tmdbKey: "tmdb-key");
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        vm.SearchQuery = "Severance";
        await vm.FindCommand.ExecuteAsync(null);
        var chosen = vm.Candidates[1];

        await vm.SelectSeriesCommand.ExecuteAsync(chosen);

        vm.Candidates.Should().BeEmpty();
        vm.Episodes.Should().HaveCount(3);
        vm.EpisodeGroups.Select(group => group.Title)
            .Should().Equal("Season 1", "Season 2");
        vm.EpisodeGroups[0].Episodes.Select(item => item.Code)
            .Should().Equal("S01E01", "S01E02");
        vm.EpisodeGroups[1].Episodes[0].AirDateText.Should().Be("2025-01-17");
        provider.Verify(
            candidate => candidate.GetEpisodesAsync(
                first,
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task FindAsync_StaleSearch_DoesNotReplaceNewerResults()
    {
        var provider = CreateProvider("tmdb", "TMDB");
        var oldCompletion =
            new TaskCompletionSource<IReadOnlyList<SearchResult>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var oldResult = new SearchResult("Old", 1);
        var currentResult = new SearchResult("Current", 2);
        provider
            .Setup(candidate => candidate.SearchAsync(
                "Old",
                It.IsAny<CancellationToken>()))
            .Returns(oldCompletion.Task);
        provider
            .Setup(candidate => candidate.SearchAsync(
                "Current",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([currentResult]);
        provider
            .Setup(candidate => candidate.GetEpisodesAsync(
                currentResult,
                SortOrder.Airdate,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([Episode("Current", 1, 1)]);
        using var services = CreateServices([provider.Object], tmdbKey: "tmdb-key");
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        vm.SearchQuery = "Old";
        var oldSearch = vm.FindCommand.ExecuteAsync(null);
        vm.SearchQuery = "Current";

        await vm.FindCommand.ExecuteAsync(null);
        oldCompletion.SetResult([oldResult]);
        await oldSearch;

        vm.Episodes.Should().ContainSingle()
            .Which.SeriesName.Should().Be("Current");
        provider.Verify(
            candidate => candidate.GetEpisodesAsync(
                oldResult,
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task FindAsync_SelectedSeason_PopulatesOnlyMatchingGroup()
    {
        var provider = CreateProvider("tmdb", "TMDB");
        provider
            .Setup(candidate => candidate.GetEpisodesAsync(
                It.Is<SearchResult>(result => result.Name == "Dune"),
                SortOrder.DvdOrder,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                Episode("Dune", 0, 1),
                Episode("Dune", 1, 1),
                Episode("Dune", 2, 1)
            ]);
        using var services = CreateServices(
            [provider.Object],
            tmdbKey: "tmdb-key");
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        vm.SearchQuery = "Dune";
        vm.SelectedSeasonIndex = 2;
        vm.SelectedOrderIndex = (int)SortOrder.DvdOrder;

        await vm.FindCommand.ExecuteAsync(null);

        vm.Episodes.Should().ContainSingle()
            .Which.Season.Should().Be(2);
        vm.EpisodeGroups.Should().ContainSingle()
            .Which.Title.Should().Be("Season 2");
    }

    [Fact]
    public void CopyAndHandoff_UseFormattedMetadataAndOnlyExistingFiles()
    {
        var vm = new TestEpisodesPanelViewModel();
        vm.Populate(
            new Episode(
                "Severance",
                1,
                1,
                "Good News About Hell",
                AirDate: new SimpleDate(2022, 2, 18)));
        var existing = Path.GetTempFileName();
        try
        {
            vm.SetLoadedFilesProvider(() =>
                [existing, Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mkv")]);
            EpisodesRenameHandoffEventArgs? handoff = null;
            vm.RenameHandoffRequested += (_, args) => handoff = args;

            vm.CopyEpisodeListCommand.Execute(null);
            vm.EpisodeGroups[0].Episodes[0].IsSelected = true;
            vm.SendToRenameCommand.Execute(null);

            vm.CopiedText.Should().Be(
                "Season 1" + Environment.NewLine +
                "S01E01 - Good News About Hell - 2022-02-18");
            handoff.Should().NotBeNull();
            handoff!.LoadedFiles.Should().Equal(existing);
            handoff.ProviderName.Should().Be("TVmaze");
            handoff.Series.Id.Should().Be(42);
            handoff.SeriesInfo.Name.Should().Be("Severance");
            handoff.Episodes.Should().ContainSingle();
        }
        finally
        {
            File.Delete(existing);
        }
    }

    [Fact]
    public async Task SelectSeriesAsync_ChangingCandidate_ChangesHandoffIdentity()
    {
        var provider = CreateProvider("tvdb", "TheTVDB");
        var severance = new SearchResult("Severance", 101);
        var severanceUk = new SearchResult("Severance UK", 202);
        provider
            .Setup(candidate => candidate.SearchAsync(
                "Severance",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([severance, severanceUk]);
        provider
            .Setup(candidate => candidate.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((SearchResult result, CancellationToken _) => Series(result));
        provider
            .Setup(candidate => candidate.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                SortOrder.Airdate,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((SearchResult result, SortOrder _, CancellationToken _) =>
                [Episode(result.Name, 1, 1)]);
        using var services = CreateServices(
            [provider.Object],
            tvdbKey: "tvdb-key");
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();
        var existing = Path.GetTempFileName();
        try
        {
            vm.SearchQuery = "Severance";
            vm.SetLoadedFilesProvider(() => [existing]);
            var identities = new List<(string Provider, int SeriesId)>();
            vm.RenameHandoffRequested += (_, args) =>
                identities.Add((args.ProviderName, args.Series.Id));

            await vm.FindCommand.ExecuteAsync(null);
            await vm.SelectSeriesCommand.ExecuteAsync(vm.Candidates[0]);
            vm.EpisodeGroups[0].Episodes[0].IsSelected = true;
            vm.SendToRenameCommand.Execute(null);
            await vm.FindCommand.ExecuteAsync(null);
            await vm.SelectSeriesCommand.ExecuteAsync(vm.Candidates[1]);
            vm.EpisodeGroups[0].Episodes[0].IsSelected = true;
            vm.SendToRenameCommand.Execute(null);

            identities.Should().Equal(
                ("TheTVDB", 101),
                ("TheTVDB", 202));
        }
        finally
        {
            File.Delete(existing);
        }
    }

    [Fact]
    public void TvMazeSelection_DisablesLanguageAndTooltipThenRestoresForCapableProvider()
    {
        var tvMaze = CreateProvider("tvmaze", "TVmaze");
        tvMaze.As<IConfiguredMetadataProvider>()
            .SetupGet(provider => provider.IsConfigured)
            .Returns(true);
        tvMaze.As<IEpisodeProviderCapabilities>()
            .SetupGet(provider => provider.SupportsLocalizedEpisodeTitles)
            .Returns(false);
        var tmdb = CreateProvider("tmdb", "TMDB");
        using var services = CreateServices(
            [tvMaze.Object, tmdb.Object],
            tmdbKey: "tmdb-key");
        var vm = services.GetRequiredService<EpisodesPanelViewModel>();

        vm.SelectedDatasourceIndex = 0;
        vm.IsLanguageSelectionEnabled.Should().BeFalse();
        vm.LanguageSelectionTooltip.Should().Contain("TVmaze");

        vm.SelectedDatasourceIndex = 1;
        vm.IsLanguageSelectionEnabled.Should().BeTrue();
        vm.LanguageSelectionTooltip.Should().BeEmpty();
    }

    [Fact]
    public void SendToRename_SelectedEpisodes_AreDeterministicAndExcludeUnselectedRows()
    {
        var vm = new TestEpisodesPanelViewModel();
        vm.Populate(new Episode("Show", 2, 2, "Second season"));
        vm.Populate(new Episode("Show", 1, 2, "Second episode"));
        vm.Populate(new Episode("Show", 1, 1, "Pilot"));
        var existing = Path.GetTempFileName();
        try
        {
            vm.SetLoadedFilesProvider(() => [existing]);
            var episodeItems = vm.EpisodeGroups
                .SelectMany(group => group.Episodes)
                .ToArray();
            episodeItems[2].IsSelected = true;
            episodeItems[0].IsSelected = true;
            EpisodesRenameHandoffEventArgs? handoff = null;
            vm.RenameHandoffRequested += (_, args) => handoff = args;

            vm.SendToRenameCommand.Execute(null);

            handoff.Should().NotBeNull();
            handoff!.Episodes.Select(episode => $"{episode.Season}:{episode.EpisodeNumber}")
                .Should().Equal("2:2", "1:1");
        }
        finally
        {
            File.Delete(existing);
        }
    }

    [Fact]
    public async Task FindAsync_ConfiguredAniDbId_UsesIdLookupWithoutTitleSearch()
    {
        var aniDb = new Mock<IAniDbProvider>(MockBehavior.Strict);
        aniDb.SetupGet(provider => provider.Name).Returns("AniDB");
        aniDb.As<IProviderIdentity>()
            .SetupGet(provider => provider.ProviderId)
            .Returns("anidb");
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
        aniDb.As<IProviderIdentity>()
            .SetupGet(provider => provider.ProviderId)
            .Returns("anidb");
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

    private static Mock<IEpisodeProvider> CreateProvider(
        string providerId,
        string name)
    {
        var provider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns(name);
        provider.As<IProviderIdentity>()
            .SetupGet(candidate => candidate.ProviderId)
            .Returns(providerId);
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
        var liveConfiguration = new TestLiveProviderConfiguration(configuration);
        var services = new ServiceCollection();
        foreach (var provider in providers)
            services.AddSingleton(provider);
        services.AddSingleton<ILiveProviderConfiguration>(liveConfiguration);
        services.AddSingleton(new AniDbConfiguration { ClientName = aniDbClientName });
        services.AddSingleton<ILogger<EpisodesPanelViewModel>>(
            NullLogger<EpisodesPanelViewModel>.Instance);
        services.AddTransient<EpisodesPanelViewModel>(EpisodesPanelViewModel.Create);
        return services.BuildServiceProvider();
    }

    private static Episode Episode(string series, int season, int episode) =>
        new(series, season, episode, "Episode");

    private static SeriesInfo Series(SearchResult result) =>
        new(
            result.Name,
            result.Id.ToString(),
            null,
            null,
            null,
            null,
            null,
            []);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ResolveAndDetach(IServiceProvider services)
    {
        var viewModel = services.GetRequiredService<EpisodesPanelViewModel>();
        viewModel.DetachFromLiveConfiguration();
        return new WeakReference(viewModel);
    }

    private sealed class TestLiveProviderConfiguration(
        ProviderConfiguration current) : ILiveProviderConfiguration
    {
        public event EventHandler? ConfigurationApplied;

        public ProviderConfiguration Current { get; } = current;

        public void Apply(AppSettings settings) =>
            ConfigurationApplied?.Invoke(this, EventArgs.Empty);
    }

    private sealed class TestEpisodesPanelViewModel : EpisodesPanelViewModel
    {
        public string? CopiedText { get; private set; }

        public void Populate(Episode episode)
        {
            Episodes.Add(episode);
            EpisodeGroups.Add(new EpisodeSeasonGroup(
                $"Season {episode.Season}",
                [new EpisodeListItem(episode)]));
            SetSelectedSeriesContext(
                "TVmaze",
                new SearchResult(episode.SeriesName, 42),
                new SeriesInfo(
                    episode.SeriesName,
                    "42",
                    null,
                    null,
                    null,
                    null,
                    null,
                    []));
        }

        internal override void CopyTextToClipboard(string text) =>
            CopiedText = text;
    }

    private sealed class RecordingSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _pending = new();

        public int PendingCount => _pending.Count;

        public override void Post(SendOrPostCallback d, object? state) =>
            _pending.Enqueue((d, state));

        public void RunPending()
        {
            while (_pending.TryDequeue(out var item))
                item.Callback(item.State);
        }
    }
}
