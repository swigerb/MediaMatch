using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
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
        undo.Setup(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync(() => journal.ToList());
        undo.Setup(service => service.UndoSessionAsync(
                It.IsAny<Guid>(),
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                Guid sessionId,
                IReadOnlyCollection<Guid> _,
                CancellationToken _) =>
            {
                var entry = journal.Single(item => item.SessionId == sessionId);
                journal[journal.IndexOf(entry)] = entry with { State = UndoEntryState.Undone };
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
            confirmRevertSession: (_, _) => Task.FromResult(true));
        var completionSnapshots = new List<(string Summary, int Reverted)>();
        var presentations = new List<(InfoBarSeverity Severity, string Message, int Reverted)>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(viewModel.IsRevertResultOpen) && viewModel.IsRevertResultOpen)
                presentations.Add((viewModel.RevertResultSeverity, viewModel.RevertResultMessage,
                    viewModel.Sessions.Count(session => session.HasRevertedFiles)));
        };
        viewModel.RevertCompleted += (_, _) =>
            completionSnapshots.Add((
                viewModel.LastUndoSummary,
                viewModel.Sessions.Count(session => session.HasRevertedFiles)));

        await viewModel.LoadHistoryCommand.ExecuteAsync(null);
        viewModel.SelectedSession = viewModel.Sessions.Single(
            session => session.SessionId == firstId);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);
        viewModel.SelectedSession!.SessionId.Should().Be(firstId);
        viewModel.CanRevertSelected.Should().BeFalse();
        viewModel.SelectedSession = viewModel.Sessions.Single(
            session => session.SessionId == secondId);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);

        completionSnapshots.Should().Equal(
            ("Reverted 1 file.", 1),
            ("Reverted 1 file.", 2));
        presentations.Select(item => (item.Severity, item.Reverted)).Should().Equal(
            (InfoBarSeverity.Success, 1),
            (InfoBarSeverity.Success, 2));
        presentations[0].Message.Should().Contain("Reverted 1 file.").And.Contain("first.mkv");
        presentations[1].Message.Should().Contain("Reverted 1 file.").And.Contain("second.mkv").And.NotContain("first.mkv");
        viewModel.LastUndoResults.Should().ContainSingle().Which.Should().Contain("second.mkv");
        viewModel.LastRevertSucceeded.Should().BeTrue();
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
        undo.Setup(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync([entry]);
        undo.Setup(service => service.UndoSessionAsync(
                sessionId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException(@"Access denied: C:\private\destination.mkv"));
        var viewModel = new HistoryViewModel(
            undo.Object,
            confirmRevertSession: (_, _) => Task.FromResult(true));
        var completionCount = 0;
        viewModel.RevertCompleted += (_, _) => completionCount++;

        await viewModel.LoadHistoryCommand.ExecuteAsync(null);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);

        completionCount.Should().Be(1);
        viewModel.StatusMessage.Should().Contain("1 session");
        viewModel.RevertResultMessage.Should().Contain("permissions").And.NotContain("private");
        viewModel.Sessions.Should().ContainSingle();
        viewModel.LastUndoSummary.Should().Be("Revert failed.");
        viewModel.LastUndoResults.Should().BeEmpty();
        viewModel.LastRevertSucceeded.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedRevert_AfterFilteredSuccess_ClearsSuccessBeforeWaitingAndReopensForEachError(bool checkedOnly)
    {
        var successfulId = Guid.NewGuid();
        var failedId = Guid.NewGuid();
        var timestamp = DateTimeOffset.UtcNow;
        var successfulEntry = CreateEntry(
            timestamp,
            "match-successful",
            successfulId);
        var failedEntry = CreateEntry(
            timestamp.AddSeconds(-1),
            "match-failed",
            failedId);
        var journal = new List<UndoEntry>
        {
            successfulEntry,
            failedEntry,
            CreateEntry(timestamp.AddMinutes(-1), "hidden", Guid.NewGuid())
        };
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.GetJournalAsync(includeUndone: true))
            .ReturnsAsync(() => journal.ToList());
        undo.Setup(service => service.UndoSessionAsync(
                successfulId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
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
        var logger = new Mock<ILogger<HistoryViewModel>>();
        var pending = new TaskCompletionSource<UndoSessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = new TimeoutException(
            @"Timed out waiting for undo journal lock 'C:\private\MediaMatch\undo.json.lock'.");
        undo.SetupSequence(service => service.UndoSessionAsync(
                failedId,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Single() == failedEntry.EntryId),
                It.IsAny<CancellationToken>()))
            .Returns(pending.Task)
            .ThrowsAsync(timeout);
        var viewModel = new HistoryViewModel(
            undo.Object,
            confirmRevertSession: (_, _) => Task.FromResult(true),
            confirmRevertCheckedFiles: (_, _) => Task.FromResult(true),
            logger: logger.Object);
        var completionStates = new List<bool>();
        var presentations = new List<InfoBarSeverity>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(viewModel.IsRevertResultOpen) && viewModel.IsRevertResultOpen)
                presentations.Add(viewModel.RevertResultSeverity);
        };
        viewModel.RevertCompleted += (_, _) =>
            completionStates.Add(viewModel.LastRevertSucceeded);

        await viewModel.LoadHistoryCommand.ExecuteAsync(null);
        viewModel.SearchText = "match-";
        viewModel.Sessions.Single(session => session.SessionId == failedId).DisplayEntries.Single().IsChecked = true;
        viewModel.SelectedSession = viewModel.Sessions.Single(
            session => session.SessionId == successfulId);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);
        viewModel.LastRevertSucceeded.Should().BeTrue();
        viewModel.SelectedSession!.SessionId.Should().Be(failedId);
        viewModel.IsRevertResultOpen.Should().BeTrue();

        var command = checkedOnly ? viewModel.RevertCheckedFilesCommand : viewModel.RevertSelectedCommand;
        var inFlight = command.ExecuteAsync(null);
        var duringWait = (viewModel.IsRevertResultOpen, viewModel.LastRevertSucceeded,
            viewModel.LastUndoSummary, viewModel.HasUndoResults, viewModel.RevertResultTitle,
            viewModel.RevertResultMessage, viewModel.RevertResultSeverity);
        pending.SetException(timeout);
        await inFlight;
        await command.ExecuteAsync(null);

        duringWait.Should().Be((false, false, "", false, "", "", InfoBarSeverity.Informational));
        completionStates.Should().Equal(true, false, false);
        presentations.Should().Equal(InfoBarSeverity.Success, InfoBarSeverity.Error, InfoBarSeverity.Error);
        viewModel.LastRevertSucceeded.Should().BeFalse();
        viewModel.StatusMessage.Should().Be("2 sessions, 2 total operations");
        viewModel.SearchText.Should().Be("match-");
        viewModel.FilteredSessions.Should().ContainSingle().Which.SessionId.Should().Be(failedId);
        viewModel.SelectedSession!.SessionId.Should().Be(failedId);
        viewModel.CheckedEntryCount.Should().Be(1);
        viewModel.RevertCheckedFilesCommand.CanExecute(null).Should().BeTrue();
        // Initial load, the reload after success, and a reload after each failure so a journal
        // changed before the exception can't leave a stale selection revertible.
        undo.Verify(service => service.GetJournalAsync(includeUndone: true), Times.Exactly(4));
        viewModel.LastUndoSummary.Should().Be("Revert failed.");
        viewModel.LastUndoResults.Should().BeEmpty();
        viewModel.IsRevertResultOpen.Should().BeTrue();
        viewModel.RevertResultSeverity.Should().Be(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error);
        viewModel.RevertResultTitle.Should().Be("Revert failed");
        viewModel.RevertResultMessage.Should()
            .Contain("busy").And.Contain("try again")
            .And.NotContain("private").And.NotContain("undo.json.lock");
        logger.Verify(item => item.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            timeout,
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
