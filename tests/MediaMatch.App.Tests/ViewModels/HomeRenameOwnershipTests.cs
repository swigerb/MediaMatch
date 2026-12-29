using FluentAssertions;
using MediaMatch.App.Pages;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HomeRenameOwnershipTests : IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, $"rename-{Guid.NewGuid():N}");
    private readonly string _a;
    private readonly string _b;
    private readonly Mock<IBatchOperationService> _batch = new();
    private readonly Mock<IUndoService> _undo = new();
    private readonly Mock<IMediaServerRefresher> _servers = new();
    private readonly Mock<IMatchSelectionPreviewService> _exact;
    private readonly List<FileOrganizationPlan> _executions = [];
    private readonly List<string[]> _previews = [];
    private readonly HomeViewModel _home;
    private readonly RenamePanelHandoff _handoff;
    private TaskCompletionSource? _settingsGate;
    private TaskCompletionSource? _matchGate;
    private TaskCompletionSource? _episodeGate;
    private TaskCompletionSource? _batchGate;
    private string? _moviesRoot;
    private bool _fileHandlingChanged;
    private bool _ambiguous;
    private int _navigations;

    public HomeRenameOwnershipTests()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        _a = Path.Combine(folder, "Signal.S01E01.mkv");
        _b = Path.Combine(_root, "Orbit.S01E01.mkv");
        File.WriteAllText(_a, "a");
        File.WriteAllText(_b, "b");

        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                if (_settingsGate is { } gate)
                    await gate.Task;
                return new AppSettings
                {
                    OutputFolders = new OutputFolderSettings { MoviesRoot = _moviesRoot ?? _root, SeriesRoot = _root },
                    RenameCompanionFiles = !_fileHandlingChanged,
                    RemoveEmptySourceFolders = _fileHandlingChanged
                };
            });
        var preview = new Mock<IRenamePreviewService>();
        _exact = preview.As<IMatchSelectionPreviewService>();
        preview.As<IOptionsRenamePreviewService>()
            .Setup(service => service.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<RenameAction>(), It.IsAny<MatchingOptions>(), It.IsAny<CancellationToken>()))
            .Returns(async (IReadOnlyList<string> paths, string _, string root, RenameAction action,
                MatchingOptions options, CancellationToken _) =>
            {
                _previews.Add(paths.ToArray());
                var request = _previews.Count;
                // Deliberately complete even after cancellation, like a non-cooperative provider.
                var gate = options.EpisodeSeriesContext is null ? _matchGate : _episodeGate;
                if (gate is not null)
                    await gate.Task;
                var identity = new MatchIdentity(MediaType.TvSeries, "Signal", null, 1, 1,
                    "Pilot", "fixture", "42", Confidence: 1);
                return new FileOrganizationPlan(Guid.NewGuid(), root, action,
                    paths.Select(path => new FileOrganizationResult(
                        path, Path.Combine(root, $"{request}-{Path.GetFileName(path)}"),
                        1, MediaType.TvSeries, [], !_ambiguous, _ambiguous ? null : identity,
                        Candidates: _ambiguous ? [identity, identity with { ProviderId = "43" }] : null)).ToArray());
            });
        _batch.Setup(service => service.ExecuteAsync(
                It.IsAny<FileOrganizationPlan>(), It.IsAny<IProgress<BatchProgress>>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (FileOrganizationPlan plan, IProgress<BatchProgress> _, CancellationToken _) =>
            {
                _executions.Add(plan);
                if (_batchGate is { } gate)
                    await gate.Task;
                return new BatchJob
                {
                    Status = BatchStatus.Completed,
                    CompletedCount = plan.Items.Count,
                    Files = plan.Items.Select(item => new BatchFileItem
                    {
                        FilePath = item.OriginalPath,
                        NewPath = item.NewPath,
                        Status = BatchFileStatus.Success
                    }).ToList()
                };
            });
        _home = new HomeViewModel(_batch.Object, _undo.Object, null, null, settings.Object, preview.Object,
            mediaServerRefresher: _servers.Object)
        {
            SelectedFolder = folder,
            SelectedRenameActionIndex = 1
        };
        _servers.Setup(servers => servers.RefreshAsync(
                It.IsAny<IReadOnlyList<FileOrganizationResult>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _home.AddFiles([_a]);
        _home.SetOriginalFilesSelected(true);
        _handoff = new RenamePanelHandoff(_home, () => _navigations++);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_LibraryRefresh_ReportsItsResultWithoutFailingTheRename(bool succeeds)
    {
        var answer = new TaskCompletionSource<IReadOnlyList<PostProcessActionOutcome>>();
        _servers.Setup(servers => servers.RefreshAsync(
                It.IsAny<IReadOnlyList<FileOrganizationResult>>(), It.IsAny<CancellationToken>()))
            .Returns(answer.Task);
        var notifications = new NotificationService();
        _home.SetNotificationService(notifications);
        await _home.MatchCommand.ExecuteAsync(null);
        foreach (var row in _home.PairedReviewRows)
            row.IsReviewSelected = true;

        await _home.TestPlanCommand.ExecuteAsync(null);
        _servers.Invocations.Should().BeEmpty("a test changes no files");
        foreach (var row in _home.PairedReviewRows)
            row.IsReviewSelected = true;
        await _home.RenameCommand.ExecuteAsync(null);

        _home.RenameCommand.IsRunning.Should().BeFalse("a slow server must not hold up the next rename");
        var renamed = _home.StatusMessage;
        answer.SetResult([new(
            MediaServerRefresher.PlexAction, succeeds, null,
            succeeds ? null : new MediaServerFailure(MediaServerProblem.SignInRefused, 401))]);
        await _home.LibraryRefresh;

        var expected = succeeds
            ? "Library refresh started: Plex."
            : "The files were renamed, but a library wasn't refreshed. " +
              "Plex refused the sign-in. Check its token or API key.";
        notifications.PublishedMessages.Should().EndWith(expected);
        _home.StatusMessage.Should().Be($"{renamed} {expected}");
        _home.MatchedFiles.Should().OnlyContain(file => file.IsCompleted);
        _servers.Invocations.Should().ContainSingle().Which.Arguments[0]
            .Should().BeAssignableTo<IReadOnlyList<FileOrganizationResult>>()
            .Which.Should().ContainSingle(item => item.OriginalPath == _a);
    }

    [Fact]
    public async Task Apply_MoviesAndEpisodesWithDifferentRoots_RunsOnePlanWithARootPerItem()
    {
        _moviesRoot = Path.Combine(_root, "movies");
        var movie = Path.Combine(_root, "source", "Inception.2010.mkv");
        File.WriteAllText(movie, "movie");
        _home.AddFiles([movie]);
        _home.SetOriginalFilesSelected(true);

        await _home.MatchCommand.ExecuteAsync(null);
        foreach (var row in _home.PairedReviewRows)
            row.IsReviewSelected = true;
        await _home.RenameCommand.ExecuteAsync(null);

        var plan = _executions.Should().ContainSingle().Subject;
        plan.Items.Should().HaveCount(2);
        foreach (var item in plan.Items)
        {
            var root = item.OriginalPath == movie ? _moviesRoot : _root;
            plan.RootFor(item).Should().Be(root);
            Path.GetDirectoryName(item.NewPath).Should().Be(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Apply_FileHandlingSettings_DecideCompanionsAndCleanupRoots(bool changed)
    {
        _fileHandlingChanged = changed;
        File.WriteAllText(Path.ChangeExtension(_a, ".nfo"), "metadata");
        await _home.AddDroppedPathsAsync([Path.GetDirectoryName(_a)!]);
        _home.SetOriginalFilesSelected(true);
        await _home.MatchCommand.ExecuteAsync(null);
        foreach (var row in _home.PairedReviewRows)
            row.IsReviewSelected = true;
        await _home.RenameCommand.ExecuteAsync(null);

        var plan = _executions.Should().ContainSingle().Subject;
        plan.Items.Should().HaveCount(changed ? 1 : 2);
        if (changed)
            plan.CleanupRoots.Should().Equal(Path.GetDirectoryName(_a));
        else
            plan.CleanupRoots.Should().BeNull();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task EpisodesSend_RefreshDuringSettingsOrPreview_DiscardsLateResult(
        bool delaySettings, bool reloadSamePath)
    {
        var gate = Gate();
        if (delaySettings)
            _settingsGate = gate;
        else
            _episodeGate = gate;
        var original = _home.OriginalFiles.Single();
        var pending = SendEpisodes();
        _home.IsProcessing.Should().BeTrue();
        _previews.Should().HaveCount(delaySettings ? 0 : 1);
        if (!reloadSamePath)
            _home.SelectedFolder = Directory.CreateDirectory(Path.Combine(_root, "empty")).FullName;

        await _home.RefreshCommand.ExecuteAsync(null);
        _home.OriginalFiles.Should().HaveCount(reloadSamePath ? 1 : 0).And.NotContain(original);
        var terminal = _home.StatusMessage;
        var everEnabled = false;
        _home.PropertyChanged += (_, _) => everEnabled |= _home.CanApplyRenames;
        gate.SetResult();
        await pending;

        await AssertNoDispatchAsync();
        everEnabled.Should().BeFalse();
        _previews.Should().HaveCount(delaySettings ? 0 : 1);
        _home.StatusMessage.Should().Be(terminal);
        _home.MatchedFiles.Should().BeEmpty();
        _home.PairedReviewRows.Should().NotContain(row => row.HasReview);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EpisodesSupersedesMatch_IdleRetryAndSamePathRefresh_NeitherOrderCanApprove(
        bool matchFirst)
    {
        var match = _matchGate = Gate();
        var first = _home.MatchCommand.ExecuteAsync(null);
        var episodes = _episodeGate = Gate();
        var retry = _matchGate = Gate();
        var idle = RetryAtFirstIdle();

        var second = SendEpisodes();
        var stayedBusy = _home.IsProcessing && idle().Task is null;
        await _home.RefreshCommand.ExecuteAsync(null);
        var status = _home.StatusMessage;
        var (retryTask, _) = idle();
        retry.SetResult();
        await (retryTask ?? Task.CompletedTask);
        await AssertNoDispatchAsync();
        (matchFirst ? match : episodes).SetResult();
        await (matchFirst ? first : second);
        await AssertNoDispatchAsync();
        (matchFirst ? episodes : match).SetResult();
        await (matchFirst ? second : first);

        await AssertNoDispatchAsync();
        stayedBusy.Should().BeTrue();
        retryTask.Should().NotBeNull("the observer must exercise the first falling edge");
        _home.StatusMessage.Should().Be(status);
        _home.MatchedFiles.Should().BeEmpty();
        _previews.Should().HaveCount(2);
        await AssertDeliberateRetryAsync(_a);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task FilterSend_ExistingBReplacesHeldA_RetryCannotUseOldSelection(
        bool firstFinishesFirst, bool onCommandNotification)
    {
        _home.AddFiles([_b]);
        var filter = new FilterPanelViewModel { SearchText = "Orbit" };
        filter.UseLoadedRenameFiles(_home.OriginalFiles.Select(file => file.FilePath));
        var match = _matchGate = Gate();
        var pending = _home.MatchCommand.ExecuteAsync(null);
        _previews.Single().Should().Equal(_a);
        var retry = _matchGate = Gate();
        var idle = RetryAtFirstIdle(onCommandNotification);

        _handoff.SendFiltered(filter);
        var (retryTask, observed) = idle();
        await AssertNoDispatchAsync();
        (firstFinishesFirst ? match : retry).SetResult();
        await (firstFinishesFirst ? pending : retryTask ?? Task.CompletedTask);
        await AssertNoDispatchAsync();
        (firstFinishesFirst ? retry : match).SetResult();
        await (firstFinishesFirst ? retryTask ?? Task.CompletedTask : pending);

        await AssertNoDispatchAsync();
        retryTask.Should().NotBeNull();
        observed.Should().Equal(_b);
        _home.OriginalFiles.Should().HaveCount(2);
        _home.OriginalFiles.Single(row => row.IsSelected).FilePath.Should().Be(_b);
        _home.MatchedFiles.Should().BeEmpty();
        _navigations.Should().Be(1);
        await AssertDeliberateRetryAsync(_b);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FilterSend_AlreadyApprovedA_FirstIdleObserverSeesOnlyB(bool commandNotification)
    {
        _home.AddFiles([_b]);
        await _home.MatchCommand.ExecuteAsync(null);
        _home.CanApplyRenames.Should().BeTrue();
        var filter = new FilterPanelViewModel();
        filter.AddFiles([_b]);
        var idle = RetryAtFirstIdle(commandNotification);

        _handoff.SendFiltered(filter);

        var (retry, selected) = idle();
        retry.Should().NotBeNull();
        await retry!;
        selected.Should().Equal(_b);
        _home.MatchedFiles.Should().BeEmpty();
        await AssertNoDispatchAsync();
        await AssertDeliberateRetryAsync(_b);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FilterSend_DeliberateRetryBeforeOldProviderSettles_OnlyBIsApproved(bool oldFirst)
    {
        _home.AddFiles([_b]);
        var oldGate = _matchGate = Gate();
        var old = _home.MatchCommand.ExecuteAsync(null);
        var filter = new FilterPanelViewModel();
        filter.AddFiles([_b]);
        _handoff.SendFiltered(filter);
        _home.MatchCommand.CanExecute(null).Should().BeTrue();
        var newGate = _matchGate = Gate();
        var current = _home.MatchCommand.ExecuteAsync(null);

        if (oldFirst)
        {
            oldGate.SetException(new IOException("obsolete failure"));
            await old;
            _home.IsProcessing.Should().BeTrue();
            await AssertNoDispatchAsync();
        }
        newGate.SetResult();
        await current;
        var status = _home.StatusMessage;
        if (!oldFirst)
        {
            oldGate.SetResult();
            await old;
        }

        _home.StatusMessage.Should().Be(status).And.StartWith("Preview ready");
        _home.MatchedFiles.Single().FilePath.Should().Be(_b);
        await AssertOnlyExecutionAsync(_b);
    }

    [Theory]
    [InlineData("Apply")]
    [InlineData("Test Plan")]
    [InlineData("Undo")]
    public async Task PanelHandoffs_ExclusiveOperation_RefuseWithoutChangingEitherPanelThenRetry(string operation)
    {
        var list = new ListPanelViewModel();
        list.AddFiles([_b]);
        list.RenameHandoffRequested += _handoff.SendList;
        var filter = new FilterPanelViewModel();
        filter.AddFiles([_b]);
        await _home.MatchCommand.ExecuteAsync(null);
        var storage = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var drop = _handoff.TryDropAsync(() => true, () => storage.Task);
        var gate = Gate();
        Task pending;
        if (operation == "Undo")
        {
            await _home.RenameCommand.ExecuteAsync(null);
            var id = _home.CompletedBatchId!.Value;
            var entry = new UndoEntry(_a, _home.MatchedFiles.Single().CurrentPath, DateTimeOffset.UtcNow,
                MediaType.TvSeries, SessionId: id, Action: RenameAction.Copy);
            _undo.Setup(service => service.GetJournalAsync()).ReturnsAsync([entry]);
            _undo.Setup(service => service.UndoSessionAsync(id, It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    await gate.Task;
                    return new UndoSessionResult(
                        [new UndoEntryResult(entry.EntryId, entry.OriginalPath, entry.NewPath, true, "Reverted")]);
                });
            _home.ConfirmUndoSessionOverride = _ => Task.FromResult(true);
            pending = _home.UndoLastCommand.ExecuteAsync(null);
        }
        else
        {
            _batchGate = gate;
            pending = operation == "Apply"
                ? _home.RenameCommand.ExecuteAsync(null)
                : _home.TestPlanCommand.ExecuteAsync(null);
        }

        bool? progressAtIdle = null;
        _home.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(HomeViewModel.IsProcessing) && !_home.IsProcessing)
                progressAtIdle ??= _home.BatchProgress.IsRunning;
        };
        try
        {
            pending.IsCompleted.Should().BeFalse();
            var review = _home.MatchedFiles.Single();
            var status = _home.StatusMessage;
            var batchId = _home.CompletedBatchId;
            _home.CanAcceptDrop.Should().BeFalse();
            storage.SetResult([_b]);
            (await drop).Should().BeFalse();
            (await _home.AddDroppedPathsAsync([_b])).Should().BeFalse();
            list.SendToRenameCommand.Execute(null);
            _handoff.SendFiltered(filter);

            _navigations.Should().Be(0);
            list.StatusMessage.Should().ContainEquivalentOf("busy").And.NotContain("Sent");
            filter.StatusMessage.Should().ContainEquivalentOf("busy").And.NotContain("Sent");
            list.Files.Single().FilePath.Should().Be(_b);
            filter.GetFilteredFilePaths().Should().Equal(_b);
            _home.OriginalFiles.Single().FilePath.Should().Be(_a);
            _home.OriginalFiles.Single().IsSelected.Should().BeTrue();
            _home.MatchedFiles.Single().Should().BeSameAs(review);
            _home.CompletedBatchId.Should().Be(batchId);
            _home.StatusMessage.Should().Be(status);
            _home.IsProcessing.Should().BeTrue();
        }
        finally
        {
            gate.SetResult();
            await pending;
        }

        _home.IsProcessing.Should().BeFalse();
        progressAtIdle.Should().BeFalse();
        _home.CanApplyRenames.Should().Be(operation == "Test Plan");
        _home.HasCompletedBatch.Should().Be(operation == "Apply");
        list.SendToRenameCommand.Execute(null);
        _navigations.Should().Be(1);
        list.StatusMessage.Should().StartWith("Sent 1");
        _home.OriginalFiles.Single(row => row.IsSelected).FilePath.Should().Be(_b);
        _home.SetOriginalFilesSelected(true);
        _handoff.SendFiltered(filter);
        _navigations.Should().Be(2);
        filter.StatusMessage.Should().NotContainEquivalentOf("busy");
        _home.OriginalFiles.Single(row => row.IsSelected).FilePath.Should().Be(_b);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Drop_ModeOrSelectionChangesWhileReadingStorage_LeavesCurrentReviewAlone(bool switchMode)
    {
        var active = true;
        var storage = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var drop = _handoff.TryDropAsync(() => active, () => storage.Task);
        drop.IsCompleted.Should().BeFalse();
        if (switchMode)
            active = false;
        else
        {
            _home.OriginalFiles.Single().IsSelected = false;
            _home.OriginalFiles.Single().IsSelected = true;
        }
        await _home.MatchCommand.ExecuteAsync(null);
        var status = _home.StatusMessage;
        storage.SetResult([_b]);

        (await drop).Should().BeFalse();
        _home.OriginalFiles.Single().FilePath.Should().Be(_a);
        _home.StatusMessage.Should().Be(status);
        await AssertOnlyExecutionAsync(_a);
    }

    [Fact]
    public async Task AutoMatchOnDrop_LaterBatch_RespectsExplicitSourceSelection()
    {
        _home.OriginalFiles.Clear();
        _home.AutoMatchOnDrop = true;
        await _home.AddDroppedPathsAsync([_a]);
        await _home.AddDroppedPathsAsync([_b]);
        _previews.Last().Should().Equal(_a, _b);

        _home.OriginalFiles[1].IsSelected = false;
        var third = Path.Combine(_root, "Third.S01E01.mkv");
        File.WriteAllText(third, "third");
        await _home.AddDroppedPathsAsync([third]);

        _home.OriginalFiles.Single(row => row.IsSelected).FilePath.Should().Be(_a);
        _previews.Should().HaveCount(2, "dropping only excluded rows must not rematch an unrelated selection");
        await AssertNoDispatchAsync();
    }

    [Fact]
    public async Task Drop_OverlappingStorageReads_SupersedePreviewAndKeepBothBatches()
    {
        var c = Path.Combine(_root, "Third.S01E01.mkv");
        File.WriteAllText(c, "c");
        var gate = _matchGate = Gate();
        var match = _home.MatchCommand.ExecuteAsync(null);
        _home.CanAcceptDrop.Should().BeTrue();
        var storage = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = _handoff.TryDropAsync(() => true, () => storage.Task);
        (await _handoff.TryDropAsync(() => true, () => Task.FromResult(new[] { _b }))).Should().BeTrue();
        storage.SetResult([c]);
        (await first).Should().BeTrue();
        var status = _home.StatusMessage;
        gate.SetResult();
        await match;

        _home.OriginalFiles.Select(row => row.FilePath).Should().Equal(_a, _b, c);
        _home.OriginalFiles.Single(row => row.IsSelected).FilePath.Should().Be(_a);
        _home.StatusMessage.Should().Be(status);
        _home.MatchedFiles.Should().BeEmpty();
        await AssertNoDispatchAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PanelSend_FileDisappeared_RefusesWholeRequestUntilRetry(bool fromList)
    {
        var list = new ListPanelViewModel();
        list.AddFiles([_a, _b]);
        list.RenameHandoffRequested += _handoff.SendList;
        var filter = new FilterPanelViewModel();
        filter.AddFiles([_a, _b]);
        await _home.MatchCommand.ExecuteAsync(null);
        File.Delete(_b);

        Send();

        _navigations.Should().Be(0);
        (fromList ? list.StatusMessage : filter.StatusMessage).Should().ContainEquivalentOf("unavailable");
        _home.OriginalFiles.Single(row => row.IsSelected).FilePath.Should().Be(_a);
        _home.CanApplyRenames.Should().BeTrue();

        File.WriteAllText(_b, "b");
        Send();
        _navigations.Should().Be(1);
        _home.OriginalFiles.Where(row => row.IsSelected).Select(row => row.FilePath).Should().Equal(_a, _b);
        await AssertNoDispatchAsync();

        void Send()
        {
            if (fromList)
                list.SendToRenameCommand.Execute(null);
            else
                _handoff.SendFiltered(filter);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task PanelSend_FileLostOnFirstAddition_PreservesApprovedInputUntilDeliberateRetry(
        bool fromList, bool alreadyLoaded)
    {
        var c = Path.Combine(_root, "Third.S01E01.mkv");
        File.WriteAllText(c, "c");
        if (alreadyLoaded)
            _home.AddFiles([c]);
        var list = new ListPanelViewModel();
        list.AddFiles([_b, c]);
        list.RenameHandoffRequested += _handoff.SendList;
        var filter = new FilterPanelViewModel();
        filter.AddFiles([_b, c]);
        await _home.MatchCommand.ExecuteAsync(null);
        var originals = _home.OriginalFiles.ToArray();
        var review = _home.MatchedFiles.Single();
        var status = _home.StatusMessage;
        var removed = false;
        _home.PropertyChanged += (_, args) =>
        {
            if (removed || args.PropertyName != nameof(HomeViewModel.FileCount) ||
                !_home.OriginalFiles.Any(row => row.FilePath == _b)) return;
            removed = true;
            File.Delete(c);
        };

        Send();

        removed.Should().BeTrue();
        _navigations.Should().Be(0);
        (fromList ? list.StatusMessage : filter.StatusMessage).Should().ContainEquivalentOf("unavailable");
        _home.OriginalFiles.Should().Equal(originals);
        _home.OriginalFiles.Single(row => row.IsSelected).FilePath.Should().Be(_a);
        _home.MatchedFiles.Single().Should().BeSameAs(review);
        _home.StatusMessage.Should().Be(status);
        _home.CanApplyRenames.Should().BeTrue();

        list.Files.RemoveAt(1);
        filter.SearchText = "Orbit";
        Send();
        _navigations.Should().Be(1);
        _home.OriginalFiles.Single(row => row.IsSelected).FilePath.Should().Be(_b);
        await AssertNoDispatchAsync();
        await AssertDeliberateRetryAsync(_b);

        void Send()
        {
            if (fromList)
                list.SendToRenameCommand.Execute(null);
            else
                _handoff.SendFiltered(filter);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true, "Observer feedback")]
    public async Task PanelSend_FileLostWhileReplacingPreview_FirstIdleAnnouncesRestoredInventoryUnlessSuperseded(
        bool episodes, bool fromList, bool editOnRollback = false, string? observerStatus = null)
    {
        var c = Path.Combine(_root, "Third.S01E01.mkv");
        File.WriteAllText(c, "c");
        var list = new ListPanelViewModel();
        list.AddFiles([_b, c]);
        list.RenameHandoffRequested += _handoff.SendList;
        var filter = new FilterPanelViewModel();
        filter.AddFiles([_b, c]);
        var original = _home.OriginalFiles.Single();
        var expectedStatus = observerStatus ?? _home.ShellStatusMessage;
        var gate = Gate();
        if (episodes)
            _episodeGate = gate;
        else
            _matchGate = gate;
        var pending = episodes ? SendEpisodes() : _home.MatchCommand.ExecuteAsync(null);
        var navigations = _navigations;
        _previews.Single().Should().Equal(_a);
        _home.ShellIsBusy.Should().BeTrue();

        var policy = new HomeStatusAnnouncementPolicy();
        var announcements = new List<string>();
        string? firstIdle = null;
        var edited = false;
        Observe();
        _home.PropertyChanged += (_, args) =>
        {
            var countChanged = args.PropertyName == nameof(HomeViewModel.FileCount);
            if (countChanged && _home.FileCount == 2 && _home.OriginalFiles[1].FilePath == _b)
                File.Delete(c);
            else if (countChanged && _home.FileCount == 1 && editOnRollback)
            {
                original.IsSelected = false;
                original.IsSelected = true;
                edited = true;
                if (observerStatus is not null)
                    _home.StatusMessage = observerStatus;
            }
            Observe();
        };

        if (fromList)
            list.SendToRenameCommand.Execute(null);
        else
            _handoff.SendFiltered(filter);

        File.Exists(c).Should().BeFalse();
        edited.Should().Be(editOnRollback);
        _navigations.Should().Be(navigations);
        (fromList ? list.StatusMessage : filter.StatusMessage).Should().ContainEquivalentOf("unavailable");
        _home.OriginalFiles.Should().Equal(original);
        original.IsSelected.Should().BeTrue();
        var onReturn = announcements.ToArray();
        var status = _home.ShellStatusMessage;
        await AssertNoDispatchAsync();
        gate.SetResult();
        await pending;

        firstIdle.Should().Be(expectedStatus);
        onReturn.Should().Equal(expectedStatus);
        status.Should().Be(expectedStatus);
        announcements.Should().Equal(onReturn);
        _home.ShellStatusMessage.Should().Be(status);
        _home.MatchedFiles.Should().BeEmpty();
        await AssertNoDispatchAsync();
        await AssertDeliberateRetryAsync(_a);

        void Observe()
        {
            if (!_home.ShellIsBusy)
                firstIdle ??= _home.ShellStatusMessage;
            if (policy.TryGetAnnouncement(_home, _home.ShellIsBusy, _home.ShellIsLoading,
                    _home.ShellStatusMessage, out var announcement))
                announcements.Add(announcement);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PanelSend_FileLostDuringSelection_OnlyIndependentEditRevokesApproval(bool edit)
    {
        var c = Path.Combine(_root, "Third.S01E01.mkv");
        File.WriteAllText(c, "c");
        _home.AddFiles([_b]);
        var filter = new FilterPanelViewModel();
        filter.AddFiles([_b, c]);
        await _home.MatchCommand.ExecuteAsync(null);
        var source = _home.OriginalFiles[0];
        var existing = _home.OriginalFiles[1];
        var changed = false;
        existing.PropertyChanged += (_, args) =>
        {
            if (changed || args.PropertyName != nameof(FileItemViewModel.IsSelected)) return;
            changed = true;
            File.Delete(c);
            if (edit)
            {
                source.IsSelected = true;
                source.IsSelected = false;
            }
        };

        _handoff.SendFiltered(filter);

        changed.Should().BeTrue();
        _navigations.Should().Be(0);
        _home.OriginalFiles.Should().Equal(source, existing);
        existing.IsSelected.Should().BeFalse();
        source.IsSelected.Should().Be(!edit);
        _home.CanApplyRenames.Should().Be(!edit);
        if (edit)
        {
            _home.MatchedFiles.Should().BeEmpty();
            await AssertNoDispatchAsync();
        }
    }

    [Theory]
    [InlineData("publishing")]
    [InlineData("idle")]
    public async Task SelectionChangedByNotification_DoesNotLeavePartialReviewOrStaleApproval(string edge)
    {
        _home.AddFiles([_b]);
        _home.SetOriginalFilesSelected(true);
        var changed = false;
        _home.TestPlanCommand.CanExecuteChanged += (_, _) =>
        {
            if (changed || _home.MatchedFiles.Count == 0 || _home.IsProcessing != (edge == "publishing"))
                return;
            changed = true;
            _home.OriginalFiles[0].IsSelected = false;
        };

        await _home.MatchCommand.ExecuteAsync(null);

        changed.Should().BeTrue();
        _home.MatchedFiles.Should().BeEmpty();
        _home.PairedReviewRows.Should().NotContain(row => row.HasReview);
        await AssertNoDispatchAsync();
        await AssertDeliberateRetryAsync(_b);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchStart_SourceChangesDuringSynchronousNotification_NoOperationDispatched(bool testPlan)
    {
        await _home.MatchCommand.ExecuteAsync(null);
        _home.BatchProgress.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(BatchProgressViewModel.IsRunning) || !_home.BatchProgress.IsRunning)
                return;
            _home.OriginalFiles[0].IsSelected = false;
            _home.OriginalFiles[0].IsSelected = true;
        };

        await (testPlan ? _home.TestPlanCommand : _home.RenameCommand).ExecuteAsync(null);

        await AssertNoDispatchAsync();
        _home.BatchProgress.IsRunning.Should().BeFalse();
        _home.StatusMessage.Should().Contain("no files were changed");
        _home.MatchedFiles.Should().BeEmpty();
    }

    [Fact]
    public async Task ChooseMatch_AfterSamePathRefresh_LateDialogCannotRestoreOldStatusOrEditNewReview()
    {
        _ambiguous = true;
        await _home.MatchCommand.ExecuteAsync(null);
        var oldRow = _home.MatchedFiles.Single();
        _home.ChooseMatchCommand.CanExecute(oldRow).Should().BeTrue();
        var choice = new TaskCompletionSource<MatchIdentity?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _home.MatchCandidateSelector = (_, _) => choice.Task;
        var dialog = _home.ChooseMatchCommand.ExecuteAsync(oldRow);
        dialog.IsCompleted.Should().BeFalse();

        await _home.RefreshCommand.ExecuteAsync(null);
        _ambiguous = false;
        await _home.MatchCommand.ExecuteAsync(null);
        var current = _home.MatchedFiles.Single();
        var terminal = _home.StatusMessage;
        choice.SetResult(oldRow.RetainedCandidates[0]);
        await dialog;

        _exact.Verify(service => service.PreviewSelectedAsync(
            It.IsAny<string>(), It.IsAny<MatchSelection>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _home.StatusMessage.Should().Be(terminal);
        _home.MatchedFiles.Single().Should().BeSameAs(current);
        _home.UpdateReviewedDestination(oldRow, "stale.mkv", _root).Should().BeFalse();
        _home.CanApplyRenames.Should().BeTrue();
    }

    [Fact]
    public async Task EpisodesSend_OnlyCompatibleFileIsUnchecked_DoesNotWidenSourceSelection()
    {
        _home.AddFiles([_b]);
        _home.OriginalFiles[0].IsSelected = false;
        _home.OriginalFiles[1].IsSelected = true;

        await SendEpisodes();

        await AssertNoDispatchAsync();
        _previews.Should().BeEmpty();
        _home.MatchedFiles.Should().BeEmpty();
        _home.OriginalFiles.Single(file => file.IsSelected).FilePath.Should().Be(_b);
    }

    [Theory]
    [InlineData("delete", "No files loaded. Add files to begin.")]
    [InlineData("add", "2 file(s) loaded")]
    [InlineData("clear", "Matches cleared.")]
    [InlineData("selection", "Source selection changed")]
    [InlineData("header", "Source selection changed")]
    [InlineData("cancel", "cancelled")]
    [InlineData("action", "File action changed")]
    [InlineData("preset", "Preset")]
    public async Task ChangeDuringMatch_FirstIdleAnnouncementIsTerminal_AndLateCompletionIsSilent(
        string change, string expected)
    {
        var announcements = new List<string>();
        var policy = new HomeStatusAnnouncementPolicy();
        Observe();
        _home.PropertyChanged += (_, _) => Observe();
        var gate = _matchGate = Gate();
        var pending = _home.MatchCommand.ExecuteAsync(null);
        switch (change)
        {
            case "delete": _home.RemoveSelectedCommand.Execute(_home.OriginalFiles.Single().RowKey); break;
            case "add": _home.AddFiles([_b]); break;
            case "clear": _home.ClearMatchesCommand.Execute(null); break;
            case "selection": _home.OriginalFiles.Single().IsSelected = false; break;
            case "header":
                _home.SelectAllCommand.CanExecute(null).Should().BeTrue();
                _home.PairedReviewRows.Single().CanSelectSource.Should().BeTrue();
                _home.SetOriginalFilesSelected(false);
                break;
            case "cancel": _home.CancelBatchCommand.Execute(null); break;
            case "action":
                _home.SelectRenameActionCommand.Execute("Move");
                _home.SelectRenameActionCommand.Execute("Copy");
                break;
            case "preset":
                _home.SelectedPreset = new PresetDefinitionSettings { Name = "New", RenameActionType = RenameAction.Copy };
                break;
        }
        var onReturn = announcements.ToArray();
        var terminal = _home.StatusMessage;
        gate.SetResult();
        await pending;

        await AssertNoDispatchAsync();
        onReturn.Should().ContainSingle().Which.Should().ContainEquivalentOf(expected);
        announcements.Should().Equal(onReturn);
        _home.StatusMessage.Should().Be(terminal);
        _home.MatchedFiles.Should().BeEmpty();

        void Observe()
        {
            if (policy.TryGetAnnouncement(_home, _home.ShellIsBusy, _home.ShellIsLoading,
                    _home.ShellStatusMessage, out var announcement) && !_home.ShellIsBusy)
                announcements.Add(announcement);
        }
    }

    [Fact]
    public async Task SelectAllReviewed_OnlyBadgeSaysPrimaryIsOrganized_CannotDispatchCompanionAlone()
    {
        File.WriteAllText(Path.ChangeExtension(_a, ".en.srt"), "subtitle");
        await _home.MatchCommand.ExecuteAsync(null);
        _home.MatchedFiles[0].MarkAlreadyOrganized(FileOrganizationNoOp.Message);

        _home.SetReviewedFilesSelected(true);

        _home.MatchedFiles[0].IsSelected.Should().BeFalse();
        _home.MatchedFiles[1].IsSelected.Should().BeTrue();
        await AssertNoDispatchAsync();
    }

    [Fact]
    public async Task Match_UncheckedSourceSubtitle_RequiresExplicitReviewOfWholeUnit()
    {
        var subtitle = Path.ChangeExtension(_a, ".en.srt");
        File.WriteAllText(subtitle, "subtitle");
        _home.AddFiles([subtitle]);
        _home.SetOriginalFilesSelected(true);
        _home.OriginalFiles.Single(row => row.FilePath == subtitle).IsSelected = false;

        await _home.MatchCommand.ExecuteAsync(null);

        _previews.Single().Should().Equal(_a);
        _home.MatchedFiles.Select(row => row.FilePath).Should().Equal(_a, subtitle);
        _home.MatchedFiles.Should().OnlyContain(row => !row.IsSelected);
        await AssertNoDispatchAsync();

        _home.PairedReviewRows.Single(row => row.Review?.FilePath == _a).IsReviewSelected = true;
        await _home.RenameCommand.ExecuteAsync(null);
        _executions.Single().Items.Select(item => item.OriginalPath).Should().Equal(_a, subtitle);
    }

    [Fact]
    public async Task Match_UncheckedSourceSubtitle_DoesNotAffectOtherUnits()
    {
        var subtitle = Path.ChangeExtension(_a, ".en.srt");
        File.WriteAllText(subtitle, "subtitle");
        _home.AddFiles([subtitle, _b]);
        _home.SetOriginalFilesSelected(true);
        _home.OriginalFiles.Single(row => row.FilePath == subtitle).IsSelected = false;

        await _home.MatchCommand.ExecuteAsync(null);

        _home.MatchedFiles.Where(row => row.IsSelected).Select(row => row.FilePath).Should().Equal(_b);
        await AssertOnlyExecutionAsync(_b);
    }

    [Fact]
    public async Task Match_UncheckedVideoDuringPublication_DoesNotApproveLaterSubtitle()
    {
        var subtitle = Path.ChangeExtension(_a, ".en.srt");
        File.WriteAllText(subtitle, "subtitle");
        var uncheckedVideo = false;
        var everEnabled = false;
        _home.TestPlanCommand.CanExecuteChanged += (_, _) =>
        {
            everEnabled |= _home.TestPlanCommand.CanExecute(null) || _home.RenameCommand.CanExecute(null);
            if (uncheckedVideo || !_home.IsProcessing || _home.MatchedFiles.Count != 1)
                return;
            uncheckedVideo = true;
            _home.PairedReviewRows[0].IsReviewSelected = false;
        };

        await _home.MatchCommand.ExecuteAsync(null);

        uncheckedVideo.Should().BeTrue();
        _home.MatchedFiles.Select(row => row.FilePath).Should().Equal(_a, subtitle);
        await AssertNoDispatchAsync();
        everEnabled.Should().BeFalse();
        _home.MatchedFiles.Should().OnlyContain(row => !row.IsSelected);
        _home.PairedReviewRows.Should().OnlyContain(pair => pair.CanSelectReview);

        // Restoring readiness must not turn a companion-only check into consent.
        _home.MatchedFiles[0].IsMatched = false;
        _home.SelectAllReviewedCommand.Execute(null);
        _home.MatchedFiles[0].IsMatched = true;
        _home.PairedReviewRows[0].IsReviewSelected.Should().BeFalse();
        await AssertNoDispatchAsync();

        _home.PairedReviewRows[0].IsReviewSelected = true;
        _home.TestPlanCommand.CanExecute(null).Should().BeTrue();
        await _home.TestPlanCommand.ExecuteAsync(null);
        _home.RenameCommand.CanExecute(null).Should().BeTrue();
        await _home.RenameCommand.ExecuteAsync(null);
        _executions.Select(plan => plan.Action).Should().Equal(RenameAction.Test, RenameAction.Copy);
        foreach (var plan in _executions)
            plan.Items.Select(item => item.OriginalPath).Should().Equal(_a, subtitle);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewSelection_ReentrantUncheckWins_OnlyOtherUnitCanRun(bool selectAll)
    {
        File.WriteAllText(Path.ChangeExtension(_a, ".en.srt"), "subtitle");
        _home.AddFiles([_b]);
        _home.OriginalFiles.Move(1, 0);
        _home.SetOriginalFilesSelected(true);
        await _home.MatchCommand.ExecuteAsync(null);
        var video = _home.PairedReviewRows[1];
        var trigger = selectAll ? _home.PairedReviewRows[0] : _home.PairedReviewRows[2];
        trigger.IsReviewSelected = false;
        var changed = false;
        trigger.Review!.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(FileItemViewModel.IsSelected) || !trigger.IsReviewSelected)
                return;
            changed = true;
            video.IsReviewSelected = false;
        };

        if (selectAll)
            _home.SelectAllReviewedCommand.Execute(null);
        else
            video.IsReviewSelected = true;

        changed.Should().BeTrue();
        _home.MatchedFiles.Single(row => row.IsSelected).FilePath.Should().Be(_b);
        _home.AreAllReviewedFilesSelected.Should().BeNull();
        await AssertOnlyExecutionAsync(_b);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task BatchStart_ReviewChangesDuringProgressNotification_RequiresDeliberateRetry(
        bool testPlan, bool restoreSelection)
    {
        File.WriteAllText(Path.ChangeExtension(_a, ".en.srt"), "subtitle");
        _home.AddFiles([_b]);
        _home.SetOriginalFilesSelected(true);
        await _home.MatchCommand.ExecuteAsync(null);
        var video = _home.MatchedFiles[0];
        var changed = false;
        _home.BatchProgress.PropertyChanged += (_, args) =>
        {
            if (changed || args.PropertyName != nameof(BatchProgressViewModel.IsRunning) ||
                !_home.BatchProgress.IsRunning)
                return;
            changed = true;
            if (restoreSelection)
            {
                video.IsSelected = false;
                video.IsSelected = true;
            }
            else
            {
                video.ReviewState = MatchReviewState.Conflict;
            }
        };

        await (testPlan ? _home.TestPlanCommand : _home.RenameCommand).ExecuteAsync(null);

        changed.Should().BeTrue();
        _home.BatchProgress.IsRunning.Should().BeFalse();
        if (restoreSelection)
        {
            _batch.VerifyNoOtherCalls();
            _undo.VerifyNoOtherCalls();
            _home.CanApplyRenames.Should().BeTrue();
        }
        else
        {
            await AssertNoDispatchAsync();
        }
        _home.MatchedFiles.Should().HaveCount(3);
        video.ReviewState = MatchReviewState.Ready;
        video.IsSelected = false;
        await AssertOnlyExecutionAsync(_b);
        _previews.Should().ContainSingle();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExplicitPreset_SameInstanceAfterMoveOverride_RequiresFreshCopyPreview(
        bool flyout, bool pending)
    {
        var preset = new PresetDefinitionSettings { Name = "Copy", RenameActionType = RenameAction.Copy };
        _home.ApplyPreset(preset);
        _home.SelectRenameActionCommand.Execute("Move");
        if (pending)
            _matchGate = Gate();
        var match = _home.MatchCommand.ExecuteAsync(null);
        _home.IsMoveRenameAction.Should().BeTrue();
        _home.CanApplyRenames.Should().Be(!pending);

        if (flyout)
            _home.TrySelectPreset(preset).Should().BeTrue();
        else
            _home.ApplyPreset(preset);
        _matchGate?.SetResult();
        await match;

        _home.IsCopyRenameAction.Should().BeTrue();
        _previews.Should().ContainSingle();
        _home.MatchedFiles.Should().BeEmpty();
        await AssertNoDispatchAsync();
        await AssertDeliberateRetryAsync(_a);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preset_BlockedScanRejectsChangeAndClear_RetryLoadsNewFolder(bool drop)
    {
        var folder = _home.SelectedFolder;
        var other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        var path = Path.Combine(other, "Other.mkv");
        File.WriteAllText(path, "other");
        var first = new PresetDefinitionSettings
        {
            Name = "First", InputFolder = folder, Datasource = "tvmaze",
            MatchMode = "strict", RenameActionType = RenameAction.Copy
        };
        var next = new PresetDefinitionSettings { Name = "Next", InputFolder = other, Datasource = "tmdb" };
        _home.SelectedPreset = first;
        var entered = Gate();
        using var release = new ManualResetEventSlim();
        _home.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(HomeViewModel.IsScanning) && _home.IsScanning && entered.TrySetResult())
                release.Wait();
        };
        var scan = Task.Run(() => drop
            ? _home.AddDroppedPathsAsync([folder])
            : _home.RefreshCommand.ExecuteAsync(null));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var status = _home.StatusMessage;
            _home.CanEditInput.Should().BeFalse();
            _home.CanAcceptDrop.Should().Be(drop);
            if (!drop)
                (await _home.AddDroppedPathsAsync([_b])).Should().BeFalse();
            _home.TrySelectPreset(first).Should().BeFalse();
            _home.SelectedPreset = next;
            _home.SelectedPreset.Should().BeSameAs(first);
            _home.ApplyPreset(next);
            _home.TrySelectPreset(next).Should().BeFalse();
            _home.SelectedPreset = null;
            _home.SelectedPreset.Should().BeSameAs(first);
            _home.ActiveDatasource.Should().Be("tvmaze");
            _home.ActiveMatchMode.Should().Be("episode");
            _home.SelectedModeIndex.Should().Be(1);
            _home.IsCopyRenameAction.Should().BeTrue();
            _home.SelectedFolder.Should().Be(folder);
            _home.OriginalFiles.Single(row => row.IsSelected).FilePath.Should().Be(_a);
            _home.StatusMessage.Should().Be(status);
        }
        finally
        {
            release.Set();
            await scan;
        }

        _home.ActiveDatasource.Should().Be("tvmaze");
        _home.TrySelectPreset(next).Should().BeTrue();
        _home.SelectedPreset.Should().BeSameAs(next);
        _home.ActiveDatasource.Should().Be("tmdb");
        _home.IsMoveRenameAction.Should().BeTrue();
        _home.SelectedFolder.Should().Be(other);
        _home.OriginalFiles.Should().Contain(row => row.FilePath == path);
        await _home.RefreshCommand.ExecuteAsync(null);
        _home.OriginalFiles.Single().FilePath.Should().Be(path);
        _home.ActiveDatasource.Should().Be("tmdb");
    }

    [Fact]
    public async Task ClearPreset_DuringPreviewPublication_CancelsOnlyThatPreview()
    {
        _home.ApplyPreset(new PresetDefinitionSettings { Datasource = "tvmaze", RenameActionType = RenameAction.Copy });
        _home.TestPlanCommand.CanExecuteChanged += (_, _) =>
        {
            if (_home.IsProcessing && _home.MatchedFiles.Count == 1 && _home.HasActivePreset)
                _home.SelectedPreset = null;
        };

        await _home.MatchCommand.ExecuteAsync(null);

        _home.HasActivePreset.Should().BeFalse();
        _home.ActiveDatasource.Should().Be("auto");
        _home.IsMoveRenameAction.Should().BeTrue();
        _home.MatchedFiles.Should().BeEmpty();
        await AssertNoDispatchAsync();
        _home.SelectRenameActionCommand.Execute("Copy");
        await AssertDeliberateRetryAsync(_a);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Copy_RejectsHeaderAndPresetEdits_WithoutChangingCheckedOrMixedState(bool matchBoth)
    {
        _home.AddFiles([_b]);
        if (matchBoth)
            _home.SetOriginalFilesSelected(true);
        await _home.MatchCommand.ExecuteAsync(null);
        _home.PairedReviewRows[1].IsReviewSelected = false;
        var gate = _batchGate = Gate();
        var copy = _home.RenameCommand.ExecuteAsync(null);
        try
        {
            _home.BatchProgress.IsRunning.Should().BeTrue();
            var status = _home.StatusMessage;
            _home.SelectAllCommand.CanExecute(null).Should().BeFalse();
            _home.SelectAllReviewedCommand.CanExecute(null).Should().BeFalse();
            _home.PairedReviewRows.Should().OnlyContain(row => !row.CanSelectSource && !row.CanSelectReview);
            _home.SetOriginalFilesSelected(true);
            _home.SetOriginalFilesSelected(false);
            _home.SetReviewedFilesSelected(true);
            _home.SetReviewedFilesSelected(false);
            _home.SelectedPreset = new PresetDefinitionSettings { Name = "Other", InputFolder = _root };

            _home.SelectedPreset.Should().BeNull();
            _home.IsCopyRenameAction.Should().BeTrue();
            _home.AreAllOriginalFilesSelected.Should().Be(matchBoth ? true : null);
            _home.AreAllReviewedFilesSelected.Should().Be(matchBoth ? null : true);
            _home.MatchedFiles.Single(row => row.IsSelected).FilePath.Should().Be(_a);
            _home.StatusMessage.Should().Be(status);
        }
        finally
        {
            gate.SetResult();
            await copy;
        }
        _executions.Single().Items.Single().OriginalPath.Should().Be(_a);
        _home.SelectAllCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_LastSourceWithSelectedSubtitle_CannotDispatchOrLeaveOrphan()
    {
        File.WriteAllText(Path.ChangeExtension(_a, ".en.srt"), "subtitle");
        await _home.MatchCommand.ExecuteAsync(null);
        _home.SelectedReviewedFileCount.Should().Be(2);
        _home.CanApplyRenames.Should().BeTrue();
        Task? reentrant = null;
        _home.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(HomeViewModel.FileCount) && !_home.HasFiles)
                reentrant = _home.RenameCommand.ExecuteAsync(null);
        };

        _home.RemoveSelectedCommand.Execute(_home.OriginalFiles.Single().RowKey);
        await (reentrant ?? throw new InvalidOperationException("No removal observed."));
        await AssertNoDispatchAsync();
        _home.MatchedFiles.Should().BeEmpty();
        _home.PairedReviewRows.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddFiles_SelectionEditedByFirstRowNotification_NeverWidensToAll(bool deselect)
    {
        _home.OriginalFiles.Clear();
        _home.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(HomeViewModel.FileCount) || _home.FileCount != 1)
                return;
            _home.OriginalFiles[0].IsSelected = false;
            if (!deselect)
                _home.OriginalFiles[0].IsSelected = true;
        };

        _home.AddFiles([_a, _b]);
        await _home.MatchCommand.ExecuteAsync(null);

        if (deselect)
        {
            _home.CanMatchFiles.Should().BeFalse();
            _previews.Should().BeEmpty();
            await AssertNoDispatchAsync();
        }
        else
        {
            _previews.Should().ContainSingle().Which.Should().Equal(_a);
            await AssertOnlyExecutionAsync(_a);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CollectionReset_RestoringSameRowDoesNotRestoreApproval(bool source)
    {
        await _home.MatchCommand.ExecuteAsync(null);
        _home.CanApplyRenames.Should().BeTrue();
        var rows = source ? _home.OriginalFiles : _home.MatchedFiles;
        var row = rows.Single();

        rows.Clear();
        rows.Add(row);

        await AssertNoDispatchAsync();
        await AssertDeliberateRetryAsync(_a);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceSelectionABA_OldCompletionCannotReplaceOrFinishNewMatch(bool oldFirst)
    {
        var oldGate = _matchGate = Gate();
        var old = _home.MatchCommand.ExecuteAsync(null);
        _home.OriginalFiles.Single().IsSelected = false;
        _home.OriginalFiles.Single().IsSelected = true;
        var currentGate = _matchGate = Gate();
        var current = _home.MatchCommand.ExecuteAsync(null);
        (oldFirst ? oldGate : currentGate).SetResult();
        await (oldFirst ? old : current);
        var stillBusy = _home.IsProcessing;
        (oldFirst ? currentGate : oldGate).SetResult();
        await (oldFirst ? current : old);

        stillBusy.Should().Be(oldFirst);
        _home.MatchedFiles.Single().NewFileName.Should().StartWith("2-");
        _home.CanApplyRenames.Should().BeTrue();
        _home.SetOriginalFilesSelected(false);
        _home.SetOriginalFilesSelected(true);
        await AssertNoDispatchAsync();
    }

    private Func<(Task? Task, string[] Selected)> RetryAtFirstIdle(bool onCommandNotification = false)
    {
        Task? retry = null;
        string[]? observed = null;
        if (onCommandNotification)
            _home.MatchCommand.CanExecuteChanged += (_, _) => Retry();
        else
            _home.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(HomeViewModel.IsProcessing))
                    Retry();
            };
        return () => (retry, observed ?? []);

        void Retry()
        {
            if (_home.IsProcessing || observed is not null)
                return;
            observed = _home.OriginalFiles.Where(row => row.IsSelected).Select(row => row.FilePath).ToArray();
            retry = _home.MatchCommand.ExecuteAsync(null);
        }
    }

    private Task SendEpisodes()
    {
        var panel = new SeriesPanel();
        panel.SetLoadedFilesProvider(() => _home.OriginalFiles.Select(file => file.FilePath).ToArray());
        Task? pending = null;
        panel.RenameHandoffRequested += (_, args) => pending = _handoff.SendEpisodesAsync(panel, args);
        panel.SendToRenameCommand.CanExecute(null).Should().BeTrue();
        panel.SendToRenameCommand.Execute(null);
        return pending ?? throw new InvalidOperationException("No Episodes handoff.");
    }

    private async Task AssertNoDispatchAsync()
    {
        var applicable = _home.CanApplyRenames || _home.RenameCommand.CanExecute(null) ||
            _home.ApplyRenamesCommand.CanExecute(null) || _home.TestPlanCommand.CanExecute(null);
        await _home.TestPlanCommand.ExecuteAsync(null);
        await _home.RenameCommand.ExecuteAsync(null);
        _batch.VerifyNoOtherCalls();
        _undo.VerifyNoOtherCalls();
        applicable.Should().BeFalse();
    }

    private async Task AssertDeliberateRetryAsync(string expected)
    {
        _home.MatchCommand.CanExecute(null).Should().BeTrue();
        await _home.MatchCommand.ExecuteAsync(null);
        _previews.Last().Should().Equal(expected);
        await AssertOnlyExecutionAsync(expected);
    }

    private async Task AssertOnlyExecutionAsync(string expected)
    {
        _home.TestPlanCommand.CanExecute(null).Should().BeTrue();
        await _home.TestPlanCommand.ExecuteAsync(null);
        _home.RenameCommand.CanExecute(null).Should().BeTrue();
        await _home.RenameCommand.ExecuteAsync(null);
        _executions.Select(plan => plan.Action).Should().Equal(RenameAction.Test, RenameAction.Copy);
        _executions.Select(plan => plan.Items.Single().OriginalPath).Should().Equal(expected, expected);
    }

    private sealed class SeriesPanel : EpisodesPanelViewModel
    {
        public SeriesPanel()
        {
            Episodes.Add(new Episode("Signal", 1, 1, "Pilot"));
            EpisodeGroups.Add(new EpisodeSeasonGroup("Season 1", [new EpisodeListItem(Episodes[0]) { IsSelected = true }]));
            SetSelectedSeriesContext("TVmaze", new SearchResult("Signal", 42),
                new SeriesInfo("Signal", "42", null, null, null, null, null, []));
        }
    }

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
