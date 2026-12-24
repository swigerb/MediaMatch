using System.Collections.Specialized;
using System.Net;
using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.App.Dialogs;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using MediaMatch.Infrastructure.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class MatchSelectionViewModelTests
{
    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.OK)]
    [InlineData(true, HttpStatusCode.TooManyRequests)]
    [InlineData(false, HttpStatusCode.TooManyRequests)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    public async Task ManualSearch_ProductionProviderAdapters_DistinguishFailure(
        bool tv,
        HttpStatusCode code)
    {
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handler.Protected().Setup<Task<HttpResponseMessage>>(
            "SendAsync",
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(code)
            {
                Content = new StringContent(tv ? "[]" : "{\"search\":[]}")
            });
        using var client = new HttpClient(handler.Object, disposeHandler: false);
        var diagnostics = new ProviderFailureDiagnostics();
        var providerId = tv ? "tvmaze" : "wikidata";
        var http = new MediaMatchHttpClient(
            client,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0,
            failureDiagnostics: diagnostics,
            providerName: providerId);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(memory);
        var config = new ApiConfiguration();
        var legacyEpisode = tv
            ? new TvMazeEpisodeProvider(
                http,
                cache,
                config,
                NullLogger<TvMazeEpisodeProvider>.Instance)
            : null;
        var legacyMovie = tv
            ? null
            : new WikidataMovieProvider(http, cache, config);
        IMediaMetadataProvider adapter = legacyEpisode is not null
            ? new LegacyMediaMetadataProviderAdapter(
                "tvmaze",
                "TVmaze",
                null,
                legacyEpisode,
                ProviderAuthMode.Keyless)
            : legacyMovie!;
        var registry = new MediaProviderRegistry([adapter]);
        var pipeline = new MatchingPipeline(
            legacyEpisode is null ? [] : [legacyEpisode],
            legacyMovie is null ? [] : [legacyMovie],
            providerRegistry: registry,
            failureDiagnostics: diagnostics);
        var file = tv ? "Barry.S04E01.mkv" : "Movie.2020.mkv";
        var vm = new MatchSelectionViewModel();
        vm.LoadSuggestions(file, [], tv ? MediaType.TvSeries : MediaType.Movie);
        vm.ConfigureManualSearch((_, query, token) =>
            pipeline.SearchByTitleAsync(file, query, token));
        vm.ManualSearchQuery = tv ? "Barry" : "Movie";

        var result = await vm.SearchAsync();

        handler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
        vm.SearchStatus.Should().StartWith(
            code == HttpStatusCode.OK ? "No matches found" : "Search failed");
        result.Should().Be(code == HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ManualSearch_ProductionAuthenticatedProvider_DistinguishesEmptyAndAuthFailure(
        HttpStatusCode code)
    {
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handler.Protected().Setup<Task<HttpResponseMessage>>(
            "SendAsync",
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(code)
            {
                Content = new StringContent("{\"results\":[]}")
            });
        using var client = new HttpClient(handler.Object, disposeHandler: false);
        var diagnostics = new ProviderFailureDiagnostics();
        var http = new MediaMatchHttpClient(
            client,
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0,
            failureDiagnostics: diagnostics,
            providerName: "tmdb");
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(memory);
        var config = new ApiConfiguration { TmdbApiKey = "test-key" };
        var tmdb = new TmdbMovieProvider(
            http,
            cache,
            config,
            NullLogger<TmdbMovieProvider>.Instance,
            failureDiagnostics: diagnostics);
        var registry = new MediaProviderRegistry(
        [
            new LegacyMediaMetadataProviderAdapter(
                "tmdb",
                "TMDb",
                tmdb,
                null,
                ProviderAuthMode.ApiKey)
        ]);
        var pipeline = new MatchingPipeline(
            [],
            [tmdb],
            providerRegistry: registry,
            failureDiagnostics: diagnostics);
        var vm = new MatchSelectionViewModel();
        vm.LoadSuggestions("Movie.2020.mkv", [], MediaType.Movie);
        vm.ConfigureManualSearch((_, query, token) =>
            pipeline.SearchByTitleAsync("Movie.2020.mkv", query, token));
        vm.ManualSearchQuery = "Movie";

        var result = await vm.SearchAsync();

        handler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
        vm.SearchStatus.Should().StartWith(
            code == HttpStatusCode.OK ? "No matches found" : "Search failed");
        result.Should().Be(code == HttpStatusCode.OK);
    }

    [Fact]
    public void ConsoleCandidatePresentation_IncludesEveryDifferentiatingField()
    {
        var identity = new MatchIdentity(
            MediaType.TvSeries,
            "The Office",
            2005,
            1,
            1,
            "Pilot",
            "TVmaze",
            "526",
            Network: "NBC",
            Country: "US",
            PosterUrl: "https://example.test/office.jpg",
            PremiereYear: 2005,
            Status: "Ended",
            ProviderKey: "tvmaze");

        var option = CommandCandidatePresentation.Create(0, identity);

        option.Detail.Should()
            .Contain("2005")
            .And.Contain("NBC")
            .And.Contain("US")
            .And.Contain("Ended")
            .And.Contain("Pilot");
        option.PosterUrl.Should().Be("https://example.test/office.jpg");
        option.AccessibleName.Should().ContainAll("The Office", "Pilot", "TVmaze");
    }

    [Fact]
    public async Task ManualSearch_ResultsExposeStatusEpisodeAndPoster()
    {
        var sut = new MatchSelectionViewModel();
        sut.LoadSuggestions("The.Office.mkv", [], MediaType.TvSeries);
        sut.ConfigureManualSearch((_, _, _) => Task.FromResult<IReadOnlyList<MatchIdentity>>(
            [
                new MatchIdentity(
                    MediaType.TvSeries,
                    "The Office",
                    2005,
                    1,
                    1,
                    "Pilot",
                    "TVmaze",
                    "526",
                    Network: "NBC",
                    Country: "US",
                    PosterUrl: "https://example.test/office.jpg",
                    Status: "Ended",
                    ProviderKey: "tvmaze")
            ]));
        sut.ManualSearchQuery = "The Office";

        var applied = await sut.SearchAsync();

        applied.Should().BeTrue();
        var result = sut.Suggestions.Should().ContainSingle().Which;
        result.DetailsText.Should().ContainAll("2005", "NBC", "US", "Ended");
        result.EpisodeTitle.Should().Be("Pilot");
        result.HasArtwork.Should().BeTrue();
        result.AccessibleName.Should().ContainAll("Pilot", "Ended", "TVmaze ID 526");
        sut.SearchStatus.Should().Contain("Found 1 match");
    }

    [Fact]
    public void SelectCandidate_RankedResultWithDisplayLabel_UsesConfiguredProviderKey()
    {
        var vm = new MatchSelectionViewModel();
        var candidate = new MatchSuggestion("The Movie Database", 0.9, "Clockwork Vale", 2024,
            null, "42", ProviderKey: "tmdb");
        vm.LoadSuggestions("Clockwork.Vale.mkv", [candidate], MediaType.Movie,
            new Dictionary<MediaType, IReadOnlyList<string>> { [MediaType.Movie] = ["TMDb", "Wikidata"] });
        vm.SelectedProviderName.Should().Be("TMDb");
        vm.SelectedProviderName = "Wikidata";
        vm.ProviderId = "Q83495";

        vm.SelectCandidate(candidate);

        vm.SelectedProviderName.Should().Be("TMDb");
        vm.TryCreateSelection(out var selection).Should().BeTrue();
        selection!.ProviderName.Should().Be("tmdb");
        selection.ProviderId.Should().Be("42");
    }

    [Fact]
    public async Task ManualSearch_LocalImdbResults_StaySelectableOutsideOverrideProviderList()
    {
        var films = new[]
        {
            new LocalImdbTitle("tt9002018", "movie", "Clockwork Vale", "Clockwork Vale", 2018, 110),
            new LocalImdbTitle("tt9002024", "movie", "Clockwork Vale", "Clockwork Vale", 2024, 110)
        };
        var index = new Mock<ILocalImdbIndexService>(MockBehavior.Strict);
        index.SetupGet(service => service.IsInstalled).Returns(true);
        index.Setup(service => service.SearchAsync("Clockwork Vale", null, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(films);
        foreach (var film in films)
            index.Setup(service => service.LookupAsync(film.ImdbId, It.IsAny<CancellationToken>())).ReturnsAsync(film);
        var pipeline = CreateLocalImdbPipeline(index.Object);
        var preview = new RenamePreviewService(pipeline, new ScribanExpressionEngine());
        var vm = new MatchSelectionViewModel();
        vm.LoadSuggestions("Clockwork.Vale.mkv", [], MediaType.Movie,
            new Dictionary<MediaType, IReadOnlyList<string>> { [MediaType.Movie] = ["wikidata"] });
        vm.ConfigureManualSearch(pipeline.SearchByTitleAsync);
        var primaryEnabled = false;
        vm.PropertyChanged += (_, args) =>
        {
            // The two-way ComboBox cannot retain a SelectedItem outside ItemsSource.
            if (args.PropertyName == nameof(vm.SelectedProviderName) &&
                vm.SelectedProviderName is { } name && !vm.ProviderNames.Contains(name))
                vm.SelectedProviderName = null;
            if (args.PropertyName == nameof(vm.CanUsePrimaryButton))
                primaryEnabled = vm.CanUsePrimaryButton;
        };
        vm.ManualSearchQuery = "Clockwork Vale";
        (await vm.SearchAsync()).Should().BeTrue();
        primaryEnabled.Should().BeFalse();

        foreach (var film in films.Reverse())
        {
            var card = vm.Suggestions.Single(item => item.Suggestion.Year == film.StartYear);
            vm.SelectCandidate(card.Suggestion);

            primaryEnabled.Should().BeTrue();
            vm.TryCreateSelection(out var selected).Should().BeTrue();
            var result = await preview.PreviewSelectedAsync(
                vm.FileName, selected!, "{n} ({y})", Path.GetTempPath());
            result.Success.Should().BeTrue(string.Join("; ", result.Warnings));
            Path.GetFileName(result.NewPath).Should().Be($"Clockwork Vale ({film.StartYear}).mkv");
            result.Identity!.ProviderKey.Should().Be("imdb-local");
            result.Identity.ProviderId.Should().Be(film.ImdbId);
            result.Identity.ExternalIds!.ImdbId.Should().Be(film.ImdbId);
            index.Verify(service => service.LookupAsync(film.ImdbId, It.IsAny<CancellationToken>()), Times.Once);
        }
        index.Verify(service => service.SearchAsync("Clockwork Vale", null, 10, It.IsAny<CancellationToken>()), Times.Once);

        vm.SelectedProviderName = "wikidata";
        vm.ProviderId = "Q83495";
        vm.SelectedMatch.Should().BeNull();
        vm.TryCreateSelection(out var exact).Should().BeTrue();
        exact!.ProviderName.Should().Be("wikidata");
        exact.ProviderId.Should().Be("Q83495");
    }

    [Theory]
    [InlineData("tt9002018", "movie")]
    [InlineData("tt9002024", "tvSeries")]
    public async Task ProcessAsync_LocalImdbReturnsDifferentMovieOrSeries_RejectsSubstitution(
        string returnedId, string type)
    {
        var index = new Mock<ILocalImdbIndexService>(MockBehavior.Strict);
        index.SetupGet(service => service.IsInstalled).Returns(true);
        index.Setup(service => service.LookupAsync("tt9002024", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LocalImdbTitle(returnedId, type, "Clockwork Vale", "Clockwork Vale", 2018, 110));
        var pipeline = CreateLocalImdbPipeline(index.Object);
        var selection = new MatchSelection("imdb-local", "tt9002024", mediaType: MediaType.Movie);

        var result = await pipeline.ProcessAsync("Clockwork.Vale.mkv", selection);

        result.IsMatch.Should().BeFalse();
        index.Verify(service => service.LookupAsync("tt9002024", It.IsAny<CancellationToken>()), Times.Once);
    }

    private static MatchingPipeline CreateLocalImdbPipeline(ILocalImdbIndexService index)
    {
        var settings = new ProviderConfiguration(new(), new(), new() { Enabled = true, IncludeTv = true });
        var provider = new LocalImdbMetadataProvider(index,
            Mock.Of<ILiveProviderConfiguration>(configuration => configuration.Current == settings));
        return new MatchingPipeline([], [], providerRegistry: new MediaProviderRegistry([provider]));
    }

    [Fact]
    public async Task ManualSearch_QueryEditDuringUncancellableRequest_InvalidatesOldResultWithoutNewInvocation()
    {
        var oldSearchResult = new TaskCompletionSource<IReadOnlyList<MatchIdentity>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var invocationCount = 0;
        var oldSearchToken = CancellationToken.None;
        var sut = new MatchSelectionViewModel();
        sut.LoadSuggestions("source.mkv", [], MediaType.Movie);
        sut.ConfigureManualSearch((_, query, token) =>
        {
            if (++invocationCount == 1)
            {
                oldSearchToken = token;
                return oldSearchResult.Task;
            }

            return Task.FromResult<IReadOnlyList<MatchIdentity>>(
                [
                    new MatchIdentity(
                        MediaType.Movie,
                        "Replacement Result",
                        2026,
                        null,
                        null,
                        null,
                        "TMDb",
                        "2",
                        ProviderKey: "tmdb")
                ]);
        });
        sut.ManualSearchQuery = "old";
        var oldSearch = sut.SearchAsync();

        sut.ManualSearchQuery = "replacement";

        var registerCanceledSearchToken = () =>
        {
            using var registration = oldSearchToken.Register(static () => { });
        };
        registerCanceledSearchToken.Should().NotThrow(
            "the superseded provider may still own and observe its cancellation token");
        sut.CanSearch.Should().BeTrue(
            "editing the box must re-enable the UI-reachable search action");
        (await sut.SearchAsync()).Should().BeTrue();
        oldSearchResult.SetResult(
        [
            new MatchIdentity(
                MediaType.Movie,
                "Obsolete Result",
                2020,
                null,
                null,
                null,
                "TMDb",
                "1",
                ProviderKey: "tmdb")
        ]);
        (await oldSearch).Should().BeFalse();
        invocationCount.Should().Be(2);
        sut.Suggestions.Should().ContainSingle()
            .Which.Title.Should().Be("Replacement Result");
        sut.SelectedMatch.Should().BeNull();
        sut.SearchStatus.Should().Be("Found 1 match(es) for \"replacement\".");
    }

    [Fact]
    public async Task ManualSearch_ObsoleteQueryCannotReplaceNewerResults()
    {
        var first = new TaskCompletionSource<IReadOnlyList<MatchIdentity>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var sut = new MatchSelectionViewModel();
        sut.LoadSuggestions("source.mkv", [], MediaType.Movie);
        sut.ConfigureManualSearch((_, query, _) =>
            query == "old"
                ? first.Task
                : Task.FromResult<IReadOnlyList<MatchIdentity>>(
                    [
                        new MatchIdentity(
                            MediaType.Movie,
                            "New Result",
                            2026,
                            null,
                            null,
                            null,
                            "TMDb",
                            "2",
                            ProviderKey: "tmdb")
                    ]));
        sut.ManualSearchQuery = "old";
        var oldSearch = sut.SearchAsync();
        sut.ManualSearchQuery = "new";
        var newSearchApplied = await sut.SearchAsync();

        first.SetResult(
        [
            new MatchIdentity(
                MediaType.Movie,
                "Old Result",
                2020,
                null,
                null,
                null,
                "TMDb",
                "1",
                ProviderKey: "tmdb")
        ]);
        var oldSearchApplied = await oldSearch;

        newSearchApplied.Should().BeTrue();
        oldSearchApplied.Should().BeFalse();
        sut.Suggestions.Should().ContainSingle()
            .Which.Title.Should().Be("New Result");
        sut.SearchStatus.Should().Contain("Found 1 match");
    }

    [Fact]
    public void ManualSearchQuery_Typing_KeepsRankedCandidatesAndSelection()
    {
        var candidate = new MatchSuggestion("TMDb", 0.9, "Ranked Result", 2020, null, "1");
        var sut = new MatchSelectionViewModel();
        sut.LoadSuggestions("source.mkv", [candidate], MediaType.Movie);
        sut.ConfigureManualSearch((_, _, _) =>
            Task.FromResult<IReadOnlyList<MatchIdentity>>([]));
        sut.SelectCandidate(candidate);

        sut.ManualSearchQuery = "r";
        sut.ManualSearchQuery = "ra";

        sut.Suggestions.Should().ContainSingle()
            .Which.Title.Should().Be("Ranked Result");
        sut.SelectedMatch.Should().Be(candidate);
        sut.CanUsePrimaryButton.Should().BeTrue();
        sut.CanSearch.Should().BeTrue();
    }

    [Fact]
    public async Task ManualSearch_NoMatchesReportsAVisibleFallback()
    {
        var sut = new MatchSelectionViewModel();
        sut.LoadSuggestions("source.mkv", [], MediaType.Movie);
        sut.ConfigureManualSearch((_, _, _) =>
            Task.FromResult<IReadOnlyList<MatchIdentity>>([]));
        sut.ManualSearchQuery = "missing";

        var applied = await sut.SearchAsync();

        applied.Should().BeTrue();
        sut.Suggestions.Should().BeEmpty();
        sut.SearchStatus.Should().Be("No matches found for \"missing\".");
    }

    [Fact]
    public void SuggestionName_SameTitleAndScore_AnnouncesDistinctSeriesAndEpisode()
    {
        var pilot = new MatchSuggestionItem(new("TVmaze", 0.95, "The Office", 2005, "Pilot", "526"));
        var other = new MatchSuggestionItem(new("TVmaze", 0.95, "The Office", null, null, "99"));

        pilot.ToString().Should().Be("The Office (2005), TVmaze #526, Pilot");
        other.ToString().Should().Be("The Office, TVmaze #99");
    }

    [Fact]
    public void SuggestionArtwork_FailedDecodeExposesFallbackState()
    {
        var item = new MatchSuggestionItem(new(
            "TVmaze",
            0.95,
            "The Office",
            2005,
            null,
            "526",
            PosterUrl: "https://example.test/missing.jpg"));

        item.HasArtwork.Should().BeTrue();
        item.MarkArtworkFailed();

        item.HasArtwork.Should().BeFalse();
        item.ArtworkUri.Should().NotBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-id")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    public void TryCreateSelection_InvalidProviderId_ReturnsAccessibleValidation(
        string providerId)
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.SelectedProviderName = "TMDb";
        sut.ProviderId = providerId;

        var valid = sut.TryCreateSelection(out var selection);

        valid.Should().BeFalse();
        selection.Should().BeNull();
        sut.ValidationMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("q83495")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Q0")]
    [InlineData("Q083495")]
    [InlineData("Q01")]
    [InlineData("83495")]
    [InlineData("tt0133093")]
    [InlineData("Q８３４９５")]
    [InlineData("Q８3495")]
    public void TryCreateSelection_InvalidWikidataQid_ReturnsProviderSpecificValidation(
        string providerId)
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.SelectedProviderName = "Wikidata";
        sut.ProviderId = providerId;

        sut.TryCreateSelection(out var selection).Should().BeFalse();

        selection.Should().BeNull();
        sut.ValidationMessage.Should().Contain("Wikidata QID");
        sut.ValidationMessage.Should().Contain("Q83495");
    }

    [Fact]
    public void TryCreateSelection_CanonicalWikidataQid_PreservesRawSourceIdentity()
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.SelectedProviderName = "Wikidata";
        sut.ProviderId = " Q83495 ";

        sut.TryCreateSelection(out var selection).Should().BeTrue();

        selection.Should().NotBeNull();
        selection!.ProviderName.Should().Be("Wikidata");
        selection.ProviderId.Should().Be("Q83495");
        selection.MediaType.Should().Be(MediaType.Movie);
    }

    [Fact]
    public void TryCreateSelection_CanonicalOmdbImdbId_PreservesRawSeriesIdentity()
    {
        var sut = CreateProviderIdViewModel(MediaType.TvSeries);
        sut.SelectedProviderName = "omdb";
        sut.ProviderId = " tt0903747 ";

        sut.TryCreateSelection(out var selection).Should().BeTrue();

        selection.Should().NotBeNull();
        selection!.ProviderName.Should().Be("omdb");
        selection.ProviderId.Should().Be("tt0903747");
        selection.MediaType.Should().Be(MediaType.TvSeries);
        sut.UsesOmdbImdbId.Should().BeTrue();
        sut.UsesStringProviderId.Should().BeTrue();
    }

    [Theory]
    [InlineData("1")]
    [InlineData("TT0903747")]
    [InlineData("tt123")]
    [InlineData("tt090374x")]
    public void TryCreateSelection_InvalidOmdbImdbId_ReturnsProviderSpecificValidation(
        string providerId)
    {
        var sut = CreateProviderIdViewModel(MediaType.TvSeries);
        sut.SelectedProviderName = "omdb";
        sut.ProviderId = providerId;

        sut.TryCreateSelection(out var selection).Should().BeFalse();

        selection.Should().BeNull();
        sut.ValidationMessage.Should().Contain("IMDb title ID");
        sut.ValidationMessage.Should().Contain("tt0903747");
    }

    [Fact]
    public void SelectedProvider_ChangesAccessibleInputGuidance()
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);

        sut.SelectedProviderName = "Wikidata";
        sut.ProviderIdPlaceholder.Should().Be("Example: Q83495");
        sut.ProviderIdAccessibleName.Should().Be("Provider ID (Wikidata QID)");
        sut.ProviderIdLocationHelp.Should().Contain("canonical Wikidata QID");

        sut.SelectedProviderName = "TMDb";
        sut.ProviderIdPlaceholder.Should().Be("Example: 11538");
        sut.ProviderIdAccessibleName.Should().Be("Provider ID (positive whole number)");
        sut.ProviderIdLocationHelp.Should().Contain("positive whole-number ID");
    }

    [Fact]
    public void ValidationMessage_IsIncludedInAccessibleHelp()
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.SelectedProviderName = "Wikidata";
        sut.ProviderId = "Q0";

        sut.TryCreateSelection(out _).Should().BeFalse();

        sut.ProviderIdAccessibleHelp.Should().Contain(sut.ValidationMessage);
        sut.ProviderIdAccessibleHelp.Should().Contain(sut.ProviderIdLocationHelp);
    }

    [Fact]
    public void SelectedProvider_ChangesNotifyInputScopeBindingBothDirections()
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        var changedProperties = new List<string>();
        sut.PropertyChanged += (_, args) =>
        {
            if (!string.IsNullOrEmpty(args.PropertyName))
                changedProperties.Add(args.PropertyName);
        };

        sut.SelectedProviderName = "Wikidata";
        sut.UsesWikidataQid.Should().BeTrue();
        sut.SelectedProviderName = "TMDb";
        sut.UsesWikidataQid.Should().BeFalse();
        sut.SelectedProviderName = "Wikidata";
        sut.UsesWikidataQid.Should().BeTrue();

        changedProperties.Count(propertyName =>
            propertyName == "UsesWikidataQid").Should().BeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public void SelectedProvider_ChangesInvalidatePriorSelectionAndError()
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.SelectedProviderName = "Wikidata";
        sut.ProviderId = "Q83495";
        sut.TryCreateSelection(out var selection).Should().BeTrue();
        sut.SelectedSelection.Should().BeSameAs(selection);

        sut.ValidationMessage = "old validation";
        sut.SelectedProviderName = "TMDb";

        sut.SelectedSelection.Should().BeNull();
        sut.ValidationMessage.Should().BeEmpty();
        sut.ProviderIdPlaceholder.Should().Be("Example: 11538");
        sut.ProviderIdAccessibleName.Should().Be("Provider ID (positive whole number)");

        sut.TryCreateSelection(out selection).Should().BeFalse();
        selection.Should().BeNull();
        sut.ValidationMessage.Should().Contain("positive whole-number");
    }

    [Fact]
    public void TryCreateSelection_UnknownMediaType_RequiresExplicitTypeAndDatasource()
    {
        var sut = CreateProviderIdViewModel(MediaType.Unknown);
        sut.ProviderId = "42";

        sut.TryCreateSelection(out _).Should().BeFalse();
        sut.ValidationMessage.Should().Contain("Movie or TV");

        sut.SelectedMediaTypeName = "TV";
        sut.SelectedProviderName = "TVDb";
        sut.TryCreateSelection(out var selection).Should().BeTrue();

        selection.Should().NotBeNull();
        selection!.ProviderName.Should().Be("TVDb");
        selection.ProviderId.Should().Be("42");
        selection.MediaType.Should().Be(MediaType.TvSeries);
    }

    [Fact]
    public void TryCreateSelection_ProviderOutsideMediaType_IsRejected()
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.ProviderId = "42";
        sut.SelectedProviderName = "TVDb";

        sut.TryCreateSelection(out var selection).Should().BeFalse();

        selection.Should().BeNull();
        sut.ValidationMessage.Should().Contain("datasource");
    }

    [Fact]
    public void TryCreateSelection_UnchangedProviders_DoNotResetBoundSelection()
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.SelectedProviderName = "TMDb";
        sut.ProviderId = "42";
        var collectionChangeCount = 0;
        sut.ProviderNames.CollectionChanged += (_, args) =>
        {
            collectionChangeCount++;
            if (args.Action == NotifyCollectionChangedAction.Reset)
                sut.SelectedProviderName = null;
        };

        sut.TryCreateSelection(out var selection).Should().BeTrue();

        collectionChangeCount.Should().Be(0);
        sut.SelectedProviderName.Should().Be("TMDb");
        selection.Should().NotBeNull();
    }

    [Fact]
    public void SelectedMediaType_UnavailableProvider_InvalidatesSelection()
    {
        var sut = CreateProviderIdViewModel(MediaType.Unknown);
        sut.SelectedMediaTypeIndex.Should().Be(-1);
        sut.SelectedMediaTypeIndex = 0;
        sut.SelectedMediaTypeName.Should().Be("Movie");
        sut.SelectedProviderName = "Wikidata";
        sut.ProviderId = "42";

        sut.SelectedMediaTypeIndex = 1;
        sut.SelectedMediaTypeName.Should().Be("TV");

        sut.SelectedProviderName.Should().BeNull();
        sut.ProviderNames.Should().NotContain("Wikidata");
        sut.TryCreateSelection(out var selection).Should().BeFalse();
        selection.Should().BeNull();
        sut.ValidationMessage.Should().Contain("datasource");
    }

    [Fact]
    public void SelectedMediaType_SharedProvider_PreservesSelectionAcrossCollectionReset()
    {
        var sut = CreateProviderIdViewModel(MediaType.Unknown);
        sut.SelectedMediaTypeName = "Movie";
        sut.SelectedProviderName = "TMDb";
        sut.ProviderId = "42";
        sut.ProviderNames.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
                sut.SelectedProviderName = null;
        };

        sut.SelectedMediaTypeName = "TV";

        sut.SelectedProviderName.Should().Be("TMDb");
        sut.TryCreateSelection(out var selection).Should().BeTrue();
        selection.Should().NotBeNull();
        selection!.ProviderName.Should().Be("TMDb");
        selection.MediaType.Should().Be(MediaType.TvSeries);
    }

    [Fact]
    public void LoadSuggestions_UnchangedProviders_PreserveSelectionWithoutReset()
    {
        var providers = new Dictionary<MediaType, IReadOnlyList<string>>
        {
            [MediaType.Movie] = ["TMDb", "Wikidata"],
            [MediaType.TvSeries] = ["TMDb", "TVDb"]
        };
        var sut = new MatchSelectionViewModel();
        sut.LoadSuggestions("first.mkv", [], MediaType.Movie, providers, true);
        sut.SelectedProviderName = "TMDb";
        var resetCount = 0;
        sut.ProviderNames.CollectionChanged += (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset)
                resetCount++;
        };

        sut.LoadSuggestions("second.mkv", [], MediaType.Movie, providers, true);

        resetCount.Should().Be(0);
        sut.SelectedProviderName.Should().Be("TMDb");
        sut.ProviderNames.Should().Equal("TMDb", "Wikidata");
    }

    [Fact]
    public void LoadSuggestions_EmptyProviders_NotifyReusedAvailabilityState()
    {
        var sut = new MatchSelectionViewModel();
        var candidate = new MatchSuggestion(
            "TMDb",
            0.9,
            "Source Movie",
            2024,
            null,
            "1");
        sut.LoadSuggestions(
            "first.mkv",
            [candidate],
            MediaType.Movie,
            new Dictionary<MediaType, IReadOnlyList<string>>(),
            providerIdOnly: false);
        sut.SelectCandidate(candidate);
        sut.CanUsePrimaryButton.Should().BeTrue();
        var changedProperties = new List<string>();
        sut.PropertyChanged += (_, args) =>
        {
            if (!string.IsNullOrEmpty(args.PropertyName))
                changedProperties.Add(args.PropertyName);
        };

        sut.LoadSuggestions(
            "second.mkv",
            [],
            MediaType.Movie,
            new Dictionary<MediaType, IReadOnlyList<string>>(),
            providerIdOnly: true);

        sut.CanUsePrimaryButton.Should().BeFalse();
        changedProperties.Should().Contain(nameof(sut.CanUsePrimaryButton));
    }

    [Theory]
    [InlineData("US", "NBC")]
    [InlineData("UK", "Channel 4")]
    [InlineData("AU", "ABC")]
    [InlineData("IN", "Disney+ Hotstar")]
    public void SuggestionDetails_OriginNetworkAndPremiere_FormatWithoutDuplicateLabels(
        string country,
        string network)
    {
        var item = new MatchSuggestionItem(new(
            "TVmaze",
            0.95,
            "The Office",
            2005,
            "S01E01 · Pilot",
            "526",
            network,
            country,
            "A documentary crew follows an office.",
            "https://example.test/office.jpg"));

        item.Title.Should().Be("The Office");
        item.DetailsText.Should().Be($"{country} · {network} · Premiered 2005");
        item.Description.Should().Contain("S01E01").And.Contain("documentary crew");
        item.HasArtwork.Should().BeTrue();
        item.AccessibleName.Should()
            .Contain(country)
            .And.Contain(network)
            .And.Contain("TVmaze ID 526");
    }

    [Fact]
    public void SuggestionDetails_TvMazeMarkup_DisplaysPlainTextForSightedAndScreenReaderUsers()
    {
        var item = new MatchSuggestionItem(new(
            "TVmaze", 0.95, "The Office", 2005, "Pilot", "526",
            Synopsis: "<p>A <b>documentary</b> &amp; a comedy.</p><p>Episode 1.</p>"));

        item.Description.Should().Be("Pilot — A documentary & a comedy. Episode 1.");
        item.AccessibleName.Should().Contain(item.Description).And.NotContain("<p>");
    }

    [Fact]
    public void SuggestionDetails_MissingMetadata_RemainsReadable()
    {
        var item = new MatchSuggestionItem(new(
            "TVmaze",
            0.9,
            "Untitled Series",
            null,
            null,
            null));

        item.DetailsText.Should().BeEmpty();
        item.Description.Should().BeEmpty();
        item.HasArtwork.Should().BeFalse();
        item.AccessibleName.Should().Be("Untitled Series, TVmaze");
    }

    [Fact]
    public void LoadSuggestions_EqualScores_HidesEachTiedPercentage()
    {
        var sut = new MatchSelectionViewModel();
        sut.LoadSuggestions(
            "source.mkv",
            [
                new("TVmaze", 0.95, "First Office", 2005, null, "1"),
                new("TVmaze", 0.95, "Second Office", 2001, null, "2")
            ],
            MediaType.TvSeries);

        sut.Suggestions.Should().OnlyContain(item => !item.ShowConfidence);
    }

    [Fact]
    public void LoadSuggestions_DistinctScores_PreservesPercentages()
    {
        var sut = new MatchSelectionViewModel();
        sut.LoadSuggestions(
            "source.mkv",
            [
                new("TVmaze", 0.95, "First Office", 2005, null, "1"),
                new("TVmaze", 0.9, "Second Office", 2001, null, "2")
            ],
            MediaType.TvSeries);

        sut.Suggestions.Should().OnlyContain(item => item.ShowConfidence);
    }

    [Fact]
    public void PrimaryButton_StateFollowsCandidateAndProviderIdValidation()
    {
        var candidate = new MatchSuggestion(
            "TMDb",
            0.9,
            "Office Space",
            1999,
            null,
            "154");
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.LoadSuggestions(
            "Office.Space.mkv",
            [candidate],
            MediaType.Movie,
            new Dictionary<MediaType, IReadOnlyList<string>>
            {
                [MediaType.Movie] = ["TMDb"]
            });

        sut.CanUsePrimaryButton.Should().BeFalse();

        sut.SelectCandidate(candidate);
        sut.CanUsePrimaryButton.Should().BeTrue();

        sut.ProviderId = "0";
        sut.CanUsePrimaryButton.Should().BeFalse();

        sut.ProviderId = "11538";
        sut.CanUsePrimaryButton.Should().BeTrue();

        sut.SelectedProviderName = "Other";
        sut.CanUsePrimaryButton.Should().BeFalse();
    }

    [Fact]
    public void PrimaryButton_ProviderIdOnlyRequiresAValidCompleteEntry()
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.SelectedProviderName = "TMDb";

        sut.CanUsePrimaryButton.Should().BeFalse();

        sut.ProviderId = "not-an-id";
        sut.CanUsePrimaryButton.Should().BeFalse();

        sut.ProviderId = "11538";
        sut.CanUsePrimaryButton.Should().BeTrue();
    }

    [Fact]
    public void SelectCandidate_MissingProviderId_DisablesPrimaryAndExplainsRecovery()
    {
        var candidate = new MatchSuggestion(
            "TMDb",
            0.9,
            "Office Space",
            1999,
            null,
            null);
        var sut = new MatchSelectionViewModel();
        sut.LoadSuggestions("Office.Space.mkv", [candidate], MediaType.Movie);

        sut.SelectCandidate(candidate);

        sut.CanUsePrimaryButton.Should().BeFalse();
        sut.ValidationMessage.Should().Contain("no provider ID").And.Contain("Enter an ID");
    }

    [Fact]
    public void ProviderSearchLink_UsesSelectedDatasourceAndSyntheticFileName()
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.SelectedProviderName = "TMDb";
        sut.FileName = "Dune.Part.Two.2024.mkv";

        sut.ProviderSearchUri.Should().NotBeNull();
        sut.ProviderSearchUri!.ToString().Should()
            .Contain("themoviedb.org/search?query=Dune.Part.Two.2024");
        sut.ProviderSearchLinkText.Should().Be("Search TMDb");
        sut.ProviderSearchAccessibleName.Should().Be("Search TMDb for a provider ID");
    }

    private static MatchSelectionViewModel CreateProviderIdViewModel(
        MediaType mediaType)
    {
        var sut = new MatchSelectionViewModel();
        sut.LoadSuggestions(
            "source.mkv",
            [],
            mediaType,
            new Dictionary<MediaType, IReadOnlyList<string>>
            {
                [MediaType.Movie] = ["TMDb", "Wikidata"],
                [MediaType.TvSeries] = ["TMDb", "TVDb", "omdb"]
            },
            providerIdOnly: true);
        return sut;
    }
}
