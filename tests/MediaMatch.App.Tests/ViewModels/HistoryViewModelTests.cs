using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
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
            confirmRevertSession: (_, _) => Task.FromResult(true));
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

        var callCount = 0;
        _undoServiceMock
            .Setup(s => s.GetJournalAsync())
            .ReturnsAsync(() => callCount++ == 0 ? entries : []);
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
            .Setup(s => s.GetJournalAsync())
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
    public async Task ClearHistory_ServiceThrows_PreservesSessionsAndReportsError()
    {
        var entry = CreateEntry(DateTimeOffset.UtcNow, sessionId: Guid.NewGuid());
        _undoServiceMock
            .Setup(s => s.GetJournalAsync())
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
        _undoServiceMock.Setup(service => service.GetJournalAsync())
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
        _undoServiceMock.Setup(service => service.GetJournalAsync())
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
        _undoServiceMock.Setup(service => service.GetJournalAsync())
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
        _undoServiceMock.Setup(service => service.GetJournalAsync())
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
        _undoServiceMock.Setup(service => service.GetJournalAsync())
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
        _undoServiceMock.Setup(service => service.GetJournalAsync())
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
        _undoServiceMock.SetupSequence(service => service.GetJournalAsync())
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
        _undoServiceMock.Setup(service => service.GetJournalAsync())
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
        _undoServiceMock.Setup(service => service.GetJournalAsync())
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

    [Fact]
    public void FormatRevertConfirmation_ListsExactCountAndPaths()
    {
        var entries = new[]
        {
            new App.ViewModels.HistoryEntryViewModel(
                CreateEntry(DateTimeOffset.UtcNow, "first")),
            new App.ViewModels.HistoryEntryViewModel(
                CreateEntry(DateTimeOffset.UtcNow, "second"))
        };

        var confirmation = App.ViewModels.HistoryViewModel
            .FormatRevertConfirmation(
                "Revert 2 files?",
                entries,
                HistoryRevertScope.CheckedFiles);

        confirmation.Should().Contain("Revert 2 files?")
            .And.Contain(entries[0].OriginalPath)
            .And.Contain(entries[0].NewPath)
            .And.Contain(entries[1].OriginalPath)
            .And.Contain(entries[1].NewPath)
            .And.Contain("Unchecked entries in this session will not be changed");
    }

    [Fact]
    public void FormatRevertConfirmation_ForSessionExplainsCheckboxesDoNotLimitScope()
    {
        var entries = new[]
        {
            new App.ViewModels.HistoryEntryViewModel(
                CreateEntry(DateTimeOffset.UtcNow, "first")),
            new App.ViewModels.HistoryEntryViewModel(
                CreateEntry(DateTimeOffset.UtcNow, "second"))
        };

        var confirmation = App.ViewModels.HistoryViewModel
            .FormatRevertConfirmation(
                "Revert Session?",
                entries,
                HistoryRevertScope.Session);

        confirmation.Should()
            .Contain("Every revertible file listed above is included")
            .And.Contain("even if its checkbox is unchecked")
            .And.NotContain("Unchecked entries in this session will not be changed");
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
