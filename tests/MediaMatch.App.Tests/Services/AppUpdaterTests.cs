using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.Application.Services;
using Moq;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace MediaMatch.App.Tests.Services;

public sealed class AppUpdaterTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("mediamatch_updater_");
    private readonly MutationBoundary _mutations = new();
    private readonly FakeManager _manager;
    private bool _busy;
    private bool _otherWindows;
    private int _closed;

    public AppUpdaterTests() => _manager = new FakeManager(_root.FullName);

    [Fact]
    public async Task DownloadAsync_NewVersion_IsReadyWithoutClosingTheApp()
    {
        var updater = Create();
        var states = new List<(AppUpdateState, string?, int)>();
        updater.Changed += () => states.Add((updater.State, updater.Version, updater.Progress));
        _manager.Download = (progress, _) =>
        {
            progress(40);
            return Task.CompletedTask;
        };

        await updater.DownloadAsync();

        states.Should().Equal(
            (AppUpdateState.Downloading, null, 0),
            (AppUpdateState.Downloading, "1.3.1", 0),
            (AppUpdateState.Downloading, "1.3.1", 40),
            (AppUpdateState.Ready, "1.3.1", 0));
        _closed.Should().Be(0);
    }

    [Fact]
    public async Task CancelDownload_ReportsACancellationAndCanStartAgain()
    {
        var updater = Create();
        var started = new TaskCompletionSource();
        _manager.Download = async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        };
        var download = updater.DownloadAsync();
        await started.Task;

        updater.CancelDownload();

        await ((Func<Task>)(() => download)).Should().ThrowAsync<OperationCanceledException>();
        updater.State.Should().Be(AppUpdateState.None);
        _manager.Download = (_, _) => Task.CompletedTask;
        await updater.DownloadAsync();
        updater.State.Should().Be(AppUpdateState.Ready);
    }

    [Fact]
    public async Task CancelDownload_IgnoredByTheDownload_StillReportsACancellation()
    {
        var updater = Create();
        _manager.Download = (_, _) =>
        {
            updater.CancelDownload();
            return Task.CompletedTask;
        };

        await ((Func<Task>)updater.DownloadAsync).Should().ThrowAsync<OperationCanceledException>();

        updater.State.Should().Be(AppUpdateState.None);
    }

    [Fact]
    public async Task DownloadAsync_Failure_LeavesNothingToInstall()
    {
        var updater = Create();
        _manager.Download = (_, _) => throw new HttpRequestException("connection lost");

        await ((Func<Task>)updater.DownloadAsync).Should().ThrowAsync<HttpRequestException>();

        updater.State.Should().Be(AppUpdateState.None);
        await ((Func<Task>)updater.RestartAsync).Should().ThrowAsync<InvalidOperationException>();
        _closed.Should().Be(0);
    }

    [Theory]
    [InlineData(true, false, AppRestartResult.Busy)]
    [InlineData(false, true, AppRestartResult.OtherWindowsOpen)]
    public async Task RestartAsync_WorkOrAnotherWindowIsOpen_KeepsTheAppOpen(
        bool busy, bool otherWindows, AppRestartResult expected)
    {
        _manager.Pending = FakeManager.NewVersion;
        (_busy, _otherWindows) = (busy, otherWindows);
        var updater = Create();
        updater.State.Should().Be(AppUpdateState.Ready, "the download survives closing the app");

        (await updater.RestartAsync()).Should().Be(expected);

        _closed.Should().Be(0);
        updater.State.Should().Be(AppUpdateState.Ready);
    }

    [Fact]
    public async Task RestartAsync_FileOperationIsRunning_KeepsTheAppOpen()
    {
        _manager.Pending = FakeManager.NewVersion;
        var updater = Create();
        var finish = new TaskCompletionSource();
        var operation = _mutations.ExecuteAsync(_ => finish.Task);

        (await updater.RestartAsync()).Should().Be(AppRestartResult.Busy);

        _closed.Should().Be(0);
        finish.SetResult();
        await operation;
    }

    [Fact]
    public async Task DownloadAsync_DevelopmentBuild_DoesNothing()
    {
        _manager.Supported = false;
        var updater = Create();

        await updater.DownloadAsync();

        updater.IsSupported.Should().BeFalse();
        updater.State.Should().Be(AppUpdateState.None);
    }

    public void Dispose()
    {
        _mutations.Dispose();
        _root.Delete(recursive: true);
    }

    private AppUpdater Create() => new(
        _manager,
        _mutations,
        () => _busy,
        () =>
        {
            _closed++;
            return Task.CompletedTask;
        },
        () => _otherWindows);

    private sealed class FakeManager(string packages) : VerifiedUpdateManager(
        Mock.Of<IUpdateSource>(), new TestVelopackLocator("MediaMatch.Desktop", "1.3.0", packages))
    {
        public static readonly VelopackAsset NewVersion = new()
        {
            Version = SemanticVersion.Parse("1.3.1"),
            Type = VelopackAssetType.Full,
            FileName = "MediaMatch.Desktop-1.3.1-win-x64-full.nupkg"
        };

        public Func<Action<int>, CancellationToken, Task> Download { get; set; } = (_, _) => Task.CompletedTask;

        public VelopackAsset? Pending { get; set; }

        public bool Supported { get; set; } = true;

        public override bool CanUpdate => Supported;

        public override VelopackAsset? UpdatePendingRestart => Pending;

        public override Task<UpdateInfo?> CheckForUpdatesAsync() =>
            Task.FromResult<UpdateInfo?>(new UpdateInfo(NewVersion, isDowngrade: false));

        public override Task DownloadUpdatesAsync(
            UpdateInfo updates, Action<int>? progress = null, CancellationToken cancelToken = default) =>
            Download(progress!, cancelToken);
    }
}
