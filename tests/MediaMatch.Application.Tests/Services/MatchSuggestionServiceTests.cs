using FluentAssertions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class MatchSuggestionServiceTests
{
    private const string MoviePath = "/private folder/that robot film.mkv";
    private readonly AppSettings _settings = new()
    {
        LlmSettings = { Provider = LlmProviderType.OpenAI, OpenAiApiKey = "sk-test" }
    };
    private readonly Mock<ILlmProvider> _ai = new();
    private readonly Mock<IMovieProvider> _movies = new();
    private readonly Mock<IEpisodeProvider> _series = new();
    private LlmQuestion? _asked;

    public MatchSuggestionServiceTests()
    {
        _ai.SetupGet(ai => ai.Type).Returns(() => _settings.LlmSettings.Provider);
        _movies.SetupGet(provider => provider.Name).Returns("TMDb");
        _movies.As<IProviderIdentity>().SetupGet(provider => provider.ProviderId).Returns("tmdb");
        _movies.Setup(provider => provider.SearchAsync(
                It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _series.SetupGet(provider => provider.Name).Returns("TVmaze");
        _series.As<IProviderIdentity>().SetupGet(provider => provider.ProviderId).Returns("tvmaze");
        _series.Setup(provider => provider.SearchAsync("The Office", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SearchResult("The Office", 526)]);
        _series.Setup(provider => provider.GetEpisodesAsync(
                It.IsAny<SearchResult>(), It.IsAny<SortOrder>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new Episode("The Office", 1, 1, "Pilot", SeriesId: "526"),
                new Episode("The Office", 1, 2, "Diversity Day", SeriesId: "526")
            ]);
        _series.Setup(provider => provider.GetSeriesInfoAsync(It.IsAny<SearchResult>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "The Office", "526", null, "NBC", "Ended", null, null, [], null, StartDate: new SimpleDate(2005, 3, 24)));
    }

    private LlmDestination Destination => _settings.LlmSettings.GetDestination()!;

    [Fact]
    public async Task SuggestAsync_WithoutConsent_SendsNothing()
    {
        Answer("""{"candidates":[]}""");

        await CreateService().Invoking(service => service.SuggestAsync(MoviePath))
            .Should().ThrowAsync<InvalidOperationException>();
        await CreateService().Invoking(service => service.SuggestAsync(
                MoviePath, new LlmDestination("Azure OpenAI", "example.openai.azure.com", true)))
            .Should().ThrowAsync<InvalidOperationException>("consent for one service isn't consent for another");
        _settings.LlmSettings.Provider = LlmProviderType.None;
        await CreateService().Invoking(service => service.SuggestAsync(MoviePath))
            .Should().ThrowAsync<InvalidOperationException>();

        _asked.Should().BeNull();
    }

    [Fact]
    public async Task SuggestAsync_SavedConsentOrLocalService_NeedsNoFurtherApproval()
    {
        Answer("""{"candidates":[]}""");
        _settings.LlmSettings.AllowedDestination = Destination.ConsentKey;
        (await CreateService().SuggestAsync(MoviePath)).SuggestedTitles.Should().BeEmpty();

        _settings.LlmSettings = new LlmConfiguration { Provider = LlmProviderType.Ollama };
        (await CreateService().SuggestAsync(MoviePath)).ServiceName.Should().Be("Ollama");
    }

    [Fact]
    public async Task SuggestAsync_ConfirmedMovie_IsOfferedAndOnlyTheFileNameIsSent()
    {
        Answer(Movie("Ex Machina", 2015));
        _movies.Setup(provider => provider.SearchAsync(
                "Ex Machina", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("Ex Machina", 2015, TmdbId: 264660), new Movie("Machine Gun", 2015, TmdbId: 5)]);

        var result = await CreateService().SuggestAsync(MoviePath, Destination);

        _asked!.Text.Should().Be("that robot film.mkv");
        _asked.Instructions.Should().NotContain("private folder");
        var match = result.Matches.Should().ContainSingle().Which;
        match.Title.Should().Be("Ex Machina");
        match.ProviderId.Should().Be("264660");
        match.MediaType.Should().Be(MediaType.Movie);
    }

    [Theory]
    [InlineData("Ex Machina", 1999)]
    [InlineData("Robots of the Deep", 2015)]
    public async Task SuggestAsync_ProviderFindsOnlySomethingElse_OffersNothing(string found, int year)
    {
        Answer(Movie("Ex Machina", 2015));
        _movies.Setup(provider => provider.SearchAsync(
                "Ex Machina", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie(found, year, TmdbId: 1)]);

        var result = await CreateService().SuggestAsync(MoviePath, Destination);

        result.Matches.Should().BeEmpty();
        result.SuggestedTitles.Should().Equal("Ex Machina");
        result.CouldNotCheck.Should().BeFalse();
    }

    [Fact]
    public async Task SuggestAsync_ProvidersFail_OffersNothingAndSaysSo()
    {
        Answer(Movie("Ex Machina", 2015));
        _movies.Setup(provider => provider.SearchAsync(
                "Ex Machina", It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("offline"));

        var result = await CreateService().SuggestAsync(MoviePath, Destination);

        result.Matches.Should().BeEmpty();
        result.CouldNotCheck.Should().BeTrue();
    }

    [Theory]
    [InlineData("/tv/the office diversity.mkv", 2, "Diversity Day")]
    [InlineData("/tv/office.S01E01.mkv", 1, "Pilot")]
    public async Task SuggestAsync_Episode_UsesTheSuggestedNumberOnlyWhenTheFileNameHasNone(
        string path, int episode, string title)
    {
        Answer("""{"candidates":[{"kind":"tv","title":"The Office","original_title":null,"year":2005,"season":1,"episode":2}]}""");

        var result = await CreateService().SuggestAsync(path, Destination);

        var match = result.Matches.Should().ContainSingle().Which;
        match.MediaType.Should().Be(MediaType.TvSeries);
        match.EpisodeNumber.Should().Be(episode);
        match.EpisodeTitle.Should().Be(title);
    }

    [Fact]
    public async Task ProcessAsync_SelectedSuggestion_KeepsTheReviewedEpisode()
    {
        Answer("""{"candidates":[{"kind":"tv","title":"The Office","original_title":null,"year":2005,"season":1,"episode":2}]}""");
        const string path = "/tv/the office diversity.mkv";
        var suggested = (await CreateService().SuggestAsync(path, Destination)).Matches.Single();

        var match = await ((IExactMatchingPipeline)CreatePipeline())
            .ProcessAsync(path, MatchSelection.FromSuggestion(suggested));

        match.Episode!.Title.Should().Be("Diversity Day");
    }

    [Theory]
    [InlineData("I think it is Ex Machina")]
    [InlineData("[]")]
    [InlineData("""{"candidates":[{"title":"Ex Machina"}]}""")]
    [InlineData("""{"candidates":[{"kind":5,"title":"Ex Machina"}]}""")]
    public async Task SuggestAsync_AnswerInAnotherShape_IsUnusable(string answer)
    {
        Answer(answer);

        (await CreateService().Invoking(service => service.SuggestAsync(MoviePath, Destination))
            .Should().ThrowAsync<LlmServiceException>())
            .Which.Problem.Should().Be(LlmProblem.UnusableAnswer);
    }

    private static string Movie(string title, int year) =>
        $$"""{"candidates":[{"kind":"movie","title":"{{title}}","original_title":null,"year":{{year}},"season":null,"episode":null}]}""";

    private void Answer(string answer) =>
        _ai.Setup(ai => ai.AskAsync(
                It.IsAny<LlmConfiguration>(), It.IsAny<LlmQuestion>(), It.IsAny<CancellationToken>()))
            .Callback<LlmConfiguration, LlmQuestion, CancellationToken>((_, question, _) => _asked = question)
            .ReturnsAsync(answer);

    private MatchingPipeline CreatePipeline() => new([_series.Object], [_movies.Object]);

    private MatchSuggestionService CreateService()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(settings => settings.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_settings);
        return new MatchSuggestionService([_ai.Object], repository.Object, CreatePipeline());
    }
}
