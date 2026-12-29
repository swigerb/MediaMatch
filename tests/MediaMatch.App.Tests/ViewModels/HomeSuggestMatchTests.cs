using FluentAssertions;
using MediaMatch.App.Dialogs;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HomeSuggestMatchTests : IDisposable
{
    private static readonly LlmDestination OpenAi = new("OpenAI", "api.openai.com", LeavesComputer: true);

    private readonly string _root = Directory.CreateTempSubdirectory("mediamatch_home_suggest_").FullName;
    private readonly string _movies;
    private readonly string _series;
    private readonly string _source;
    private readonly AppSettings _settings;
    private readonly Mock<IMatchSuggestionService> _suggestions = new();
    private readonly List<MatchSelectionViewModel> _dialogs = [];
    private readonly HomeViewModel _home;

    public HomeSuggestMatchTests()
    {
        _movies = Directory.CreateDirectory(Path.Combine(_root, "movies")).FullName;
        _series = Directory.CreateDirectory(Path.Combine(_root, "series")).FullName;
        _source = Path.Combine(_root, "that office film.mkv");
        File.WriteAllText(_source, "unchanged");
        _settings = new AppSettings
        {
            RenamePatterns = new RenameSettings { MoviePattern = "{n} ({y})", SeriesPattern = "{n} - {s00e00} - {t}" },
            OutputFolders = new OutputFolderSettings { MoviesRoot = _movies, SeriesRoot = _series },
            LlmSettings = new LlmConfiguration { Provider = LlmProviderType.OpenAI, OpenAiApiKey = "sk-test" }
        };
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_settings);
        repository.Setup(repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((update, _) => update(_settings))
            .Returns(Task.CompletedTask);
        var pipeline = new MatchingPipeline([CreateSeriesProvider()], [CreateMovieProvider()]);
        _home = new HomeViewModel(
            null, null, pipeline, NullLogger<HomeViewModel>.Instance, repository.Object,
            new RenamePreviewService(pipeline, new ScribanExpressionEngine()),
            matchSuggestionService: _suggestions.Object)
        {
            MatchDialogPresenter = dialog =>
            {
                _dialogs.Add(dialog);
                dialog.SelectCandidate(dialog.Suggestions[0].Suggestion);
                dialog.TryCreateSelection(out var selection).Should().BeTrue();
                return Task.FromResult(selection);
            }
        };
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task SuggestMatch_NoServiceSetUp_IsNotOffered()
    {
        _settings.LlmSettings = new LlmConfiguration();
        var row = await MatchAsync();

        row.CanSuggestMatch.Should().BeFalse();
        _home.SuggestMatchCommand.CanExecute(row).Should().BeFalse();

        _settings.LlmSettings = new LlmConfiguration { Provider = LlmProviderType.Ollama };
        await _home.RefreshSuggestionServiceAsync();

        row.CanSuggestMatch.Should().BeTrue("the service was set up in Settings meanwhile");
        _home.PairedReviewRows.Single().ShowMatchActions.Should().BeTrue();
    }

    [Fact]
    public async Task SuggestMatch_ConsentRefused_SendsNothing()
    {
        var row = await MatchAsync();
        var asked = new List<(string, LlmDestination)>();
        _home.SuggestionConsentPrompt = (file, destination) =>
        {
            asked.Add((file, destination));
            return Task.FromResult(default(HomeViewModel.SuggestionConsent));
        };

        await _home.SuggestMatchCommand.ExecuteAsync(row);

        asked.Should().Equal(("that office film.mkv", OpenAi));
        _suggestions.VerifyNoOtherCalls();
        _dialogs.Should().BeEmpty();
        row.IsMatched.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuggestMatch_ConfirmedMovie_IsUsedAfterTheUserChoosesIt(bool remember)
    {
        var row = await MatchAsync();
        Suggest(new MatchIdentity(MediaType.Movie, "Office Space", 1999, null, null, null, "TMDb", "1542", ProviderKey: "tmdb"));
        var questions = 0;
        _home.SuggestionConsentPrompt = (_, _) =>
        {
            questions++;
            return Task.FromResult(new HomeViewModel.SuggestionConsent(Send: true, remember));
        };

        await _home.SuggestMatchCommand.ExecuteAsync(row);

        questions.Should().Be(1);
        _settings.LlmSettings.AllowedDestination.Should().Be(remember ? OpenAi.ConsentKey : string.Empty);
        _suggestions.Verify(service => service.SuggestAsync(_source, OpenAi, It.IsAny<CancellationToken>()), Times.Once);
        var dialog = _dialogs.Should().ContainSingle().Subject;
        dialog.SuggestionNote.Should().Contain("OpenAI");
        dialog.CanApplySeriesChoice.Should().BeFalse();
        row.IsMatched.Should().BeTrue();
        row.IsSelected.Should().BeFalse("the user still decides what is renamed");
        row.PreviewDestination.Should().Be(Path.Combine(_movies, "Office Space (1999).mkv"));
        row.CanSuggestMatch.Should().BeFalse();
        File.Exists(_source).Should().BeTrue();
    }

    [Fact]
    public async Task SuggestMatch_FileIsAnEpisode_UsesTheSeriesPatternAndFolder()
    {
        _settings.LlmSettings.AllowedDestination = OpenAi.ConsentKey;
        var row = await MatchAsync();
        row.MediaType.Should().Be(nameof(MediaType.Movie));
        Suggest(new MatchIdentity(
            MediaType.TvSeries, "The Office", 2005, 1, 2, "Diversity Day", "TVmaze", "526", ProviderKey: "tvmaze"));

        await _home.SuggestMatchCommand.ExecuteAsync(row);

        row.PreviewDestination.Should().Be(Path.Combine(_series, "The Office - S01E02 - Diversity Day.mkv"));
        row.IsMatched.Should().BeTrue();
    }

    [Fact]
    public async Task SuggestMatch_NothingConfirmed_IsExplainedAndNotOffered()
    {
        _settings.LlmSettings.AllowedDestination = OpenAi.ConsentKey;
        var row = await MatchAsync();
        _suggestions.Setup(service => service.SuggestAsync(
                _source, It.IsAny<LlmDestination?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchSuggestionResult("OpenAI", ["Invented Film"], [], CouldNotCheck: false));

        await _home.SuggestMatchCommand.ExecuteAsync(row);

        _dialogs.Should().BeEmpty();
        row.IsMatched.Should().BeFalse();
        _home.StatusMessage.Should().Contain("Invented Film").And.Contain("no database confirms it");
    }

    [Theory]
    [InlineData(LlmProblem.KeyRefused, "refused the API key")]
    [InlineData(LlmProblem.LimitReached, "limit")]
    [InlineData(LlmProblem.UnusableAnswer, "can’t be used")]
    public async Task SuggestMatch_ServiceFails_SaysWhatToDo(LlmProblem problem, string message)
    {
        _settings.LlmSettings.AllowedDestination = OpenAi.ConsentKey;
        var row = await MatchAsync();
        _suggestions.Setup(service => service.SuggestAsync(
                _source, It.IsAny<LlmDestination?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new LlmServiceException(problem, 400));

        await _home.SuggestMatchCommand.ExecuteAsync(row);

        _home.StatusMessage.Should().Contain("OpenAI").And.Contain(message);
        _home.IsProcessing.Should().BeFalse();
        row.CanSuggestMatch.Should().BeTrue();
    }

    [Fact]
    public void SuggestionText_EveryProblem_HasItsOwnMessage()
    {
        var configuration = new LlmConfiguration { Provider = LlmProviderType.Ollama };
        var service = configuration.GetDestination()!;

        var messages = Enum.GetValues<LlmProblem>()
            .Select(problem => SuggestionText.Describe(new LlmServiceException(problem, 400), service, configuration))
            .ToList();

        messages.Should().OnlyHaveUniqueItems().And.OnlyContain(message => message.Contains("Ollama"));
        messages.Should().Contain(message => message.Contains("ollama pull gemma4:e2b"));
    }

    private async Task<FileItemViewModel> MatchAsync()
    {
        _home.AddFiles([_source]);
        await _home.MatchCommand.ExecuteAsync(null);
        return _home.MatchedFiles.Should().ContainSingle().Subject;
    }

    private void Suggest(MatchIdentity identity) =>
        _suggestions.Setup(service => service.SuggestAsync(
                _source, It.IsAny<LlmDestination?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchSuggestionResult("OpenAI", [identity.Title], [identity], CouldNotCheck: false));

    private static IMovieProvider CreateMovieProvider()
    {
        var provider = new Mock<IMovieProvider>();
        provider.SetupGet(item => item.Name).Returns("TMDb");
        provider.As<IProviderIdentity>().SetupGet(item => item.ProviderId).Returns("tmdb");
        provider.As<IExactIdMetadataProvider>();
        provider.Setup(item => item.SearchAsync(
                It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        provider.Setup(item => item.GetMovieInfoAsync(It.IsAny<Movie>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo("Office Space", 1999, 1542, null, null, null, null, null, null, null, [], [], []));
        return provider.Object;
    }

    private static IEpisodeProvider CreateSeriesProvider()
    {
        var provider = new Mock<IEpisodeProvider>();
        provider.SetupGet(item => item.Name).Returns("TVmaze");
        provider.As<IProviderIdentity>().SetupGet(item => item.ProviderId).Returns("tvmaze");
        provider.As<IExactIdMetadataProvider>();
        provider.Setup(item => item.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        provider.Setup(item => item.GetEpisodesAsync(
                It.IsAny<SearchResult>(), It.IsAny<SortOrder>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Episode("The Office", 1, 2, "Diversity Day", SeriesId: "526")]);
        provider.Setup(item => item.GetSeriesInfoAsync(It.IsAny<SearchResult>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                "The Office", "526", null, "NBC", "Ended", null, null, [], null, StartDate: new SimpleDate(2005, 3, 24)));
        return provider.Object;
    }
}
