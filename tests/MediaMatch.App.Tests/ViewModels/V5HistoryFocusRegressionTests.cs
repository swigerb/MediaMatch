using FluentAssertions;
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
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                Guid sessionId,
                IReadOnlyCollection<Guid> _,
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
            confirmRevertSession: (_, _) => Task.FromResult(true));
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
            ("Reverted 1 file.", 1),
            ("Reverted 1 file.", 0));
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
        undo.Setup(service => service.GetJournalAsync())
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
        var timeout = new TimeoutException(
            @"Timed out waiting for undo journal lock 'C:\private\MediaMatch\undo.json.lock'.");
        undo.Setup(service => service.UndoSessionAsync(
                failedId,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(timeout);
        var viewModel = new HistoryViewModel(
            undo.Object,
            confirmRevertSession: (_, _) => Task.FromResult(true),
            logger: logger.Object);
        var completionStates = new List<bool>();
        viewModel.RevertCompleted += (_, _) =>
            completionStates.Add(viewModel.LastRevertSucceeded);

        await viewModel.LoadHistoryCommand.ExecuteAsync(null);
        viewModel.SelectedSession = viewModel.Sessions.Single(
            session => session.SessionId == successfulId);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);
        viewModel.LastRevertSucceeded.Should().BeTrue();

        viewModel.SelectedSession = viewModel.Sessions.Single(
            session => session.SessionId == failedId);
        await viewModel.RevertSelectedCommand.ExecuteAsync(null);

        completionStates.Should().Equal(true, false);
        viewModel.LastRevertSucceeded.Should().BeFalse();
        viewModel.StatusMessage.Should().Contain("1 session").And.NotContain("private");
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
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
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
