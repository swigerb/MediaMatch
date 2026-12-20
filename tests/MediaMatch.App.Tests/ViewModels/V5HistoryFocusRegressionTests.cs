using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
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
    }

    [Fact]
    public async Task FailedRevert_CompletesFocusRecoveryWithoutChangingErrorAnnouncement()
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
            .ThrowsAsync(new IOException("destination is read-only"));
        var viewModel = new HistoryViewModel(
            undo.Object,
            confirmRevertSession: _ => Task.FromResult(true));
        var completionCount = 0;
        viewModel.RevertCompleted += (_, _) => completionCount++;

        await viewModel.LoadHistoryCommand.ExecuteAsync(null);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);

        completionCount.Should().Be(1);
        viewModel.StatusMessage.Should()
            .Be("Revert error: destination is read-only");
        viewModel.Sessions.Should().ContainSingle();
        viewModel.LastUndoSummary.Should().BeEmpty();
        viewModel.LastUndoResults.Should().BeEmpty();
        viewModel.LastRevertSucceeded.Should().BeFalse();
    }

    [Fact]
    public async Task FailedRevert_AfterSuccessfulRevert_ClearsSuccessFocusState()
    {
        var successfulId = Guid.NewGuid();
        var failedId = Guid.NewGuid();
        var timestamp = DateTimeOffset.UtcNow;
        var successfulEntry = CreateEntry(
            timestamp,
            "successful",
            successfulId);
        var failedEntry = CreateEntry(
            timestamp.AddSeconds(-1),
            "failed",
            failedId);
        var journal = new List<UndoEntry>
        {
            successfulEntry,
            failedEntry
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
        undo.Setup(service => service.UndoSessionAsync(
                failedId,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException(@"Timed out waiting for D:\private\undo.json.lock"));
        var viewModel = new HistoryViewModel(
            undo.Object,
            confirmRevertSession: _ => Task.FromResult(true));
        var completionStates = new List<bool>();
        viewModel.RevertCompleted += (_, _) =>
            completionStates.Add(viewModel.LastRevertSucceeded);

        await viewModel.LoadHistoryCommand.ExecuteAsync(null);
        viewModel.SearchText = "original";
        viewModel.SelectedSession = viewModel.Sessions.Single(
            session => session.SessionId == successfulId);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);
        viewModel.LastRevertSucceeded.Should().BeTrue();
        viewModel.HasUndoResults.Should().BeTrue();

        viewModel.SelectedSession = viewModel.Sessions.Single(
            session => session.SessionId == failedId);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);

        completionStates.Should().Equal(true, false);
        viewModel.LastRevertSucceeded.Should().BeFalse();
        viewModel.StatusMessage.Should()
            .Be("Revert error: History is busy. Wait a moment, then try again.");
        viewModel.LastUndoResults.Should().BeEmpty();
        viewModel.LastUndoSummary.Should().BeEmpty();
        viewModel.HasUndoResults.Should().BeFalse("the previous success header must leave the visual tree");
        viewModel.SearchText.Should().Be("original");
        viewModel.SelectedSession!.SessionId.Should().Be(failedId);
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
