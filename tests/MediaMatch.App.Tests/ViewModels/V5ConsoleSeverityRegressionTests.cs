using System.Xml.Linq;
using FluentAssertions;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class V5ConsoleSeverityRegressionTests
{
    [Fact]
    public void StatusStates_AreOwnedByTheContentRootAndUseAnInertGlyph()
    {
        var document = XDocument.Parse(Read(
            "src/MediaMatch.App/Controls/CommandConsolePane.xaml"));
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var contentRoot = document.Root!.Elements()
            .Single(element => element.Name.LocalName == "Border");
        var stateGroup = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "VisualStateGroup" &&
                (string?)element.Attribute(xamlNamespace + "Name") ==
                    "StatusSeverityStates");

        stateGroup.Parent!.Name.LocalName.Should()
            .Be("VisualStateManager.VisualStateGroups");
        stateGroup.Parent.Parent.Should().BeSameAs(contentRoot);
        stateGroup.Descendants().Should().Contain(element =>
            (string?)element.Attribute("Target") == "CommandConsoleStatus.Foreground" &&
            element.Attribute("Value")!.Value ==
                "{ThemeResource SystemFillColorCriticalBrush}");
        stateGroup.Descendants().Should().Contain(element =>
            (string?)element.Attribute("Target") ==
                "CommandConsoleStatusErrorIcon.Visibility" &&
            element.Attribute("Value")!.Value == "Visible");
        var errorIcon = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") ==
                "CommandConsoleStatusErrorIcon");
        var defaultVisibility = errorIcon.Attribute("Visibility");
        defaultVisibility.Should().NotBeNull();
        defaultVisibility!.Value.Should().Be("Collapsed");
        errorIcon
            .Attribute("AutomationProperties.AccessibilityView")!.Value
            .Should().Be("Raw");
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
