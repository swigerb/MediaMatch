using System.Collections.Concurrent;
using System.Diagnostics;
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
using Microsoft.Extensions.Logging;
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
    public async Task PatternEdit_EditorCatalogAndExamples_ValidateAndApplyImmediately()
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
        await viewModel.WaitForPendingSettingsSavesAsync();
        repository.Verify(repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClearOutputFolder_InstantlyResetsOnlyChosenDestination(bool movies)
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
        await viewModel.WaitForPendingSettingsSavesAsync();

        settings.OutputFolders.MoviesRoot.Should().Be(movies ? string.Empty : @"D:\Movies");
        settings.OutputFolders.SeriesRoot.Should().Be(movies ? @"E:\Series" : string.Empty);
    }

    [Fact]
    public async Task AnimeTitleLanguage_Change_PersistsImmediately()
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
        await viewModel.WaitForPendingSettingsSavesAsync();

        settings.AnimeTitleLanguage.Should().Be(AnimeTitleLanguage.Romaji);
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
                viewModel.StatusMessage == "Appearance saved.")
            {
                persisted.TrySetResult();
            }
        };

        viewModel.TmdbApiKey = "unsaved-tmdb";
        viewModel.SelectedThemeIndex = (int)ThemeMode.Dark;
        await persisted.Task.WaitAsync(TimeSpan.FromSeconds(60));

        settings.ThemeMode.Should().Be(ThemeMode.Dark);
        settings.ApiKeys.TmdbApiKey.Should().Be("saved-tmdb");
        viewModel.StatusMessage.Should().Be("Appearance saved.");
        repository.Verify(
            repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        var reloaded = new SettingsViewModel(repository.Object);
        await reloaded.LoadSettingsCommand.ExecuteAsync(null);
        reloaded.SelectedThemeIndex.Should().Be((int)ThemeMode.Dark);
    }

    [Theory]
    [InlineData(ThemeMode.Light, FontScale.Large)]
    [InlineData(ThemeMode.Dark, FontScale.ExtraLarge)]
    [InlineData(ThemeMode.Light, FontScale.Small)]
    public async Task SelectedFontScaleIndex_ExplicitTheme_PersistsFontScaleAndKeepsTheme(
        ThemeMode theme, FontScale fontScale)
    {
        // Changing the Font size under an explicit Light or Dark theme once left the window with
        // the Windows theme's colors; the size change must never touch the theme setting.
        var settings = new AppSettings { ThemeMode = theme, FontScale = FontScale.Medium };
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

        viewModel.SelectedFontScaleIndex = (int)fontScale;
        await viewModel.WaitForPendingSettingsSavesAsync();

        settings.FontScale.Should().Be(fontScale);
        settings.ThemeMode.Should().Be(theme);
        viewModel.SelectedThemeIndex.Should().Be((int)theme);
        viewModel.FontPreviewSize.Should().Be(TypeRamp.BaseSize(fontScale));
    }

    [Fact]
    public async Task SelectedThemeIndex_PersistenceFails_ReportsError()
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
        await attempted.Task.WaitAsync(TimeSpan.FromSeconds(60));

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
        var viewModel = new SettingsViewModel(
            repository.Object,
            settingsPersistenceCoordinator: new SettingsPersistenceCoordinator(
                _ => Task.CompletedTask));
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.SelectedThemeIndex = (int)ThemeMode.Dark;
        await firstWriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));
        viewModel.SelectedThemeIndex = (int)ThemeMode.System;

        await Task.Delay(50);
        Volatile.Read(ref writeCount).Should().Be(1,
            "the second persistence must wait for the first to finish");

        releaseFirstWrite.TrySetResult();
        await WaitForAsync(
            () => Volatile.Read(ref writeCount) == 2,
            TimeSpan.FromSeconds(60));

        writes.Should().Equal(ThemeMode.Dark, ThemeMode.System);
        settings.ThemeMode.Should().Be(ThemeMode.System);
    }

    [Fact]
    public async Task SelectedThemeIndex_FailedWrite_PreservesLastPersistedTheme()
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
            TimeSpan.FromSeconds(60));
        viewModel.SelectedThemeIndex = (int)ThemeMode.System;
        await WaitForAsync(
            () => viewModel.StatusSeverity == SettingsStatusSeverity.Error,
            TimeSpan.FromSeconds(60));

        viewModel.SelectedThemeIndex.Should().Be((int)ThemeMode.System);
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
        await WaitForAsync(
            () => Volatile.Read(ref writeCount) == 1,
            TimeSpan.FromSeconds(60));
        viewModel.SelectedThemeIndex = (int)ThemeMode.System;

        await WaitForAsync(
            () => settings.ThemeMode == ThemeMode.System,
            TimeSpan.FromSeconds(60));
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
    public async Task InstantApply_DoesNotPersistUnrelatedProviderDrafts()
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
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>(
                (update, _) => update(settings))
            .Returns(Task.CompletedTask);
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
        await viewModel.WaitForPendingSettingsSavesAsync();

        settings.ApiKeys.TmdbApiKey.Should().Be("tmdb");
        settings.ApiKeys.TvdbApiKey.Should().Be("tvdb");
        settings.ApiKeys.OpenSubtitlesApiKey.Should().Be("subtitles");
        settings.RenamePatterns.MoviePattern.Should().Be("{y}{extension}");
        settings.RenamePatterns.SeriesPattern.Should().Be("{s00e00}{extension}");
        settings.RenamePatterns.AnimePattern.Should().Be("{t}{extension}");
        settings.OutputFolders.MoviesRoot.Should().BeEmpty();
        settings.OutputFolders.SeriesRoot.Should().Be(@"F:\Anime");
        settings.ThemeMode.Should().Be(ThemeMode.Dark);
        settings.FontScale.Should().Be(FontScale.ExtraLarge);
        viewModel.TmdbApiKey.Should().Be("changed");
        repository.Verify(
            repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(3));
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

    private sealed class PumpingSynchronizationContext :
        SynchronizationContext
    {
        private readonly ConcurrentQueue<(
            SendOrPostCallback Callback,
            object? State)> _callbacks = new();
        private readonly AutoResetEvent _available = new(false);

        public override void Post(
            SendOrPostCallback callback,
            object? state)
        {
            _callbacks.Enqueue((callback, state));
            _available.Set();
        }

        public void PumpUntil(Task task)
        {
            var timeout = Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                if (_callbacks.TryDequeue(out var work))
                {
                    work.Callback(work.State);
                    continue;
                }

                _available.WaitOne(10);
                if (timeout.Elapsed > TimeSpan.FromSeconds(60))
                    throw new TimeoutException(
                        "The settings persistence task did not complete.");
            }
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
        viewModel.TmdbStatus.Should().Be("Not saved");
        viewModel.HasTvdbApiKey.Should().BeTrue();
        viewModel.TvdbStatus.Should().Be("Not saved");
        viewModel.HasOpenSubtitlesApiKey.Should().BeTrue();
        viewModel.OpenSubtitlesStatus.Should().Be("Not saved");
    }

    [Fact]
    public async Task ClearProviderKeys_Enablement_IncludesTypedAndSavedValues()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.CanClearTmdbApiKey.Should().BeFalse();
        viewModel.TmdbApiKey = "typed-but-unsaved";
        viewModel.HasTmdbApiKey.Should().BeTrue();
        viewModel.CanClearTmdbApiKey.Should().BeTrue();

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

    [Fact]
    public async Task SaveTvdbProvider_PinOnlyChange_EnablesExplicitSave()
    {
        var settings = new AppSettings();
        settings.ApiKeys.TvdbApiKey = "tvdb-key";
        settings.ApiKeys.TvdbPin = "old-pin";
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

        viewModel.TvdbPin = "new-pin";
        viewModel.CanSaveTvdbApiKey.Should().BeTrue();
        await viewModel.SaveTvdbApiKeyCommand.ExecuteAsync(null);

        settings.ApiKeys.TvdbApiKey.Should().Be("tvdb-key");
        settings.ApiKeys.TvdbPin.Should().Be("new-pin");
    }

    [Fact]
    public async Task ClearProviderKey_TypedOnly_ClearsDraftWithoutPersisting()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.TmdbApiKey = "unsaved-key";

        await viewModel.ClearTmdbApiKeyCommand.ExecuteAsync(null);

        viewModel.TmdbApiKey.Should().BeEmpty();
        repository.Verify(
            repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ClearProviderKey_SavedValue_PersistsOnlyThatProvider()
    {
        var settings = new AppSettings();
        settings.ApiKeys.TmdbApiKey = "tmdb-key";
        settings.ApiKeys.OmdbApiKey = "omdb-key";
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>(
                (update, _) => update(settings))
            .Returns(Task.CompletedTask);
        var live = new Mock<ILiveSettingsService>();
        var viewModel = new SettingsViewModel(
            repository.Object,
            liveSettingsService: live.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        await viewModel.ClearTmdbApiKeyCommand.ExecuteAsync(null);

        settings.ApiKeys.TmdbApiKey.Should().BeEmpty();
        settings.ApiKeys.OmdbApiKey.Should().Be("omdb-key");
        viewModel.TmdbStatus.Should().Be("Optional · not configured");
        live.Verify(
            service => service.ApplySavedAsync(It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task TestProviderKey_ChangedWhileRunning_DoesNotApplyStaleResult()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var validation = new TaskCompletionSource<ProviderKeyValidationResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var validator = new Mock<IProviderKeyValidator>();
        validator.Setup(service => service.ValidateAsync(
                "omdb",
                "old-key",
                null,
                It.IsAny<CancellationToken>()))
            .Returns(validation.Task);
        var viewModel = new SettingsViewModel(
            repository.Object,
            providerKeyValidator: validator.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.OmdbApiKey = "old-key";
        var test = viewModel.TestOmdbApiKeyCommand.ExecuteAsync(null);

        viewModel.OmdbApiKey = "new-key";
        validation.SetResult(new(
            ProviderKeyValidationStatus.InvalidKey,
            "Invalid key"));
        await test;

        viewModel.OmdbTestStatus.Should().BeEmpty();
        viewModel.OmdbTestValidationStatus.Should().BeNull();
        viewModel.OmdbTestTone.Should().Be(ProviderStatusTone.None);
        viewModel.OmdbStatusTone.Should().Be(ProviderStatusTone.Attention);
        viewModel.OmdbStatus.Should().Be("Not saved");
    }

    [Fact]
    public async Task ProviderStatus_SavedKeyAndTestResult_ShowAsSeparatePills()
    {
        // Native review: "Configured" and "Valid" were two plain lines; an invalid saved key
        // replaced "Configured" with "Invalid key", so the saved state was lost.
        var settings = new AppSettings();
        settings.ApiKeys.TmdbApiKey = "saved-key";
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var pending = new TaskCompletionSource<ProviderKeyValidationResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var validator = new Mock<IProviderKeyValidator>();
        validator.Setup(service => service.ValidateAsync(
                "tmdb",
                "saved-key",
                null,
                It.IsAny<CancellationToken>()))
            .Returns(pending.Task);
        validator.Setup(service => service.ValidateAsync(
                "tmdb",
                "typed-key",
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderKeyValidationResult(
                ProviderKeyValidationStatus.Valid,
                "Valid"));
        var viewModel = new SettingsViewModel(
            repository.Object,
            providerKeyValidator: validator.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.TmdbStatus.Should().Be("Configured");
        viewModel.TmdbStatusTone.Should().Be(ProviderStatusTone.Success);
        viewModel.TmdbTestTone.Should().Be(ProviderStatusTone.None);

        var test = viewModel.TestTmdbApiKeyCommand.ExecuteAsync(null);
        viewModel.TmdbTestStatus.Should().Be("Testing…");
        viewModel.TmdbTestTone.Should().Be(ProviderStatusTone.Busy);
        pending.SetResult(new(ProviderKeyValidationStatus.InvalidKey, "Invalid key"));
        await test;

        viewModel.TmdbStatus.Should().Be("Configured");
        viewModel.TmdbStatusTone.Should().Be(ProviderStatusTone.Success);
        viewModel.TmdbTestStatus.Should().Be("Invalid key");
        viewModel.TmdbTestTone.Should().Be(ProviderStatusTone.Critical);

        viewModel.TmdbApiKey = "typed-key";
        await viewModel.TestTmdbApiKeyCommand.ExecuteAsync(null);

        viewModel.TmdbStatus.Should().Be("Not saved");
        viewModel.TmdbStatusTone.Should().Be(ProviderStatusTone.Attention);
        viewModel.TmdbTestStatus.Should().Be("Valid");
        viewModel.TmdbTestTone.Should().Be(ProviderStatusTone.Success);

        viewModel.TmdbApiKey = "bad key!";
        viewModel.TmdbStatus.Should().Be("Invalid key · not saved");
        viewModel.TmdbStatusTone.Should().Be(ProviderStatusTone.Critical);
        viewModel.TmdbTestTone.Should().Be(ProviderStatusTone.None);
    }

    [Fact]
    public async Task ProviderStatus_RejectedUnsavedKey_ShowsOnePill()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new AppSettings());
        var validator = new Mock<IProviderKeyValidator>();
        validator.Setup(service => service.ValidateAsync(
                It.IsAny<string>(), "typed-key", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderKeyValidationResult(ProviderKeyValidationStatus.InvalidKey, "Invalid key"));
        var viewModel = new SettingsViewModel(repository.Object, providerKeyValidator: validator.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        var changed = new HashSet<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        viewModel.TmdbApiKey = "typed-key";
        viewModel.ShowsTmdbStatus.Should().BeTrue();
        changed.Clear();
        await viewModel.TestTmdbApiKeyCommand.ExecuteAsync(null);

        viewModel.ShowsTmdbStatus.Should().BeFalse("two pills would repeat one problem");
        viewModel.TmdbTestPill.Should().Be("Invalid key · not saved");
        viewModel.TmdbTestTone.Should().Be(ProviderStatusTone.Critical);
        changed.Should().Contain([nameof(viewModel.ShowsTmdbStatus), nameof(viewModel.TmdbTestPill)]);

        viewModel.TmdbApiKey = "other-key";
        viewModel.ShowsTmdbStatus.Should().BeTrue();
        viewModel.TmdbTestPill.Should().BeEmpty();
    }

    [Fact]
    public void BuiltInProviders_AnimeOnlyProvider_SaysAnimeMatchingAndNoKeyRequired()
    {
        var registry = new Mock<IMediaProviderRegistry>();
        registry.SetupGet(r => r.Providers).Returns(
        [
            CreateProvider("anilist", "AniList", ProviderAuthMode.Keyless, MediaKinds.Anime),
            CreateProvider("tvmaze", "TVmaze", ProviderAuthMode.Keyless, MediaKinds.TvEpisode)
        ]);

        var viewModel = new SettingsViewModel(Mock.Of<ISettingsRepository>(), providerRegistry: registry.Object);

        viewModel.BuiltInProviders.Select(row => row.Description).Should().Equal("Anime matching", "TV show matching");
        viewModel.BuiltInProviders.Should().OnlyContain(row =>
            row.Status == "No key required" && row.StatusTone == ProviderStatusTone.Neutral);
    }

    [Fact]
    public void ProviderHealth_FailureAndRecovery_UpdateTheRowOnlyWhileThePageIsOpen()
    {
        var registry = new Mock<IMediaProviderRegistry>();
        registry.SetupGet(r => r.Providers).Returns(
            [CreateProvider("anilist", "AniList", ProviderAuthMode.Keyless, MediaKinds.Anime)]);
        var health = new MediaMatch.Infrastructure.Providers.ProviderHealthMonitor();
        health.Record("anilist", new ProviderHealth(true, StatusCode: System.Net.HttpStatusCode.BadRequest));
        var viewModel = new SettingsViewModel(
            Mock.Of<ISettingsRepository>(), providerRegistry: registry.Object, providerHealth: health);
        var row = viewModel.BuiltInProviders.Single();
        var queued = new Queue<Action>();

        viewModel.StartProviderHealthUpdates(queued.Enqueue);
        row.Status.Should().Be("Last lookup failed (HTTP 400)", "earlier failures show when the page opens");
        row.StatusTone.Should().Be(ProviderStatusTone.Caution);
        row.AutomationName.Should().Be("AniList: Last lookup failed (HTTP 400)");

        health.Record("anilist", new ProviderHealth(true, TimedOut: true));
        row.Status.Should().Be("Last lookup failed (HTTP 400)", "updates wait for the UI thread");
        queued.Dequeue()();
        row.Status.Should().Be("Last lookup timed out");

        health.Record("anilist", ProviderHealth.Healthy);
        queued.Dequeue()();
        row.Status.Should().Be("No key required");

        viewModel.StopProviderHealthUpdates();
        health.Record("anilist", new ProviderHealth(true));
        queued.Should().BeEmpty();
        row.Status.Should().Be("No key required");
    }

    [Fact]
    public async Task RapidPatternEdits_PersistOnlyNewestValidSnapshot()
    {
        var settings = new AppSettings();
        var savedPatterns = new List<string>();
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Action<AppSettings>, CancellationToken>((update, _) =>
            {
                update(settings);
                savedPatterns.Add(settings.RenamePatterns.MoviePattern);
                return Task.CompletedTask;
            });
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.MovieRenamePattern = "{n}{extension}";
        viewModel.MovieRenamePattern = "{n} ({y}){extension}";
        await viewModel.WaitForPendingSettingsSavesAsync();

        savedPatterns.Should().Equal("{n} ({y}){extension}");
        settings.RenamePatterns.MoviePattern.Should()
            .Be("{n} ({y}){extension}");
    }

    [Fact]
    public async Task RapidPatternEdits_InvalidLatestInput_PersistsLastValidSnapshot()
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
        var delayEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new SettingsPersistenceCoordinator(delay =>
        {
            delayEntered.TrySetResult();
            return releaseDelay.Task;
        });
        var viewModel = new SettingsViewModel(
            repository.Object,
            settingsPersistenceCoordinator: coordinator);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.MovieRenamePattern = "{n}{extension}";
        await delayEntered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        viewModel.MovieRenamePattern = "{n";
        releaseDelay.TrySetResult();
        await viewModel.WaitForPendingSettingsSavesAsync();

        settings.RenamePatterns.MoviePattern.Should().Be("{n}{extension}");
        viewModel.MovieRenamePattern.Should().Be("{n");
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should().Contain("last valid pattern");
    }

    [Fact]
    public async Task RapidNavigation_TwoInstances_PersistFirstEditAndSiblingUpdate()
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
        var delayEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new SettingsPersistenceCoordinator(delay =>
        {
            delayEntered.TrySetResult();
            return releaseDelay.Task;
        });
        var coordinatedRepository = new CoordinatedSettingsRepository(
            repository.Object,
            coordinator);
        var first = new SettingsViewModel(
            coordinatedRepository,
            settingsPersistenceCoordinator: coordinator);
        var second = new SettingsViewModel(
            coordinatedRepository,
            settingsPersistenceCoordinator: coordinator);
        await first.LoadSettingsCommand.ExecuteAsync(null);
        first.MovieRenamePattern = "{n} [{y}]{extension}";
        await delayEntered.Task.WaitAsync(TimeSpan.FromSeconds(60));

        var reload = second.LoadSettingsCommand.ExecuteAsync(null);
        reload.IsCompleted.Should().BeFalse(
            "a replacement page must wait for the first page's pending save");

        releaseDelay.TrySetResult();
        await reload;
        second.MovieRenamePattern.Should().Be("{n} [{y}]{extension}");

        second.SeriesRenamePattern = "{n} - S{s00}E{e00}{extension}";
        await second.WaitForPendingSettingsSavesAsync();

        settings.RenamePatterns.MoviePattern.Should().Be("{n} [{y}]{extension}");
        settings.RenamePatterns.SeriesPattern.Should()
            .Be("{n} - S{s00}E{e00}{extension}");
    }

    [Fact]
    public async Task CloseFlush_DuringDebounce_PersistsLatestEditBeforeCompleting()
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
        var delayEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new SettingsPersistenceCoordinator(delay =>
        {
            delayEntered.TrySetResult();
            return releaseDelay.Task;
        });
        var viewModel = new SettingsViewModel(
            repository.Object,
            settingsPersistenceCoordinator: coordinator);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.MovieOutputFolder = @"D:\Movies";
        await delayEntered.Task.WaitAsync(TimeSpan.FromSeconds(60));

        var closeFlush = coordinator.FlushAsync();
        closeFlush.IsCompleted.Should().BeFalse(
            "window close must remain deferred until persistence completes");
        releaseDelay.TrySetResult();
        await closeFlush;

        settings.OutputFolders.MoviesRoot.Should().Be(@"D:\Movies");
    }

    [Fact]
    public async Task InstantApplyBurst_CoalescesDelayAndPersistsLatestSnapshot()
    {
        var delayEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var delayCount = 0;
        var coordinator = new SettingsPersistenceCoordinator(_ =>
        {
            Interlocked.Increment(ref delayCount);
            delayEntered.TrySetResult();
            return releaseDelay.Task;
        });
        var persisted = new List<int>();

        for (var value = 0; value < 8; value++)
        {
            var snapshot = value;
            _ = coordinator.ScheduleAsync(
                SettingsPersistenceScope.Patterns,
                TimeSpan.FromMilliseconds(250),
                () =>
                {
                    persisted.Add(snapshot);
                    return Task.CompletedTask;
                });
        }

        await delayEntered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        Volatile.Read(ref delayCount).Should().Be(1);
        var flush = coordinator.FlushAsync();
        flush.IsCompleted.Should().BeFalse();

        releaseDelay.TrySetResult();
        await flush;

        persisted.Should().Equal(7);
        Volatile.Read(ref delayCount).Should().Be(1);
    }

    [Fact]
    public async Task InstantApplyNotifications_UseCapturedUiSynchronizationContext()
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
        var delayEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new SettingsPersistenceCoordinator(_ =>
        {
            delayEntered.TrySetResult();
            return releaseDelay.Task;
        });
        var uiContext = new PumpingSynchronizationContext();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(uiContext);
        try
        {
            var viewModel = new SettingsViewModel(
                repository.Object,
                settingsPersistenceCoordinator: coordinator);
            await viewModel.LoadSettingsCommand.ExecuteAsync(null);
            var notificationContexts = new List<SynchronizationContext?>();
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is
                    nameof(SettingsViewModel.StatusMessage) or
                    nameof(SettingsViewModel.NeedsSettingsLoadRetry))
                {
                    notificationContexts.Add(SynchronizationContext.Current);
                    if (!ReferenceEquals(
                            SynchronizationContext.Current,
                            uiContext))
                    {
                        throw new InvalidOperationException(
                            "Settings notification was raised off the UI thread.");
                    }
                }
            };

            viewModel.MovieRenamePattern = "{n} ({y}){extension}";
            await delayEntered.Task.WaitAsync(TimeSpan.FromSeconds(60));
            releaseDelay.TrySetResult();
            var flush = viewModel.WaitForPendingSettingsSavesAsync();
            uiContext.PumpUntil(flush);
            await flush;

            notificationContexts.Should().NotBeEmpty();
            notificationContexts.Should().OnlyContain(context =>
                ReferenceEquals(context, uiContext));
            viewModel.StatusMessage.Should().Be("Patterns saved.");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    [Fact]
    public async Task CoordinatedRepository_LoadAsync_WaitsForNonViewModelWrite()
    {
        var settings = new AppSettings();
        var loadCount = 0;
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                Interlocked.Increment(ref loadCount);
                return settings;
            });
        var delayEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new SettingsPersistenceCoordinator(_ =>
        {
            delayEntered.TrySetResult();
            return releaseDelay.Task;
        });
        var coordinated = new CoordinatedSettingsRepository(
            repository.Object,
            coordinator);
        _ = coordinator.ScheduleAsync(
            SettingsPersistenceScope.OutputFolders,
            TimeSpan.FromMilliseconds(250),
            () =>
            {
                settings.OutputFolders.MoviesRoot = @"D:\Movies";
                return Task.CompletedTask;
            });
        await delayEntered.Task.WaitAsync(TimeSpan.FromSeconds(60));

        var load = coordinated.LoadAsync();
        load.IsCompleted.Should().BeFalse();
        Volatile.Read(ref loadCount).Should().Be(0);
        releaseDelay.TrySetResult();
        var loaded = await load;

        loaded.OutputFolders.MoviesRoot.Should().Be(@"D:\Movies");
        Volatile.Read(ref loadCount).Should().Be(1);
    }

    [Fact]
    public async Task CoordinatorFault_ReportsErrorAndAllowsLaterSave()
    {
        var settings = new AppSettings();
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var logger = new Mock<ILogger<SettingsPersistenceCoordinator>>();
        var coordinator = new SettingsPersistenceCoordinator(
            _ => Task.CompletedTask,
            logger.Object);
        await coordinator.ScheduleAsync(
            SettingsPersistenceScope.Appearance,
            TimeSpan.Zero,
            () => throw new InvalidOperationException("first write failed"));
        var saved = 0;
        await coordinator.ScheduleAsync(
            SettingsPersistenceScope.Appearance,
            TimeSpan.Zero,
            () =>
            {
                saved++;
                return Task.CompletedTask;
            });

        await coordinator.FlushAsync();
        var loaded = await new CoordinatedSettingsRepository(
            repository.Object,
            coordinator).LoadAsync();

        saved.Should().Be(1);
        loaded.Should().BeSameAs(settings);
        logger.Verify(
            item => item.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) =>
                    state != null &&
                    state.ToString()!.Contains(
                        "scope remains available",
                        StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public void SettingsCloseFlushGate_CancelsReentrantCloseUntilFlushCompletes()
    {
        var gate = new SettingsCloseFlushGate();

        gate.ShouldCancelClose.Should().BeTrue();
        gate.TryBeginFlush().Should().BeTrue();
        gate.ShouldCancelClose.Should().BeTrue();
        gate.TryBeginFlush().Should().BeFalse();

        gate.AllowClose();

        gate.ShouldCancelClose.Should().BeFalse();
        gate.TryBeginFlush().Should().BeFalse();
    }

    [Fact]
    public async Task PatternPersistenceFailure_LeavesLastValidValuePersisted()
    {
        var settings = new AppSettings();
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SettingsPersistenceException("write failed"));
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.MovieRenamePattern = "{n}{extension}";
        await viewModel.WaitForPendingSettingsSavesAsync();

        settings.RenamePatterns.MoviePattern.Should()
            .Be(RenameSettings.DefaultMoviePattern);
        viewModel.MovieRenamePattern.Should().Be("{n}{extension}");
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should().Contain("last valid patterns remain active");
    }

    [Fact]
    public async Task NamingStyles_ApplyAbovePatternsWithoutSeedingPresets()
    {
        var settings = new AppSettings
        {
            RenamePatterns = new()
            {
                MoviePattern = "{n}{extension}",
                SeriesPattern = "{n}{extension}",
                AnimePattern = "{n}{extension}"
            },
            OutputFolders = new()
            {
                MoviesRoot = @"D:\Movies",
                SeriesRoot = @"E:\Series"
            }
        };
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

        viewModel.ApplyNamingStyleCommand.Execute("Simple In-Place");
        await viewModel.WaitForPendingSettingsSavesAsync();

        viewModel.MovieRenamePattern.Should().Be("{n} ({y}){extension}");
        viewModel.SeriesRenamePattern.Should()
            .Be("{n} - {s00e00} - {t}{extension}");
        settings.OutputFolders.MoviesRoot.Should().BeEmpty();
        settings.OutputFolders.SeriesRoot.Should().BeEmpty();
        settings.Presets.Should().BeEmpty(
            "starter preset seeding belongs to issue 220");
        viewModel.IsInPlaceNamingStyle.Should().BeTrue();
        settings.RenamePatterns.NamingStyle.Should().Be(NamingStyles.SimpleInPlace);
        viewModel.NamingStyleMessage.Should().Be(
            "Simple In-Place naming is now active. Files stay in their current folders.");
        viewModel.StatusMessage.Should().BeEmpty(
            "the confirmation belongs beside the naming styles, not in the page banner");
    }

    [Theory]
    [InlineData("Jellyfin", false, NamingStyles.Jellyfin)]
    [InlineData("Kodi", false, NamingStyles.Kodi)]
    [InlineData("", false, NamingStyles.Plex)]
    [InlineData("Plex", true, NamingStyles.SimpleInPlace)]
    [InlineData("Custom", false, NamingStyles.Custom)]
    public async Task LoadSettings_SavedPatternsAndStyle_SelectsMatchingNamingStyle(
        string savedStyle,
        bool inPlacePatterns,
        string expected)
    {
        var settings = new AppSettings();
        settings.RenamePatterns.NamingStyle = savedStyle;
        if (inPlacePatterns)
        {
            settings.RenamePatterns.MoviePattern = NamingStyles.InPlaceMoviePattern;
            settings.RenamePatterns.SeriesPattern = NamingStyles.InPlaceSeriesPattern;
            settings.RenamePatterns.AnimePattern = NamingStyles.InPlaceAnimePattern;
        }
        var viewModel = new SettingsViewModel(CreatePersistingRepository(settings).Object);

        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.ActiveNamingStyle.Should().Be(expected);
        new[]
        {
            viewModel.IsPlexNamingStyle,
            viewModel.IsJellyfinNamingStyle,
            viewModel.IsKodiNamingStyle,
            viewModel.IsInPlaceNamingStyle,
            viewModel.IsCustomNamingStyle
        }.Should().ContainSingle(isActive => isActive);
    }

    [Fact]
    public async Task ApplyNamingStyle_LibraryStyle_SelectsSavesAndConfirmsInline()
    {
        var settings = new AppSettings();
        var viewModel = new SettingsViewModel(CreatePersistingRepository(settings).Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.IsPlexNamingStyle.Should().BeTrue();

        viewModel.ApplyNamingStyleCommand.Execute("Jellyfin");
        await viewModel.WaitForPendingSettingsSavesAsync();

        viewModel.IsJellyfinNamingStyle.Should().BeTrue();
        viewModel.IsPlexNamingStyle.Should().BeFalse();
        viewModel.IsNamingStyleMessageOpen.Should().BeTrue();
        viewModel.NamingStyleMessage.Should().Be("Jellyfin naming is now active.");
        viewModel.StatusMessage.Should().BeEmpty();
        settings.RenamePatterns.NamingStyle.Should().Be(NamingStyles.Jellyfin,
            "Plex, Jellyfin and Kodi share patterns, so only the saved name keeps the choice");

        var reopened = new SettingsViewModel(CreatePersistingRepository(settings).Object);
        await reopened.LoadSettingsCommand.ExecuteAsync(null);
        reopened.IsJellyfinNamingStyle.Should().BeTrue();
        reopened.IsNamingStyleMessageOpen.Should().BeFalse();
    }

    [Fact]
    public async Task PatternEdit_AfterChoosingStyle_SelectsCustomAndClosesConfirmation()
    {
        var settings = new AppSettings();
        var viewModel = new SettingsViewModel(CreatePersistingRepository(settings).Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.ApplyNamingStyleCommand.Execute("Kodi");
        await viewModel.WaitForPendingSettingsSavesAsync();

        viewModel.MovieRenamePattern = "{n}{extension}";
        await viewModel.WaitForPendingSettingsSavesAsync();

        viewModel.IsCustomNamingStyle.Should().BeTrue();
        viewModel.IsKodiNamingStyle.Should().BeFalse();
        viewModel.IsNamingStyleMessageOpen.Should().BeFalse();
        settings.RenamePatterns.NamingStyle.Should().Be(NamingStyles.Custom);
        viewModel.StatusMessage.Should().Be("Patterns saved.");

        viewModel.ApplyNamingStyleCommand.Execute("Plex");
        await viewModel.WaitForPendingSettingsSavesAsync();

        viewModel.IsPlexNamingStyle.Should().BeTrue();
        viewModel.MovieRenamePattern.Should().Be(RenameSettings.DefaultMoviePattern);
        settings.RenamePatterns.NamingStyle.Should().Be(NamingStyles.Plex);
        viewModel.StatusMessage.Should().BeEmpty(
            "the inline confirmation replaces the earlier page banner");
    }

    [Fact]
    public async Task ApplyNamingStyle_Custom_KeepsPatternsAndSelectsCustom()
    {
        var settings = new AppSettings();
        var viewModel = new SettingsViewModel(CreatePersistingRepository(settings).Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);

        viewModel.ApplyNamingStyleCommand.Execute("Custom");
        await viewModel.WaitForPendingSettingsSavesAsync();

        viewModel.IsCustomNamingStyle.Should().BeTrue();
        viewModel.MovieRenamePattern.Should().Be(RenameSettings.DefaultMoviePattern);
        viewModel.NamingStyleMessage.Should().Be(
            "Custom naming is now active. Edit the patterns below.");
        settings.RenamePatterns.NamingStyle.Should().Be(NamingStyles.Custom);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    [InlineData("{n}/Season {s00}/{n} - {s00e00} - {t} [{vf}] {group}{extension}",
        "{n}/Season {s00}/{n} - {s00e00} - {t} [{vf}] {group}{extension}")]
    public void PatternToolTip_Pattern_ShowsTheWholePatternOrNothingWhenEmpty(
        string? pattern,
        string? expected) =>
        SettingsViewModel.PatternToolTip(pattern).Should().Be(expected);

    private static Mock<ISettingsRepository> CreatePersistingRepository(AppSettings settings)
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>(
                (update, _) => update(settings))
            .Returns(Task.CompletedTask);
        return repository;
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
        viewModel.CanClearOmdbApiKey.Should().BeTrue();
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
    public async Task ProviderSave_CredentialRecoveryCompleted_HidesNoticeFromSharedState()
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

        await viewModel.SaveOmdbApiKeyCommand.ExecuteAsync(null);

        viewModel.ShowCredentialRecoveryNotice.Should().BeFalse();
        viewModel.CredentialRecoveryArchivePath.Should().BeEmpty();
        recovery.Verify(state => state.ClearCredentialRecovery(), Times.Once);
    }

    [Fact]
    public async Task ProviderSave_OmdbAndTvdbPin_PersistOnlyTheirProviders()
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
        viewModel.TvdbApiKey = "tvdb-key";
        viewModel.TvdbPin = "subscriber-pin";

        await viewModel.SaveOmdbApiKeyCommand.ExecuteAsync(null);
        await viewModel.SaveTvdbApiKeyCommand.ExecuteAsync(null);

        settings.ApiKeys.OmdbApiKey.Should().Be("omdb-key");
        settings.ApiKeys.TvdbApiKey.Should().Be("tvdb-key");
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

#if MEDIAMATCH_STORE
    [Fact]
    public async Task CheckForUpdates_StoreBuild_NeverCallsDirectService()
    {
        var updates = new Mock<IUpdateCheckService>(MockBehavior.Strict);
        var viewModel = new SettingsViewModel(
            Mock.Of<ISettingsRepository>(),
            updateCheckService: updates.Object);

        viewModel.UpdateAvailabilityText.Should().Be("Microsoft Store manages updates.");
        viewModel.CheckForUpdatesCommand.CanExecute(null).Should().BeFalse();
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);

        viewModel.StatusMessage.Should().Be(viewModel.UpdateAvailabilityText);
        viewModel.IsUpdateAvailable.Should().BeFalse();
        viewModel.UpdateMessage.Should().BeEmpty();
        updates.VerifyNoOtherCalls();
    }
#else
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
    public async Task InstallUpdate_DownloadsAndThenAsksBeforeRestarting()
    {
        var updater = new FakeUpdater();
        var viewModel = await CreateWithUpdateAsync(updater);
        viewModel.UpdateActionText.Should().Be("Update now");
        viewModel.UpdateMessage.Should().Contain("1.3.1");

        var download = viewModel.InstallUpdateCommand.ExecuteAsync(null);
        updater.Report(AppUpdateState.Downloading, 40);
        viewModel.UpdateActionText.Should().Be("Cancel download");
        viewModel.UpdateProgress.Should().Be(40);
        viewModel.CanDismissUpdate.Should().BeFalse();

        updater.Report(AppUpdateState.Ready);
        updater.Download.SetResult();
        await download;
        viewModel.UpdateActionText.Should().Be("Restart now");
        updater.Restarts.Should().Be(0);

        await viewModel.InstallUpdateCommand.ExecuteAsync(null);
        updater.Restarts.Should().Be(1);
        viewModel.StatusMessage.Should().Be("Wait until the current task has finished, and then restart.");
    }

    [Fact]
    public async Task InstallUpdate_SecondPress_CancelsTheDownload()
    {
        var updater = new FakeUpdater();
        var viewModel = await CreateWithUpdateAsync(updater);
        var download = viewModel.InstallUpdateCommand.ExecuteAsync(null);
        updater.Report(AppUpdateState.Downloading);

        await viewModel.InstallUpdateCommand.ExecuteAsync(null);
        await download;

        viewModel.UpdateActionText.Should().Be("Update now");
        viewModel.UpdateMessage.Should().StartWith("Version 1.3.1 is available.");
        viewModel.StatusMessage.Should().Contain("cancelled");
    }

    [Fact]
    public async Task InstallUpdate_Failure_PointsToTheManualDownload()
    {
        var updater = new FakeUpdater();
        var viewModel = await CreateWithUpdateAsync(updater);
        updater.Download.SetException(new HttpRequestException("connection lost"));

        await viewModel.InstallUpdateCommand.ExecuteAsync(null);

        viewModel.IsUpdateAvailable.Should().BeTrue();
        viewModel.UpdateMessage.Should().Contain("1.3.1").And.Contain("GitHub Releases");
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
    }

    [Fact]
    public void StartAppUpdateProgress_ReopenedPage_ShowsTheRunningDownload()
    {
        var updater = new FakeUpdater();
        updater.Report(AppUpdateState.Downloading, 60);
        var viewModel = new SettingsViewModel(Mock.Of<ISettingsRepository>(), appUpdater: updater);

        viewModel.StartAppUpdateProgress(update => update());

        viewModel.IsUpdateAvailable.Should().BeTrue();
        viewModel.UpdateProgress.Should().Be(60);
        viewModel.StopAppUpdateProgress();
        updater.HasListeners.Should().BeFalse();
    }

    private static async Task<SettingsViewModel> CreateWithUpdateAsync(IAppUpdater updater)
    {
        var updates = new Mock<IUpdateCheckService>();
        updates.SetupGet(service => service.SupportsUpdateChecks).Returns(true);
        updates.Setup(service => service.CheckForUpdatesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, "1.3.1"));
        var viewModel = new SettingsViewModel(
            Mock.Of<ISettingsRepository>(), updateCheckService: updates.Object, appUpdater: updater);
        viewModel.StartAppUpdateProgress(update => update());
        await viewModel.CheckForUpdatesCommand.ExecuteAsync(null);
        return viewModel;
    }

    private sealed class FakeUpdater : IAppUpdater
    {
        public TaskCompletionSource Download { get; } = new();

        public int Restarts { get; private set; }

        public bool HasListeners => Changed is not null;

        public bool IsSupported => true;

        public AppUpdateState State { get; private set; }

        public string? Version => State == AppUpdateState.None ? null : "1.3.1";

        public int Progress { get; private set; }

        public event Action? Changed;

        public void Report(AppUpdateState state, int progress = 0)
        {
            (State, Progress) = (state, progress);
            Changed?.Invoke();
        }

        public Task DownloadAsync() => Download.Task;

        public void CancelDownload()
        {
            Report(AppUpdateState.None);
            Download.SetCanceled();
        }

        public Task<AppRestartResult> RestartAsync()
        {
            Restarts++;
            return Task.FromResult(AppRestartResult.Busy);
        }
    }
#endif

    [Fact]
    public async Task InvalidRenameBinding_DoesNotPersistAndExplainsToken()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.MovieRenamePattern = "{unknownMediaToken}";

        await viewModel.WaitForPendingSettingsSavesAsync();

        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should()
            .Contain("Pattern not saved")
            .And.Contain("unknownMediaToken");
        viewModel.RenamePreview.Should().Contain("unknownMediaToken");
        repository.Verify(
            repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task UnbalancedRenamePattern_DoesNotPersist()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.MovieRenamePattern = "{n";

        await viewModel.WaitForPendingSettingsSavesAsync();

        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should()
            .Contain("Pattern not saved")
            .And.Contain("Unbalanced");
        viewModel.RenamePreview.Should().Contain("Unbalanced");
        repository.Verify(
            repo => repo.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ValidScribanExpression_InstantlyUsesRealEnginePreview()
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

        await viewModel.WaitForPendingSettingsSavesAsync();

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
    public async Task ProviderSave_LiveApplyFails_DistinguishesCachePurgeFromOtherFailures(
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
        viewModel.TmdbApiKey = "synthetic-key";

        await viewModel.SaveTmdbApiKeyCommand.ExecuteAsync(null);

        repository.Verify(repo => repo.UpdateAsync(
            It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()), Times.Once);
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Warning);
        viewModel.StatusMessage.Should().Contain("saved").And.Contain(expectedWarning);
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

        viewModel.HasLoadedSettings.Should().BeFalse();
        viewModel.NeedsSettingsLoadRetry.Should().BeTrue();
        viewModel.SaveTmdbApiKeyCommand.CanExecute(null).Should().BeFalse();
        viewModel.TmdbApiKey.Should().Be("existing-key");
        viewModel.MovieRenamePattern.Should().Be("existing-pattern");
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should().Contain("could not be loaded");
        repository.Verify(
            repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ProviderSaveFailure_ReportsThatPersistedCredentialsWereNotChanged()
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
        viewModel.TmdbApiKey = "replacement-key";

        await viewModel.SaveTmdbApiKeyCommand.ExecuteAsync(null);

        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        viewModel.StatusMessage.Should().Contain("TMDB was not changed");
        viewModel.SaveTmdbApiKeyCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task AppearanceSave_PreservesPresetsIntegrationsCredentialsAndUnknownFields()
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

            viewModel.SelectedThemeIndex = (int)ThemeMode.Dark;
            await viewModel.WaitForPendingSettingsSavesAsync();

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
