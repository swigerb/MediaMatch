using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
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
            .Setup(s => s.GetJournalAsync(includeUndone: true))
            .ReturnsAsync(entries);

        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            confirmRevertSession: (_, _) => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.Sessions.Should().HaveCount(2);
        vm.Sessions[0].SessionId.Should().Be(recentSession);
        vm.Sessions[0].FileCount.Should().Be(3);
        vm.Sessions[0].AccessibleName.Should().Contain(vm.Sessions[0].FormattedTimestamp)
            .And.Contain("Moved: 3 files");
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
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true)).ReturnsAsync(entries);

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
            .Setup(s => s.GetJournalAsync(includeUndone: true))
            .ReturnsAsync(new List<UndoEntry>());

        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.Sessions.Should().BeEmpty();
        vm.IsEmpty.Should().BeTrue();
        vm.HasHistory.Should().BeFalse();
        vm.StatusMessage.Should().Contain("No rename history");
    }

    [Fact]
    public async Task LoadHistory_UnappliedEntries_AreNotOfferedForEitherRevert()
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
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true)).ReturnsAsync([failed, recoverable]);
        var vm = new HistoryViewModel(_undoServiceMock.Object,
            confirmRevertSession: (_, _) => Task.FromResult(true),
            confirmRevertCheckedFiles: (_, _) => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.SelectedSession!.SessionId.Should().Be(failed.SessionId);
        vm.SelectedSessionEntries[0].IsChecked = true;
        vm.StatusMessage.Should().Be("This session has no files to revert.");
        vm.RevertSelectedCommand.CanExecute(null).Should().BeFalse();
        vm.RevertCheckedFilesCommand.CanExecute(null).Should().BeFalse();
        await vm.RevertSelectedCommand.ExecuteAsync(null);
        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);
        _undoServiceMock.Verify(service => service.UndoSessionAsync(It.IsAny<Guid>(),
            It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
        vm.IsRevertResultOpen.Should().BeFalse();

        vm.SelectedSession = vm.Sessions.Last();
        vm.RevertSelectedCommand.CanExecute(null).Should().BeTrue();
        vm.StatusMessage.Should().Be("2 sessions, 2 total operations");
    }

    [Fact]
    public async Task RevertCheckedFiles_AuditWriteDenied_PreservesSuccessfulResultAndReportsLogFailure()
    {
        var sessionId = Guid.NewGuid();
        var entry = CreateEntry(DateTimeOffset.UtcNow, "checked", sessionId);
        _undoServiceMock.SetupSequence(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([entry])
            .ReturnsAsync([]);
        _undoServiceMock.Setup(service => service.UndoSessionAsync(sessionId,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Single() == entry.EntryId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult(
                [new UndoEntryResult(entry.EntryId, entry.OriginalPath, entry.NewPath, true, "Restored.")]));
        var audit = new Mock<IRenameAuditLog>();
        audit.Setup(log => log.AppendAsync(It.IsAny<RenameAuditRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnauthorizedAccessException());
        var vm = new HistoryViewModel(_undoServiceMock.Object,
            confirmRevertCheckedFiles: (_, _) => Task.FromResult(true), auditLog: audit.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SelectedSessionEntries.Single().IsChecked = true;

        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);

        audit.Verify(log => log.AppendAsync(It.Is<RenameAuditRecord>(record =>
            record.BatchId == sessionId && record.Host == "gui" && record.Event == "undo" &&
            record.Items.Count == 1 && record.ExitCode == 0), It.IsAny<CancellationToken>()), Times.Once);
        vm.LastRevertSucceeded.Should().BeTrue();
        vm.RevertResultSeverity.Should().Be(InfoBarSeverity.Warning);
        vm.LastUndoSummary.Should().Contain("Reverted 1 file").And.Contain("audit log");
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
            .SetupSequence(s => s.GetJournalAsync(includeUndone: true))
            .ReturnsAsync(entries)
            .ReturnsAsync([entries[0], entries[2]]);
        _undoServiceMock
            .Setup(s => s.UndoSessionAsync(
                sessionId,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 2),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(results);

        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            confirmRevertSession: (_, confirmedEntries) =>
            {
                confirmedEntries.Select(entry => entry.EntryId).Should()
                    .BeEquivalentTo(entries.Skip(1).Select(entry => entry.EntryId));
                confirmedEntries.Select(entry => entry.OriginalPath).Should()
                    .BeEquivalentTo(entries.Skip(1).Select(entry => entry.OriginalPath));
                confirmedEntries.Select(entry => entry.NewPath).Should()
                    .BeEquivalentTo(entries.Skip(1).Select(entry => entry.NewPath));
                return Task.FromResult(true);
            });
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SelectedSession = vm.Sessions.Single(session => session.SessionId == sessionId);
        vm.SelectedSessionEntries
            .Single(entry => entry.EntryId == entries[1].EntryId)
            .IsChecked = true;
        await vm.RevertSelectedCommand.ExecuteAsync(null);

        _undoServiceMock.Verify(
            s => s.UndoSessionAsync(
                sessionId,
                It.Is<IReadOnlyCollection<Guid>>(ids =>
                    ids.Count == 2 &&
                    ids.Contains(entries[1].EntryId) &&
                    ids.Contains(entries[2].EntryId)),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _undoServiceMock.Verify(
            s => s.UndoAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
        vm.LastUndoResults.Should().HaveCount(2);
        vm.LastUndoResults[1].Should().Contain("Not undone — Destination changed after copy.");
        vm.LastUndoSummary.Should().Be("Reverted 1 file; 1 not undone.");
        vm.RevertResultMessage.Should().Contain("1 not undone");
        vm.StatusMessage.Should().NotContain("1 not undone");
        vm.LastRevertSucceeded.Should().BeFalse();
        vm.RevertResultTitle.Should().Be("Revert incomplete");
        vm.RevertResultSeverity.Should().Be(InfoBarSeverity.Error);
        vm.SelectedSession!.SessionId.Should().Be(sessionId);
        vm.SelectedSession.Entries.Should().Equal(entries[2]);
        vm.SelectedSessionEntries.Should().ContainSingle().Which.IsChecked.Should().BeFalse();
        vm.Sessions.Single(session => session.SessionId == newerSessionId).Entries.Should().Equal(entries[0]);
    }

    [Theory]
    [InlineData("filter")]
    [InlineData("selection")]
    [InlineData("reload")]
    [InlineData("clear")]
    [InlineData("no-op")]
    public async Task History_AfterSuccessfulRevert_DiscardsPreviousResult(string transition)
    {
        var first = CreateEntry(DateTimeOffset.UnixEpoch, "match-first", Guid.NewGuid());
        var next = CreateEntry(first.Timestamp.AddMinutes(-1), "match-next", Guid.NewGuid());
        var last = CreateEntry(first.Timestamp.AddMinutes(-2), "match-last", Guid.NewGuid());
        var added = CreateEntry(first.Timestamp.AddMinutes(1), "match-new", Guid.NewGuid());
        _undoServiceMock.SetupSequence(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([first, next, last])
            .ReturnsAsync([next, last])
            .ReturnsAsync(transition == "reload" ? [added, next, last] : []);
        _undoServiceMock.Setup(service => service.UndoSessionAsync(first.SessionId,
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult([new(first.EntryId, first.OriginalPath, first.NewPath, true, "Restored.")]));
        _undoServiceMock.Setup(service => service.UndoSessionAsync(next.SessionId,
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult([]));
        var vm = new HistoryViewModel(_undoServiceMock.Object, () => Task.FromResult(true),
            confirmRevertSession: (_, _) => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SearchText = "match";
        await vm.RevertSelectedCommand.ExecuteAsync(null);
        vm.LastRevertSucceeded.Should().BeTrue();
        vm.SelectedSession!.SessionId.Should().Be(next.SessionId);

        switch (transition)
        {
            case "filter":
                vm.SearchText = "match-next";
                vm.SelectedSession!.SessionId.Should().Be(next.SessionId);
                break;
            case "selection":
                vm.SelectedSession = vm.FilteredSessions.Last();
                vm.SelectedSession.SessionId.Should().Be(last.SessionId);
                break;
            case "reload":
                await vm.LoadHistoryCommand.ExecuteAsync(null);
                vm.FilteredSessions.Select(s => s.SessionId).Should().Equal(added.SessionId, next.SessionId, last.SessionId);
                vm.SelectedSession!.SessionId.Should().Be(next.SessionId);
                vm.SearchText.Should().Be("match");
                break;
            case "clear":
                await vm.ClearHistoryCommand.ExecuteAsync(null);
                vm.Sessions.Should().BeEmpty();
                vm.StatusMessage.Should().Be("History cleared.");
                break;
            case "no-op":
                await vm.RevertSelectedCommand.ExecuteAsync(null);
                vm.IsEmpty.Should().BeTrue();
                vm.SelectedSession.Should().BeNull();
                vm.SearchText.Should().Be("match");
                vm.RevertResultMessage.Should().Contain("No files were reverted.");
                vm.StatusMessage.Should().NotContain("reverted");
                break;
        }

        vm.LastRevertSucceeded.Should().BeFalse();
        vm.LastUndoResults.Should().BeEmpty();
        vm.HasUndoResults.Should().BeFalse();
        vm.IsRevertResultOpen.Should().Be(transition == "no-op");
        vm.RevertResultSeverity.Should().Be(transition == "no-op" ? InfoBarSeverity.Warning : InfoBarSeverity.Informational);
        vm.LastUndoSummary.Should().Be(transition == "no-op" ? "No files were reverted." : "");
        vm.RevertResultMessage.Should().NotContain("match-first");
        vm.RevertResultTitle.Should().NotBe("Revert complete");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Revert_ConfirmationScopeChanged_RejectsStaleSelection(bool checkedOnly)
    {
        var first = CreateEntry(DateTimeOffset.UnixEpoch, "first", Guid.NewGuid());
        var second = CreateEntry(first.Timestamp, "second", first.SessionId);
        var other = CreateEntry(first.Timestamp.AddMinutes(-1), "other", Guid.NewGuid());
        var previous = CreateEntry(first.Timestamp.AddMinutes(1), "previous", Guid.NewGuid());
        _undoServiceMock.SetupSequence(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([previous, first, second, other])
            .ReturnsAsync([first, second, other]);
        _undoServiceMock.Setup(service => service.UndoSessionAsync(previous.SessionId,
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult([new(previous.EntryId, previous.OriginalPath, previous.NewPath, true, "Restored.")]));
        var confirm = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new HistoryViewModel(_undoServiceMock.Object,
            confirmRevertSession: (session, _) => session.SessionId == previous.SessionId ? Task.FromResult(true) : confirm.Task,
            confirmRevertCheckedFiles: (_, _) => confirm.Task);
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        await vm.RevertSelectedCommand.ExecuteAsync(null);
        vm.LastRevertSucceeded.Should().BeTrue();
        vm.SelectedSessionEntries[0].IsChecked = true;
        var command = checkedOnly ? vm.RevertCheckedFilesCommand : vm.RevertSelectedCommand;
        var attempt = command.ExecuteAsync(null);
        if (checkedOnly)
        {
            vm.SelectedSessionEntries[0].IsChecked = false;
            vm.SelectedSessionEntries[1].IsChecked = true;
        }
        else
        {
            vm.SelectedSession = vm.Sessions.Last();
        }
        confirm.SetResult(true);
        await attempt;

        _undoServiceMock.Verify(service => service.UndoSessionAsync(It.Is<Guid>(id => id != previous.SessionId),
            It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
        vm.IsRevertResultOpen.Should().BeFalse();
        vm.LastRevertSucceeded.Should().BeFalse();
        vm.LastUndoResults.Should().BeEmpty();
        command.CanExecute(null).Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Revert_IncompleteEntryResults_DoNotClaimTheSelectionWasReverted(bool mismatchedId)
    {
        var first = CreateEntry(DateTimeOffset.UnixEpoch, "first", Guid.NewGuid());
        var second = CreateEntry(first.Timestamp, "second", first.SessionId);
        var results = new List<UndoEntryResult> { new(first.EntryId, first.OriginalPath, first.NewPath, true, "Restored.") };
        if (mismatchedId)
            results.Add(new(Guid.NewGuid(), second.OriginalPath, second.NewPath, true, "Restored."));
        _undoServiceMock.SetupSequence(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([first, second])
            .ReturnsAsync([second]);
        _undoServiceMock.Setup(service => service.UndoSessionAsync(first.SessionId,
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult(results));
        var vm = new HistoryViewModel(_undoServiceMock.Object, confirmRevertSession: (_, _) => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        await vm.RevertSelectedCommand.ExecuteAsync(null);

        vm.LastRevertSucceeded.Should().BeFalse();
        vm.RevertResultTitle.Should().Be("Revert incomplete");
        vm.RevertResultSeverity.Should().Be(InfoBarSeverity.Warning);
        vm.RevertResultMessage.Should().Contain("verify the remaining files");
        vm.SelectedSessionEntries.Should().ContainSingle().Which.EntryId.Should().Be(second.EntryId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Revert_CompetingCommands_AreBlockedFromConfirmationThroughPublication(bool checkedOnly)
    {
        var first = CreateEntry(DateTimeOffset.UnixEpoch, "first", Guid.NewGuid());
        var second = CreateEntry(first.Timestamp.AddMinutes(-1), "second", Guid.NewGuid());
        var confirm = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var undo = new TaskCompletionSource<UndoSessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reload = new TaskCompletionSource<IReadOnlyList<UndoEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredUndo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredReload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _undoServiceMock.SetupSequence(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([first, second])
            .Returns(() =>
            {
                enteredReload.TrySetResult();
                return reload.Task;
            });
        _undoServiceMock.Setup(service => service.UndoSessionAsync(first.SessionId,
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                enteredUndo.TrySetResult();
                return undo.Task;
            });
        var confirmations = 0;
        Task<bool> Confirm()
        {
            confirmations++;
            return confirm.Task;
        }
        var vm = new HistoryViewModel(_undoServiceMock.Object, Confirm, (_, _) => Confirm(),
            confirmRevertCheckedFiles: (_, _) => Confirm());
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        foreach (var session in vm.Sessions)
            session.DisplayEntries.Single().IsChecked = true;
        var clearEnabled = vm.ClearHistoryCommand.CanExecute(null);
        vm.ClearHistoryCommand.CanExecuteChanged += (_, _) => clearEnabled = vm.ClearHistoryCommand.CanExecute(null);
        var publication = new List<(bool Clear, bool Full, bool Checked)>();
        (bool, bool, bool) Availability() => (vm.ClearHistoryCommand.CanExecute(null),
            vm.RevertSelectedCommand.CanExecute(null), vm.RevertCheckedFilesCommand.CanExecute(null));
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.IsRevertResultOpen) && vm.IsRevertResultOpen)
                publication.Add(Availability());
        };

        void AssertExclusive()
        {
            Availability().Should().Be((false, false, false));
            clearEnabled.Should().BeFalse();
            vm.IsRevertResultOpen.Should().BeFalse();
            vm.LastRevertSucceeded.Should().BeFalse();
            // ExecuteAsync can bypass CanExecute, including on the running command itself.
            vm.ClearHistoryCommand.ExecuteAsync(null).IsCompletedSuccessfully.Should().BeTrue();
            vm.RevertSelectedCommand.ExecuteAsync(null).IsCompletedSuccessfully.Should().BeTrue();
            vm.RevertCheckedFilesCommand.ExecuteAsync(null).IsCompletedSuccessfully.Should().BeTrue();
            confirmations.Should().Be(1);
        }

        var command = checkedOnly ? vm.RevertCheckedFilesCommand : vm.RevertSelectedCommand;
        var attempt = command.ExecuteAsync(null);
        AssertExclusive();
        confirm.SetResult(true);
        await enteredUndo.Task.WaitAsync(TimeSpan.FromSeconds(60));
        AssertExclusive();
        undo.SetResult(new UndoSessionResult([new(first.EntryId, first.OriginalPath, first.NewPath, true, "Restored.")]));
        await enteredReload.Task.WaitAsync(TimeSpan.FromSeconds(60));
        AssertExclusive();
        reload.SetResult([second]);
        await attempt;

        publication.Should().Equal((false, false, false));
        Availability().Should().Be((true, true, true));
        clearEnabled.Should().BeTrue();
        vm.LastRevertSucceeded.Should().BeTrue();
        vm.SelectedSession!.SessionId.Should().Be(second.SessionId);
        vm.CheckedEntryCount.Should().Be(1);
        await vm.ClearHistoryCommand.ExecuteAsync(null);
        _undoServiceMock.Verify(service => service.ClearAsync(It.IsAny<CancellationToken>()), Times.Once);
        vm.IsRevertResultOpen.Should().BeFalse();
        vm.LastRevertSucceeded.Should().BeFalse();
        vm.Sessions.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, @"Restored C:\private\file.mkv.", "Undo completed.")]
    [InlineData(false, @"Undo failed. Temporary path retained: C:\private\temp.mkv", "A temporary file was kept.")]
    [InlineData(false, "Unexpected diagnostic with private metadata.", "Check the diagnostic log")]
    public async Task Revert_ReloadTimeout_PreservesOutcomeWithoutClaimingSuccessOrExposingDiagnostics(
        bool reverted, string diagnostic, string guidance)
    {
        var entry = CreateEntry(DateTimeOffset.UnixEpoch, "match", Guid.NewGuid());
        var timeout = new TimeoutException(@"Timed out waiting for 'C:\private\undo.json.lock'.");
        _undoServiceMock.SetupSequence(service => service.GetJournalAsync(includeUndone: true)).ReturnsAsync([entry]).ThrowsAsync(timeout);
        _undoServiceMock.Setup(service => service.UndoSessionAsync(entry.SessionId,
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult([new(entry.EntryId, entry.OriginalPath, entry.NewPath, reverted, diagnostic)]));
        var logger = new Mock<ILogger<HistoryViewModel>>();
        var vm = new HistoryViewModel(_undoServiceMock.Object,
            confirmRevertSession: (_, _) => Task.FromResult(true), logger: logger.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SearchText = "match";

        await vm.RevertSelectedCommand.ExecuteAsync(null);

        vm.LastRevertSucceeded.Should().BeFalse();
        vm.IsRevertResultOpen.Should().BeTrue();
        vm.RevertResultSeverity.Should().Be(reverted ? InfoBarSeverity.Warning : InfoBarSeverity.Error);
        vm.RevertResultTitle.Should().NotBe("Revert complete");
        vm.LastUndoSummary.Should().Contain(reverted ? "Reverted 1 file. History may be out of date." : "1 not undone.");
        vm.LastUndoResults.Should().ContainSingle().Which.Should().Contain(guidance).And.NotContain("private");
        vm.RevertResultMessage.Should().Contain(vm.LastUndoSummary).And.Contain("History may be out of date.")
            .And.Contain("Reopen History").And.NotContain("private");
        vm.StatusMessage.Should().Be("History is busy. Wait a moment, then reopen History.");
        vm.CanRevertSelected.Should().BeFalse("a stale selection may include files already reverted");
        vm.CanRevertCheckedFiles.Should().BeFalse();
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
            .Setup(s => s.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([entry]);

        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        await vm.RevertSelectedCommand.ExecuteAsync(null);

        _undoServiceMock.Verify(
            s => s.UndoSessionAsync(
                It.IsAny<Guid>(),
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        vm.HasLegacySelection.Should().BeTrue();
        vm.LegacySelectionMessage.Should().Contain("missing or ambiguous");
    }

    [Fact]
    public async Task RevertSelected_Cancelled_DoesNotUndo()
    {
        var sessionId = Guid.NewGuid();
        var entries = new List<UndoEntry>
        {
            CreateEntry(DateTimeOffset.UtcNow, "checked", sessionId),
            CreateEntry(DateTimeOffset.UtcNow.AddSeconds(-1), "unchecked", sessionId)
        };
        _undoServiceMock
            .Setup(s => s.GetJournalAsync(includeUndone: true))
            .ReturnsAsync(entries);
        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            confirmRevertSession: (_, confirmedEntries) =>
            {
                confirmedEntries.Select(entry => entry.EntryId).Should()
                    .BeEquivalentTo(entries.Select(entry => entry.EntryId));
                confirmedEntries.Select(entry => entry.OriginalPath).Should()
                    .BeEquivalentTo(entries.Select(entry => entry.OriginalPath));
                confirmedEntries.Select(entry => entry.NewPath).Should()
                    .BeEquivalentTo(entries.Select(entry => entry.NewPath));
                return Task.FromResult(false);
            });
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SelectedSessionEntries[0].IsChecked = true;

        await vm.RevertSelectedCommand.ExecuteAsync(null);

        _undoServiceMock.Verify(
            s => s.UndoSessionAsync(
                It.IsAny<Guid>(),
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        vm.SelectedSessionEntries[0].IsChecked.Should().BeTrue();
        vm.Sessions.Should().ContainSingle();
    }

    [Fact]
    public async Task ClearHistory_Confirmed_ClearsRecordsOnly()
    {
        var entry = CreateEntry(DateTimeOffset.UtcNow, sessionId: Guid.NewGuid());
        _undoServiceMock
            .Setup(s => s.GetJournalAsync(includeUndone: true))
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
        var entry = CreateEntry(DateTimeOffset.UnixEpoch, sessionId: Guid.NewGuid());
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true)).ReturnsAsync([entry]);
        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            () => Task.FromResult(false));
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        await vm.ClearHistoryCommand.ExecuteAsync(null);

        _undoServiceMock.Verify(
            s => s.ClearAsync(It.IsAny<CancellationToken>()),
            Times.Never);
        vm.SelectedSession!.SessionId.Should().Be(entry.SessionId);
    }

    [Fact]
    public async Task ClearHistory_WhilePending_BlocksBothRevertsAndReenablesThemAfterFailure()
    {
        var entry = CreateEntry(DateTimeOffset.UnixEpoch, sessionId: Guid.NewGuid());
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clear = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredClear = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true)).ReturnsAsync([entry]);
        _undoServiceMock.Setup(service => service.ClearAsync(It.IsAny<CancellationToken>())).Returns(() =>
        {
            enteredClear.TrySetResult();
            return clear.Task;
        });
        var logger = new Mock<ILogger<HistoryViewModel>>();
        var vm = new HistoryViewModel(_undoServiceMock.Object, () => confirmation.Task,
            (_, _) => Task.FromResult(true), confirmRevertCheckedFiles: (_, _) => Task.FromResult(true),
            logger: logger.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SelectedSessionEntries[0].IsChecked = true;
        var states = new List<(bool, bool)>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.CanRevertSelected))
                states.Add((vm.CanRevertSelected, vm.CanRevertCheckedFiles));
        };

        var clearing = vm.ClearHistoryCommand.ExecuteAsync(null);
        vm.RevertSelectedCommand.CanExecute(null).Should().BeFalse();
        vm.RevertCheckedFilesCommand.CanExecute(null).Should().BeFalse();
        await vm.RevertSelectedCommand.ExecuteAsync(null);
        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);
        confirmation.SetResult(true);
        await enteredClear.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await vm.RevertSelectedCommand.ExecuteAsync(null);
        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);
        var failure = new IOException(@"C:\private\undo.json is read-only");
        clear.SetException(failure);
        await clearing;

        _undoServiceMock.Verify(service => service.UndoSessionAsync(It.IsAny<Guid>(),
            It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
        states.Should().Equal((false, false), (true, true));
        vm.RevertSelectedCommand.CanExecute(null).Should().BeTrue();
        vm.RevertCheckedFilesCommand.CanExecute(null).Should().BeTrue();
        vm.SelectedSession!.SessionId.Should().Be(entry.SessionId);
        vm.StatusMessage.Should().Be("Clear error: Reopen History and try again.");
        vm.IsRevertResultOpen.Should().BeFalse();
        logger.Invocations.Should().ContainSingle(call => call.Arguments.Contains(failure));
    }

    [Fact]
    public async Task ClearHistory_ServiceThrows_PreservesSessionsAndReportsError()
    {
        var entry = CreateEntry(DateTimeOffset.UtcNow, sessionId: Guid.NewGuid());
        _undoServiceMock
            .Setup(s => s.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([entry]);
        _undoServiceMock
            .Setup(s => s.ClearAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("journal is read-only"));
        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            () => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        await vm.ClearHistoryCommand.ExecuteAsync(null);

        vm.Sessions.Should().ContainSingle();
        vm.HasHistory.Should().BeTrue();
        vm.StatusMessage.Should().Contain("Clear error");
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
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true)).ReturnsAsync(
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
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true))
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
    public async Task RevertCheckedFiles_UsesStableIdsIndependentOfDisplaySort()
    {
        var sessionId = Guid.NewGuid();
        var first = CreateEntry(
            DateTimeOffset.UtcNow,
            "Episode E10",
            sessionId);
        var second = CreateEntry(
            DateTimeOffset.UtcNow.AddSeconds(-1),
            "Episode E2",
            sessionId);
        var journal = new List<UndoEntry> { first, second };
        var confirmed = new List<HistoryEntryViewModel>();
        var requestedIds = Array.Empty<Guid>();
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync(() => journal.ToList());
        _undoServiceMock.Setup(service => service.UndoSessionAsync(
                sessionId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                Guid _,
                IReadOnlyCollection<Guid> ids,
                CancellationToken _) =>
            {
                requestedIds = ids.ToArray();
                journal.RemoveAll(entry => ids.Contains(entry.EntryId));
                return new UndoSessionResult(
                [
                    new UndoEntryResult(
                        first.EntryId,
                        first.OriginalPath,
                        first.NewPath,
                        true,
                        "Restored original.")
                ]);
            });
        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            confirmRevertCheckedFiles: (session, entries) =>
            {
                session.SessionId.Should().Be(sessionId);
                confirmed.AddRange(entries);
                entries.Select(entry => entry.EntryId).Should().Equal(first.EntryId);
                entries.Select(entry => entry.OriginalPath).Should().Equal(first.OriginalPath);
                entries.Select(entry => entry.NewPath).Should().Equal(first.NewPath);
                return Task.FromResult(true);
            });
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        var checkedEntry = vm.SelectedSessionEntries
            .Single(entry => entry.EntryId == first.EntryId);
        checkedEntry.IsChecked = true;

        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);

        confirmed.Should().ContainSingle().Which.EntryId.Should().Be(first.EntryId);
        requestedIds.Should().Equal(first.EntryId);
        journal.Should().ContainSingle().Which.EntryId.Should().Be(second.EntryId);
        vm.SelectedSessionEntries.Should().ContainSingle()
            .Which.EntryId.Should().Be(second.EntryId);
    }

    [Fact]
    public async Task CheckedRevert_ReloadDropsNonRevertibleCheckAndPreservesValidCheck()
    {
        var sessionId = Guid.NewGuid();
        var failedEntry = CreateEntry(
            DateTimeOffset.UtcNow,
            "failed",
            sessionId);
        var validEntry = CreateEntry(
            DateTimeOffset.UtcNow.AddSeconds(-1),
            "valid",
            sessionId);
        var journal = new List<UndoEntry> { failedEntry, validEntry };
        var requestedSelections = new List<IReadOnlyCollection<Guid>>();
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync(() => journal.ToList());
        _undoServiceMock.Setup(service => service.UndoSessionAsync(
                sessionId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                Guid _,
                IReadOnlyCollection<Guid> entryIds,
                CancellationToken _) =>
            {
                requestedSelections.Add(entryIds.ToArray());
                failedEntry = failedEntry with
                {
                    State = UndoEntryState.Failed,
                    StateReason = "same file refusal"
                };
                journal = [failedEntry, validEntry];
                return new UndoSessionResult(
                [
                    new UndoEntryResult(
                        failedEntry.EntryId,
                        failedEntry.OriginalPath,
                        failedEntry.NewPath,
                        false,
                        "same file refusal")
                ]);
            });
        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            confirmRevertCheckedFiles: (_, _) => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        foreach (var entry in vm.SelectedSessionEntries)
            entry.IsChecked = true;

        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);

        vm.SelectedSessionEntries.Single(entry => entry.EntryId == failedEntry.EntryId)
            .IsChecked.Should().BeFalse();
        vm.SelectedSessionEntries.Single(entry => entry.EntryId == validEntry.EntryId)
            .IsChecked.Should().BeTrue();
        vm.CheckedEntryCount.Should().Be(1);
        vm.RevertCheckedFilesCommand.CanExecute(null).Should().BeTrue();

        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);

        requestedSelections.Should().HaveCount(2);
        requestedSelections[0].Should().BeEquivalentTo(
            [failedEntry.EntryId, validEntry.EntryId]);
        requestedSelections[1].Should().Equal(validEntry.EntryId);
    }

    [Fact]
    public async Task RevertCheckedFiles_NoSelection_IsDisabledAndDoesNotUndo()
    {
        var entry = CreateEntry(
            DateTimeOffset.UtcNow,
            sessionId: Guid.NewGuid());
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([entry]);
        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.CheckedEntryCount.Should().Be(0);
        vm.RevertCheckedFilesLabel.Should().Be("Revert Checked Files (0)");
        vm.RevertCheckedFilesCommand.CanExecute(null).Should().BeFalse();

        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);
        _undoServiceMock.Verify(
            service => service.UndoSessionAsync(
                It.IsAny<Guid>(),
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task FilterAndReload_PreserveCheckedFilesByStableIdentity()
    {
        var sessionId = Guid.NewGuid();
        var first = CreateEntry(DateTimeOffset.UtcNow, "needle", sessionId);
        var second = CreateEntry(DateTimeOffset.UtcNow.AddSeconds(-1), "other", sessionId);
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([first, second]);
        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SelectedSessionEntries
            .Single(entry => entry.EntryId == second.EntryId)
            .IsChecked = true;

        vm.SearchText = "needle";
        vm.FilteredSessions.Should().ContainSingle();
        vm.CheckedEntryCount.Should().Be(1);

        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.SelectedSessionEntries
            .Single(entry => entry.EntryId == second.EntryId)
            .IsChecked.Should().BeTrue();
        vm.CheckedEntryCount.Should().Be(1);
    }

    [Fact]
    public async Task FilterChange_ClearsStaleRevertResult()
    {
        var sessionId = Guid.NewGuid();
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([CreateEntry(
                DateTimeOffset.UtcNow,
                "needle",
                sessionId)]);
        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.IsRevertResultOpen = true;
        vm.RevertResultTitle = "Revert complete";

        vm.SearchText = "needle";

        vm.IsRevertResultOpen.Should().BeFalse();
        vm.RevertResultTitle.Should().BeEmpty();
        vm.FilteredSessions.Should().ContainSingle();
    }

    [Fact]
    public async Task CheckedRevert_Cancelled_PreservesChecksAndJournal()
    {
        var sessionId = Guid.NewGuid();
        var checkedEntry = CreateEntry(
            DateTimeOffset.UtcNow,
            "checked",
            sessionId);
        var uncheckedEntry = CreateEntry(
            DateTimeOffset.UtcNow.AddSeconds(-1),
            "unchecked",
            sessionId);
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([checkedEntry, uncheckedEntry]);
        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            confirmRevertCheckedFiles: (_, entries) =>
            {
                entries.Select(entry => entry.EntryId).Should().Equal(checkedEntry.EntryId);
                entries.Select(entry => entry.OriginalPath)
                    .Should().Equal(checkedEntry.OriginalPath);
                entries.Select(entry => entry.NewPath).Should().Equal(checkedEntry.NewPath);
                return Task.FromResult(false);
            });
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SelectedSessionEntries
            .Single(entry => entry.EntryId == checkedEntry.EntryId)
            .IsChecked = true;

        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);

        _undoServiceMock.Verify(
            service => service.UndoSessionAsync(
                It.IsAny<Guid>(),
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        vm.SelectedSessionEntries
            .Single(entry => entry.EntryId == checkedEntry.EntryId)
            .IsChecked.Should().BeTrue();
        vm.SelectedSessionEntries
            .Single(entry => entry.EntryId == uncheckedEntry.EntryId)
            .IsChecked.Should().BeFalse();
        vm.Sessions.Should().ContainSingle().Which.DisplayEntries.Should().HaveCount(2);
    }

    [Fact]
    public async Task CheckedRevert_PartialFailureAndReloadTimeout_KeepPathsOutOfResultAndStatus()
    {
        var sessionId = Guid.NewGuid();
        var entry = CreateEntry(DateTimeOffset.UtcNow, sessionId: sessionId);
        _undoServiceMock.SetupSequence(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([entry])
            .ThrowsAsync(new TimeoutException("Timed out waiting for undo journal lock '/private/undo.json.lock'."));
        _undoServiceMock.Setup(service => service.UndoSessionAsync(
                sessionId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult(
            [
                new UndoEntryResult(entry.EntryId, entry.OriginalPath, entry.NewPath,
                    false, @"Undo failed: Access denied to 'C:\private\file.mkv'.")
            ]));
        var vm = new HistoryViewModel(
            _undoServiceMock.Object,
            confirmRevertCheckedFiles: (_, _) => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SelectedSessionEntries[0].IsChecked = true;

        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);

        vm.RevertResultTitle.Should().Be("Revert incomplete");
        vm.RevertResultMessage.Should().Contain("1 not undone").And.NotContain("private");
        vm.LastUndoResults.Should().ContainSingle().Which.Should().Contain("Not undone").And.NotContain("private");
        vm.StatusMessage.Should().Contain("reopen History").And.NotContain("private").And.NotContain("undo.json.lock");
    }

    [Fact]
    public async Task CheckedRevert_StaleSelection_ReportsErrorWithoutClearingHistory()
    {
        var sessionId = Guid.NewGuid();
        var entry = CreateEntry(DateTimeOffset.UtcNow, sessionId: sessionId);
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([entry]);
        _undoServiceMock.Setup(service => service.UndoSessionAsync(
                sessionId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(
                "selected entry is missing or stale; no files were reverted."));
        var vm = new App.ViewModels.HistoryViewModel(
            _undoServiceMock.Object,
            confirmRevertCheckedFiles: (_, _) => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SelectedSessionEntries[0].IsChecked = true;

        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);

        vm.Sessions.Should().ContainSingle();
        vm.SelectedSessionEntries.Should().ContainSingle();
        vm.IsRevertResultOpen.Should().BeTrue();
        vm.RevertResultSeverity.Should().Be(
            Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error);
        vm.RevertResultMessage.Should().Contain("no files were reverted");
    }

    [Fact]
    public async Task SessionWithAmbiguousEntryIds_DisablesBothRevertScopes()
    {
        var sessionId = Guid.NewGuid();
        var duplicateId = Guid.NewGuid();
        var first = CreateEntry(DateTimeOffset.UtcNow, "first", sessionId)
            with { EntryId = duplicateId };
        var second = CreateEntry(DateTimeOffset.UtcNow.AddSeconds(-1), "second", sessionId)
            with { EntryId = duplicateId };
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([first, second]);
        var vm = new App.ViewModels.HistoryViewModel(_undoServiceMock.Object);

        await vm.LoadHistoryCommand.ExecuteAsync(null);

        vm.HasLegacySelection.Should().BeTrue();
        vm.LegacySelectionMessage.Should().Contain("missing or ambiguous");
        vm.RevertSelectedCommand.CanExecute(null).Should().BeFalse();
        vm.RevertCheckedFilesCommand.CanExecute(null).Should().BeFalse();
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
        viewModel.SelectionAutomationName.Should().Be("Revert New E2.mkv");
    }

    [Theory]
    [InlineData(RenameAction.Move, "incoming", "Renamed", "original filenames in place")]
    [InlineData(RenameAction.Move, "library", "Moved", "original folders")]
    [InlineData(RenameAction.Copy, "incoming", "Copied", "Deletes the copied files and leaves their originals unchanged")]
    [InlineData(RenameAction.Hardlink, "library", "Hardlinked", "only the new hard links")]
    [InlineData(RenameAction.Symlink, "library", "Symlinked", "only the new symbolic links")]
    [InlineData(RenameAction.Clone, "library", "Cloned", "Deletes the clones")]
    [InlineData(RenameAction.Reflink, "library", "Cloned", "Deletes the clones")]
    public void CompletedRowAndHistory_UseRecordedActionAndExplainItsInverse(
        RenameAction action, string folder, string label, string effect)
    {
        var original = Path.Combine("incoming", "old.mkv");
        var target = Path.Combine(folder, "new.mkv");
        var row = FileItemViewModel.FromPreview(
            new FileOrganizationResult(original, target, 1, MediaType.Movie, [], true, null),
            action: RenameAction.Test);
        row.MarkCompleted(target, action, moveSource: action == RenameAction.Move);
        var session = new HistorySessionViewModel(
            [new UndoEntry(original, target, DateTimeOffset.UnixEpoch, MediaType.Movie, Action: action)]);
        var file = session.DisplayEntries.Single();

        row.ReviewStatusLabel.Should().Be(label);
        row.AutomationName.Should().Contain(label);
        session.Summary.Should().Be($"{label}: 1 file");
        file.FileNamePair.Should().Be("old.mkv → new.mkv");
        file.FullPathTooltip.Should().Contain(original).And.Contain(target);
        file.AccessibleName.Should().Contain(label).And.Contain("Original: old.mkv").And.Contain("Target: new.mkv");
        HistoryViewModel.FormatRevertEffects(session.DisplayEntries).Should().Contain(effect).And.NotContain(original);
    }

    [Fact]
    public void MixedLegacySession_SummarizesEachActionAndLimitsEffectsToConfirmedFiles()
    {
        var copied = CreateEntry(DateTimeOffset.UnixEpoch, "a", action: RenameAction.Copy);
        var session = HistoryViewModel.GroupIntoSessions(
        [
            copied, copied with { EntryId = Guid.NewGuid(), DisplacedPath = "displaced" },
            CreateEntry(copied.Timestamp, "b")
        ]).Single();

        session.HasStableIdentities.Should().BeFalse();
        session.Summary.Should().Be("Copied: 2 files · Moved: 1 file");
        HistoryViewModel.FormatRevertEffects(session.DisplayEntries).Should()
            .Contain("Deletes the copied files", Exactly.Once()).And.Contain("original folders")
            .And.Contain("restores any files replaced");
        session.DisplayEntries.Last().IsChecked = true;
        HistoryViewModel.FormatRevertEffects(session.CheckedEntries).Should()
            .Contain("original folders").And.NotContain("copied").And.NotContain("replaced");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Revert_JournalWriteFailsAfterMutation_NeverLeavesTheStaleSelectionRevertible(bool reloadFails)
    {
        var sessionId = Guid.NewGuid();
        var entry = CreateEntry(DateTimeOffset.UtcNow, "copied", sessionId, action: RenameAction.Copy);
        var loads = _undoServiceMock.SetupSequence(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([entry]);
        if (reloadFails)
            loads.ThrowsAsync(new TimeoutException("Timed out waiting for undo journal lock."));
        else
            loads.ReturnsAsync([entry with { State = UndoEntryState.Undone }]);
        _undoServiceMock.Setup(service => service.UndoSessionAsync(
                sessionId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("The journal could not be saved."));
        var vm = new HistoryViewModel(_undoServiceMock.Object,
            confirmRevertSession: (_, _) => Task.FromResult(true),
            confirmRevertCheckedFiles: (_, _) => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SelectedSessionEntries.Single().IsChecked = true;

        await vm.RevertSelectedCommand.ExecuteAsync(null);

        vm.RevertSelectedCommand.CanExecute(null).Should().BeFalse();
        vm.RevertCheckedFilesCommand.CanExecute(null).Should().BeFalse();
        vm.RevertResultSeverity.Should().Be(InfoBarSeverity.Error);
        vm.RevertResultMessage.Should().Contain("permissions");
        if (reloadFails)
        {
            vm.RevertResultMessage.Should().Contain("History may be out of date");
            vm.StatusMessage.Should().Contain("History is busy");
        }
        else
        {
            vm.RevertResultMessage.Should().NotContain("out of date");
            vm.SelectedSession!.RevertStatus.Should().Be("Reverted");
            vm.SelectedSessionEntries.Single().IsReverted.Should().BeTrue();
            vm.CheckedEntryCount.Should().Be(0);
        }

        await vm.RevertSelectedCommand.ExecuteAsync(null);
        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);
        _undoServiceMock.Verify(service => service.UndoSessionAsync(sessionId,
            It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void MixedReplacementConfirmation_IdentifiesEachRestoredTargetVisiblyAndAccessibly()
    {
        var sessionId = Guid.NewGuid();
        var replacing = CreateEntry(DateTimeOffset.UnixEpoch, "Movie (2020)", sessionId, action: RenameAction.Copy) with
        {
            DisplacedPath = @"C:\renamed\.Movie (2020).mkv.displaced"
        };
        var plain = CreateEntry(DateTimeOffset.UnixEpoch, "Other (2021)", sessionId, action: RenameAction.Copy);
        var session = new HistorySessionViewModel([replacing, plain]);
        var replaced = session.DisplayEntries.Single(entry => entry.EntryId == replacing.EntryId);
        var unchanged = session.DisplayEntries.Single(entry => entry.EntryId == plain.EntryId);

        replaced.RestoresReplacement.Should().BeTrue();
        replaced.ReplacementNote.Should().Be("Also restores the earlier Movie (2020).mkv that this file replaced.");
        replaced.ConfirmationAccessibleName.Should().StartWith(replaced.AccessibleName)
            .And.EndWith(replaced.ReplacementNote);
        unchanged.RestoresReplacement.Should().BeFalse();
        unchanged.ReplacementNote.Should().BeEmpty();
        unchanged.ConfirmationAccessibleName.Should().Be(unchanged.AccessibleName);
        HistoryViewModel.FormatRevertEffects(session.DisplayEntries).Should()
            .Contain("Deletes the copied files", Exactly.Once()).And.Contain("restores any files replaced");
    }

    [Theory]
    [InlineData(true, false, "Not applied")]
    [InlineData(false, false, "Outcome uncertain")]
    [InlineData(true, true, "Outcome uncertain")]
    public async Task InterruptedApply_ShowsNotAppliedOnlyWhenRecoveryVerifiedTheOriginal(
        bool sourceExists, bool destinationExists, string label)
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-history-");
        try
        {
            var journal = Path.Combine(root.FullName, "undo.json");
            var entry = new UndoEntry(Path.Combine(root.FullName, "a.mkv"), Path.Combine(root.FullName, "b.mkv"),
                DateTimeOffset.UnixEpoch, MediaType.Movie);
            if (sourceExists)
                await File.WriteAllTextAsync(entry.OriginalPath, "original");
            if (destinationExists)
                await File.WriteAllTextAsync(entry.NewPath, "original");
            using (var interrupted = new UndoService(new PhysicalFileSystem(), journalPath: journal))
                await interrupted.RecordPendingAsync(entry, Guid.NewGuid());

            using var reopened = new UndoService(new PhysicalFileSystem(), journalPath: journal);
            var vm = new HistoryViewModel(reopened);
            await vm.LoadHistoryCommand.ExecuteAsync(null);

            var file = vm.SelectedSessionEntries.Single();
            file.OperationLabel.Should().Be(label);
            file.AccessibleName.Should().StartWith($"{label}.");
            file.IsRevertible.Should().BeFalse();
            file.RevealPath.Should().Be(label == "Not applied" ? entry.OriginalPath : entry.NewPath);
            vm.SelectedSession!.Summary.Should().Be($"{label}: 1 file");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Mutation failed before completion: Access denied.", "Not applied", "Reverted")]
    [InlineData("Mutation was cancelled before completion.", "Not applied", "Reverted")]
    [InlineData(@"Mutation failed before completion. Temporary path retained: 'C:\t.tmp'. Busy.",
        "Outcome uncertain", "Partially reverted")]
    [InlineData("Interrupted undo left both source and destination.", "Outcome uncertain", "Partially reverted")]
    public void FailedEntry_OnlyVerifiedNotAppliedReasonsCompleteASessionRevert(
        string reason, string label, string revertStatus)
    {
        var sessionId = Guid.NewGuid();
        var reverted = CreateEntry(DateTimeOffset.UnixEpoch, "a", sessionId) with { State = UndoEntryState.Undone };
        var failed = CreateEntry(DateTimeOffset.UnixEpoch, "b", sessionId) with
        {
            State = UndoEntryState.Failed,
            StateReason = reason
        };

        var session = new HistorySessionViewModel([reverted, failed]);

        session.DisplayEntries.Single(entry => entry.EntryId == failed.EntryId).OperationLabel.Should().Be(label);
        session.RevertStatus.Should().Be(revertStatus);
        session.Summary.Should().Contain($"{label}: 1 file").And.NotContain("Not applied.");
    }

    [Fact]
    public async Task RevertCopy_PartialFailureThenRetry_RetainsHistoryAcrossReloadWithoutDoubleUndo()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-history-");
        try
        {
            var journal = Path.Combine(root.FullName, "undo.json");
            var sessionId = Guid.NewGuid();
            var files = new[] { "a", "b" }.Select(name => new UndoEntry(
                Path.Combine(root.FullName, $"{name}.mkv"), Path.Combine(root.FullName, $"{name}-copy.mkv"),
                DateTimeOffset.UnixEpoch, MediaType.Movie, Action: RenameAction.Copy)).ToArray();
            foreach (var file in files)
            {
                await File.WriteAllTextAsync(file.OriginalPath, "original");
                File.Copy(file.OriginalPath, file.NewPath);
            }
            using (var undo = new UndoService(new PhysicalFileSystem(), journalPath: journal))
            {
                await undo.RecordAsync(files, sessionId);
                File.Delete(files[1].OriginalPath);
                var vm = new HistoryViewModel(undo,
                    confirmRevertSession: (_, _) => Task.FromResult(true),
                    confirmRevertCheckedFiles: (_, _) => Task.FromResult(true));
                await vm.LoadHistoryCommand.ExecuteAsync(null);
                foreach (var entry in vm.SelectedSessionEntries)
                    entry.IsChecked = true;
                await vm.RevertSelectedCommand.ExecuteAsync(null);

                vm.SelectedSession!.RevertStatus.Should().Be("Partially reverted");
                vm.SelectedSession.CheckedEntries.Should().ContainSingle().Which.NewPath.Should().Be(files[1].NewPath);
                vm.SelectedSessionEntries[0].RevealPath.Should().Be(files[0].OriginalPath);
                File.Exists(files[0].NewPath).Should().BeFalse();
                File.Exists(files[1].NewPath).Should().BeTrue();
                (await File.ReadAllTextAsync(files[0].OriginalPath)).Should().Be("original");
                await File.WriteAllTextAsync(files[1].OriginalPath, "original");
                await vm.RevertCheckedFilesCommand.ExecuteAsync(null);
                vm.LastRevertSucceeded.Should().BeTrue();
                vm.SelectedSession.RevertStatus.Should().Be("Reverted");
                File.Exists(files[1].NewPath).Should().BeFalse();
            }

            using var reopened = new UndoService(new PhysicalFileSystem(), journalPath: journal);
            var reloaded = new HistoryViewModel(reopened);
            await reloaded.LoadHistoryCommand.ExecuteAsync(null);
            reloaded.HasHistory.Should().BeTrue();
            reloaded.SelectedSession!.AccessibleName.Should().Contain("Copied: 2 files").And.Contain("Reverted");
            reloaded.SelectedSessionEntries.Should().HaveCount(2).And.OnlyContain(e => e.IsReverted && !e.IsRevertible);
            reloaded.SelectedSessionEntries[0].IsChecked = true;
            reloaded.RevertSelectedCommand.CanExecute(null).Should().BeFalse();
            reloaded.RevertCheckedFilesCommand.CanExecute(null).Should().BeFalse();
            (await reopened.GetJournalAsync()).Should().BeEmpty();
            (await new RenameHistoryService(reopened).ExportAsync(RenameHistoryExportFormat.Csv))
                .Should().Contain(",copy,undone,", Exactly.Twice());
        }
        finally
        {
            root.Delete(recursive: true);
        }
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
            .Should().Be("Reverted 1 file.");
        App.ViewModels.HistoryViewModel.FormatUndoSummary(new UndoSessionResult([success, failure]))
            .Should().Be("Reverted 1 file; 1 not undone.");
    }

    [Fact]
    public async Task LoadHistory_AfterHistoryIsCleared_ClearsFilteredSessionsAndSelection()
    {
        var calls = 0;
        var entry = CreateEntry(DateTimeOffset.UtcNow, sessionId: Guid.NewGuid());
        _undoServiceMock.Setup(service => service.GetJournalAsync(includeUndone: true))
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
