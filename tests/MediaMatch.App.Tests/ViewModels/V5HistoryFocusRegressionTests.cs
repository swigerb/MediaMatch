using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class V5HistoryFocusRegressionTests
{
    [Fact]
    public async Task RepeatedReverts_WithIdenticalSummaries_CompleteAfterEachReload()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var timestamp = DateTimeOffset.UtcNow;
        var journal = new List<UndoEntry>
        {
            CreateEntry(timestamp, "first", firstId),
            CreateEntry(timestamp.AddSeconds(-1), "second", secondId)
        };
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.GetJournalAsync())
            .ReturnsAsync(() => journal.ToList());
        undo.Setup(service => service.UndoSessionAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                Guid sessionId,
                CancellationToken _) =>
            {
                var entry = journal.Single(item => item.SessionId == sessionId);
                journal.Remove(entry);
                return new UndoSessionResult(
                [
                    new UndoEntryResult(
                        entry.EntryId,
                        entry.OriginalPath,
                        entry.NewPath,
                        true,
                        "Restored original.")
                ]);
            });
        var viewModel = new HistoryViewModel(
            undo.Object,
            confirmRevertSession: _ => Task.FromResult(true));
        var completionSnapshots = new List<(string Summary, int Remaining)>();
        viewModel.RevertCompleted += (_, _) =>
            completionSnapshots.Add((
                viewModel.LastUndoSummary,
                viewModel.Sessions.Count));

        await viewModel.LoadHistoryCommand.ExecuteAsync(null);
        viewModel.SelectedSession = viewModel.Sessions.Single(
            session => session.SessionId == firstId);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);
        viewModel.SelectedSession = viewModel.Sessions.Single(
            session => session.SessionId == secondId);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);

        completionSnapshots.Should().Equal(
            ("Reverted 1 operation.", 1),
            ("Reverted 1 operation.", 0));
        viewModel.LastRevertSucceeded.Should().BeTrue();
        viewModel.StatusAnnouncement.Should().BeEmpty("the expander announces its own summary");
        viewModel.LastUndoResults.Should().ContainSingle().Which.Should().Contain("second.mkv");
    }

    [Fact]
    public async Task FailedRevert_CompletesFocusRecoveryWithSafeFileAccessGuidance()
    {
        var sessionId = Guid.NewGuid();
        var entry = CreateEntry(
            DateTimeOffset.UtcNow,
            "failed",
            sessionId);
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.GetJournalAsync())
            .ReturnsAsync([entry]);
        undo.Setup(service => service.UndoSessionAsync(
                sessionId,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException(@"Access denied to C:\private\destination.mkv"));
        var viewModel = new HistoryViewModel(
            undo.Object,
            confirmRevertSession: _ => Task.FromResult(true));
        var completionCount = 0;
        viewModel.RevertCompleted += (_, _) => completionCount++;

        await viewModel.LoadHistoryCommand.ExecuteAsync(null);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);

        completionCount.Should().Be(1);
        viewModel.StatusMessage.Should()
            .Be("Revert error: Close open files and check folder permissions before trying again.");
        viewModel.Sessions.Should().ContainSingle();
        viewModel.LastUndoSummary.Should().BeEmpty();
        viewModel.LastUndoResults.Should().BeEmpty();
        viewModel.LastRevertSucceeded.Should().BeFalse();
    }

    [Fact]
    public async Task FailedRevert_AfterFilteredSuccess_ClearsResultBeforeTimeoutAndAnnouncesOnlyTheFailure()
    {
        var successfulId = Guid.NewGuid();
        var failedId = Guid.NewGuid();
        var timestamp = DateTimeOffset.UnixEpoch;
        var successfulEntry = CreateEntry(
            timestamp,
            "match-first",
            successfulId);
        var failedEntry = CreateEntry(
            timestamp.AddSeconds(-2),
            "match-failed",
            failedId);
        var journal = new List<UndoEntry>
        {
            successfulEntry,
            CreateEntry(timestamp.AddSeconds(-1), "match-other", Guid.NewGuid()),
            failedEntry,
            CreateEntry(timestamp.AddSeconds(-3), "hidden", Guid.NewGuid())
        };
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.GetJournalAsync())
            .ReturnsAsync(() => journal.ToList());
        undo.Setup(service => service.UndoSessionAsync(
                successfulId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                journal.Remove(successfulEntry);
                return new UndoSessionResult(
                [
                    new UndoEntryResult(
                        successfulEntry.EntryId,
                        successfulEntry.OriginalPath,
                        successfulEntry.NewPath,
                        true,
                        "Restored original.")
                ]);
            });
        var pending = new TaskCompletionSource<UndoSessionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = new TimeoutException(
            @"Timed out waiting for undo journal lock 'C:\private\MediaMatch\undo.json.lock'.");
        undo.SetupSequence(service => service.UndoSessionAsync(
                failedId,
                It.IsAny<CancellationToken>()))
            .Returns(pending.Task)
            .ThrowsAsync(timeout);
        var logger = new Mock<ILogger<HistoryViewModel>>();
        var viewModel = new HistoryViewModel(
            undo.Object,
            confirmRevertSession: _ => Task.FromResult(true),
            logger: logger.Object);
        var completionStates = new List<(bool Succeeded, string Summary, int Count, string Status)>();
        viewModel.RevertCompleted += (_, _) =>
            completionStates.Add((viewModel.LastRevertSucceeded, viewModel.LastUndoSummary,
                viewModel.LastUndoResults.Count, viewModel.StatusMessage));

        await viewModel.LoadHistoryCommand.ExecuteAsync(null);
        viewModel.SearchText = "match-";
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);
        viewModel.LastRevertSucceeded.Should().BeTrue();
        viewModel.LastUndoResults.Should().ContainSingle().Which.Should().Contain("match-first.mkv");
        viewModel.HasUndoResults.Should().BeTrue();
        viewModel.FilteredSessions.Should().HaveCount(2);
        viewModel.SelectedSession!.SessionId.Should().NotBe(failedId);

        viewModel.SelectedSession = viewModel.FilteredSessions.Single(
            session => session.SessionId == failedId);
        var afterSelection = (viewModel.LastRevertSucceeded, viewModel.LastUndoSummary,
            viewModel.HasUndoResults, viewModel.StatusMessage);
        var announcements = new List<string>();
        var policy = new LiveRegionAnnouncementPolicy();
        using var observer = new LiveRegionAnnouncementObserver(
            viewModel, nameof(HistoryViewModel.StatusMessage), () => viewModel.StatusAnnouncement,
            text =>
            {
                if (policy.TryGetAnnouncement(text, out var announcement))
                    announcements.Add(announcement);
            });
        observer.Attach();
        var attempt = viewModel.RevertSelectedCommand.ExecuteAsync(null);
        var duringRevert = (viewModel.LastRevertSucceeded, viewModel.LastUndoSummary,
            viewModel.HasUndoResults, viewModel.StatusMessage);
        pending.SetException(timeout);
        await attempt;

        viewModel.LastUndoSummary.Should().BeEmpty();
        viewModel.LastUndoResults.Should().BeEmpty();
        viewModel.HasUndoResults.Should().BeFalse();
        viewModel.LastRevertSucceeded.Should().BeFalse();
        afterSelection.Should().Be((false, "", false, "3 sessions, 3 total operations"));
        duringRevert.Should().Be((false, "", false, ""));
        const string error = "Revert error: History is busy. Wait a moment, then try again.";
        viewModel.StatusMessage.Should().Be(error);

        await viewModel.RevertSelectedCommand.ExecuteAsync(null);

        announcements.Should().Equal(error, error);
        completionStates.Should().Equal(
            (true, "Reverted 1 operation.", 1, "Reverted 1 operation."),
            (false, "", 0, error),
            (false, "", 0, error));
        viewModel.SearchText.Should().Be("match-");
        viewModel.FilteredSessions.Should().HaveCount(2);
        viewModel.SelectedSession!.SessionId.Should().Be(failedId);
        viewModel.CanRevertSelected.Should().BeTrue();
        undo.Verify(service => service.GetJournalAsync(), Times.Exactly(2));
        logger.Verify(log => log.Log(
            LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), timeout,
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Exactly(2));
    }

    private static UndoEntry CreateEntry(
        DateTimeOffset timestamp,
        string name,
        Guid sessionId) =>
        new(
            $@"C:\original\{name}.mkv",
            $@"C:\renamed\{name}.mkv",
            timestamp,
            MediaType.Movie,
            EntryId: Guid.NewGuid(),
            SessionId: sessionId,
            Action: RenameAction.Move);
}
