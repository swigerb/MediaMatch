using System.Text.Json.Nodes;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.Expressions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Configuration;
using MediaMatch.Infrastructure.Persistence;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class SettingsViewModelTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void TitleBarColorPolicy_HighContrast_DisablesCustomColors(
        bool highContrast,
        bool expected)
    {
        TitleBarColorPolicy.ShouldApplyCustomColors(highContrast)
            .Should().Be(expected);
    }

    [Fact]
    public void TitleBarColorPolicy_ReadsLiveHighContrastAndResetsAllOverrides()
    {
        var target = new FakeTitleBarColorTarget();
        var highContrast = false;
        var reads = 0;

        TitleBarColorPolicy.Apply(
            target,
            () =>
            {
                reads++;
                return highContrast;
            },
            isDarkTheme: true);

        reads.Should().Be(1);
        target.ButtonForegroundColor.Should().Be(TitleBarColorValue.White);
        target.ButtonHoverForegroundColor.Should().Be(TitleBarColorValue.White);
        target.ButtonHoverBackgroundColor.Should().Be(TitleBarColorValue.WhiteHover);
        target.ButtonPressedBackgroundColor.Should().Be(TitleBarColorValue.WhitePressed);
        target.ButtonBackgroundColor.Should().Be(TitleBarColorValue.Transparent);
        target.ButtonInactiveBackgroundColor.Should().Be(TitleBarColorValue.Transparent);

        highContrast = true;
        TitleBarColorPolicy.Apply(target, () =>
        {
            reads++;
            return highContrast;
        }, isDarkTheme: false);

        reads.Should().Be(2);
        target.AllColors().Should().OnlyContain(color => color == null);
    }

    [Fact]
    public void TitleBarColorPolicy_LightThemePreservesExistingCustomColors()
    {
        var target = new FakeTitleBarColorTarget();

        TitleBarColorPolicy.Apply(target, () => false, isDarkTheme: false);

        target.ButtonForegroundColor.Should().Be(TitleBarColorValue.Black);
        target.ButtonHoverForegroundColor.Should().Be(TitleBarColorValue.Black);
        target.ButtonHoverBackgroundColor.Should().Be(TitleBarColorValue.BlackHover);
        target.ButtonPressedBackgroundColor.Should().Be(TitleBarColorValue.BlackPressed);
        target.ButtonBackgroundColor.Should().Be(TitleBarColorValue.Transparent);
        target.ButtonInactiveBackgroundColor.Should().Be(TitleBarColorValue.Transparent);
    }

    [Fact]
    public void TitleBarThemeRefresh_DispatchesUpdateBeforeRunningIt()
    {
        Action? queuedUpdate = null;
        var updateRan = false;

        TitleBarThemeRefresh.Dispatch(
            callback =>
            {
                queuedUpdate = callback;
                return true;
            },
            () => updateRan = true);

        updateRan.Should().BeFalse();
        queuedUpdate.Should().NotBeNull();
        queuedUpdate!();
        updateRan.Should().BeTrue();
    }

    private sealed class FakeTitleBarColorTarget : ITitleBarColorTarget
    {
        public TitleBarColorValue? ButtonForegroundColor { get; set; }
        public TitleBarColorValue? ButtonHoverForegroundColor { get; set; }
        public TitleBarColorValue? ButtonHoverBackgroundColor { get; set; }
        public TitleBarColorValue? ButtonPressedBackgroundColor { get; set; }
        public TitleBarColorValue? ButtonBackgroundColor { get; set; }
        public TitleBarColorValue? ButtonInactiveBackgroundColor { get; set; }

        public TitleBarColorValue?[] AllColors() =>
        [
            ButtonForegroundColor,
            ButtonHoverForegroundColor,
            ButtonHoverBackgroundColor,
            ButtonPressedBackgroundColor,
            ButtonBackgroundColor,
            ButtonInactiveBackgroundColor
        ];
    }

    [Fact]
    public async Task SaveSettings_EditorCatalogAndExamples_ValidateWithRuntimeBindings()
    {
        var editor = new ExpressionEditorViewModel(new ScribanExpressionEngine());
        var settings = new AppSettings();
        foreach (var category in editor.Categories)
        {
            editor.SelectedCategory = category;
            foreach (var example in editor.ExampleExpressions)
            {
                editor.Expression = example.Expression;
                editor.IsValid.Should().BeTrue($"{category}: {example.Expression}");
                editor.Preview.Should().NotBeNullOrWhiteSpace();
            }

            editor.Expression = string.Join(" ", editor.FilteredTokens.Select(token => token.Name));
            editor.IsValid.Should().BeTrue($"{category}: {editor.ValidationMessage}");
            editor.SaveToSettings(settings.RenamePatterns);
        }

        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(settings);
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.RenamePreview.Should().NotContain("Error").And.Contain("1080p").And.Contain("Christopher Nolan");
        viewModel.SeriesRenamePattern += " - {y}";
        await viewModel.SaveSettingsCommand.ExecuteAsync(null);
        repository.Verify(repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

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
        viewModel.IsDirty.Should().BeTrue();
        settings.OutputFolders.MoviesRoot.Should().Be(@"D:\Movies");
        settings.OutputFolders.SeriesRoot.Should().Be(@"E:\Series");
        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        settings.OutputFolders.MoviesRoot.Should().Be(movies ? string.Empty : @"D:\Movies");
        settings.OutputFolders.SeriesRoot.Should().Be(movies ? @"E:\Series" : string.Empty);
        viewModel.IsDirty.Should().BeFalse();
    }

    [Fact]
    public async Task SaveSettings_AnimeTitleLanguage_PersistsAndDiscardRestoresSnapshot()
    {
        var settings = new AppSettings
        {
            AnimeTitleLanguage = AnimeTitleLanguage.English
        };
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((update, _) => update(settings))
            .Returns(Task.CompletedTask);
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.SelectedAnimeTitleLanguageIndex =
            (int)AnimeTitleLanguage.Romaji;
        viewModel.DiscardSettingsCommand.Execute(null);
        viewModel.SelectedAnimeTitleLanguageIndex.Should().Be(
            (int)AnimeTitleLanguage.English);

        viewModel.SelectedAnimeTitleLanguageIndex =
            (int)AnimeTitleLanguage.Romaji;
        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        settings.AnimeTitleLanguage.Should().Be(AnimeTitleLanguage.Romaji);
        viewModel.IsDirty.Should().BeFalse();
    }

    [Fact]
    public async Task SelectedThemeIndex_AfterLoad_PersistsOnlyThemeImmediately()
    {
        var settings = new AppSettings { ThemeMode = ThemeMode.Light };
        settings.ApiKeys.TmdbApiKey = "saved-tmdb";
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>(
                (update, _) => update(settings))
            .Returns(Task.CompletedTask);
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        var persisted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.StatusMessage) &&
                viewModel.StatusMessage.Contains("Theme saved", StringComparison.Ordinal))
            {
                persisted.TrySetResult();
            }
        };

        viewModel.TmdbApiKey = "unsaved-tmdb";
        viewModel.SelectedThemeIndex = (int)ThemeMode.Dark;
        await persisted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        settings.ThemeMode.Should().Be(ThemeMode.Dark);
        settings.ApiKeys.TmdbApiKey.Should().Be("saved-tmdb");
        viewModel.IsDirty.Should().BeTrue();
        viewModel.StatusMessage.Should().Contain("Other settings still have unsaved changes");
        repository.Verify(
            repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        var reloaded = new SettingsViewModel(repository.Object);
        await reloaded.LoadSettingsCommand.ExecuteAsync(null);
        reloaded.SelectedThemeIndex.Should().Be((int)ThemeMode.Dark);
    }

    [Fact]
    public async Task SelectedThemeIndex_PersistenceFails_LeavesThemeDirtyAndReportsError()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings { ThemeMode = ThemeMode.Light });
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SettingsPersistenceException("write failed"));
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        var attempted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.StatusMessage) &&
                viewModel.StatusSeverity == SettingsStatusSeverity.Error)
            {
                attempted.TrySetResult();
            }
        };

        viewModel.SelectedThemeIndex = (int)ThemeMode.Dark;
        await attempted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        viewModel.IsDirty.Should().BeTrue();
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should().Contain("could not be saved");
    }

    [Fact]
    public async Task SelectedThemeIndex_RapidChanges_PersistsInSelectionOrder()
    {
        var settings = new AppSettings { ThemeMode = ThemeMode.Light };
        var repository = new Mock<ISettingsRepository>();
        var firstWriteStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstWrite = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = new List<ThemeMode>();
        var writeCount = 0;
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Action<AppSettings>, CancellationToken>(async (update, _) =>
            {
                var index = Interlocked.Increment(ref writeCount);
                if (index == 1)
                {
                    firstWriteStarted.TrySetResult();
                    await releaseFirstWrite.Task;
                }

                update(settings);
                writes.Add(settings.ThemeMode);
            });
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.SelectedThemeIndex = (int)ThemeMode.Dark;
        await firstWriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        viewModel.SelectedThemeIndex = (int)ThemeMode.System;

        await Task.Delay(50);
        Volatile.Read(ref writeCount).Should().Be(1,
            "the second persistence must wait for the first to finish");

        releaseFirstWrite.TrySetResult();
        await WaitForAsync(
            () => Volatile.Read(ref writeCount) == 2,
            TimeSpan.FromSeconds(2));

        writes.Should().Equal(ThemeMode.Dark, ThemeMode.System);
        settings.ThemeMode.Should().Be(ThemeMode.System);
    }

    [Fact]
    public async Task SelectedThemeIndex_SuccessThenFailure_DiscardRestoresLastPersistedTheme()
    {
        var settings = new AppSettings { ThemeMode = ThemeMode.Light };
        var repository = new Mock<ISettingsRepository>();
        var writeCount = 0;
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Action<AppSettings>, CancellationToken>((update, _) =>
            {
                if (Interlocked.Increment(ref writeCount) == 2)
                    throw new SettingsPersistenceException("second write failed");

                update(settings);
                return Task.CompletedTask;
            });
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.SelectedThemeIndex = (int)ThemeMode.Dark;
        await WaitForAsync(
            () => settings.ThemeMode == ThemeMode.Dark,
            TimeSpan.FromSeconds(2));
        viewModel.SelectedThemeIndex = (int)ThemeMode.System;
        await WaitForAsync(
            () => viewModel.StatusSeverity == SettingsStatusSeverity.Error,
            TimeSpan.FromSeconds(2));

        viewModel.DiscardSettingsCommand.Execute(null);

        viewModel.SelectedThemeIndex.Should().Be((int)ThemeMode.Dark);
        viewModel.IsDirty.Should().BeFalse();
        settings.ThemeMode.Should().Be(ThemeMode.Dark);
    }

    [Fact]
    public async Task SelectedThemeIndex_UnexpectedPriorFault_DoesNotPoisonLaterWrites()
    {
        var settings = new AppSettings { ThemeMode = ThemeMode.Light };
        var repository = new Mock<ISettingsRepository>();
        var writeCount = 0;
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Action<AppSettings>, CancellationToken>((update, _) =>
            {
                if (Interlocked.Increment(ref writeCount) == 1)
                    return Task.FromException(
                        new InvalidOperationException("unexpected first write fault"));

                update(settings);
                return Task.CompletedTask;
            });
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.SelectedThemeIndex = (int)ThemeMode.Dark;
        viewModel.SelectedThemeIndex = (int)ThemeMode.System;

        await WaitForAsync(
            () => settings.ThemeMode == ThemeMode.System,
            TimeSpan.FromSeconds(2));
        Volatile.Read(ref writeCount).Should().Be(2);
    }

    [Fact]
    public void DefaultRenamePatterns_UseSupportedBindingsInRealEnginePreview()
    {
        var viewModel = new SettingsViewModel(Mock.Of<ISettingsRepository>());

        viewModel.MovieRenamePattern.Should().Be(RenameSettings.DefaultMoviePattern);
        viewModel.SeriesRenamePattern.Should().Be(RenameSettings.DefaultSeriesPattern);
        viewModel.AnimeRenamePattern.Should().Be(RenameSettings.DefaultAnimePattern);
        viewModel.RenamePreview.Should().Contain(
            "Movie (in place): Inception (2010).mkv");
        viewModel.RenamePreview.Should().Contain(
            "Series (in place): Breaking Bad - S01E01 - Pilot.mkv");
        viewModel.RenamePreview.Should().Contain(
            "Anime (in place): Cowboy Bebop - S01E01 - Asteroid Blues.mkv");
        viewModel.RenamePreview.Should().NotContain("Error");
    }

    [Fact]
    public async Task RenamePreview_OrganizedOutput_UsesFullRenderedDestination()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings
            {
                OutputFolders = new()
                {
                    MoviesRoot = @"D:\Library\Movies",
                    SeriesRoot = @"D:\Library\Series"
                }
            });
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.RenamePreview.Should().Contain(
            Path.Combine(
                @"D:\Library\Movies",
                "Inception (2010)",
                "Inception (2010).mkv"));
        viewModel.RenamePreview.Should().Contain(
            Path.Combine(
                @"D:\Library\Series",
                "Breaking Bad",
                "Season 01",
                "Breaking Bad - S01E01 - Pilot.mkv"));
        viewModel.RenamePreview.Should().Contain(
            Path.Combine(
                @"D:\Library\Series",
                "Cowboy Bebop",
                "Season 01",
                "Cowboy Bebop - S01E01 - Asteroid Blues.mkv"));
    }

    [Fact]
    public async Task EditedSettings_Discard_RestoresSnapshotExceptAutoSavedTheme()
    {
        var settings = new AppSettings
        {
            ThemeMode = ThemeMode.Light,
            FontScale = FontScale.Medium,
            RenamePatterns = new()
            {
                MoviePattern = "{n}{extension}",
                SeriesPattern = "{n} - {s00e00}{extension}",
                AnimePattern = "{n} - {t}{extension}"
            },
            OutputFolders = new()
            {
                MoviesRoot = @"D:\Movies",
                SeriesRoot = @"E:\Series"
            }
        };
        settings.ApiKeys.TmdbApiKey = "tmdb";
        settings.ApiKeys.TvdbApiKey = "tvdb";
        settings.ApiKeys.OpenSubtitlesApiKey = "subtitles";
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.TmdbApiKey = "changed";
        viewModel.TvdbApiKey = string.Empty;
        viewModel.OpenSubtitlesApiKey = "changed-subtitles";
        viewModel.MovieRenamePattern = "{y}{extension}";
        viewModel.SeriesRenamePattern = "{s00e00}{extension}";
        viewModel.AnimeRenamePattern = "{t}{extension}";
        viewModel.MovieOutputFolder = string.Empty;
        viewModel.SeriesOutputFolder = @"F:\Anime";
        viewModel.SelectedThemeIndex = (int)ThemeMode.Dark;
        viewModel.SelectedFontScaleIndex = (int)FontScale.ExtraLarge;

        viewModel.IsDirty.Should().BeTrue();
        viewModel.DiscardSettingsCommand.CanExecute(null).Should().BeTrue();

        viewModel.DiscardSettingsCommand.Execute(null);

        viewModel.IsDirty.Should().BeFalse();
        viewModel.DiscardSettingsCommand.CanExecute(null).Should().BeFalse();
        viewModel.TmdbApiKey.Should().Be("tmdb");
        viewModel.TvdbApiKey.Should().Be("tvdb");
        viewModel.OpenSubtitlesApiKey.Should().Be("subtitles");
        viewModel.MovieRenamePattern.Should().Be("{n}{extension}");
        viewModel.SeriesRenamePattern.Should().Be("{n} - {s00e00}{extension}");
        viewModel.AnimeRenamePattern.Should().Be("{n} - {t}{extension}");
        viewModel.MovieOutputFolder.Should().Be(@"D:\Movies");
        viewModel.SeriesOutputFolder.Should().Be(@"E:\Series");
        viewModel.SelectedThemeIndex.Should().Be((int)ThemeMode.Dark);
        viewModel.SelectedFontScaleIndex.Should().Be((int)FontScale.Medium);
        repository.Verify(
            repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The expected asynchronous state was not reached.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task ProviderConfiguration_ReflectsWhetherClearActionsAreNeeded()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.HasTmdbApiKey.Should().BeFalse();
        viewModel.TmdbStatus.Should().Be("Optional · not configured");
        viewModel.HasTvdbApiKey.Should().BeFalse();
        viewModel.HasOpenSubtitlesApiKey.Should().BeFalse();

        viewModel.TmdbApiKey = "tmdb";
        viewModel.TvdbApiKey = "tvdb";
        viewModel.OpenSubtitlesApiKey = "opensubtitles";

        viewModel.HasTmdbApiKey.Should().BeTrue();
        viewModel.TmdbStatus.Should().Be("Configured");
        viewModel.HasTvdbApiKey.Should().BeTrue();
        viewModel.TvdbStatus.Should().Be("Configured");
        viewModel.HasOpenSubtitlesApiKey.Should().BeTrue();
        viewModel.OpenSubtitlesStatus.Should().Be("Configured");
    }

    [Fact]
    public async Task ClearProviderKeys_Enablement_UsesSavedStateNotTypedDraft()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.CanClearTmdbApiKey.Should().BeFalse();
        viewModel.TmdbApiKey = "typed-but-unsaved";
        viewModel.HasTmdbApiKey.Should().BeTrue();
        viewModel.CanClearTmdbApiKey.Should().BeFalse();

        var settings = new AppSettings();
        settings.ApiKeys.TmdbApiKey = "saved-key";
        settings.ApiKeys.OmdbApiKey = "saved-omdb";
        settings.ApiKeys.TvdbApiKey = "saved-tvdb";
        settings.ApiKeys.OpenSubtitlesApiKey = "saved-open-subtitles";
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var savedViewModel = new SettingsViewModel(repository.Object);
        await savedViewModel.LoadSettingsCommand.ExecuteAsync(null);

        savedViewModel.CanClearTmdbApiKey.Should().BeTrue();
        savedViewModel.CanClearOmdbApiKey.Should().BeTrue();
        savedViewModel.CanClearTvdbApiKey.Should().BeTrue();
        savedViewModel.CanClearOpenSubtitlesApiKey.Should().BeTrue();
    }

    [Theory]
    [InlineData(ProviderKeyValidationStatus.Valid, "Valid")]
    [InlineData(ProviderKeyValidationStatus.InvalidKey, "Invalid key")]
    [InlineData(ProviderKeyValidationStatus.Unavailable, "Couldn't reach provider")]
    public async Task TestOmdbApiKeyCommand_MapsValidatorResult(
        ProviderKeyValidationStatus validationStatus,
        string expectedText)
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var validator = new Mock<IProviderKeyValidator>();
        validator
            .Setup(service => service.ValidateAsync(
                "omdb",
                "typed-key",
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderKeyValidationResult(validationStatus));
        var viewModel = new SettingsViewModel(
            repository.Object,
            providerKeyValidator: validator.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.OmdbApiKey = "typed-key";

        await viewModel.TestOmdbApiKeyCommand.ExecuteAsync(null);

        viewModel.OmdbTestStatus.Should().Be(expectedText);
        viewModel.CanClearOmdbApiKey.Should().BeFalse();
        validator.VerifyAll();
    }

    [Fact]
    public void TestProviderKeyCommands_RequireNonEmptyPrimaryKey()
    {
        var viewModel = new SettingsViewModel(Mock.Of<ISettingsRepository>());

        viewModel.TestTmdbApiKeyCommand.CanExecute(null).Should().BeFalse();
        viewModel.TestOmdbApiKeyCommand.CanExecute(null).Should().BeFalse();
        viewModel.TestTvdbApiKeyCommand.CanExecute(null).Should().BeFalse();
        viewModel.TestOpenSubtitlesApiKeyCommand.CanExecute(null).Should().BeFalse();

        viewModel.TmdbApiKey = "tmdb-key";
        viewModel.OmdbApiKey = "omdb-key";
        viewModel.TvdbPin = "pin-without-key";
        viewModel.OpenSubtitlesApiKey = "opensubtitles-key";

        viewModel.TestTmdbApiKeyCommand.CanExecute(null).Should().BeTrue();
        viewModel.TestOmdbApiKeyCommand.CanExecute(null).Should().BeTrue();
        viewModel.TestTvdbApiKeyCommand.CanExecute(null).Should().BeFalse();
        viewModel.TestOpenSubtitlesApiKeyCommand.CanExecute(null).Should().BeTrue();

        viewModel.TvdbApiKey = "tvdb-key";
        viewModel.TestTvdbApiKeyCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task TestOmdbApiKeyCommand_UsesValidatorMessage()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var validator = new Mock<IProviderKeyValidator>();
        validator.Setup(service => service.ValidateAsync(
                "omdb",
                "typed-key",
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderKeyValidationResult(
                ProviderKeyValidationStatus.InvalidKey,
                "Enter a key to test."));
        var viewModel = new SettingsViewModel(
            repository.Object,
            providerKeyValidator: validator.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.OmdbApiKey = "typed-key";

        await viewModel.TestOmdbApiKeyCommand.ExecuteAsync(null);

        viewModel.OmdbTestStatus.Should().Be("Enter a key to test.");
    }

    [Fact]
    public void CredentialRecoveryState_ShowsDismissibleNoticeAndArchivePath()
    {
        const string archivePath = "C:\\profile\\credentials.unreadable-test.dat";
        var repository = new Mock<ISettingsRepository>();
        string? currentArchivePath = archivePath;
        var recovery = repository.As<ICredentialRecoveryState>();
        recovery
            .SetupGet(state => state.CredentialRecoveryArchivePath)
            .Returns(() => currentArchivePath);
        recovery
            .Setup(state => state.ClearCredentialRecovery())
            .Callback(() => currentArchivePath = null);

        var viewModel = new SettingsViewModel(repository.Object);

        viewModel.ShowCredentialRecoveryNotice.Should().BeTrue();
        viewModel.CredentialRecoveryArchivePath.Should().Be(archivePath);
        viewModel.ShowCredentialRecoveryNotice = false;
        viewModel.ShowCredentialRecoveryNotice.Should().BeFalse();
        viewModel.CredentialRecoveryArchivePath.Should().BeEmpty();
        recovery.Verify(state => state.ClearCredentialRecovery(), Times.Once);

        new SettingsViewModel(repository.Object)
            .ShowCredentialRecoveryNotice.Should().BeFalse();
    }

    [Fact]
    public async Task SaveSettings_CredentialRecoveryCompleted_HidesNoticeFromSharedState()
    {
        string? currentArchivePath =
            "C:\\profile\\credentials.unreadable-test.dat";
        var settings = new AppSettings();
        var repository = new Mock<ISettingsRepository>();
        var recovery = repository.As<ICredentialRecoveryState>();
        recovery
            .SetupGet(state => state.CredentialRecoveryArchivePath)
            .Returns(() => currentArchivePath);
        recovery
            .Setup(state => state.ClearCredentialRecovery())
            .Callback(() => currentArchivePath = null);
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((update, _) =>
            {
                update(settings);
                recovery.Object.ClearCredentialRecovery();
            })
            .Returns(Task.CompletedTask);
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.ShowCredentialRecoveryNotice.Should().BeTrue();
        viewModel.OmdbApiKey = "replacement-key";

        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        viewModel.ShowCredentialRecoveryNotice.Should().BeFalse();
        viewModel.CredentialRecoveryArchivePath.Should().BeEmpty();
        recovery.Verify(state => state.ClearCredentialRecovery(), Times.Once);
    }

    [Fact]
    public async Task SaveSettings_OmdbAndTvdbPin_AreIncludedInSharedSettingsUpdate()
    {
        var settings = new AppSettings();
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>(
                (update, _) => update(settings))
            .Returns(Task.CompletedTask);
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.OmdbApiKey = "omdb-key";
        viewModel.TvdbPin = "subscriber-pin";

        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        settings.ApiKeys.OmdbApiKey.Should().Be("omdb-key");
        settings.ApiKeys.TvdbPin.Should().Be("subscriber-pin");
    }

    [Fact]
    public void NavigateToHomeCommand_UsesPageNavigation()
    {
        var navigation = new Mock<INavigationService>();
        var viewModel = new SettingsViewModel(
            Mock.Of<ISettingsRepository>(),
            navigationService: navigation.Object);

        viewModel.NavigateToHomeCommand.Execute(null);

        navigation.Verify(service => service.NavigateTo("home"), Times.Once);
    }

    [Fact]
    public void UnsupportedUpdateService_DisablesCheckCommand()
    {
        var updates = new Mock<IUpdateCheckService>();
        updates.SetupGet(service => service.SupportsUpdateChecks).Returns(false);
        var viewModel = new SettingsViewModel(
            Mock.Of<ISettingsRepository>(),
            updateCheckService: updates.Object);

        viewModel.CanCheckForUpdates.Should().BeFalse();
        viewModel.UpdateAvailabilityText.Should()
            .Be("Unavailable in portable/preview build");
        viewModel.CheckForUpdatesCommand.CanExecute(null).Should().BeFalse();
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

        viewModel.RenamePreview.Should().StartWith("Movie (in place): Inception.mkv");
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
            initial.PresetStarterSeedVersion = PresetStarterCatalog.CurrentSeedVersion;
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

    [Fact]
    public void BuiltInProviders_ConfiguredLocalIndexProvider_IsLeftToItsSettingsCard()
    {
        var keyless = CreateProvider("tvmaze", "TVmaze", ProviderAuthMode.Keyless, MediaKinds.TvEpisode);
        var localImdb = CreateProvider("imdb-local", "IMDb (local index)", ProviderAuthMode.LocalIndex, MediaKinds.Movie | MediaKinds.TvEpisode);
        var registry = new Mock<IMediaProviderRegistry>();
        registry.SetupGet(r => r.Providers).Returns([keyless, localImdb]);

        var viewModel = new SettingsViewModel(
            Mock.Of<ISettingsRepository>(),
            providerRegistry: registry.Object);

        viewModel.BuiltInProviders.Select(provider => provider.Id).Should().Equal("tvmaze");
    }

    private static IMediaMetadataProvider CreateProvider(
        string id,
        string displayName,
        ProviderAuthMode authMode,
        MediaKinds kinds)
    {
        var provider = new Mock<IMediaMetadataProvider>();
        provider.SetupGet(p => p.Id).Returns(id);
        provider.SetupGet(p => p.DisplayName).Returns(displayName);
        provider.SetupGet(p => p.AuthMode).Returns(authMode);
        provider.SetupGet(p => p.SupportedKinds).Returns(kinds);
        provider.SetupGet(p => p.IsConfigured).Returns(true);
        return provider.Object;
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
