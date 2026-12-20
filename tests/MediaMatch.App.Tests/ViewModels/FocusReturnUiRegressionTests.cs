using System.Xml.Linq;
using FluentAssertions;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class FocusReturnUiRegressionTests
{
    [Fact]
    public void HomePage_MatchAndManualRecoveryShareInReviewFocusRestoration()
    {
        var xaml = XDocument.Parse(Read(
            "src/MediaMatch.App/Pages/HomePage.xaml"));
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var matchButton = xaml.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "MatchPreviewButton");

        ((string?)matchButton.Attribute("Command")).Should().BeNull();
        ((string?)matchButton.Attribute("Click")).Should()
            .Be("MatchPreviewButton_Click");
        ((string?)matchButton.Attribute(xamlNamespace + "Name")).Should()
            .Be("MatchPreviewButton");
        ((string?)matchButton.Attribute("IsEnabled")).Should().Contain(
            "ViewModel.CanMatchFiles");
        var commands = new[]
        {
            ("ChooseMatchButton", "ChooseMatch_Click"),
            ("MatchByProviderIdButton", "MatchByProviderId_Click"),
            ("UndoBatchButton", "UndoBatchButton_Click")
        };
        foreach (var (id, handler) in commands)
        {
            var button = xaml.Descendants().Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == id);
            ((string?)button.Attribute("Command")).Should().BeNull("the page awaits the command before returning focus");
            ((string?)button.Attribute("Click")).Should().Be(handler);
        }
    }

    [Fact]
    public void HistoryPage_ResultHeaderIsTheNamedInteractivePeerThatOwnsDetails()
    {
        var xaml = XDocument.Parse(Read(
            "src/MediaMatch.App/Pages/HistoryPage.xaml"));
        var toggle = xaml.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == "HistoryRevertResultToggle");
        toggle.Name.LocalName.Should().Be("ToggleButton");
        ((string?)toggle.Attribute("AutomationProperties.Name")).Should().Contain("LastUndoSummary");
        ((string?)toggle.Parent!.Attribute("Visibility")).Should().Contain("ViewModel.HasUndoResults");
        var details = toggle.ElementsAfterSelf().Single(element => element.Name.LocalName == "ListView");
        ((string?)details.Attribute("Visibility")).Should().Contain("HistoryRevertResultToggle.IsChecked");
    }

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
