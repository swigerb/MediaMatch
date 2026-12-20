using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HistoryAccessibilityRegressionTests
{
    [Fact]
    public void FirstSummary_HiddenUnboundOrMissingPeer_RetainsOnePendingAnnouncement()
    {
        const string summary = "Reverted 1 operation.";
        var pending = new HistoryResultAnnouncement();
        var queued = new List<Func<object?>>();
        var peer = new object();
        pending.Update(summary);

        bool Layout(bool ready, string text, object? availablePeer) =>
            pending.TryQueue(ready, text, () => availablePeer, (message, resolve) =>
            {
                message.Should().Be(summary);
                queued.Add(resolve);
            });

        Layout(false, summary, peer).Should().BeFalse();
        Layout(true, string.Empty, peer).Should().BeFalse();
        Layout(true, summary, null).Should().BeFalse();
        queued.Should().BeEmpty();
        Layout(true, summary, peer).Should().BeTrue();
        Layout(true, summary, peer).Should().BeFalse();
        queued.Should().ContainSingle().Which.Invoke().Should().BeSameAs(peer);
    }

    [Fact]
    public async Task FilteredReverts_IdenticalSummariesRejectStaleDeliveryAndKeepFailuresInTheFooter()
    {
        const string summary = "Reverted 1 operation.";
        var journal = Enumerable.Range(1, 5).Select(index => new UndoEntry(
            $@"C:\original\match-{index}.mkv", $@"C:\renamed\match-{index}.mkv",
            DateTimeOffset.UnixEpoch.AddMinutes(-index), MediaType.Movie,
            EntryId: Guid.NewGuid(), SessionId: Guid.NewGuid())).ToList();
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.GetJournalAsync()).ReturnsAsync(() => journal.ToArray());
        undo.Setup(service => service.UndoSessionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid sessionId, CancellationToken _) =>
            {
                if (journal.Count == 1)
                    throw new TimeoutException(@"C:\private\undo.json.lock");
                var entry = journal.Single(item => item.SessionId == sessionId);
                journal.Remove(entry);
                return new UndoSessionResult([new(entry.EntryId, entry.OriginalPath, entry.NewPath, true, "Restored.")]);
            });
        var vm = new HistoryViewModel(undo.Object, confirmRevertSession: _ => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SearchText = "match";

        var pending = new HistoryResultAnnouncement();
        var header = new LiveRegionAnnouncementPolicy();
        var footer = new LiveRegionAnnouncementPolicy();
        var peer = new object();
        var queued = new Queue<Func<object?>>();
        var statuses = new List<string>();
        using var resultObserver = new LiveRegionAnnouncementObserver(
            vm, nameof(vm.LastUndoSummary), () => vm.LastUndoSummary, text =>
            {
                pending.Update(text);
                pending.TryQueue(text.Length > 0, text, () => peer, (message, resolve) =>
                {
                    if (header.TryGetAnnouncement(text.Length > 0, message, out _))
                        queued.Enqueue(resolve);
                });
            });
        using var statusObserver = new LiveRegionAnnouncementObserver(
            vm, nameof(vm.StatusMessage), () => vm.StatusAnnouncement, text =>
            {
                if (footer.TryGetAnnouncement(text, out var message))
                    statuses.Add(message);
            });
        resultObserver.Attach();
        statusObserver.Attach();

        for (var index = 0; index < 2; index++)
        {
            await vm.RevertSelectedCommand.ExecuteAsync(null);
            vm.LastUndoSummary.Should().Be(summary);
            queued.Should().ContainSingle();
            queued.Dequeue().Invoke().Should().BeSameAs(peer);
            statuses.Should().BeEmpty();
        }

        await vm.RevertSelectedCommand.ExecuteAsync(null);
        vm.SelectedSession = vm.FilteredSessions.Last();
        await vm.RevertSelectedCommand.ExecuteAsync(null);
        vm.LastUndoSummary.Should().Be(summary);
        queued.Should().HaveCount(2);
        queued.Dequeue().Invoke().Should().BeNull("the previous selection was invalidated before dispatch");
        queued.Dequeue().Invoke().Should().BeSameAs(peer);
        statuses.Should().NotContain(summary);
        statuses.Clear();

        await vm.RevertSelectedCommand.ExecuteAsync(null);
        queued.Should().BeEmpty();
        statuses.Should().Equal("Revert error: History is busy. Wait a moment, then try again.");
    }

    [Fact]
    public void PopulatedHistory_OptionalResultsFollowSessionsInNativeTabOrder()
    {
        var page = XDocument.Parse(ReadAppFile("Pages/HistoryPage.xaml"));
        var stops = page.Descendants()
            .Where(element => element.Name.LocalName is "AppBarButton" or "TextBox" or "ListView" or "ToggleButton")
            .ToList();

        // The conditional header and its expanded list must not change the four Tabs to Sessions.
        stops.Select(element => (string?)element.Attribute("AutomationProperties.AutomationId")).Should().Equal(
            "UndoSelectedSessionButton", "ExportHistoryButton", "ClearHistoryButton",
            "HistorySearchBox", "HistorySessionList", "HistorySessionEntriesList",
            "HistoryRevertResultToggle", "HistoryRevertResultsList");
        stops.Should().OnlyContain(element =>
            element.Attribute("TabIndex") == null && (string?)element.Attribute("IsTabStop") != "False");
        var sessions = stops[4];
        ((string?)sessions.Attribute("IsTabStop")).Should().Be("True");
        ((string?)sessions.Attribute("TabFocusNavigation")).Should().Be("Once");
        ((string?)sessions.Attribute("SelectedItem")).Should().Contain("ViewModel.SelectedSession");
        var toggle = stops.Single(element => element.Name.LocalName == "ToggleButton");
        ((string?)toggle.Attribute("IsTabStop")).Should().Be("True");
        ((string?)toggle.Parent!.Attribute("Visibility")).Should().Contain("ViewModel.HasUndoResults");
        var entries = stops.Last();
        ((string?)entries.Attribute("Visibility")).Should().Contain("HistoryRevertResultToggle.IsChecked");
        ((string?)entries.Attribute("ItemsSource")).Should().Contain("ViewModel.LastUndoResults");
        ((string?)entries.Attribute("IsTabStop")).Should().Be("True");
    }

    [Fact]
    public void HistorySummary_FirstPresentationWaitsForLayoutAndResolvesItsOwnPeer()
    {
        var page = XDocument.Parse(ReadAppFile("Pages/HistoryPage.xaml"));
        var x = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var summary = page.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "LastUndoSummaryText");
        ((string?)summary.Attribute("AutomationProperties.LiveSetting")).Should().Be("Polite");
        ((string?)summary.Attribute("Text")).Should().Contain("ViewModel.LastUndoSummary");

        var code = ReadAppFile("Pages/HistoryPage.xaml.cs");
        code.Should().Contain("LastUndoSummaryText.Loaded +=")
            .And.Contain("LastUndoSummaryText.Loaded -=")
            .And.Contain("LastUndoSummaryText.LayoutUpdated +=")
            .And.Contain("LastUndoSummaryText.LayoutUpdated -=")
            .And.Contain("FrameworkElementAutomationPeer.CreatePeerForElement(LastUndoSummaryText)")
            .And.Match("*Unloaded +=*OnRevertSummaryChanged(string.Empty);*")
            .And.Contain("ViewModel.LastUndoSummary == text && LastUndoSummaryText.Text == text")
            .And.Contain("ViewModel.StatusAnnouncement")
            .And.NotContain("Task.Delay(");
        Regex.Matches(code, @"LiveRegionAnnouncer\.Raise\(\s*LastUndoSummaryText,").Should().ContainSingle();
        Regex.Matches(code, @"LiveRegionAnnouncer\.Raise\(\s*HistoryStatusText,").Should().ContainSingle();
        ReadAppFile("Services/LiveRegionAnnouncer.cs").Should().Match(
            "*region.DispatcherQueue.TryEnqueue*IsLoadedAndVisible(region)*resolveCurrentPeer is null*" +
            "FrameworkElementAutomationPeer.FromElement(region)*: resolveCurrentPeer();*peer?.RaiseAutomationEvent(*",
            "a stale peer must be rejected at dispatch, not replaced with a peer from the next selection");
    }

    private static string ReadAppFile(string path)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
                return File.ReadAllText(Path.Combine(directory.FullName, "src", "MediaMatch.App", path));
        }

        throw new DirectoryNotFoundException("Could not locate the MediaMatch repository root.");
    }
}
