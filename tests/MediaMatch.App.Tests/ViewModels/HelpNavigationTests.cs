using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HelpNavigationTests
{
    private const string AutomationId = "AutomationProperties.AutomationId";

    [Fact]
    public void WalkthroughSteps_EachTargetResolvesOnItsOwnPageOrHomePanel()
    {
        var app = FindApp();
        var home = XElement.Load(Path.Combine(app, "Pages", "HomePage.xaml"));
        var pages = new Dictionary<string, XElement>
        {
            ["rename"] = home,
            ["history"] = XElement.Load(Path.Combine(app, "Pages", "HistoryPage.xaml")),
            ["settings"] = XElement.Load(Path.Combine(app, "Pages", "SettingsPage.xaml")),
            ["episodes"] = HomePanel("EpisodesPanel"),
            ["subtitles"] = HomePanel("SubtitlePanel")
        };

        var steps = HelpTopic.Steps;
        steps.Count.Should().BeInRange(8, 12);
        steps.Should().Equal(HelpTopic.Topics.Where(topic => topic.Page is not null));
        steps.Select(step => step.Page).Distinct().Should().BeEquivalentTo(pages.Keys);
        steps.Select(step => (step.Page, step.TargetId)).Should().OnlyHaveUniqueItems();
        foreach (var step in steps)
        {
            step.TargetId.Should().NotBeNullOrWhiteSpace("step '{0}' needs a target", step.Title);
            var target = pages[step.Page!].DescendantsAndSelf().Should().ContainSingle(
                element => (string?)element.Attribute(AutomationId) == step.TargetId,
                "step '{0}' must resolve '{1}' on '{2}'", step.Title, step.TargetId, step.Page).Which;
            if (step.Page == "settings")
            {
                target.Name.LocalName.Should().Be("SettingsCard", "the highlight must fit a single provider row");
                target.Descendants().Should().Contain(element => element.Name.LocalName == "PasswordBox",
                    "the API key step should point to the row where a key can be entered");
            }
        }

        XElement HomePanel(string name)
        {
            XNamespace controls = "using:MediaMatch.App.Controls";
            home.Descendants(controls + name).Should().ContainSingle("Home must host {0}", name);
            return XElement.Load(Path.Combine(app, "Controls", name + ".xaml"));
        }
    }

    [Fact]
    public void Help_IsImmediatelyAboveAboutWithAccessibleNameAccessKeyAndTooltip()
    {
        var window = XElement.Load(Path.Combine(FindApp(), "MainWindow.xaml"));
        var ns = window.Name.Namespace;
        var menu = window.Descendants(ns + "NavigationView.MenuItems").Single();
        var help = menu.Elements(ns + "NavigationViewItem").Should().ContainSingle(
            item => (string?)item.Attribute(AutomationId) == "MainNavigationHelp").Which;

        ((string?)help.ElementsAfterSelf().FirstOrDefault()?.Attribute(AutomationId))
            .Should().Be("MainNavigationAbout");
        ((string?)help.Attribute("Tag")).Should().Be("help");
        ((string?)help.Attribute("AutomationProperties.Name")).Should().NotBeNullOrWhiteSpace();
        ((string?)help.Attribute("ToolTipService.ToolTip")).Should().NotBeNullOrWhiteSpace();
        var accessKey = (string?)help.Attribute("AccessKey");
        accessKey.Should().NotBeNullOrWhiteSpace();
        menu.Descendants().Attributes("AccessKey").Should().ContainSingle(
            key => string.Equals(key.Value, accessKey, StringComparison.OrdinalIgnoreCase),
            "the Help access key must not conflict with another menu item");
    }

    private static string FindApp()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "MediaMatch.slnx")))
                return Path.Combine(dir.FullName, "src", "MediaMatch.App");
        throw new DirectoryNotFoundException("Could not locate MediaMatch.slnx.");
    }
}
