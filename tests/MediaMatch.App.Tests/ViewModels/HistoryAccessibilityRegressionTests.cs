using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.UI.Xaml.Controls;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HistoryAccessibilityRegressionTests
{
    [Fact]
    public async Task FilteredReverts_RepeatedResultsAndCancel_AnnounceOnlyNewResultsNotRefreshedCounts()
    {
        var journal = Enumerable.Range(1, 3).Select(index => new UndoEntry(
            $@"C:\original\match-{index}.mkv", $@"C:\renamed\match-{index}.mkv",
            DateTimeOffset.UnixEpoch.AddMinutes(-index), MediaType.Movie,
            EntryId: Guid.NewGuid(), SessionId: Guid.NewGuid())).ToList();
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.GetJournalAsync()).ReturnsAsync(() => journal.ToArray());
        undo.Setup(service => service.UndoSessionAsync(It.IsAny<Guid>(),
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid sessionId, IReadOnlyCollection<Guid> ids, CancellationToken _) =>
            {
                if (journal.Count == 1)
                    throw new TimeoutException(@"C:\private\undo.json.lock");
                var entry = journal.Single(item => item.SessionId == sessionId && item.EntryId == ids.Single());
                journal.Remove(entry);
                return new UndoSessionResult([new(entry.EntryId, entry.OriginalPath, entry.NewPath, true, "Restored.")]);
            });
        var confirm = true;
        var vm = new HistoryViewModel(undo.Object,
            confirmRevertSession: (_, _) => Task.FromResult(confirm),
            confirmRevertCheckedFiles: (_, _) => Task.FromResult(confirm),
            revealEntry: _ => Task.FromResult(true));
        await vm.LoadHistoryCommand.ExecuteAsync(null);
        vm.SearchText = "match";

        var footer = new LiveRegionAnnouncementPolicy();
        var statuses = new List<string>();
        using var observer = new LiveRegionAnnouncementObserver(
            vm, nameof(vm.StatusMessage), () => vm.StatusAnnouncement, text =>
            {
                if (footer.TryGetAnnouncement(text, out var announcement))
                    statuses.Add(announcement);
            });
        observer.Attach();
        var presentations = new List<(InfoBarSeverity Severity, string Title, string Summary)>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.IsRevertResultOpen) && vm.IsRevertResultOpen)
                presentations.Add((vm.RevertResultSeverity, vm.RevertResultTitle, vm.LastUndoSummary));
        };
        var completions = 0;
        vm.RevertCompleted += (_, _) => completions++;

        await vm.RevertSelectedCommand.ExecuteAsync(null);
        var success = vm.RevertResultMessage;
        vm.SelectedSessionEntries.Single().IsChecked = true;
        confirm = false;
        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);
        presentations.Should().ContainSingle();
        completions.Should().Be(1);
        vm.IsRevertResultOpen.Should().BeTrue();
        vm.RevertResultMessage.Should().Be(success);
        vm.CheckedEntryCount.Should().Be(1);
        journal.Should().HaveCount(2);

        confirm = true;
        await vm.RevertCheckedFilesCommand.ExecuteAsync(null);
        await vm.RevertSelectedCommand.ExecuteAsync(null);
        presentations.Should().Equal(
            (InfoBarSeverity.Success, "Revert complete", "Reverted 1 file."),
            (InfoBarSeverity.Success, "Revert complete", "Reverted 1 file."),
            (InfoBarSeverity.Error, "Revert failed", "Revert failed."));
        completions.Should().Be(3);
        statuses.Should().BeEmpty();
        vm.StatusMessage.Should().Be("1 session, 1 total operation");
        vm.SearchText.Should().Be("match");
        await vm.RevealEntryCommand.ExecuteAsync(vm.SelectedSessionEntries.Single());
        statuses.Should().Equal("Revealed match-3.mkv in File Explorer.");
    }

    [Fact]
    public void PopulatedHistory_BothScopesAndDetailsPrecedeOptionalResultInNativeTabOrder()
    {
        var page = XDocument.Parse(ReadPage("HistoryPage.xaml"));
        var stops = page.Descendants().Where(element =>
                element.Name.LocalName is "AppBarButton" or "TextBox" or "ListView" or "CheckBox" or "Button" ||
                element.Name.LocalName == "InfoBar" && (string?)element.Attribute("IsClosable") == "True")
            .ToList();
        stops.Select(Id).Should().Equal(
            "RevertSessionButton", "RevertCheckedFilesButton", "ExportHistoryButton", "ClearHistoryButton",
            "HistorySearchBox", "HistorySessionList", "HistorySessionEntriesList",
            "HistoryEntryRevertCheckBox", "RevealHistoryEntryButton", "HistoryRevertResultInfoBar");
        stops.Should().OnlyContain(element =>
            element.Attribute("TabIndex") == null && (string?)element.Attribute("IsTabStop") != "False");
        var toolbar = stops.Single(element => Id(element) == "ExportHistoryButton").Parent!;
        toolbar.Name.LocalName.Should().Be("CommandBar");
        stops.Take(2).Should().OnlyContain(button => button.Parent == toolbar);
        var scoped = stops.Single(element => Id(element) == "RevertCheckedFilesButton");
        ((string?)scoped.Attribute("AutomationProperties.Name")).Should().Contain("ViewModel.RevertCheckedFilesLabel")
            .And.Be((string?)scoped.Attribute("Label"));
        var sessions = stops.Single(element => Id(element) == "HistorySessionList");
        ((string?)sessions.Attribute("SelectedItem")).Should().Contain("ViewModel.SelectedSession, Mode=TwoWay");
        ((string?)sessions.Attribute("IsTabStop")).Should().Be("True");
        ((string?)sessions.Attribute("TabFocusNavigation")).Should().Be("Once");
        var check = stops.Single(element => Id(element) == "HistoryEntryRevertCheckBox");
        var details = check.Ancestors().Single(element => Id(element) == "HistorySessionEntriesList");
        ((string?)details.Attribute("TabFocusNavigation")).Should().Be("Local");
        ((string?)check.Attribute("IsChecked")).Should().Contain("IsChecked, Mode=TwoWay");
        ((string?)check.Attribute("IsEnabled")).Should().Contain("IsRevertible");
        ((string?)check.Attribute("AutomationProperties.Name")).Should().Contain("SelectionAutomationName");
        ((string?)check.Attribute("UseSystemFocusVisuals")).Should().Be("True");
    }

    [Fact]
    public void RevertResult_UsesOneSeverityAwareNativeInfoBarWithoutASecondLiveRegion()
    {
        var page = XDocument.Parse(ReadPage("HistoryPage.xaml"));
        var result = page.Descendants().Single(element => Id(element) == "HistoryRevertResultInfoBar");
        result.Name.LocalName.Should().Be("InfoBar");
        ((string?)result.Attribute("AutomationProperties.Name")).Should().Be((string?)result.Attribute("Title"));
        ((string?)result.Attribute("AutomationProperties.HelpText")).Should().Be((string?)result.Attribute("Message"));
        ((string?)result.Attribute("Title")).Should().Contain("ViewModel.RevertResultTitle");
        ((string?)result.Attribute("Message")).Should().Contain("ViewModel.RevertResultMessage");
        ((string?)result.Attribute("AutomationProperties.LiveSetting")).Should()
            .Contain("ResultLiveSetting(ViewModel.RevertResultSeverity), Mode=OneWay");
        page.Descendants().Should().NotContain(element => element.Name.LocalName == "Expander" ||
            element.Name.LocalName == "ToggleButton");
        page.Descendants().Except([result]).Attributes().Should().NotContain(attribute =>
            attribute.Value.Contains("ViewModel.RevertResult") || attribute.Value.Contains("ViewModel.LastUndo"));
        var footer = page.Descendants().Single(element => Id(element) == "HistoryStatusText");
        ((string?)footer.Attribute("Text")).Should().Contain("ViewModel.StatusMessage");
        var code = ReadPage("HistoryPage.xaml.cs");
        code.Should().Match("*InfoBarSeverity.Error or InfoBarSeverity.Warning*AutomationLiveSetting.Assertive*" +
                "AutomationLiveSetting.Polite*")
            .And.Contain("() => ViewModel.StatusAnnouncement")
            .And.Contain("ViewModel.HasNoSearchResults && !ViewModel.IsReverting")
            .And.NotContain("LiveRegionAnnouncer.Raise(HistoryRevertResultInfoBar");
    }

    private static string? Id(XElement element) => (string?)element.Attribute("AutomationProperties.AutomationId");

    private static string ReadPage(string file)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MediaMatch.slnx")))
                return File.ReadAllText(Path.Combine(dir.FullName, "src", "MediaMatch.App", "Pages", file));
        }

        throw new DirectoryNotFoundException("Could not locate the MediaMatch repository root.");
    }
}
