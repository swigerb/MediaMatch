using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Paths;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.Services;

/// <summary>Covers the watched folder with real files, renames and undo journal. Only the matching is faked.</summary>
public sealed class FolderWatchServiceTests : IAsyncDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mediamatch_watch_app_").FullName;
    private readonly string _folder;
    private readonly string _movies;
    private readonly AppSettings _settings;
    private readonly Mock<ISettingsRepository> _repository = new();
    private readonly Mock<IRenamePreviewService> _preview = new();
    private readonly Clock _clock = new();
    private readonly MediaMatchPaths _paths;
    private readonly ServiceProvider _provider;
    private readonly List<FolderWatchNews> _news = [];
    private FolderWatchService _service;
    private float _confidence = 0.99f;

    public FolderWatchServiceTests()
    {
        _folder = Directory.CreateDirectory(Path.Combine(_root, "downloads")).FullName;
        _movies = Directory.CreateDirectory(Path.Combine(_root, "movies")).FullName;
        _paths = new MediaMatchPaths(Path.Combine(_root, "data"), Path.Combine(_root, "logs"));
        _settings = new AppSettings
        {
            RenameCompanionFiles = true,
            FolderWatch = new FolderWatchSettings { Enabled = true, Folder = _folder, RenameAutomatically = true },
            OutputFolders = new OutputFolderSettings { MoviesRoot = _movies, SeriesRoot = _movies }
        };
        _repository.Setup(item => item.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_settings);
        _preview.As<IOptionsRenamePreviewService>()
            .Setup(item => item.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RenameAction>(),
                It.IsAny<MatchingOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<string> files, string _, string root, RenameAction action,
                MatchingOptions _, CancellationToken _) =>
                new FileOrganizationPlan(Guid.NewGuid(), root, action, files.Select(Match).ToArray()));

        var services = new ServiceCollection();
        services.AddMediaMatchInfrastructure(persistentCacheDirectory: Path.Combine(_root, "cache"));
        services.AddSingleton(_repository.Object);
        services.AddSingleton(Mock.Of<IFolderPickerService>());
        services.AddSingleton(_paths);
        services.AddDesktopWorkflows();
        services.AddSingleton(_preview.Object);
        services.AddSingleton(sp => new UndoService(
            sp.GetRequiredService<IFileSystem>(), journalPath: _paths.UndoJournalPath));
        _provider = services.BuildServiceProvider();
        _service = CreateService();
    }

    private IUndoService Undo => _provider.GetRequiredService<IUndoService>();

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        await _provider.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Look_ConfidentMatch_IsRenamedAndCanBeReverted()
    {
        await LookAsync();
        var source = Download("arrival.mkv");
        var subtitle = Download("arrival.en.srt");
        await LookForTwoMinutesAsync();

        var renamed = Path.Combine(_movies, "arrival (2016).mkv");
        File.Exists(renamed).Should().BeTrue();
        File.Exists(source).Should().BeFalse();
        File.Exists(subtitle).Should().BeFalse("subtitles go along with their video");
        _news.Should().Equal(new FolderWatchNews(0, 1));
        _service.Waiting.Should().BeEmpty();
        var entry = (await Undo.GetJournalAsync()).Should().Contain(item => item.NewPath == renamed).Subject;

        await Undo.UndoSessionAsync(entry.SessionId, CancellationToken.None);

        File.Exists(source).Should().BeTrue();
        File.Exists(subtitle).Should().BeTrue();
        await LookForTwoMinutesAsync();
        File.Exists(source).Should().BeTrue("a reverted rename must not be done again");
        _service.Waiting.Should().BeEmpty();
    }

    [Fact]
    public async Task Look_TwoVideos_AreSeparateHistoryEntries()
    {
        await LookAsync();
        Download("arrival.mkv");
        Download("dune.mkv");
        await LookForTwoMinutesAsync();

        (await Undo.GetJournalAsync()).Select(entry => entry.SessionId).Distinct().Should().HaveCount(2);
        _news.Should().Equal(new FolderWatchNews(0, 2));
    }

    [Fact]
    public async Task Look_AutomaticRenamingOff_OnlyQueues()
    {
        _settings.FolderWatch.RenameAutomatically = false;
        await LookAsync();
        var source = Download("arrival.mkv");
        await LookForTwoMinutesAsync();

        File.Exists(source).Should().BeTrue();
        _service.Waiting.Should().ContainSingle().Which.Path.Should().Be(source);
        _news.Should().Equal(new FolderWatchNews(1, 0));
        VerifyMatchedOnce();
    }

    [Theory]
    [InlineData("low confidence")]
    [InlineData("name taken")]
    [InlineData("same name twice")]
    [InlineData("empty parts")]
    public async Task Look_AnythingUnclear_WaitsForReview(string reason)
    {
        await LookAsync();
        List<string> sources = [Download("arrival.mkv")];
        switch (reason)
        {
            case "low confidence":
                _confidence = 0.7f;
                break;
            case "name taken":
                await File.WriteAllTextAsync(Path.Combine(_movies, "arrival (2016).mkv"), "my copy");
                break;
            case "same name twice":
                sources.Add(Download("again/arrival.mkv"));
                break;
            case "empty parts":
                await File.WriteAllBytesAsync(sources[0], new byte[200_000]);
                break;
        }

        await LookForTwoMinutesAsync();

        sources.Should().OnlyContain(path => File.Exists(path));
        _service.Waiting.Select(file => file.Path).Should().BeEquivalentTo(sources);
        (await Undo.GetJournalAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Look_PartialDownload_IsNotMatchedOrRenamed()
    {
        await LookAsync();
        var source = Download("arrival.mkv");
        Download("arrival.mkv.part");
        await LookForTwoMinutesAsync();

        File.Exists(source).Should().BeTrue();
        _service.Waiting.Should().BeEmpty();
        _preview.As<IOptionsRenamePreviewService>().Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Look_SubtitleStillDownloading_WaitsForIt()
    {
        await LookAsync();
        var source = Download("arrival.mkv");
        var subtitle = Download("arrival.en.srt");
        File.SetLastWriteTimeUtc(subtitle, _clock.Now.UtcDateTime.AddMinutes(4));
        await LookForTwoMinutesAsync();
        File.Exists(source).Should().BeTrue();

        await LookForTwoMinutesAsync();
        await LookForTwoMinutesAsync();

        File.Exists(source).Should().BeFalse();
        File.Exists(subtitle).Should().BeFalse();
    }

    [Fact]
    public async Task Acknowledge_File_IsNotOfferedAgainAfterRestart()
    {
        _settings.FolderWatch.RenameAutomatically = false;
        await LookAsync();
        Download("arrival.mkv");
        await LookForTwoMinutesAsync();

        _service.Acknowledge(_service.Waiting);
        _service.Waiting.Should().BeEmpty();
        await _service.DisposeAsync();
        _service = CreateService();
        Download("dune.mkv");
        await LookForTwoMinutesAsync();

        _service.Waiting.Should().ContainSingle().Which.Path.Should().EndWith("dune.mkv");
    }

    [Fact]
    public async Task Look_FileOnTheRenamePage_IsLeftToTheUser()
    {
        await LookAsync();
        var source = Download("arrival.mkv");
        _service.FilesInUse = () => Task.FromResult<IReadOnlyCollection<string>>([source]);
        await LookForTwoMinutesAsync();

        File.Exists(source).Should().BeTrue();
        _service.Waiting.Should().BeEmpty();
    }

    [Fact]
    public async Task Look_SecondWindow_DoesNotWatch()
    {
        await LookAsync();
        await using var second = CreateService();
        await second.LookAsync();
        second.Status.Should().Be(FolderWatchStatus.WatchedElsewhere);

        await _service.DisposeAsync();
        await second.LookAsync();

        second.Status.Should().Be(FolderWatchStatus.Watching);
    }

    [Fact]
    public async Task WatchingStarted_OnlyTheWindowThatWatches_IsRaisedOnceEachTime()
    {
        var started = new List<string>();
        _service.WatchingStarted += () => started.Add("first");
        await _service.LookAsync();
        await _service.LookAsync();
        await using var second = CreateService();
        second.WatchingStarted += () => started.Add("second");
        await second.LookAsync();
        started.Should().Equal("first");

        _settings.FolderWatch.Enabled = false;
        await _service.LookAsync();
        started.Should().Equal("first");

        _settings.FolderWatch.Enabled = true;
        await second.LookAsync();
        started.Should().Equal("first", "second");
    }

    [Fact]
    public async Task Look_TurnedOffAndOn_StartsWithTheFilesThatAreThere()
    {
        await LookAsync();
        _service.Status.Should().Be(FolderWatchStatus.Watching);
        _settings.FolderWatch.Enabled = false;
        await LookAsync();
        _service.Status.Should().Be(FolderWatchStatus.Off);
        var source = Download("arrival.mkv");
        _settings.FolderWatch.Enabled = true;
        await LookForTwoMinutesAsync();

        File.Exists(source).Should().BeTrue();
        _service.Waiting.Should().BeEmpty();
    }

    [Fact]
    public async Task Look_MissingFolder_SaysSo()
    {
        await LookAsync();
        Directory.Delete(_folder);
        await LookAsync();

        _service.Status.Should().Be(FolderWatchStatus.FolderUnavailable);
    }

    [Fact]
    public async Task Look_MetadataServiceDown_TriesAgainBeforeAsking()
    {
        var processor = new Mock<IWatchedFileProcessor>();
        processor.Setup(item => item.ProcessAsync(
                It.IsAny<IReadOnlyList<WatchedFile>>(), It.IsAny<FolderWatcher>(), _settings, It.IsAny<CancellationToken>()))
            .ReturnsAsync([WatchedFileResult.ServiceUnavailable]);
        await _service.DisposeAsync();
        _service = CreateService(processor.Object);
        await LookAsync();
        Download("arrival.mkv");
        await LookForTwoMinutesAsync();
        processor.Invocations.Should().ContainSingle();
        _service.Waiting.Should().BeEmpty();

        for (var look = 0; look < 80; look++)
            await LookAsync();

        processor.Invocations.Should().HaveCount(4);
        _service.Waiting.Should().ContainSingle("the user can still identify it");
        _news.Should().Equal(new FolderWatchNews(1, 0));
    }

    [Fact]
    public async Task Start_WatchesInTheBackgroundUntilDisposed()
    {
        var looked = new TaskCompletionSource();
        _service.Changed += () => looked.TrySetResult();
        _service.Start();

        await looked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await _service.DisposeAsync();

        File.Exists(Path.Combine(_paths.SettingsDirectory, "folder-watch.json")).Should().BeTrue();
    }

    [Fact]
    public async Task Bar_FilesWaiting_ReviewAddsThemToTheRenamePage()
    {
        _settings.FolderWatch.RenameAutomatically = false;
        var navigation = new Mock<INavigationService>();
        var home = _provider.GetRequiredService<HomeViewModel>();
        var bar = new WatchedFilesViewModel(_service, home, navigation.Object);
        bar.Follow(update => update());
        await LookAsync();
        bar.IsOpen.Should().BeFalse();
        var source = Download("arrival.mkv");
        await LookForTwoMinutesAsync();
        bar.IsOpen.Should().BeTrue();
        bar.Message.Should().Be("1 new file is ready to review.");
        bar.ActionText.Should().Be("Review");

        await bar.ActCommand.ExecuteAsync(null);

        navigation.Verify(item => item.NavigateTo("home", "rename"));
        home.OriginalFiles.Select(file => file.FilePath).Should().Equal(source);
        bar.IsOpen.Should().BeFalse();
        await LookForTwoMinutesAsync();
        bar.IsOpen.Should().BeFalse();
        File.Exists(source).Should().BeTrue();
    }

    [Fact]
    public async Task Bar_OnlyAutomaticRenames_OffersHistory()
    {
        var navigation = new Mock<INavigationService>();
        var bar = new WatchedFilesViewModel(_service, _provider.GetRequiredService<HomeViewModel>(), navigation.Object);
        bar.Follow(update => update());
        await LookAsync();
        Download("arrival.mkv");
        await LookForTwoMinutesAsync();
        bar.Message.Should().Be("1 file was renamed automatically.");
        bar.ActionText.Should().Be("Open History");

        await bar.ActCommand.ExecuteAsync(null);

        navigation.Verify(item => item.NavigateTo("history", null));
        bar.IsOpen.Should().BeFalse();
    }

    private FolderWatchService CreateService(IWatchedFileProcessor? processor = null)
    {
        var service = new FolderWatchService(
            _repository.Object, Undo, processor ?? _provider.GetRequiredService<IWatchedFileProcessor>(), _paths,
            NullLogger<FolderWatchService>.Instance, _clock);
        service.NewsArrived += _news.Add;
        return service;
    }

    private FileOrganizationResult Match(string path)
    {
        var title = Path.GetFileNameWithoutExtension(path);
        return new FileOrganizationResult(
            path, Path.Combine(_movies, $"{title} (2016).mkv"), _confidence, MediaType.Movie, [], Success: true,
            new MatchIdentity(MediaType.Movie, title, 2016, null, null, null, "TMDb", "1"));
    }

    private void VerifyMatchedOnce() =>
        _preview.As<IOptionsRenamePreviewService>().Invocations.Should().ContainSingle();

    private string Download(string name)
    {
        var path = Path.Combine(_folder, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, name);
        return path;
    }

    private Task LookAsync()
    {
        _clock.Now += FolderWatcher.ScanInterval;
        return _service.LookAsync();
    }

    private async Task LookForTwoMinutesAsync()
    {
        for (var look = 0; look < 4; look++)
            await LookAsync();
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
