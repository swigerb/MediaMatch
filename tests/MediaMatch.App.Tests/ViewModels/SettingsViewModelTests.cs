using System.Text.Json.Nodes;
using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Infrastructure.Configuration;
using MediaMatch.Infrastructure.Persistence;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class SettingsViewModelTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveSettings_ClearOutputFolder_ResetsOnlyChosenDestination(bool movies)
    {
        var settings = new AppSettings
        {
            OutputFolders = new() { MoviesRoot = @"D:\Movies", SeriesRoot = @"E:\Series" }
        };
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((update, _) => update(settings))
            .Returns(Task.CompletedTask);
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        var clear = movies ? viewModel.ClearMovieOutputFolderCommand : viewModel.ClearSeriesOutputFolderCommand;
        clear.Execute(null);
        settings.OutputFolders.MoviesRoot.Should().Be(@"D:\Movies");
        settings.OutputFolders.SeriesRoot.Should().Be(@"E:\Series");
        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        settings.OutputFolders.MoviesRoot.Should().Be(movies ? string.Empty : @"D:\Movies");
        settings.OutputFolders.SeriesRoot.Should().Be(movies ? @"E:\Series" : string.Empty);
    }

    [Fact]
    public void DefaultRenamePatterns_UseSupportedBindingsInRealEnginePreview()
    {
        var viewModel = new SettingsViewModel(Mock.Of<ISettingsRepository>());

        viewModel.MovieRenamePattern.Should().Be(RenameSettings.DefaultMoviePattern);
        viewModel.SeriesRenamePattern.Should().Be(RenameSettings.DefaultSeriesPattern);
        viewModel.AnimeRenamePattern.Should().Be(RenameSettings.DefaultAnimePattern);
        viewModel.RenamePreview.Should().Contain(
            "Movie: Inception (2010)/Inception (2010).mkv");
        viewModel.RenamePreview.Should().Contain(
            "Series: Breaking Bad/Season 01/Breaking Bad - S01E01 - Pilot.mkv");
        viewModel.RenamePreview.Should().Contain(
            "Anime: Breaking Bad/Season 01/Breaking Bad - S01E01 - Pilot.mkv");
        viewModel.RenamePreview.Should().NotContain("Error");
    }

    [Fact]
    public async Task SaveSettings_InvalidRenameBinding_DoesNotPersistAndExplainsToken()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.MovieRenamePattern = "{unknownMediaToken}";

        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should()
            .Contain("Settings were not changed")
            .And.Contain("unknownMediaToken");
        viewModel.RenamePreview.Should().Contain("unknownMediaToken");
        repository.Verify(
            repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SaveSettings_UnbalancedRenamePattern_DoesNotPersist()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.MovieRenamePattern = "{n";

        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should()
            .Contain("Settings were not changed")
            .And.Contain("Unbalanced");
        viewModel.RenamePreview.Should().Contain("Unbalanced");
        repository.Verify(
            repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SaveSettings_ScribanExpression_UsesRealEnginePreview()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.MovieRenamePattern = "{{ mm.upper_first n }}";

        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        viewModel.RenamePreview.Should().StartWith("Movie: Inception");
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Success);
        repository.Verify(
            repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData(true, "persistent cache")]
    [InlineData(false, "after restart")]
    public async Task SaveSettings_LiveApplyFails_DistinguishesCachePurgeFromOtherFailures(
        bool purgeFailed,
        string expectedWarning)
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var liveSettings = new Mock<ILiveSettingsService>();
        var error = purgeFailed
            ? new PersistentCachePurgeException()
            : new InvalidOperationException("Synthetic live-apply failure");
        liveSettings.Setup(service => service.ApplySavedAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(error);
        var viewModel = new SettingsViewModel(
            repository.Object, liveSettingsService: liveSettings.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        repository.Verify(repo => repo.UpdateAsync(
            It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()), Times.Once);
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Warning);
        viewModel.StatusMessage.Should().Contain("saved").And.Contain(expectedWarning);
        viewModel.CanSaveSettings.Should().BeTrue();
    }

    [Fact]
    public async Task LoadFailure_DisablesSaveAndPreservesViewModelValues()
    {
        var repository = new Mock<ISettingsRepository>();
        repository
            .Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SettingsPersistenceException("locked"));
        var viewModel = new SettingsViewModel(repository.Object)
        {
            TmdbApiKey = "existing-key",
            MovieRenamePattern = "existing-pattern"
        };

        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should().Contain("could not be loaded");
        viewModel.StatusMessage.Should().Contain("Existing settings were not changed");

        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        viewModel.HasLoadedSettings.Should().BeFalse();
        viewModel.CanSaveSettings.Should().BeFalse();
        viewModel.NeedsSettingsLoadRetry.Should().BeTrue();
        viewModel.SaveSettingsCommand.CanExecute(null).Should().BeFalse();
        viewModel.TmdbApiKey.Should().Be("existing-key");
        viewModel.MovieRenamePattern.Should().Be("existing-pattern");
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should().Contain("cannot be saved");
        repository.Verify(
            repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SaveFailure_ReportsThatPersistedSettingsWereNotChanged()
    {
        var repository = new Mock<ISettingsRepository>();
        repository
            .Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        repository
            .Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SettingsPersistenceException("locked"));
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should().Contain("Settings were not changed");
        viewModel.CanSaveSettings.Should().BeTrue();
        viewModel.SaveSettingsCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task ThemeOnlySave_PreservesPresetsIntegrationsCredentialsAndUnknownFields()
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_viewmodel_settings_").FullName;
        try
        {
            var repository = new SettingsRepository(new PassthroughEncryption(), directory);
            var initial = CreatePopulatedSettings();
            await repository.SaveAsync(initial);

            var path = Path.Combine(directory, "settings.json");
            var document = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            document["futureIntegration"] = new JsonObject
            {
                ["apiUrl"] = "https://future.invalid"
            };
            await File.WriteAllTextAsync(path, document.ToJsonString());

            var viewModel = new SettingsViewModel(repository);
            await viewModel.LoadSettingsCommand.ExecuteAsync(null);

            viewModel.CanSaveSettings.Should().BeTrue();
            viewModel.SelectedThemeIndex = (int)ThemeMode.Dark;
            await viewModel.SaveSettingsCommand.ExecuteAsync(null);

            var loaded = await repository.LoadAsync();
            loaded.ThemeMode.Should().Be(ThemeMode.Dark);
            loaded.Presets.Should().ContainSingle().Which.Name.Should().Be("TV Plex");
            loaded.Plex.Url.Should().Be("https://plex.local");
            loaded.Plex.Token.Should().Be("plex-token");
            loaded.Jellyfin.Url.Should().Be("https://jellyfin.local");
            loaded.Jellyfin.ApiKey.Should().Be("jellyfin-key");
            loaded.ApiKeys.AcoustIdApiKey.Should().Be("acoust-key");
            loaded.LlmSettings.OpenAiApiKey.Should().Be("openai-key");
            loaded.LlmSettings.AzureOpenAiEndpoint.Should().Be("https://azure-openai.local");

            var persisted = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            persisted["futureIntegration"]!["apiUrl"]!.GetValue<string>()
                .Should().Be("https://future.invalid");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static AppSettings CreatePopulatedSettings()
    {
        var settings = new AppSettings
        {
            ThemeMode = ThemeMode.Light,
            FontScale = FontScale.Large
        };
        settings.ApiKeys.TmdbApiKey = "tmdb-key";
        settings.ApiKeys.TvdbApiKey = "tvdb-key";
        settings.ApiKeys.OpenSubtitlesApiKey = "subtitles-key";
        settings.ApiKeys.AcoustIdApiKey = "acoust-key";
        settings.Presets.Add(new PresetDefinitionSettings
        {
            Name = "TV Plex",
            RenamePattern = "{n}/Season {s00}/{t}"
        });
        settings.Plex.Url = "https://plex.local";
        settings.Plex.Token = "plex-token";
        settings.Plex.LibrarySectionIds.Add("7");
        settings.Jellyfin.Url = "https://jellyfin.local";
        settings.Jellyfin.ApiKey = "jellyfin-key";
        settings.LlmSettings.OpenAiApiKey = "openai-key";
        settings.LlmSettings.AzureOpenAiEndpoint = "https://azure-openai.local";
        return settings;
    }

    private sealed class PassthroughEncryption : ISettingsEncryption
    {
        public string Encrypt(string plainText) => plainText;

        public string Decrypt(string cipherText) => cipherText;

        public bool IsEncrypted(string value) => false;
    }
}
