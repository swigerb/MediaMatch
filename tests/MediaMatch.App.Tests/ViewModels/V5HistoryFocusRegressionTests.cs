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
