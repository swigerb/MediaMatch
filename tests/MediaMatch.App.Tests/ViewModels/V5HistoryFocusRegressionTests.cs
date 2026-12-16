using System.Xml.Linq;
using FluentAssertions;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class V5HistoryFocusRegressionTests
{
    [Fact]
    public void UndoResult_FocusesAVisibleSystemFocusTargetInsideHistory()
    {
        var xaml = XDocument.Parse(Read(
            "src/MediaMatch.App/Pages/HistoryPage.xaml"));
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var sessionList = xaml.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") ==
                "HistorySessionList");
        var code = Read("src/MediaMatch.App/Pages/HistoryPage.xaml.cs");

        sessionList.Name.LocalName.Should().Be("ListView");
        ((string?)sessionList.Attribute("IsTabStop")).Should().Be("True");
        ((string?)sessionList.Attribute("UseSystemFocusVisuals")).Should().Be("True");
        code.Should().Contain(
            "LiveRegionAnnouncer.Raise(LastUndoSummaryText, text)");
        code.Should().Contain(
            "HistorySessionList.Focus(FocusState.Programmatic)");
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
