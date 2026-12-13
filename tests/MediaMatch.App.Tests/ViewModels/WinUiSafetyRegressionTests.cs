using System.Xml.Linq;
using FluentAssertions;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class WinUiSafetyRegressionTests
{
    [Theory]
    [InlineData("ExpressionEditorDialog.xaml")]
    [InlineData("MatchSelectionDialog.xaml")]
    public void DialogChoices_ExposeAccessibleNames(string fileName)
    {
        var document = XDocument.Parse(Read($"src/MediaMatch.App/Dialogs/{fileName}"));
        var choices = document.Descendants()
            .Where(element => element.Name.LocalName is "RadioButton" or "ListView")
            .ToList();

        choices.Should().NotBeEmpty();
        foreach (var choice in choices)
        {
            var name = (string?)choice.Attribute("AutomationProperties.Name");
            name.Should().NotBeNullOrWhiteSpace(
                $"{choice.Name.LocalName} choices in {fileName} must be identifiable to screen readers");
        }
    }

    [Fact]
    public void SfvPanel_UsesControlLocalVisibilityWithoutSwallowingBindingErrors()
    {
        var xaml = Read("src/MediaMatch.App/Controls/SfvPanel.xaml");
        var codeBehind = Read("src/MediaMatch.App/Controls/SfvPanel.xaml.cs");

        xaml.Should().NotContain("StaticResource BoolToVisibility");
        xaml.Should().Contain("local:SfvPanel.BoolToVisibility");
        codeBehind.IndexOf("ViewModel = new SfvPanelViewModel()", StringComparison.Ordinal)
            .Should().BeLessThan(
                codeBehind.IndexOf("InitializeComponent()", StringComparison.Ordinal));
        codeBehind.Should().NotContain("catch (Exception ex)");
        codeBehind.Should().NotContain("Log.Error");
    }

    [Fact]
    public void NarrowLayouts_ReflowInsteadOfMeasuringHorizontalRows()
    {
        var subtitle = Read("src/MediaMatch.App/Controls/SubtitlePanel.xaml");
        var history = Read("src/MediaMatch.App/Pages/HistoryPage.xaml");

        subtitle.Should().Contain("MinWindowWidth=\"720\"");
        var subtitleDocument = XDocument.Parse(subtitle);
        var presentationNamespace = subtitleDocument.Root!.Name.Namespace;
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var searchBox = subtitleDocument.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "SearchTextBox");
        var toolbarColumnCount = searchBox.Parent!
            .Element(presentationNamespace + "Grid.ColumnDefinitions")!.Elements().Count();
        var searchSpan = subtitleDocument.Descendants(presentationNamespace + "Setter")
            .Single(element => (string?)element.Attribute("Target") == "SearchTextBox.(Grid.ColumnSpan)");
        ((int?)searchSpan.Attribute("Value")).Should().Be(toolbarColumnCount,
            "the narrow search row should span the entire toolbar");
        subtitle.Should().Contain("Target=\"LanguageSelector.(Grid.Row)\" Value=\"1\"");
        subtitle.Should().Contain("Target=\"FindSubtitlesButton.(Grid.Row)\" Value=\"1\"");
        subtitle.Should().NotContain("<StackPanel Grid.Row=\"0\" Orientation=\"Horizontal\"");
        history.Should().NotContain("MaxWidth=\"400\"");
        history.Should().Contain("<Grid Grid.Row=\"0\" ColumnSpacing=\"8\">");
        history.Should().Contain("MinWidth=\"0\"");
    }

    [Fact]
    public void SettingsLoadFailure_PreservesVisibleRetryAndDisablesUnsavedForm()
    {
        var xaml = Read("src/MediaMatch.App/Pages/SettingsPage.xaml");
        var viewModel = Read("src/MediaMatch.App/ViewModels/SettingsViewModel.cs");

        var codeBehind = Read("src/MediaMatch.App/Pages/SettingsPage.xaml.cs");
        xaml.Should().Contain("IsClosable=\"False\"");
        codeBehind.Should().Contain("SettingsNotification.ActionButton");
        codeBehind.Should().Contain("Command = ViewModel.LoadSettingsCommand");
        codeBehind.Should().Contain("\"RetryLoadSettingsButton\"");
        codeBehind.Should().Contain(
            "SettingsNotification.IsClosable = ViewModel.HasLoadedSettings");
        viewModel.Should().Contain(
            "[RelayCommand(CanExecute = nameof(CanSaveSettings))]");
        viewModel.Should().Contain("if (!CanSaveSettings)");
        viewModel.Should().Contain("Values shown are not your saved settings");
    }

    [Fact]
    public void HomePage_UsesThemeStatesAndNamesEveryStaticMenuItem()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var document = XDocument.Parse(xaml);
        var menuItems = document
            .Descendants()
            .Where(element =>
                element.Name.LocalName is "MenuFlyoutItem" or "MenuFlyoutSubItem")
            .ToList();

        menuItems.Should().NotBeEmpty();
        foreach (var menuItem in menuItems)
        {
            var automationName = (string?)menuItem.Attribute("AutomationProperties.Name");
            automationName.Should().NotBeNullOrWhiteSpace()
                .And.Be((string?)menuItem.Attribute("Text"));
        }
        xaml.Should().NotContain("MatchModeBrush");
        xaml.Should().Contain("{ThemeResource AccentFillColorDefaultBrush}");
        xaml.Should().Contain("{ThemeResource SystemFillColorCautionBrush}");
        xaml.Should().Contain("{ThemeResource SystemFillColorCriticalBrush}");
        xaml.Should().Contain("{ThemeResource SystemFillColorSuccessBrush}");
        xaml.Should().NotContain("Color=\"#");
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var modeStates = document.Descendants()
            .Single(element => element.Attribute(xamlNamespace + "Name")?.Value == "MatchModeVisualStates");
        var stateRootName = (string?)modeStates.Parent!.Parent!.Attribute(xamlNamespace + "Name");
        stateRootName.Should().Be("HomeLayoutRoot",
            "GoToState(Page, ...) resolves groups on the page's content root, not the Page");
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

        throw new DirectoryNotFoundException("Could not locate the MediaMatch repository root.");
    }
}
