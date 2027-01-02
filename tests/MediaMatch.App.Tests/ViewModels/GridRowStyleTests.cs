using System.Xml.Linq;
using FluentAssertions;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class GridRowStyleTests
{
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] GridBrushes =
        ["GridRowSeparatorBrush", "GridRowAlternateBackgroundBrush", "GridHeaderSeparatorBrush"];

    [Fact]
    public void GridRowStyles_EveryTheme_DefinesLinesAndShadingFromThemeTokens()
    {
        var styles = XDocument.Parse(Read("src/MediaMatch.App/Styles/GridRowStyles.xaml"));
        var themes = styles.Descendants()
            .Where(element => element.Parent?.Name.LocalName == "ResourceDictionary.ThemeDictionaries")
            .ToDictionary(element => (string)element.Attribute(XamlNamespace + "Key")!);

        themes.Keys.Should().BeEquivalentTo("Light", "Dark", "HighContrast");
        foreach (var theme in themes.Values)
        {
            theme.Elements().Select(element => (string?)element.Attribute(XamlNamespace + "Key"))
                .Should().BeEquivalentTo(GridBrushes);
        }

        var highContrast = themes["HighContrast"].Elements().ToDictionary(
            element => (string)element.Attribute(XamlNamespace + "Key")!,
            element => (string?)element.Attribute("ResourceKey"));
        highContrast["GridRowSeparatorBrush"].Should().StartWith("SystemColor",
            "high contrast lines use the user's system colors");
        highContrast["GridHeaderSeparatorBrush"].Should().StartWith("SystemColor");
        highContrast["GridRowAlternateBackgroundBrush"].Should().Be("SubtleFillColorTransparentBrush",
            "shading would cover the system hover color, so high contrast has none");
        styles.ToString().Should().NotContain("Color=\"#",
            "grid lines and shading must follow the theme rather than fixed colors");
    }

    [Fact]
    public void GridRowStyles_HeaderAndRows_ShareColumnPaddingAndCenterCells()
    {
        var styles = XDocument.Parse(Read("src/MediaMatch.App/Styles/GridRowStyles.xaml"));

        static (string Left, string Right) Sides(string thickness)
        {
            var parts = thickness.Split(',');
            return (parts[0], parts[2]);
        }

        Sides(Resource(styles, "GridRowPadding").Value)
            .Should().Be(Sides(Resource(styles, "GridHeaderPadding").Value),
                "header labels must start where their column's cells start");
        Setter(styles, "GridCellCheckBoxStyle", "MinWidth").Should().Be("0",
            "WinUI's 120 px label minimum left a wide gap after a row's check box");
        Setter(styles, "GridCellCheckBoxStyle", "VerticalAlignment").Should().Be("Center");
        Setter(styles, "GridCellTextStyle", "VerticalAlignment").Should().Be("Center");
        Setter(styles, "GridHeaderTextStyle", "VerticalAlignment").Should().Be("Center");
        Setter(styles, "GridCellTextStyle", "FontSize").Should().BeNull(
            "cells follow the Font size setting");
        Setter(styles, "GridRowStyle", "BorderThickness").Should().Be("0,0,0,1");
        Setter(styles, "GridRowStyle", "BorderBrush").Should().Be("{ThemeResource GridRowSeparatorBrush}");
        Setter(styles, "GridHeaderRowStyle", "BorderBrush").Should().Be("{ThemeResource GridHeaderSeparatorBrush}");
        Setter(styles, "GridRowListViewItemStyle", "Padding").Should().Be("0",
            "the row Grid owns the padding so rows and header measure from the same edge");
    }

    [Fact]
    public void App_MergesGridRowStylesAfterTheControlResources()
    {
        var app = XDocument.Parse(Read("src/MediaMatch.App/App.xaml"));
        var merged = app.Descendants()
            .Single(element => element.Name.LocalName == "ResourceDictionary.MergedDictionaries")
            .Elements()
            .ToList();

        var controls = merged.FindIndex(element => element.Name.LocalName == "XamlControlsResources");
        var grid = merged.FindIndex(element =>
            (string?)element.Attribute("Source") == "ms-appx:///Styles/GridRowStyles.xaml");
        controls.Should().BeGreaterThanOrEqualTo(0);
        grid.Should().BeGreaterThan(controls,
            "the grid styles are based on WinUI's default check box and list item styles");
    }

    [Fact]
    public void SubtitlePanel_Results_UseTheSharedGridRowStyle()
    {
        var panel = XDocument.Parse(Read("src/MediaMatch.App/Controls/SubtitlePanel.xaml"));
        var presentation = panel.Root!.Name.Namespace;
        var list = panel.Descendants(presentation + "ListView").Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "SubtitleResultsList");
        var header = panel.Descendants(presentation + "Grid").Single(element =>
            (string?)element.Attribute(XamlNamespace + "Name") == "SubtitleResultsHeader");
        var row = list.Descendants(presentation + "DataTemplate").Single()
            .Element(presentation + "Grid")!;

        ((string?)list.Attribute("ItemContainerStyle")).Should().Be("{StaticResource GridRowListViewItemStyle}");
        ((string?)list.Attribute("{using:MediaMatch.App.Styles}GridRows.AlternateBackground"))
            .Should().Be("{ThemeResource GridRowAlternateBackgroundBrush}");
        list.Descendants(presentation + "ListView.HeaderTemplate").Should().BeEmpty(
            "the column header stays visible above the scrolling rows");
        ((string?)header.Attribute("Style")).Should().Be("{StaticResource GridHeaderRowStyle}");
        ((string?)row.Attribute("Style")).Should().Be("{StaticResource GridRowStyle}");
        row.Attribute("Background").Should().BeNull("GridRows paints every other row's background");
        Columns(header).Should().Equal(Columns(row), "each label must sit over its column");
        Columns(row)[1].Should().Be("*", "the title takes the spare width");

        var checkBox = row.Element(presentation + "CheckBox")!;
        ((string?)checkBox.Attribute("Style")).Should().Be("{StaticResource GridCellCheckBoxStyle}");
        row.Elements()
            .Where(element => !element.Name.LocalName.Contains('.'))
            .Should().OnlyContain(cell =>
                (string?)cell.Attribute("VerticalAlignment") == "Center" ||
                (string?)cell.Attribute("Style") == "{StaticResource GridCellTextStyle}" ||
                (string?)cell.Attribute("Style") == "{StaticResource GridCellCheckBoxStyle}",
                "every cell is centered in its row");

        var rows = panel.Root!.Element(presentation + "Grid")!
            .Element(presentation + "Grid.RowDefinitions")!.Elements()
            .Select(definition => (string?)definition.Attribute("Height"))
            .ToList();
        var resultsRow = list.Ancestors(presentation + "Border").First();
        rows[(int)resultsRow.Attribute("Grid.Row")!].Should().Be("*",
            "the results fill the page height, so the rows scroll inside it and stay virtualized");
        rows.Count(height => height == "*").Should().Be(1);
    }

    private static List<string?> Columns(XElement grid) =>
        grid.Elements()
            .Single(element => element.Name.LocalName == "Grid.ColumnDefinitions")
            .Elements()
            .Select(column => (string?)column.Attribute("Width"))
            .ToList();

    private static XElement Resource(XDocument document, string key) =>
        document.Root!.Elements().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Key") == key);

    private static string? Setter(XDocument document, string styleKey, string property) =>
        Resource(document, styleKey).Elements()
            .Where(element => element.Name.LocalName == "Setter" &&
                              (string?)element.Attribute("Property") == property)
            .Select(element => (string?)element.Attribute("Value"))
            .SingleOrDefault();

    private static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(FindRepositoryRoot(), relativePath));

    private static string FindRepositoryRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
                    return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not locate the MediaMatch repository root.");
    }
}
