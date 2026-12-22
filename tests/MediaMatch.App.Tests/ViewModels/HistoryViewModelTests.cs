using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HistoryViewModelTests
{
    private readonly Mock<IUndoService> _undoServiceMock = new();

    private static UndoEntry CreateEntry(
        DateTimeOffset timestamp,
        string name = "file",
        Guid? sessionId = null,
        MediaType mediaType = MediaType.Movie,
        RenameAction action = RenameAction.Move) =>
        new(
            $@"C:\original\{name}.mkv",
            $@"C:\renamed\{name}.mkv",
            timestamp,
            mediaType,
            EntryId: Guid.NewGuid(),
            SessionId: sessionId ?? Guid.Empty,
            Action: action);

    [Fact]
    public async Task LoadHistory_WithEntries_GroupsBySessionIdentity()
    {
        var baseTime = DateTimeOffset.UtcNow;
        var recentSession = Guid.NewGuid();
        var olderSession = Guid.NewGuid();
        var entries = new List<UndoEntry>
        {
            CreateEntry(baseTime, "file1", recentSession),
            CreateEntry(baseTime.AddSeconds(-15), "file2", recentSession),
            CreateEntry(baseTime.AddSeconds(-30), "file3", recentSession),
            CreateEntry(baseTime.AddSeconds(-35), "file4", olderSession),
            CreateEntry(baseTime.AddSeconds(-45), "file5", olderSession),
        };

        _undoServiceMock
            .Setup(s => s.GetJournalAsync())
            .ReturnsAsync(entries);

        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            confirmRevertSession: _ => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.Sessions.Should().HaveCount(2);
        vm.Sessions[0].SessionId.Should().Be(recentSession);
        vm.Sessions[0].FileCount.Should().Be(3);
        vm.Sessions[0].AccessibleName.Should().Contain(vm.Sessions[0].FormattedTimestamp)
            .And.Contain("3 files renamed");
        vm.Sessions[1].SessionId.Should().Be(olderSession);
        vm.Sessions[1].FileCount.Should().Be(2);
        vm.IsEmpty.Should().BeFalse();
        vm.HasHistory.Should().BeTrue();
    }

    [Fact]
    public async Task LoadHistory_WithEntries_SortsSessionsNewestFirstAndDisplayEntriesNaturally()
    {
        var olderSession = Guid.NewGuid();
        var newerSession = Guid.NewGuid();
        var baseTime = DateTimeOffset.UtcNow;
        var entries = new List<UndoEntry>
        {
            CreateEntry(baseTime.AddMinutes(-5), "Episode E10", olderSession),
            CreateEntry(baseTime, "Episode E10", newerSession),
            CreateEntry(baseTime.AddSeconds(-1), "Episode E2", newerSession)
        };
        _undoServiceMock.Setup(service => service.GetJournalAsync()).ReturnsAsync(entries);

        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.Sessions.Select(session => session.SessionId)
            .Should().Equal(newerSession, olderSession);
        vm.Sessions[0].Entries.Select(entry => Path.GetFileNameWithoutExtension(entry.NewPath))
            .Should().Equal("Episode E10", "Episode E2");
        vm.Sessions[0].DisplayEntries.Select(entry => Path.GetFileNameWithoutExtension(entry.NewFileName))
            .Should().Equal("Episode E2", "Episode E10");
    }

    [Fact]
    public async Task LoadHistory_EmptyJournal_SetsIsEmpty()
    {
        _undoServiceMock
            .Setup(s => s.GetJournalAsync())
            .ReturnsAsync(new List<UndoEntry>());

        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.Sessions.Should().BeEmpty();
        vm.IsEmpty.Should().BeTrue();
        vm.HasHistory.Should().BeFalse();
        vm.StatusMessage.Should().Contain("No rename history");
    }

    [Fact]
    public async Task LoadHistory_UnappliedEntries_AreNotOfferedForRevert()
    {
        var failed = CreateEntry(DateTimeOffset.UnixEpoch, "failed", Guid.NewGuid()) with
        {
            State = UndoEntryState.Failed,
            StateReason = @"Could not create C:\private\failed.mkv."
        };
        var recoverable = CreateEntry(failed.Timestamp.AddMinutes(-1), "applied", Guid.NewGuid()) with
        {
            State = UndoEntryState.RollbackFailed
        };
        _undoServiceMock.Setup(service => service.GetJournalAsync()).ReturnsAsync([failed, recoverable]);
        var vm = new HistoryViewModel(_undoServiceMock.Object, confirmRevertSession: _ => Task.FromResult(true));

        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.SelectedSession!.SessionId.Should().Be(failed.SessionId);
        vm.StatusMessage.Should().Be("This session has no operations to revert.");
        vm.RevertSelectedCommand.CanExecute(null).Should().BeFalse();
        await vm.RevertSelectedCommand.ExecuteAsync(null);
        _undoServiceMock.Verify(service => service.UndoSessionAsync(
            It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        vm.StatusMessage.Should().Be("This session has no operations to revert.");
        vm.LastRevertSucceeded.Should().BeFalse();
        vm.HasUndoResults.Should().BeFalse();

        vm.SelectedSession = vm.Sessions.Single(session => session.SessionId == recoverable.SessionId);
        vm.RevertSelectedCommand.CanExecute(null).Should().BeTrue();
        vm.StatusMessage.Should().Be("2 sessions, 2 total operations");
    }

    [Fact]
    public async Task RevertSelected_UndoesOnlySelectedSessionAndShowsEntryResults()
    {
        var sessionId = Guid.NewGuid();
        var newerSessionId = Guid.NewGuid();
        var entries = new List<UndoEntry>
        {
            CreateEntry(DateTimeOffset.UtcNow, "newer", newerSessionId),
            CreateEntry(DateTimeOffset.UtcNow.AddMinutes(-5), "file1", sessionId),
            CreateEntry(DateTimeOffset.UtcNow.AddMinutes(-5).AddSeconds(-10), "file2", sessionId)
        };
        var results = new UndoSessionResult(
        [
            new UndoEntryResult(entries[1].EntryId, entries[1].OriginalPath, entries[1].NewPath, true, "Restored original."),
            new UndoEntryResult(entries[2].EntryId, entries[2].OriginalPath, entries[2].NewPath, false, "Destination changed after copy.")
        ]);

        _undoServiceMock
            .SetupSequence(s => s.GetJournalAsync())
            .ReturnsAsync(entries)
            .ReturnsAsync([entries[0], entries[2]]);
        _undoServiceMock
            .Setup(s => s.UndoSessionAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(results);

        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            confirmRevertSession: _ => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SelectedSession = vm.Sessions.Single(session => session.SessionId == sessionId);
        await vm.RevertSelectedCommand.ExecuteAsync(null);

        _undoServiceMock.Verify(
            s => s.UndoSessionAsync(sessionId, It.IsAny<CancellationToken>()),
            Times.Once);
        _undoServiceMock.Verify(
            s => s.UndoAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
        vm.LastUndoResults.Should().HaveCount(2);
        vm.LastUndoResults[1].Should().Contain("Not undone — Destination changed after copy.");
        vm.LastUndoSummary.Should().Be("Reverted 1 operation; 1 not undone.");
        vm.StatusMessage.Should().Contain("1 not undone");
        vm.LastRevertSucceeded.Should().BeFalse();
        vm.SelectedSession!.SessionId.Should().Be(sessionId);
        vm.SelectedSession.Entries.Should().Equal(entries[2]);
        vm.Sessions.Single(session => session.SessionId == newerSessionId).Entries.Should().Equal(entries[0]);
    }

    [Theory]
    [InlineData("filter")]
    [InlineData("apply")]
    [InlineData("clear")]
    [InlineData("empty-revert")]
    public async Task History_AfterSuccessfulRevert_DiscardsPreviousResult(string transition)
    {
        var first = CreateEntry(DateTimeOffset.UnixEpoch, "match-first", Guid.NewGuid());
        var next = CreateEntry(first.Timestamp.AddMinutes(-1), "match-next", Guid.NewGuid());
        var applied = CreateEntry(first.Timestamp.AddMinutes(1), "match-new", Guid.NewGuid());
        _undoServiceMock.SetupSequence(service => service.GetJournalAsync())
            .ReturnsAsync([first, next])
            .ReturnsAsync([next])
            .ReturnsAsync(transition == "apply" ? [applied, next] : []);
        _undoServiceMock.Setup(service => service.UndoSessionAsync(first.SessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult(
                [new(first.EntryId, first.OriginalPath, first.NewPath, true, "Restored original.")]));
        _undoServiceMock.Setup(service => service.UndoSessionAsync(next.SessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult([]));
        var vm = new HistoryViewModel(_undoServiceMock.Object,
            confirmClearHistory: () => Task.FromResult(true),
            confirmRevertSession: _ => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SearchText = "match";
        await vm.RevertSelectedCommand.ExecuteAsync(null);
        vm.LastUndoSummary.Should().Be("Reverted 1 operation.");
        vm.LastRevertSucceeded.Should().BeTrue();
        vm.SelectedSession!.SessionId.Should().Be(next.SessionId);

        switch (transition)
        {
            case "filter":
                vm.SearchText = "match-next";
                vm.SelectedSession!.SessionId.Should().Be(next.SessionId);
                vm.StatusMessage.Should().Be("1 session, 1 total operation");
                break;
            case "apply":
                await vm.LoadHistoryCommand.ExecuteAsync(null);
                vm.FilteredSessions.Select(s => s.SessionId).Should().Equal(applied.SessionId, next.SessionId);
                vm.SearchText.Should().Be("match");
                vm.StatusMessage.Should().Be("2 sessions, 2 total operations");
                break;
            case "clear":
                await vm.ClearHistoryCommand.ExecuteAsync(null);
                vm.Sessions.Should().BeEmpty();
                vm.StatusMessage.Should().Be("History cleared.");
                break;
            case "empty-revert":
                await vm.RevertSelectedCommand.ExecuteAsync(null);
                vm.StatusMessage.Should().Be("No operations were reverted.");
                vm.SearchText.Should().Be("match");
                vm.IsEmpty.Should().BeTrue();
                vm.SelectedSession.Should().BeNull();
                break;
        }

        vm.LastRevertSucceeded.Should().BeFalse();
        vm.LastUndoSummary.Should().BeEmpty();
        vm.LastUndoResults.Should().BeEmpty();
        vm.HasUndoResults.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevertSelected_ClearRequestedDuringUndoOrReload_CanOnlyClearAfterPublication(bool duringReload)
    {
        var entry = CreateEntry(DateTimeOffset.UnixEpoch, "first", Guid.NewGuid());
        var remaining = CreateEntry(entry.Timestamp.AddMinutes(-1), "second", Guid.NewGuid());
        var result = new UndoSessionResult(
            [new(entry.EntryId, entry.OriginalPath, entry.NewPath, true, "Restored original.")]);
        var undo = new TaskCompletionSource<UndoSessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reload = new TaskCompletionSource<IReadOnlyList<UndoEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var afterUndo = new List<UndoEntry> { remaining };
        _undoServiceMock.SetupSequence(service => service.GetJournalAsync())
            .ReturnsAsync([entry, remaining])
            .Returns(reload.Task);
        _undoServiceMock.Setup(service => service.UndoSessionAsync(entry.SessionId, It.IsAny<CancellationToken>()))
            .Returns(undo.Task);
        _undoServiceMock.Setup(service => service.ClearAsync(It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                // A competing clear would get the journal after Undo but before the reload.
                await undo.Task;
                afterUndo.Clear();
            });
        var confirmClear = new Mock<Func<Task<bool>>>();
        confirmClear.Setup(confirm => confirm()).ReturnsAsync(true);
        var vm = new HistoryViewModel(_undoServiceMock.Object, confirmClear.Object, _ => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        var statuses = new List<string>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.StatusMessage))
                statuses.Add(vm.StatusMessage);
        };
        var clearEnabled = vm.ClearHistoryCommand.CanExecute(null);
        vm.ClearHistoryCommand.CanExecuteChanged += (_, _) => clearEnabled = vm.ClearHistoryCommand.CanExecute(null);

        if (duringReload)
            undo.SetResult(result);
        var revert = vm.RevertSelectedCommand.ExecuteAsync(null);
        _undoServiceMock.Verify(service => service.GetJournalAsync(), Times.Exactly(duringReload ? 2 : 1));
        var availability = (vm.CanClearHistory, vm.ClearHistoryCommand.CanExecute(null), clearEnabled);
        // ExecuteAsync can be called directly without consulting CanExecute.
        var competingClear = vm.ClearHistoryCommand.ExecuteAsync(null);
        if (!duringReload)
            undo.SetResult(result);
        await competingClear;
        reload.SetResult(afterUndo);
        await revert;

        statuses.Should().Equal(string.Empty, "Reverted 1 operation.");
        availability.Should().Be((false, false, false));
        confirmClear.Verify(confirm => confirm(), Times.Never);
        vm.SelectedSession!.SessionId.Should().Be(remaining.SessionId);
        vm.LastRevertSucceeded.Should().BeTrue();
        vm.LastUndoResults.Should().ContainSingle().Which.Should().Contain("first.mkv");
        clearEnabled.Should().BeTrue();

        await vm.ClearHistoryCommand.ExecuteAsync(null);

        _undoServiceMock.Verify(service => service.ClearAsync(It.IsAny<CancellationToken>()), Times.Once);
        vm.StatusMessage.Should().Be("History cleared.");
        vm.Sessions.Should().BeEmpty();
        vm.LastRevertSucceeded.Should().BeFalse();
        vm.LastUndoSummary.Should().BeEmpty();
        vm.LastUndoResults.Should().BeEmpty();
        vm.HasUndoResults.Should().BeFalse();
    }

    [Theory]
    [InlineData(false, "Reverted 0 operations; 1 not undone.")]
    [InlineData(true, "Reverted 1 operation. History may be out of date.")]
    public async Task RevertSelected_ReloadTimeout_PreservesActualOutcomeAndSafeRecoveryStatus(
        bool reverted, string expectedSummary)
    {
        var entry = CreateEntry(DateTimeOffset.UnixEpoch, "match", Guid.NewGuid());
        var timeout = new TimeoutException("Timed out waiting for '/private/undo.json.lock'.");
        var diagnostic = reverted
            ? @"Restored C:\private\match.mkv."
            : @"Undo failed. Temporary path retained: 'C:\private\temp.mkv'.";
        _undoServiceMock.SetupSequence(service => service.GetJournalAsync())
            .ReturnsAsync([entry])
            .ThrowsAsync(timeout);
        _undoServiceMock.Setup(service => service.UndoSessionAsync(entry.SessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult(
                [new(entry.EntryId, entry.OriginalPath, entry.NewPath, reverted, diagnostic)]));
        var logger = new Mock<ILogger<HistoryViewModel>>();
        var vm = new HistoryViewModel(_undoServiceMock.Object,
            confirmRevertSession: _ => Task.FromResult(true), logger: logger.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SearchText = "match";

        await vm.RevertSelectedCommand.ExecuteAsync(null);

        vm.LastRevertSucceeded.Should().BeFalse();
        vm.LastUndoSummary.Should().Be(expectedSummary);
        vm.LastUndoResults.Should().ContainSingle().Which.Should().Be(reverted
            ? "match.mkv: Reverted — Undo completed."
            : "match.mkv: Not undone — A temporary file was kept. Check the diagnostic log for its location.");
        vm.StatusMessage.Should().Be("History is busy. Wait a moment, then reopen History.");
        vm.SearchText.Should().Be("match");
        vm.SelectedSession!.SessionId.Should().Be(entry.SessionId);
        logger.Invocations.Should().ContainSingle(call => call.Arguments.Contains(timeout));
        if (!reverted)
        {
            logger.Invocations.Select(call => call.Arguments[2]?.ToString())
                .Should().ContainSingle(message => message != null && message.Contains(diagnostic));
        }
    }

    [Fact]
    public async Task RevertSelected_LegacySessionWithoutIdentity_DoesNotUndo()
    {
        var entry = CreateEntry(DateTimeOffset.UtcNow);
        _undoServiceMock
            .Setup(s => s.GetJournalAsync())
            .ReturnsAsync([entry]);

        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        await vm.RevertSelectedCommand.ExecuteAsync(null);

        _undoServiceMock.Verify(
            s => s.UndoSessionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
        vm.StatusMessage.Should().Contain("no stable identity");
    }

    [Fact]
    public async Task RevertSelected_Cancelled_DoesNotUndo()
    {
        var sessionId = Guid.NewGuid();
        _undoServiceMock
            .Setup(s => s.GetJournalAsync())
            .ReturnsAsync([CreateEntry(DateTimeOffset.UtcNow, sessionId: sessionId)]);
        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            confirmRevertSession: _ => Task.FromResult(false));
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        await vm.RevertSelectedCommand.ExecuteAsync(null);

        _undoServiceMock.Verify(
            s => s.UndoSessionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ClearHistory_Confirmed_ClearsRecordsOnly()
    {
        var entry = CreateEntry(DateTimeOffset.UtcNow, sessionId: Guid.NewGuid());
        _undoServiceMock
            .Setup(s => s.GetJournalAsync())
            .ReturnsAsync([entry]);
        _undoServiceMock
            .Setup(s => s.ClearAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            () => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        await vm.ClearHistoryCommand.ExecuteAsync(null);

        _undoServiceMock.Verify(
            s => s.ClearAsync(It.IsAny<CancellationToken>()),
            Times.Once);
        _undoServiceMock.Verify(
            s => s.UndoAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
        vm.Sessions.Should().BeEmpty();
        vm.FilteredSessions.Should().BeEmpty();
        vm.IsEmpty.Should().BeTrue();
        vm.HasNoSearchResults.Should().BeFalse();
        vm.ClearHistoryCommand.CanExecute(null).Should().BeFalse();
        vm.StatusMessage.Should().Be("History cleared.");
    }

    [Fact]
    public async Task ClearHistory_Cancelled_DoesNotClearRecords()
    {
        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            () => Task.FromResult(false));

        await vm.ClearHistoryCommand.ExecuteAsync(null);

        _undoServiceMock.Verify(
            s => s.ClearAsync(It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ClearHistory_WhilePending_BlocksRevertAndReenablesItAfterFailure()
    {
        var entry = CreateEntry(DateTimeOffset.UnixEpoch, sessionId: Guid.NewGuid());
        var clear = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _undoServiceMock.Setup(service => service.GetJournalAsync()).ReturnsAsync([entry]);
        _undoServiceMock.Setup(service => service.ClearAsync(It.IsAny<CancellationToken>())).Returns(clear.Task);
        var vm = new HistoryViewModel(_undoServiceMock.Object, () => Task.FromResult(true), _ => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        var revertEnabled = new List<bool>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.CanRevertSelected))
                revertEnabled.Add(vm.CanRevertSelected);
        };

        var clearing = vm.ClearHistoryCommand.ExecuteAsync(null);
        var canExecute = vm.RevertSelectedCommand.CanExecute(null);
        await vm.RevertSelectedCommand.ExecuteAsync(null);
        clear.SetException(new IOException(@"C:\private\undo.json is read-only"));
        await clearing;

        canExecute.Should().BeFalse();
        _undoServiceMock.Verify(service => service.UndoSessionAsync(
            It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        revertEnabled.Should().Equal(false, true);
        vm.RevertSelectedCommand.CanExecute(null).Should().BeTrue();
        vm.SelectedSession!.SessionId.Should().Be(entry.SessionId);
        vm.StatusMessage.Should().Be("Clear error: Reopen History and try again.");
        vm.HasUndoResults.Should().BeFalse();
    }

    [Fact]
    public async Task ClearHistory_ServiceThrows_PreservesSessionsAndReportsError()
    {
        var entry = CreateEntry(DateTimeOffset.UtcNow, sessionId: Guid.NewGuid());
        _undoServiceMock
            .Setup(s => s.GetJournalAsync())
            .ReturnsAsync([entry]);
        _undoServiceMock
            .Setup(s => s.ClearAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException(@"C:\private\undo.json is read-only"));
        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            () => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        await vm.ClearHistoryCommand.ExecuteAsync(null);

        vm.Sessions.Should().ContainSingle();
        vm.HasHistory.Should().BeTrue();
        vm.StatusMessage.Should().Be("Clear error: Reopen History and try again.");
    }

    [Fact]
    public void GroupIntoSessions_EntriesWithSameIdentityStayTogetherRegardlessOfTime()
    {
        var sessionId = Guid.NewGuid();
        var entries = new List<UndoEntry>
        {
            CreateEntry(DateTimeOffset.UtcNow, "a", sessionId),
            CreateEntry(DateTimeOffset.UtcNow.AddHours(-2), "b", sessionId)
        };

        var sessions = App.ViewModels.HistoryViewModel.GroupIntoSessions(entries);

        sessions.Should().ContainSingle();
        sessions[0].SessionId.Should().Be(sessionId);
        sessions[0].FileCount.Should().Be(2);
    }

    [Fact]
    public void GroupIntoSessions_LegacyEntriesBeyondGap_FormSeparateSessions()
    {
        var baseTime = DateTimeOffset.UtcNow;
        var entries = new List<UndoEntry>
        {
            CreateEntry(baseTime, "a"),
            CreateEntry(baseTime.AddMinutes(-10), "b"),
            CreateEntry(baseTime.AddMinutes(-20), "c"),
        };

        var sessions = App.ViewModels.HistoryViewModel.GroupIntoSessions(entries);

        sessions.Should().HaveCount(3);
        sessions.Should().AllSatisfy(session =>
        {
            session.FileCount.Should().Be(1);
            session.SessionId.Should().Be(Guid.Empty);
        });
    }

    [Fact]
    public async Task SearchText_FiltersByPathAndUpdatesSelectionAndEmptyState()
    {
        var matchingId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        _undoServiceMock.Setup(service => service.GetJournalAsync()).ReturnsAsync(
        [
            CreateEntry(DateTimeOffset.UtcNow, "needle", matchingId),
            CreateEntry(DateTimeOffset.UtcNow.AddMinutes(-1), "other", otherId)
        ]);
        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.SearchText = "NEEDLE";

        vm.FilteredSessions.Should().ContainSingle(session => session.SessionId == matchingId);
        vm.SelectedSession.Should().BeSameAs(vm.FilteredSessions[0]);
        vm.HasNoSearchResults.Should().BeFalse();

        vm.SearchText = "missing";

        vm.FilteredSessions.Should().BeEmpty();
        vm.SelectedSession.Should().BeNull();
        vm.HasNoSearchResults.Should().BeTrue();
        vm.HasHistory.Should().BeTrue();

        vm.SearchText = string.Empty;
        vm.FilteredSessions.Should().HaveCount(2);
        vm.SelectedSession.Should().NotBeNull();
        vm.HasNoSearchResults.Should().BeFalse();
    }

    [Fact]
    public async Task EmptyHistory_DisablesClearAndRevertCommands()
    {
        _undoServiceMock.Setup(service => service.GetJournalAsync())
            .ReturnsAsync([]);
        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);

        vm.ClearHistoryCommand.CanExecute(null).Should().BeFalse();
        vm.RevertSelectedCommand.CanExecute(null).Should().BeFalse();
        vm.CanClearHistory.Should().BeFalse();
        vm.CanExportHistory.Should().BeFalse();

        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.ClearHistoryCommand.CanExecute(null).Should().BeFalse();
        vm.RevertSelectedCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task RevealEntry_Failure_ReportsActionableStatus()
    {
        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            revealEntry: _ => Task.FromResult(false));
        var entry = new App.ViewModels.HistoryEntryViewModel(CreateEntry(DateTimeOffset.UtcNow, "sample"));

        await vm.RevealEntryCommand.ExecuteAsync(entry);

        vm.StatusMessage.Should().Be("Reveal error: Windows could not reveal sample.mkv.");
    }

    [Fact]
    public void HistoryEntry_FormatsFileNamesDirectoryTooltipAndMediaType()
    {
        var entry = new UndoEntry(
            @"C:\Media\Incoming\Old E2.mkv",
            @"C:\Media\Renamed\New E2.mkv",
            DateTimeOffset.UtcNow,
            MediaType.TvSeries);

        var viewModel = new App.ViewModels.HistoryEntryViewModel(entry);

        viewModel.OriginalFileName.Should().Be("Old E2.mkv");
        viewModel.NewFileName.Should().Be("New E2.mkv");
        viewModel.Directory.Should().Be(@"C:\Media\");
        viewModel.DirectoryLabel.Should().Be(@"C:\Media\");
        viewModel.MediaType.Should().Be("TV series");
        viewModel.FullPathTooltip.Should().Be(
            $"{entry.OriginalPath}{Environment.NewLine}→{Environment.NewLine}{entry.NewPath}");
    }

    [Fact]
    public void FormatHistorySummary_UsesSingularAndPluralLabels()
    {
        App.ViewModels.HistoryViewModel.FormatHistorySummary(1, 1)
            .Should().Be("1 session, 1 total operation");
        App.ViewModels.HistoryViewModel.FormatHistorySummary(2, 3)
            .Should().Be("2 sessions, 3 total operations");
    }

    [Fact]
    public void FormatUndoSummary_UsesSingularAndPluralLabels()
    {
        var entry = CreateEntry(DateTimeOffset.UtcNow);
        var success = new UndoEntryResult(entry.EntryId, entry.OriginalPath, entry.NewPath, true, "Restored.");
        var failure = new UndoEntryResult(entry.EntryId, entry.OriginalPath, entry.NewPath, false, "Changed.");

        App.ViewModels.HistoryViewModel.FormatUndoSummary(new UndoSessionResult([success]))
            .Should().Be("Reverted 1 operation.");
        App.ViewModels.HistoryViewModel.FormatUndoSummary(new UndoSessionResult([success, failure]))
            .Should().Be("Reverted 1 operation; 1 not undone.");
    }

    [Fact]
    public async Task LoadHistory_AfterHistoryIsCleared_ClearsFilteredSessionsAndSelection()
    {
        var calls = 0;
        var entry = CreateEntry(DateTimeOffset.UtcNow, sessionId: Guid.NewGuid());
        _undoServiceMock.Setup(service => service.GetJournalAsync())
            .ReturnsAsync(() => calls++ == 0 ? [entry] : []);
        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SearchText = "file";

        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.Sessions.Should().BeEmpty();
        vm.FilteredSessions.Should().BeEmpty();
        vm.SelectedSession.Should().BeNull();
        vm.HasNoSearchResults.Should().BeFalse();
        vm.CanRevertSelected.Should().BeFalse();
    }

    [Fact]
    public void IUndoService_ClearHistory_ExposesRecordsOnlyOperation()
    {
        typeof(IUndoService).GetMethod(nameof(IUndoService.ClearAsync))
            .Should().NotBeNull();
    }
}
