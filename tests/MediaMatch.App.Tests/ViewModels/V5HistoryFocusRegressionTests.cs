using System.Xml.Linq;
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
    public void UndoCompletion_FocusesAVisibleSystemFocusTargetInsideHistory()
    {
        var xaml = XDocument.Parse(Read(
            "src/MediaMatch.App/Pages/HistoryPage.xaml"));
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var focusTarget = xaml.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") ==
                "LastUndoResultExpander");
        var pageCode = Read(
            "src/MediaMatch.App/Pages/HistoryPage.xaml.cs");
        var viewModelCode = Read(
            "src/MediaMatch.App/ViewModels/HistoryViewModel.cs");

        focusTarget.Name.LocalName.Should().Be("Expander");
        ((string?)focusTarget.Attribute("IsTabStop")).Should().Be("True");
        ((string?)focusTarget.Attribute("UseSystemFocusVisuals")).Should().Be("True");
        pageCode.Should().Contain(
                "ViewModel.RevertCompleted += ViewModel_RevertCompleted")
            .And.Contain(
                "LiveRegionAnnouncer.Raise(LastUndoSummaryText, ViewModel.LastUndoSummary)")
            .And.Contain(
                "LastUndoResultExpander.Focus(FocusState.Programmatic)")
            .And.NotContain(nameof(HistoryViewModel.LastUndoSummary) +
                "),\n                () => ViewModel.LastUndoSummary");
        viewModelCode.IndexOf(
                "await LoadHistoryAsync();",
                StringComparison.Ordinal)
            .Should().BeLessThan(viewModelCode.IndexOf(
                "RevertCompleted?.Invoke(this, EventArgs.Empty);",
                StringComparison.Ordinal));
    }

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
        var summaryChanges = 0;
        var completionSnapshots = new List<(string Summary, int Remaining)>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(HistoryViewModel.LastUndoSummary))
                summaryChanges++;
        };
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

        summaryChanges.Should().Be(1);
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

    private static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(FindRepositoryRoot(), relativePath));

    private static string FindRepositoryRoot()
    {
        foreach (var start in new[]
                 {
                     Directory.GetCurrentDirectory(),
                     AppContext.BaseDirectory
                 })
        {
            for (var directory = new DirectoryInfo(start);
                 directory is not null;
                 directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
                    return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate the MediaMatch repository root.");
    }
}
