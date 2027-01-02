using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class WinUiSafetyRegressionTests
{
    [Fact]
    public void MainWindow_FooterAndConsoleLayoutKeepUsableMinimumSizes()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/MainWindow.xaml"));
        var navigation = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "NavigationView" &&
                (string?)element.Attribute("AutomationProperties.Name") == "Main navigation");

        ((int?)navigation.Attribute("OpenPaneLength")).Should().BeGreaterThanOrEqualTo(240);

        var contentRows = navigation.Parent!
            .Element(document.Root!.Name.Namespace + "Grid.RowDefinitions");

        contentRows.Should().NotBeNull();
        var rows = contentRows!.Elements().ToList();
        rows[0].Attribute("Height").Should().NotBeNull();
        var shellRows = navigation.Parent.Parent!
            .Element(document.Root.Name.Namespace + "Grid.RowDefinitions")!.Elements().ToArray();
        shellRows[2].Attribute("Height")!.Value.Should().Be("Auto");
        var minimumChrome = (int)shellRows[0].Attribute("Height")! + (int)shellRows[2].Attribute("MinHeight")!;
        var pageMinimum = (int)rows[0].Attribute("MinHeight")!;
        pageMinimum.Should().BeGreaterThanOrEqualTo(300);
        rows[1].Attribute("Height")!.Value.Should().Be("Auto");
        var splitterHeight = (int)document.Descendants()
            .Single(element => element.Name.LocalName == "GridSplitter").Attribute("Height")!;
        const int consoleMinimum = 220;
        (minimumChrome + pageMinimum + splitterHeight + consoleMinimum).Should()
            .BeLessThanOrEqualTo(640 - 10, "the minimum window must also fit the non-client frame");
        Read("src/MediaMatch.App/MainWindow.xaml.cs").Should().Contain("FooterRow.ActualHeight",
            "the console must reserve the wrapped footer's measured height");
        rows[2].Attribute("Height")!.Value.Should().Be("0");

        var logButton = document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == "LogViewerButton");
        ((int?)logButton.Attribute("MinWidth")).Should().BeGreaterThanOrEqualTo(32);
        ((int?)logButton.Attribute("MinHeight")).Should().BeGreaterThanOrEqualTo(32);
    }

    [Fact]
    public void MainWindow_TitleBarTemplate_IsAppliedBeforeTheWindowCanBeMinimized()
    {
        var code = Read("src/MediaMatch.App/MainWindow.xaml.cs");
        var constructor = code[code.IndexOf("public MainWindow()", StringComparison.Ordinal)..
            code.IndexOf("GetDpiForWindow(nint", StringComparison.Ordinal)];

        constructor.Should().Contain("AppTitleBar.ApplyTemplate();",
            "WinUI ends the app when it applies this template in a minimized window");
    }

    [Fact]
    public void HomePage_PairedReviewAndMinimumLayoutKeepUsableBounds()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var presentationNamespace = document.Root!.Name.Namespace;
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");

        var pairedList = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "PairedReviewList");
        pairedList.Descendants()
            .Should().Contain(element =>
                element.Name.LocalName == "Grid" &&
                (string?)element.Attribute("MinHeight") == "56");

        var minimum = document.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "MinimumPageLayout");
        var trigger = minimum.Descendants(presentationNamespace + "AdaptiveTrigger").Single();
        ((string?)trigger.Attribute("MinWindowWidth")).Should().Be("520");

        document.Descendants().Should().NotContain(element =>
            element.Name.LocalName == "SelectorBar" ||
            element.Name.LocalName == "SelectorBarItem");

        // Presets shares the command bar's row, right of the bar; only the narrowest layout moves it below.
        XElement Named(string name) => document.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == name);
        var presets = Named("PresetsPanel");
        presets.Parent.Should().BeSameAs(Named("RenameCommandRow"));
        Named("FileMatchingCommandBar").Parent.Should().BeSameAs(presets.Parent);
        ((string?)presets.Attribute("Grid.Column")).Should().Be("1");
        ((string?)presets.Attribute("Grid.Row")).Should().BeNull();
        ((string?)Named("RenameCommandRow").Attribute("Grid.Row")).Should().Be("2");
        Dictionary<string, string?> PresetsSetters(string state) => Named(state).Descendants()
            .Where(element => element.Name.LocalName == "Setter" &&
                ((string?)element.Attribute("Target"))!.StartsWith("PresetsPanel.", StringComparison.Ordinal))
            .ToDictionary(element => (string)element.Attribute("Target")!, element => (string?)element.Attribute("Value"));
        PresetsSetters("NarrowPageLayout").Should().Equal(new Dictionary<string, string?>
        {
            ["PresetsPanel.(Grid.Row)"] = "1",
            ["PresetsPanel.(Grid.Column)"] = "0",
            ["PresetsPanel.HorizontalAlignment"] = "Left"
        });
        PresetsSetters("MinimumPageLayout").Should().BeEmpty();
        PresetsSetters("ShortPageHeight").Should().Equal(new Dictionary<string, string?>
        {
            ["PresetsPanel.Margin"] = "0,4,0,0"
        });
        Named("HomeContentGrid").Elements().Should().NotContain(element =>
            (string?)element.Attribute("Grid.Row") == "1",
            "the dedicated Presets row is gone");
    }

    [Fact]
    public void HomePage_StandardPair_AccountsForNestedPaddingAndSeparatorAt150Percent()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var x = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        XElement Named(string name) => document.Descendants().Single(element =>
            (string?)element.Attribute(x + "Name") == name);

        var row = Named("PairedReviewRow");
        var source = Named("PairedSourceCard");
        var proposal = Named("PairedReviewCard");
        var container = Named("PairedReviewList").Descendants().Single(element =>
            (string?)element.Attribute("TargetType") == "ListViewItem");
        var settings = container.Elements().ToDictionary(
            setter => (string)setter.Attribute("Property")!, setter => (string)setter.Attribute("Value")!);
        settings["Padding"].Should().Be("0");
        settings["Margin"].Should().Be("0");
        settings["MinHeight"].Should().Be("0");
        settings["HorizontalContentAlignment"].Should().Be("Stretch");
        ((string?)row.Attribute("BorderThickness")).Should().Be("1");
        ((string?)row.Attribute("BorderBrush")).Should().Be("{ThemeResource CardStrokeColorDefaultBrush}");
        ((string?)row.Attribute("CornerRadius")).Should().Be("{ThemeResource OverlayCornerRadius}");
        ((string?)row.Attribute("Background")).Should().Be("{ThemeResource CardBackgroundFillColorDefaultBrush}");
        var inclusion = source.Descendants().Single(element => element.Name.LocalName == "CheckBox");
        ((int?)inclusion.Attribute("MinWidth")).Should().Be(32);
        ((int?)inclusion.Attribute("MinHeight")).Should().Be(32);
        ((int?)inclusion.Attribute("Grid.RowSpan")).Should().Be(2);
        var buttons = proposal.Descendants().Where(element => element.Name.LocalName == "Button").ToArray();
        buttons.Should().HaveCount(5).And.OnlyContain(button =>
            (int?)button.Attribute("Height") == 32 &&
            ((int?)button.Attribute("Width") ?? (int?)button.Attribute("MinWidth")) == 32);
        var fixMatch = buttons.Single(button =>
            (string?)button.Attribute("AutomationProperties.AutomationId") == "MatchByProviderIdButton");
        fixMatch.Attribute("Width").Should().BeNull("the Fix match label must never be clipped");
        fixMatch.Descendants().Should().Contain(element =>
            (string?)element.Attribute(x + "Uid") == "HomePageFixMatchText" &&
            (string?)element.Attribute("Text") == "Fix match…");
        // The status and every button are centered on the whole card, not on its first two lines.
        var centered = buttons.Where(button => button.Parent == proposal)
            .Append(Named("ReviewStatusBadge"))
            .Append(fixMatch.Ancestors().First(element => element.Parent == proposal))
            .ToArray();
        centered.Should().HaveCount(4).And.OnlyContain(element =>
            (int?)element.Attribute("Grid.RowSpan") == 5 &&
            (string?)element.Attribute("VerticalAlignment") == "Center");
        new[] { source, proposal }.Should().OnlyContain(card =>
            (string?)card.Attribute("VerticalAlignment") == "Center");
        ((string?)inclusion.Attribute("VerticalAlignment")).Should().Be("Center");
        ((string?)Named("RemovePairButton").Attribute("Opacity")).Should().BeNull(
            "the remove button is always visible, not only on hover or focus");
        row.Attributes().Select(attribute => attribute.Name.LocalName)
            .Should().NotContain(["PointerEntered", "PointerExited", "GotFocus", "LostFocus"]);

        // MinHeight alone missed the measured 88 px pitch: both cards added vertical padding.
        const double sourceContent = 20 + 16; // Body + caption, taller than one 32 DIP input.
        const double proposalContent = 20 + 18; // The operation pill's outline adds 2 DIP to the caption.
        var artwork = Named("PairedArtwork");
        ((int?)artwork.Attribute("Width"), (int?)artwork.Attribute("Height")).Should().Be((32, 46));
        ((string?)artwork.Attribute("Margin")).Should().Be(
            "{x:Bind local:HomePage.ArtworkMargin(ReviewLayout.IsWide), Mode=OneWay}");
        ((string?)artwork.Attribute("VerticalAlignment")).Should().Be(
            "{x:Bind local:HomePage.ArtworkVerticalAlignment(ReviewLayout.IsWide), Mode=OneWay}");
        Read("src/MediaMatch.App/Pages/HomePage.xaml.cs").Should().Contain("new(8, isWide ? 4 : 31, 0, 2);")
            .And.Contain("isWide ? VerticalAlignment.Center : VerticalAlignment.Top;");
        var chrome = Vertical(row, "Margin") + Vertical(row, "BorderThickness");
        var sourceHeight = sourceContent + Vertical(source, "Padding");
        var proposalHeight = proposalContent + Vertical(proposal, "Padding");
        var wide = Math.Max((double)row.Attribute("MinHeight")!,
            chrome + Math.Max(4 + 46 + 2, Math.Max(sourceHeight, proposalHeight)));
        var stacked = chrome + Math.Max(31 + 46 + 2, sourceHeight + proposalHeight);
        wide.Should().BeLessThanOrEqualTo(HomePageLayoutMetrics.CompactReviewRowHeight);
        (8 * Math.Ceiling(wide * 1.5)).Should().BeLessThanOrEqualTo(703);
        var warning = Math.Max(wide, chrome + proposalHeight + 16); // The artwork absorbs most of this line.
        (7 * Math.Ceiling(wide * 1.5) + Math.Ceiling(warning * 1.5)).Should().BeLessThanOrEqualTo(703,
            "a single-line warning should fit alongside seven clean pairs without clipping");
        (3 * Math.Ceiling(stacked * 1.5)).Should().BeLessThanOrEqualTo(
            HomePageLayoutMetrics.ListViewportMinimum(0, isStacked: true) * 1.5);
        // At 520×640 DIP the real list was 413 physical pixels high. S01E03 used
        // one more filename line than S01E01; keep that line, not a two-line cap.
        const int extraTitleLinePixels = 206 - 177;
        (3 * Math.Ceiling(stacked * 1.5) + extraTitleLinePixels).Should().BeLessThanOrEqualTo(413,
            "the clean S01E01, S01E03 and S01E04 pairs should fit including the wrapped title");
        row.DescendantsAndSelf().Where(element => element.Name.LocalName == "Grid")
            .Should().OnlyContain(grid => grid.Attribute("Height") == null && grid.Attribute("MaxHeight") == null,
                "long names, scaled text, warnings and conflict actions must still grow the pair");

        static double Vertical(XElement element, string attribute) =>
            element.Attribute(attribute)!.Value.Split(',').Select(System.Xml.XmlConvert.ToDouble).ToArray() switch
            {
                [var all] => 2 * all,
                [_, var vertical] => 2 * vertical,
                [_, var top, _, var bottom] => top + bottom,
                _ => throw new InvalidOperationException($"Unexpected {attribute} on {element.Name}")
            };
    }

    [Fact]
    public void ExpressionEditor_UnknownTokenValidationWrapsInRemainingColumn()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Dialogs/ExpressionEditorDialog.xaml"));
        var validation = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "TextBlock" &&
                (string?)element.Attribute("Text") ==
                "{x:Bind ViewModel.ValidationMessage, Mode=OneWay}");

        ((string?)validation.Attribute("TextWrapping")).Should().Be("Wrap");
        var grid = validation.Ancestors()
            .Single(element => element.Name.LocalName == "Grid");
        grid.Descendants()
            .Where(element => element.Name.LocalName == "ColumnDefinition")
            .Should().Contain(element =>
                (string?)element.Attribute("Width") == "*",
                "validation text must have a flexible column for wrapping");
    }

    [Fact]
    public void EditorValidationMessagesExposeAccessibleDescriptionsAndThemeAwareBrushes()
    {
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var expression = XDocument.Parse(
            Read("src/MediaMatch.App/Dialogs/ExpressionEditorDialog.xaml"));
        var expressionValidation = expression.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "ExpressionValidationMessage");

        ((string?)expressionValidation.Attribute("AutomationProperties.Name"))
            .Should().Be("{x:Bind ViewModel.ValidationMessage, Mode=OneWay}");
        ((string?)expressionValidation.Attribute("AutomationProperties.LiveSetting"))
            .Should().Be("Polite");

        var preset = XDocument.Parse(
            Read("src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml"));
        var presetValidation = preset.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "PresetNameValidationInfoBar");

        ((string?)presetValidation.Attribute("AutomationProperties.Name"))
            .Should().Be("{x:Bind ViewModel.NameValidationMessage, Mode=OneWay}");
        ((string?)presetValidation.Attribute("AutomationProperties.LiveSetting"))
            .Should().Be("Polite");

        // Validation colors must come from ThemeResource style setters so they follow the
        // dialog's ActualTheme (root RequestedTheme override, High Contrast), not the app theme.
        var expressionXaml = Read("src/MediaMatch.App/Dialogs/ExpressionEditorDialog.xaml");
        var styleSetters = expression.Descendants().Where(element => element.Name.LocalName == "Setter")
            .Where(setter => (string?)setter.Attribute("Property") == "Foreground")
            .Select(setter => (string?)setter.Attribute("Value"))
            .ToList();
        styleSetters.Should().Contain("{ThemeResource SystemFillColorSuccessBrush}");
        styleSetters.Should().Contain("{ThemeResource SystemFillColorCriticalBrush}");
        expressionValidation.Attribute("Foreground").Should().BeNull();
        ((string?)expressionValidation.Attribute("Style"))
            .Should().Be("{x:Bind ValidationMessageStyle(ViewModel.IsValid), Mode=OneWay}");
        expressionXaml.Should().Contain("{x:Bind ValidationIconStyle(ViewModel.IsValid), Mode=OneWay}");
        expressionXaml.Should().NotContain("ValidationBrush(");

        var codeBehind = Read("src/MediaMatch.App/Dialogs/ExpressionEditorDialog.xaml.cs");
        codeBehind.Should().NotContain("Colors.Green").And.NotContain("Colors.Red");
        codeBehind.Should().NotContain("Application.Current.Resources");
        codeBehind.Should().Contain(
            "AutomationProperties.GetDescribedBy(ExpressionTextBox)");
        codeBehind.Should().Contain(".Add(ExpressionValidationMessage)");
        codeBehind.Should().Contain("LiveRegionAnnouncer.Raise")
            .And.Contain("ExpressionValidationMessage,");
        var presetCodeBehind = Read(
            "src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml.cs");
        presetCodeBehind.Should().Contain(
            "AutomationProperties.GetDescribedBy(PresetNameTextBox)");
        presetCodeBehind.Should().Contain(".Add(PresetNameValidationInfoBar)");
        presetCodeBehind.Should().NotContain(
            "LiveRegionAnnouncer.Raise(" +
            "PresetNameValidationInfoBar,",
            "the validation InfoBar owns its native notification");
    }

    [Fact]
    public void PresetManager_PresetItemsExposePresetNamedAutomationContracts()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Dialogs/PresetManagerDialog.xaml"));

        document.Descendants()
            .Should().Contain(element =>
                element.Name.LocalName == "Grid" &&
                (string?)element.Attribute("AutomationProperties.Name") ==
                "{x:Bind dialogs:PresetManagerDialog.PresetDisplayName(Name), Mode=OneTime}");

        var buttons = document.Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .ToList();
        buttons.Should().Contain(element =>
            (string?)element.Attribute("AutomationProperties.Name") ==
            "{x:Bind dialogs:PresetManagerDialog.EditPresetAutomationName(Name), Mode=OneTime}");
        buttons.Should().Contain(element =>
            (string?)element.Attribute("AutomationProperties.Name") ==
            "{x:Bind dialogs:PresetManagerDialog.DeletePresetAutomationName(Name), Mode=OneTime}");

        var codeBehind = Read("src/MediaMatch.App/Dialogs/PresetManagerDialog.xaml.cs");
        codeBehind.Should().Contain("string.IsNullOrWhiteSpace(name) ? UiText.Get(\"ConfigUnnamed\") : name.Trim()");
        codeBehind.Should().Contain("UiText.Format(\"ConfigEditNamed\", PresetDisplayName(name))");
        codeBehind.Should().Contain("UiText.Format(\"ConfigDeleteNamed\", PresetDisplayName(name))");
        UiText.Format("ConfigEditNamed", "Plex").Should().Be("Edit preset Plex");
        UiText.Format("ConfigDeleteNamed", "Plex").Should().Be("Delete preset Plex");
        codeBehind.Should().Contain("PresetManagerSession.RunAsync");
        codeBehind.Should().Contain("TakePendingAction");
        codeBehind.Should().NotContain("_suppressNextClose");
        codeBehind.Should().NotContain("TaskCompletionSource");
    }

    [Fact]
    public void PresetEditor_UsesScrollableLivePreviewAndExplicitAutomationContracts()
    {
        var xaml = Read("src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml");
        var document = XDocument.Parse(xaml);

        document.Descendants()
            .Should().Contain(element =>
                element.Name.LocalName == "ScrollViewer" &&
                (string?)element.Attribute("VerticalScrollBarVisibility") == "Auto" &&
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                    "PresetEditorScrollViewer");
        document.Descendants()
            .Should().Contain(element =>
                element.Name.LocalName == "TextBox" &&
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                    "PresetRenamePattern" &&
                (string?)element.Attribute("PlaceholderText") != null &&
                ((string)element.Attribute("PlaceholderText")!).Contains(
                    "{n}/Season {s00}/{n} - {s00e00} - {t}{extension}",
                    StringComparison.Ordinal) == true);
        document.Descendants()
            .Should().Contain(element =>
                element.Name.LocalName == "Button" &&
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                    "EditPresetExpression" &&
                (string?)element.Attribute("Click") == "EditExpression_Click");
        xaml.Should().Contain("PresetExpressionPreview");
        xaml.Should().Contain("PresetOptionsExpander");
        xaml.Should().NotContain("Preview feature");
    }

    [Fact]
    public void PresetManager_UsesCloseOnlyAndPersistsWithinSession()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Dialogs/PresetManagerDialog.xaml"));
        var dialog = document.Root!;

        ((string?)dialog.Attribute("CloseButtonText")).Should().Be("Done");
        dialog.Attribute("PrimaryButtonText").Should().BeNull();

        var codeBehind = Read(
            "src/MediaMatch.App/Dialogs/PresetManagerDialog.xaml.cs");
        codeBehind.Should().Contain("_persistPresets");
        codeBehind.Should().Contain("PresetManagerPendingAction.Delete(index)");

        var home = Read("src/MediaMatch.App/ViewModels/HomeViewModel.cs");
        home.Should().Contain("PresetManagerSession.SavePresetsAsync");
        home.Should().Contain("await dialog.ShowManagedAsync(cancellationToken)");
    }

    [Fact]
    public void PresetMenu_HintsExplainFolderProviderAndShortcut()
    {
        var home = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");

        home.Should().Contain("AutomationProperties.SetHelpText(item, hint)");
        home.Should().Contain(
            "item.Resources[\"MenuFlyoutItemTextTrimming\"] =")
            .And.Contain("TextTrimming.CharacterEllipsis");
        home.Should().Contain("ToolTipService.SetToolTip(item, $\"{preset.Name}\\n{hint}\")");
        home.Should().Contain("KeyboardAcceleratorTextOverride = canonicalShortcut");
        home.Should().Contain("AddPresetAccelerator");
        home.Should().Contain("UiText.Format(\"HomePresetMenuHint\", inputFolder, provider, output, shortcut)");
        UiText.Format("HomePresetMenuHint", "a", "b", "c", "d").Should()
            .Contain("Folder: a").And.Contain("Provider: b").And.Contain("Shortcut: d");
    }

    [Fact]
    public void PresetFlyout_IsTriggerAnchoredAndRegistersOwnedAccelerators()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var document = XDocument.Parse(xaml);
        var flyout = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(XNamespace.Get(
                    "http://schemas.microsoft.com/winfx/2006/xaml") + "Name") ==
                "PresetsFlyout");

        ((string?)flyout.Attribute("Placement"))
            .Should().Be("BottomEdgeAlignedRight");
        ((string?)flyout.Attribute("Closed"))
            .Should().Be("PresetsFlyout_Closed");
        ((string?)flyout.Descendants()
                .Single(element => element.Name.LocalName == "Style")
                .Elements()
                .First(element =>
                    (string?)element.Attribute("Property") == "MaxWidth")
                .Attribute("Value"))
            .Should().Be("520");

        var code = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        code.Should().Contain("PresetsFlyout.ShowAt(PresetsDropDown)")
            .And.Contain("FocusManager.GetFocusedElement(XamlRoot) is null")
            .And.Contain("PresetsDropDown.Focus(FocusState.Programmatic)")
            .And.Contain("PresetShortcutPolicy.TryParseNumber")
            .And.Contain("VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift")
            .And.Contain("KeyboardShortcutPolicy.CanRunRenameCommand")
            .And.Contain("ReferenceEquals(ViewModel.SelectedPreset, preset)")
            .And.Contain("ViewModel.StatusMessage =");
        code.Should().NotContain("PresetsFlyout.XamlRoot =");
    }

    [Fact]
    public void PresetEditor_ExposesDatasourceChevronAndCriticalValidation()
    {
        var xaml = Read("src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml");

        xaml.Should().Contain("AutomationProperties.AutomationId=\"PresetDatasource\"");
        xaml.Should().Contain("Glyph=\"&#xE70D;\"");
        xaml.Should().Contain(
            "AutomationProperties.AutomationId=\"PresetShortcutValidation\"");
        xaml.Should().Contain("{ThemeResource SystemFillColorCriticalBrush}");
        xaml.Should().Contain("PresetDatasourceFlyout");
        xaml.Should().Contain("InverseBoolToVisibility(ViewModel.HasRenamePatternValidationError)")
            .And.Contain("DatasourceAutomationName(ViewModel.SelectedDatasourceText)")
            .And.Contain("DatasourceHelpText(ViewModel.SelectedDatasourceText)");

        var code = Read("src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml.cs");
        code.Should().Contain("AnnounceShortcutValidationChange")
            .And.Contain("PresetShortcutValidationMessage,")
            .And.Contain("ViewModel.KeyboardShortcutValidationMessage");
    }

    [Fact]
    public void UnoShortcutHelp_IsNotAdvertisedAndStoredWindowsValueIsReadOnly()
    {
        foreach (var head in new[] { "Linux", "macOS", "Web" })
        {
            var help = Read(
                $"src/MediaMatch.App.{head}/Dialogs/KeyboardShortcutsDialog.xaml");
            help.Should().NotContain("Ctrl + Shift + 1–9");

            var editor = Read(
                $"src/MediaMatch.App.{head}/Dialogs/PresetEditorDialog.xaml");
            editor.Should().Contain("Keyboard Shortcut (Windows only)")
                .And.Contain("IsEnabled=\"False\"")
                .And.Contain(
                    "SelectedIndex=\"{Binding ViewModel.SelectedShortcutIndex, Mode=TwoWay, ElementName=ThisDialog}\"");
        }
    }

    [Fact]
    public void EpisodesPanel_ProductionInjectionPreservesSelectorChoices()
    {
        var codeBehind = Read("src/MediaMatch.App/Controls/EpisodesPanel.xaml.cs");

        codeBehind.IndexOf(
                "ViewModel = new EpisodesPanelViewModel();",
                StringComparison.Ordinal)
            .Should().BeLessThan(
                codeBehind.IndexOf("InitializeComponent();", StringComparison.Ordinal));
        var bindingSteps = new[]
        {
            codeBehind.IndexOf(
                "var selections = vm.CaptureSelections();", StringComparison.Ordinal),
            codeBehind.IndexOf("ViewModel = vm;", StringComparison.Ordinal),
            codeBehind.IndexOf("Bindings.Update();", StringComparison.Ordinal),
            codeBehind.IndexOf(
                "vm.RestoreSelections(selections);", StringComparison.Ordinal),
            codeBehind.IndexOf(
                "Bindings.Update();",
                codeBehind.IndexOf(
                    "vm.RestoreSelections(selections);", StringComparison.Ordinal),
                StringComparison.Ordinal)
        };
        bindingSteps.Should().OnlyContain(index => index >= 0)
            .And.BeInAscendingOrder();
    }

    [Fact]
    public void EpisodesPanel_ExposesCandidateEpisodeAndHandoffAutomation()
    {
        var xaml = Read("src/MediaMatch.App/Controls/EpisodesPanel.xaml");
        var document = XDocument.Parse(xaml);

        xaml.Should().Contain("AutomationProperties.AutomationId=\"SeriesCandidatesList\"")
            .And.Contain("AutomationProperties.AutomationId=\"EpisodeGroupsList\"")
            .And.Contain("AutomationProperties.AutomationId=\"EpisodeSearchBox\"")
            .And.Contain("AutomationProperties.AutomationId=\"EpisodeDatasourceSelector\"")
            .And.Contain("AutomationProperties.AutomationId=\"EpisodeSeasonSelector\"")
            .And.Contain("AutomationProperties.AutomationId=\"EpisodeOrderSelector\"")
            .And.Contain("AutomationProperties.AutomationId=\"EpisodeLanguageSelector\"")
            .And.Contain("AutomationProperties.AutomationId=\"CopyEpisodeListButton\"")
            .And.Contain("AutomationProperties.AutomationId=\"SendEpisodesToRenameButton\"")
            .And.Contain("AutomationProperties.AutomationId=\"{x:Bind AutomationId, Mode=OneTime}\"");
        var itemsSource = document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "EpisodeDatasourceSelector")
            .Attribute("ItemsSource");
        itemsSource.Should().NotBeNull();
        itemsSource!.Value.Should().Be("{x:Bind ViewModel.DatasourceOptions, Mode=OneWay}");
    }

    [Fact]
    public void EpisodesPanel_RecycledTemplates_UseTypedItemsForActionsAndAccessibility()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Controls/EpisodesPanel.xaml"));
        var templates = document.Descendants()
            .Where(element => element.Name.LocalName == "ItemsRepeater.ItemTemplate").ToArray();
        templates.Should().HaveCount(2);
        templates.Descendants().Attributes().Should().NotContain(attribute =>
            attribute.Value.StartsWith("{Binding", StringComparison.Ordinal),
            "compiled repeater templates cannot rely on an inherited item DataContext");

        var candidate = templates.Descendants().Single(element =>
            (string?)element.Attribute("Click") == "LoadEpisodes_Click");
        ((string?)candidate.Attribute("Tag")).Should().Be("{x:Bind}");
        ((string?)candidate.Attribute("AutomationProperties.Name")).Should().Be("{x:Bind AutomationName, Mode=OneTime}");
        ((string?)candidate.Attribute("AutomationProperties.AutomationId")).Should().Be("{x:Bind AutomationId, Mode=OneTime}");
        var selection = templates.Descendants().Single(element => element.Name.LocalName == "CheckBox");
        ((string?)selection.Attribute("IsChecked")).Should().Be("{x:Bind IsSelected, Mode=TwoWay}");
        ((string?)selection.Attribute("AutomationProperties.Name")).Should().Be("{x:Bind SelectionAutomationName, Mode=OneTime}");
        var header = document.Descendants().Single(element => (string?)element.Attribute("Click") == "SortEpisodes_Click");
        ((string?)header.Attribute("Tag")).Should().Be("{x:Bind}");

        var handlers = Read("src/MediaMatch.App/Controls/EpisodesPanel.xaml.cs");
        handlers.Should().NotContain("DataContext")
            .And.Contain("Tag as SeriesCandidate")
            .And.Contain("Tag: EpisodeColumn");
    }

    [Fact]
    public void EpisodesPanel_CompactFooter_GivesTheSummaryItsOwnFullWidthRow()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Controls/EpisodesPanel.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var summary = document.Descendants().Single(element =>
            (string?)element.Attribute("Text") == "{x:Bind ViewModel.EpisodeSelectionSummary, Mode=OneWay}");
        var compact = document.Descendants().Single(element =>
            (string?)element.Attribute(x + "Name") == "Compact");
        var setters = compact.Descendants()
            .Where(element => element.Name.LocalName == "Setter")
            .ToDictionary(element => element.Attribute("Target")!.Value,
                element => element.Attribute("Value")!.Value);

        ((string?)summary.Attribute("TextWrapping")).Should().Be("Wrap");
        ((int?)summary.Attribute("Grid.ColumnSpan") ?? 1).Should().Be(1, "wide mode shares the row with actions");
        var name = summary.Attribute(x + "Name")!.Value;
        setters.Should().Contain($"{name}.(Grid.ColumnSpan)", "3")
            .And.Contain("CopyEpisodes.(Grid.Row)", "1")
            .And.Contain("SendEpisodes.(Grid.Row)", "1");
    }

    [Fact]
    public void EpisodesHandoff_AfterPreview_FocusesTheStagedRowOnlyInRename()
    {
        var page = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        var start = page.IndexOf("private async void EpisodesPanel_RenameHandoffRequested", StringComparison.Ordinal);
        var end = page.IndexOf("\n    private ", start + 1, StringComparison.Ordinal);
        var handler = page[start..end];

        handler.Should().Contain("await _renameHandoff.SendEpisodesAsync(")
            .And.Contain("QueueRenameHandoffFocus(")
            .And.Contain("ReferenceEquals(pair.Review, firstMatch)")
            .And.Contain("pair.IsReviewMatched")
            .And.Contain("RenameApplyButton")
            .And.Match("*EpisodesPanel.ViewModel, e, () => request = CaptureRenameHandoffFocus());*" +
                "if (firstMatch is null)*_focusReturn.TryRelease(request);*QueueRenameHandoffFocus(*request,*",
                "only a current episode preview should receive focus");
        page.Should().Match("*if (!ViewModel.CanSendEpisodes)*return null;*ViewModel.PreviewEpisodesHandoffAsync(handoff);*" +
            "showRename();*captureFocus?.Invoke();*return await preview;*",
            "busy sends must not navigate, and focus intent must be captured before awaiting the preview");
        page.Should().Match("*OnNavigatingFrom(*if (!e.Cancel)*_focusReturn.Cancel();*")
            .And.Match("*private PageFocusReturn.Request? CaptureRenameHandoffFocus()*_focusReturn.Capture();*");

        var targetStart = page.IndexOf("private void QueueRenameHandoffFocus(", StringComparison.Ordinal);
        var targetEnd = page.IndexOf("\n    private ", targetStart + 1, StringComparison.Ordinal);
        page[targetStart..targetEnd].Should().Contain("DispatcherQueue.TryEnqueue")
            .And.Match("*!_focusReturn.TryRelease(request)*!ReferenceEquals(Frame?.Content, this)*" +
                "!ReferenceEquals(root.Content, request.Root)*!request.Policy.ShouldFocusHandoff(*" +
                "request.InitialFocus,*FocusManager.GetFocusedElement(root),*App.MainWindow.IsCommandConsoleOpen,*" +
                "App.MainWindow.HasOpenModalDialog()*return;*PairedReviewList.ScrollIntoView(row)*")
            .And.Contain("!IsRenameModeActive")
            .And.Contain("!IsLoaded")
            .And.Contain("ViewModel.IsProcessing")
            .And.Contain("ViewModel.PairedReviewRows.FirstOrDefault(")
            .And.Contain("if (ViewModel.VisiblePairedReviewRows.Contains(row))")
            .And.Contain("PairedReviewList.ScrollIntoView(row)")
            .And.Contain("PairedReviewList.ContainerFromItem(row)")
            .And.Contain("ReferenceEquals(item.Content, row)")
            .And.Contain("item.Focus(FocusState.Programmatic)");
    }

    [Fact]
    public void Issue223Panels_ExposeDropSelectionCapabilityAndClippingContracts()
    {
        var subtitles = XDocument.Parse(
            Read("src/MediaMatch.App/Controls/SubtitlePanel.xaml"));
        var episodes = XDocument.Parse(
            Read("src/MediaMatch.App/Controls/EpisodesPanel.xaml"));
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");

        ((string?)subtitles.Root!.Attribute("AllowDrop")).Should().Be("True");
        subtitles.Descendants().Should().Contain(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") ==
            "UseSubtitleSourceFolderButton");
        subtitles.Descendants().Should().Contain(element =>
            (string?)element.Attribute("Text") ==
            "{x:Bind ViewModel.DestinationDisplayText, Mode=OneWay}");

        var language = episodes.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") ==
            "EpisodeLanguageSelector");
        ((string?)language.Attribute("IsEnabled")).Should().Contain(
            "IsLanguageSelectionEnabled");
        ((string?)language.Attribute("ToolTipService.ToolTip")).Should().Contain(
            "LanguageSelectionTooltip");
        episodes.Descendants().Should().Contain(element =>
            (string?)element.Attribute(xamlNamespace + "Name") == "SendEpisodes");
        episodes.Descendants().Where(element => element.Name.LocalName == "CheckBox")
            .Should().Contain(element =>
                (string?)element.Attribute("IsChecked") ==
                "{x:Bind IsSelected, Mode=TwoWay}");
        episodes.Descendants().Where(element => element.Name.LocalName == "Image")
            .Should().HaveCountGreaterThanOrEqualTo(2);
        episodes.Descendants().Where(element => element.Name.LocalName == "Image")
            .Select(element => (string?)element.Attribute("Source"))
            .Should().OnlyContain(source =>
                source != null &&
                source.Contains("local:EpisodesPanel.CreateImageSource", StringComparison.Ordinal))
            .And.NotContain(source =>
                source == "{x:Bind ViewModel.SelectedSeriesThumbnailUrl, Mode=OneWay}" ||
                source == "{Binding ThumbnailUrl}");
        var candidates = episodes.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") ==
            "SeriesCandidatesList");
        candidates.Ancestors()
            .First(element => element.Name.LocalName == "ScrollViewer")
            .Attribute("Padding")!
            .Value.Should().Be("8,8,8,24");
        var scroller = episodes.Descendants().Single(element =>
            (string?)element.Attribute(xamlNamespace + "Name") ==
            "EpisodeResultsScrollViewer");
        scroller.Descendants().Should().Contain(element =>
            element.Name.LocalName == "StackPanel" &&
            (string?)element.Attribute("Padding") == "0,0,0,24");

        var sourcePath = XName.Get(
            "ToolTipService.ToolTip",
            string.Empty);
        subtitles.Descendants().Should().Contain(element =>
            element.Name.LocalName == "TextBlock" &&
            (string?)element.Attribute("Text") ==
                "{x:Bind SourceLabel, Mode=OneWay}" &&
            (string?)element.Attribute("TextWrapping") == "Wrap" &&
            (string?)element.Attribute("IsTextSelectionEnabled") == "True" &&
            element.Attribute(sourcePath) != null);
    }

    [Fact]
    public void EpisodesPanel_UsesOnlyTheHomeInfoBarLiveRegionForStatusMessages()
    {
        var panel = XDocument.Parse(
            Read("src/MediaMatch.App/Controls/EpisodesPanel.xaml"));
        var shell = XDocument.Parse(
            Read("src/MediaMatch.App/MainWindow.xaml"));

        panel.Descendants()
            .Attributes()
            .Should()
            .NotContain(attribute =>
                attribute.Value.Contains("StatusMessage", StringComparison.Ordinal));
        var liveRegion = shell
            .Descendants()
            .Single(element =>
                (string?)element.Attributes()
                    .SingleOrDefault(attribute => attribute.Name.LocalName == "Name") ==
                "StatusMessageText");
        var liveSetting = liveRegion.Attribute("AutomationProperties.LiveSetting");
        liveSetting.Should().NotBeNull();
        liveSetting!.Value.Should().Be(
            "Polite",
            "Episodes delegates status to the shared shell footer");
    }

    [Fact]
    public void HomePage_ConflictRow_OffersExplicitRecoveryActions()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var conflictRow = GetConflictActions(document);
        var conflictButtons = conflictRow.Elements()
            .Where(element => element.Name.LocalName is not ("Grid.ColumnDefinitions" or "Grid.RowDefinitions"))
            .ToList();

        conflictButtons.Select(element => (
                element.Name.LocalName,
                (string?)element.Attribute("AutomationProperties.AutomationId"),
                (string?)element.Attribute("Content"),
                (string?)element.Attribute("Click"),
                (string?)element.Attribute("AutomationProperties.Name")))
            .Should().Equal(
                ("Button", "EditConflictFileNameButton", "Edit filename", "EditDestinationFileName_Click", "Edit filename for this destination"),
                ("Button", "SkipConflictButton", "Skip", "SkipReviewedUnit_Click", "Skip this reviewed file and companions"),
                ("DropDownButton", "ResolveConflictButton", "Resolve", null, "Resolve: more ways to resolve this conflict"));
        conflictButtons[2].Descendants().Where(element => element.Name.LocalName == "MenuFlyoutItem")
            .Select(element => (
                (string?)element.Attribute("AutomationProperties.AutomationId"),
                (string?)element.Attribute("Text"),
                (string?)element.Attribute("Click"),
                (string?)element.Attribute("Tag"),
                (string?)element.Attribute("AutomationProperties.HelpText")))
            .Should().Equal(
                ("ChooseConflictFolderButton", "Choose folder", "ChooseDestinationFolder_Click", "{x:Bind Key, Mode=OneWay}", "Pick a different destination folder for this file"),
                ("AutoNumberConflictButton", "Auto-number", "AutoNumberReviewedUnit_Click", "{x:Bind Key, Mode=OneWay}", "Give this file the next free numbered name"),
                ("ReplaceConflictButton", "Replace", "ReplaceReviewedUnit_Click", "{x:Bind Key, Mode=OneWay}", "Replace the existing file on disk, after you confirm"));
        ((string?)conflictButtons[2].Attribute("AutomationProperties.HelpText")).Should().Be(
            "{x:Bind PreviewWarning, Mode=OneWay}", "the compact reason's full path must stay reachable by keyboard");
        conflictButtons.Should().OnlyContain(element =>
            (int?)element.Attribute("MinHeight") >= 32 &&
            element.Attribute("Width") == null &&
            element.Attribute("Grid.ColumnSpan") == null);
        conflictRow.DescendantsAndSelf()
            .Attributes()
            .Should()
            .NotContain(attribute =>
                attribute.Value.Contains("Overwrite", StringComparison.OrdinalIgnoreCase));
        conflictRow.Parent!.Descendants()
            .Where(element =>
                element.Name.LocalName == "TextBlock" &&
                ((string?)element.Attribute("Text"))?.Contains(
                    "Summary",
                    StringComparison.Ordinal) == true)
            .Should()
            .HaveCount(2).And.OnlyContain(element =>
                element.Attribute("AutomationProperties.Name") == null,
                "static UIA names must not hide the bound comparison summary");
    }

    [Fact]
    public void HomePage_ConflictPolicyAndCancellation_AreExplicitAndAccessible()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var document = XDocument.Parse(xaml);

        document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "ApplyBatchConflictPolicyMenuItem")
            .Attribute("Command")!
            .Value.Should().Be("{x:Bind ViewModel.ApplyBatchConflictPolicyCommand}");
        document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "CancelBatchButton")
            .Attribute("Command")!
            .Value.Should().Be("{x:Bind ViewModel.CancelBatchCommand}");

        var source = Read("src/MediaMatch.App/ViewModels/HomeViewModel.cs");
        source.Should().Contain("Severity = InfoBarSeverity.Error");
        source.Should().Contain("AutomationProperties.GetDescribedBy(textBox).Add(validation)");
        source.Should().Contain("DefaultButton = ContentDialogButton.Primary");
        source.Should().NotContain("Application.Current.Resources[");
    }

    [Fact]
    public void HomePage_ConflictRow_UsesFullPairedWidthInKeyboardOrder()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var ns = document.Root!.Name.Namespace;
        var actions = GetConflictActions(document);
        actions.Name.LocalName.Should().Be("Grid",
            "a horizontal StackPanel measures without a width limit and pushes Skip offscreen at 520 DIP");
        var pair = actions.Parent!;
        ((string?)pair.Attribute("AutomationProperties.AutomationId")).Should().Be("PairedReviewRow",
            "the actions must not compete with the selection checkbox in the matched half");
        ((string?)actions.Attribute("Tag")).Should().Be("review", "keyboard selection uses the nearest review tag");
        ((string?)actions.Attribute("Visibility")).Should().Be(
            "{x:Bind CanResolveConflict, Mode=OneWay, Converter={StaticResource BoolToVisibility}}");
        ((int?)actions.Attribute("MaxWidth") ?? int.MaxValue).Should().BeGreaterThanOrEqualTo(400);
        ((int?)actions.Attribute("Grid.Column") ?? 0).Should().Be(0);
        ((int?)actions.Attribute("Grid.ColumnSpan")).Should().Be(2).And.Be(
            pair.Element(ns + "Grid.ColumnDefinitions")!.Elements().Count());
        ((int?)actions.Attribute("Grid.Row")).Should().Be(2, "actions must also clear the stacked destination");
        pair.Element(ns + "Grid.RowDefinitions")!.Elements()
            .Select(row => (string?)row.Attribute("Height")).Should().Equal("Auto", "Auto", "Auto");

        actions.Element(ns + "Grid.ColumnDefinitions")!.Elements()
            .Select(column => (string?)column.Attribute("Width"))
            .Should().Equal(["*", "*", "*"], "each action needs a bounded share, including Skip");
        var buttons = actions.Elements().Where(element => element.Name.LocalName.EndsWith("Button")).ToList();
        buttons.Select(button => (int?)button.Attribute("Grid.Column") ?? 0).Should().Equal(0, 1, 2);
        buttons.Should().OnlyContain(button =>
            button.Attribute("TabIndex") == null && button.Attribute("IsTabStop") == null &&
            button.Attribute("Visibility") == null && button.Attribute("IsEnabled") == null,
            "every action must appear in keyboard order when the conflict group is visible");
        buttons[2].Descendants().Where(element => element.Name.LocalName == "MenuFlyoutItem")
            .Select(item => (string?)item.Attribute("IsEnabled")).Should().Equal(
                null, "{x:Bind CanAutoNumberConflict, Mode=OneWay}", "{x:Bind CanReplaceConflict, Mode=OneWay}");
    }

    [Fact]
    public void HomePage_ConflictRow_WrapsVisibleButtonContentAtLargeTextSizes()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var ns = document.Root!.Name.Namespace;
        var x = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var actions = GetConflictActions(document);
        var buttons = actions.Elements().Where(element => element.Name.LocalName.EndsWith("Button")).ToList();
        buttons.Should().HaveCount(3).And.OnlyContain(button =>
            (string?)button.Attribute("Style") == "{StaticResource ConflictActionButtonStyle}" &&
            !string.IsNullOrWhiteSpace((string?)button.Attribute("ToolTipService.ToolTip")));

        var style = document.Descendants(ns + "Style").Single(element =>
            (string?)element.Attribute(x + "Key") == "ConflictActionButtonStyle");
        var setters = style.Elements(ns + "Setter");
        var label = setters.Single(setter => (string?)setter.Attribute("Property") == "ContentTemplate")
            .Descendants(ns + "TextBlock").Single();
        ((string?)label.Attribute("Text")).Should().Be("{Binding}", "the label must display the button's Content");
        ((string?)label.Attribute("TextWrapping")).Should().Be("Wrap", "even long individual words must fit");
        buttons.Append(actions).Append(label).Attributes()
            .Select(attribute => attribute.Name.LocalName)
            .Concat(setters.Select(setter => (string)setter.Attribute("Property")!))
            .Should().NotIntersectWith(
                ["Width", "Height", "MaxHeight", "MaxLines", "TextTrimming", "IsTextScaleFactorEnabled"],
                "available width and scaled text must determine each action's size");
    }

    private static XElement GetConflictActions(XDocument document) =>
        document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "ResolveConflictButton").Parent!;

    [Fact]
    public void HomePage_DatasourceIsRadioSelectorAndReviewActionsHaveStableIds()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var radios = document.Descendants()
            .Where(element => element.Name.LocalName == "RadioMenuFlyoutItem")
            .ToList();
        var datasourceRadios = radios
            .Where(radio =>
                (string?)radio.Attribute("GroupName") == "RenameDatasource")
            .ToList();
        var actionRadios = radios
            .Where(radio =>
                (string?)radio.Attribute("GroupName") == "RenameAction")
            .ToList();

        datasourceRadios.Should().HaveCount(11);
        datasourceRadios.Should().OnlyContain(radio =>
            (string?)radio.Attribute("Command") ==
            "{x:Bind ViewModel.MatchWithDatasourceCommand}");
        datasourceRadios.Select(radio =>
                (string?)radio.Attribute("AutomationProperties.AutomationId"))
            .Should().OnlyHaveUniqueItems().And.NotContainNulls();
        document.Descendants()
            .Where(element => element.Name.LocalName == "MenuFlyoutSubItem")
            .Select(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId"))
            .Should().Contain([
                "DatasourceTvEpisodesCategory",
                "DatasourceMoviesCategory",
                "DatasourceAnimeCategory"
            ]);
        datasourceRadios.Select(radio =>
                (string?)radio.Attribute("AutomationProperties.AutomationId"))
            .Should().Contain([
                "DatasourceAutoMenuItem",
                "MatchWithTvMazeMenuItem",
                "DatasourceTvDbMenuItem",
                "DatasourceTmdbTvMenuItem",
                "DatasourceTmdbMovieMenuItem",
                "MatchWithWikidataMenuItem",
                "DatasourceOmdbTvMenuItem",
                "DatasourceOmdbMovieMenuItem",
                "DatasourceImdbLocalMenuItem",
                "DatasourceAniListMenuItem",
                "DatasourceJikanMenuItem"
            ]);
        actionRadios.Should().HaveCount(4).And.OnlyContain(radio =>
            (string?)radio.Attribute("Command") ==
            "{x:Bind ViewModel.SelectRenameActionCommand}");
        actionRadios.Select(radio => (string?)radio.Attribute("Text"))
            .Should().Equal(["Move", "Copy", "Hardlink", "Symlink"]);
        actionRadios.Select(radio => (string?)radio.Attribute("IsChecked"))
            .Should().OnlyContain(binding =>
                binding != null &&
                binding.Contains("ViewModel.Is", StringComparison.Ordinal));

        var reviewIds = document.Descendants()
            .Select(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId"))
            .Where(id => id is not null)
            .ToHashSet();
        reviewIds.Should().Contain([
            "ChooseMatchButton",
            "MatchByProviderIdButton",
            "EditConflictFileNameButton",
            "ChooseConflictFolderButton",
            "AutoNumberConflictButton",
            "ReplaceConflictButton",
            "SkipConflictButton"
        ]);

        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        xaml.Should().NotContain("review-only");
        xaml.Should().Contain("{ThemeResource SystemFillColorCautionBrush}");
        xaml.Should().Contain("{ThemeResource TextFillColorSecondaryBrush}");
    }

    [Fact]
    public void HomePage_TestPlanIsSeparateAccessibleAndAvoidsDuplicateOverflowActions()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var document = XDocument.Parse(xaml);
        var testPlan = document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "TestPlanButton");

        ((string?)testPlan.Attribute("Command")).Should()
            .Be("{x:Bind ViewModel.TestPlanCommand}");
        ((string?)testPlan.Attribute("AutomationProperties.AcceleratorKey")).Should()
            .Be("Control+Shift+T");
        testPlan.Name.LocalName.Should().Be("Button", "Test Plan needs the same button chrome as Add files");
        testPlan.Parent!.Name.LocalName.Should().Be("AppBarElementContainer");
        ((string?)testPlan.Attribute("AutomationProperties.Name")).Should()
            .Be("Test plan: check what Apply would do without changing any files");
        ((string?)testPlan.Attribute("ToolTipService.ToolTip")).Should()
            .Be("Test plan: check what Apply would do without changing any files (Ctrl+Shift+T)");
        testPlan.Descendants().Select(element => element.Name.LocalName).Should()
            .Contain(["FontIcon", "TextBlock"]);
        var accelerator = XDocument.Parse(xaml).Root!
            .Elements()
            .Single(element => element.Name.LocalName == "Page.KeyboardAccelerators")
            .Elements()
            .Single(element =>
                (string?)element.Attribute("Key") == "T" &&
                (string?)element.Attribute("Modifiers") == "Control,Shift");
        ((string?)accelerator.Attribute("Invoked")).Should()
            .Be("PageKeyboardAccelerator_Invoked");

        xaml.Should().NotContain("AddIndividualFilesMenuItem")
            .And.NotContain("FetchDataButton")
            .And.NotContain("Hard Link (not available yet)")
            .And.NotContain("ReFS Clone (not available yet)")
            .And.NotContain("Auto Clone (not available yet)")
            .And.NotContain("CommandParameter=\"Test\"");

        var shortcuts = Read(
            "src/MediaMatch.App/Dialogs/KeyboardShortcutsDialog.xaml");
        shortcuts.Should().Contain("Ctrl + Shift + T")
            .And.Contain("Test / dry run the reviewed plan");
    }

    [Fact]
    public void HomePage_FileActionReadsAsLabelledDropDownWithHelpOnEveryChoice()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var selector = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "RenameActionSelector");

        selector.Name.LocalName.Should().Be("DropDownButton", "a drop-down shows a chevron and button chrome");
        selector.Parent!.Name.LocalName.Should().Be("AppBarElementContainer");
        ((string?)selector.Attribute("AutomationProperties.Name")).Should()
            .Be("{x:Bind ViewModel.SelectedRenameActionAutomationName, Mode=OneWay}");
        ((string?)selector.Attribute("ToolTipService.ToolTip")).Should()
            .Be("{x:Bind ViewModel.SelectedRenameActionToolTip, Mode=OneWay}");
        ((string?)selector.Attribute("PreviewKeyDown")).Should().Be("FileActionDropDown_PreviewKeyDown");
        selector.Descendants().Should().Contain(element =>
            element.Name.LocalName == "TextBlock" &&
            (string?)element.Attribute("Text") == "{x:Bind ViewModel.FileActionButtonText, Mode=OneWay}");

        var choices = selector.Descendants()
            .Where(element => element.Name.LocalName == "RadioMenuFlyoutItem")
            .ToList();
        choices.Select(choice => (string?)choice.Attribute("CommandParameter")).Should()
            .Equal("Move", "Copy", "Hardlink", "Symlink");
        foreach (var choice in choices)
        {
            var hint = $"{{x:Bind ViewModel.{choice.Attribute("CommandParameter")!.Value}ActionHint, Mode=OneTime}}";
            ((string?)choice.Attribute("ToolTipService.ToolTip")).Should().Be(hint);
            ((string?)choice.Attribute("AutomationProperties.HelpText")).Should().Be(hint);
        }

        var apply = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "RenameApplyButton");
        ((string?)apply.Attribute("ToolTipService.ToolTip")).Should()
            .Be("{x:Bind ViewModel.ApplyButtonToolTip, Mode=OneWay}");

        Read("src/MediaMatch.App/Pages/HomePage.xaml.cs").Should()
            .Contain("e.Key != VirtualKey.Down || !MainWindow.IsKeyDown(VirtualKey.Menu)")
            .And.Contain("flyout.ShowAt(FileActionDropDown);");
    }

    [Fact]
    public void HomePage_RemoveDropDownOffersRemoveCheckedAndClearListWithShortcuts()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var document = XDocument.Parse(xaml);
        var remove = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "RemoveFilesButton");

        remove.Name.LocalName.Should().Be("DropDownButton");
        remove.Parent!.Name.LocalName.Should().Be("AppBarElementContainer");
        ((string?)remove.Attribute("IsEnabled")).Should().Be("{x:Bind ViewModel.CanRemoveFiles, Mode=OneWay}");
        ((string?)remove.Attribute("AutomationProperties.Name")).Should().Be("Remove files from the list");
        ((string?)remove.Attribute("ToolTipService.ToolTip")).Should().Contain("Nothing is deleted from disk");
        remove.Descendants().Select(element => element.Name.LocalName).Should().Contain(["FontIcon", "TextBlock"]);

        var items = remove.Descendants().Where(element => element.Name.LocalName == "MenuFlyoutItem").ToList();
        items.Select(item => (string?)item.Attribute("AutomationProperties.AutomationId")).Should()
            .Equal("RemoveCheckedFilesMenuItem", "ClearListMenuItem");
        ((string?)items[0].Attribute("Text")).Should().Be("{x:Bind ViewModel.RemoveCheckedFilesLabel, Mode=OneWay}");
        ((string?)items[0].Attribute("IsEnabled")).Should().Be("{x:Bind ViewModel.CanRemoveCheckedFiles, Mode=OneWay}");
        ((string?)items[1].Attribute("AutomationProperties.Name")).Should().Be("Clear list");
        ((string?)items[1].Attribute("IsEnabled")).Should().Be("{x:Bind ViewModel.CanRemoveFiles, Mode=OneWay}");
        items.Select(item => (
                (string?)item.Attribute("KeyboardAcceleratorTextOverride"),
                (string?)item.Attribute("AutomationProperties.AcceleratorKey")))
            .Should().Equal(("Ctrl+Delete", "Control+Delete"), ("Ctrl+Shift+Delete", "Control+Shift+Delete"));
        items.Should().OnlyContain(item =>
            ((string?)item.Attribute("ToolTipService.ToolTip"))!.Contains("Nothing is deleted from disk") &&
            (string?)item.Attribute("AutomationProperties.HelpText") == (string?)item.Attribute("ToolTipService.ToolTip"));
        xaml.Should().NotContain("ClearSourceFilesButton", "Clear list lives in the Remove drop-down, not the overflow");

        Read("src/MediaMatch.App/Pages/HomePage.xaml.cs").Should()
            .Contain("sender.Modifiers == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift):")
            .And.Contain("case VirtualKey.Delete when sender.Modifiers == VirtualKeyModifiers.Control:")
            .And.Contain("RunBulkRemovalAsync(ViewModel.RemoveCheckedFilesCommand)")
            .And.Contain("RunBulkRemovalAsync(ViewModel.ClearFilesCommand)")
            .And.Match("*if (args.Key == VirtualKey.Delete)*if (MainWindow.IsKeyDown(VirtualKey.Control))*return;*RemovePair(pair.Key);*",
                "Ctrl+Delete on a focused row must not fall back to removing only that row");
        Read("src/MediaMatch.App/Dialogs/KeyboardShortcutsDialog.xaml").Should()
            .Contain("Text=\"Ctrl + Delete\"")
            .And.Contain("Remove the checked files from the list")
            .And.Contain("Text=\"Ctrl + Shift + Delete\"")
            .And.Contain("Clear the list and start over");
    }

    [Fact]
    public void HomePage_EveryActionableControl_HasATooltipThatAddsToItsLabel()
    {
        string[] actionable =
        [
            "Button", "AppBarButton", "AppBarToggleButton", "DropDownButton", "SplitButton",
            "ToggleSplitButton", "ToggleButton", "CheckBox", "RadioButton", "HyperlinkButton",
            "MenuFlyoutItem", "RadioMenuFlyoutItem", "ToggleMenuFlyoutItem", "MenuFlyoutSubItem",
            "ComboBox", "ToggleSwitch",
        ];
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var controls = document.Descendants()
            .Where(element => actionable.Contains(element.Name.LocalName))
            .ToList();

        controls.Should().HaveCountGreaterThan(60);
        static string? Attr(XElement element, string name) => (string?)element.Attribute(name);
        static string Id(XElement element) =>
            Attr(element, "AutomationProperties.AutomationId") ?? Attr(element, "Label") ?? element.Name.LocalName;
        controls.Where(control => string.IsNullOrWhiteSpace(Attr(control, "ToolTipService.ToolTip")))
            .Select(Id).Should().BeEmpty("every actionable control on the Rename screen needs a tooltip (#365)");
        controls.Where(control => string.IsNullOrWhiteSpace(Attr(control, "AutomationProperties.Name")))
            .Select(Id).Should().BeEmpty("every actionable control needs an accessible name");
        controls.Where(control => new[] { "Content", "Text", "Label" }
                .Select(name => Attr(control, name))
                .Any(label => label is not null && !label.StartsWith('{') &&
                    string.Equals(label, Attr(control, "ToolTipService.ToolTip"), StringComparison.OrdinalIgnoreCase)))
            .Select(Id).Should().BeEmpty("a tooltip must say more than the visible label");

        var datasourceItems = controls.Where(control =>
            ((string?)control.Attribute("CommandParameter")) is { } value && value != "auto" &&
            (string?)control.Attribute("Command") == "{x:Bind ViewModel.MatchWithDatasourceCommand}").ToList();
        datasourceItems.Should().HaveCount(10).And.OnlyContain(item =>
            (string?)item.Attribute("ToolTipService.ToolTip") == "{x:Bind ViewModel.DatasourceChoiceHint, Mode=OneTime}" &&
            (string?)item.Attribute("AutomationProperties.HelpText") == "{x:Bind ViewModel.DatasourceChoiceHint, Mode=OneTime}");
        UiText.Get("HomeDatasourceChoiceHint").Should().Contain("isn't set up yet, Settings opens")
            .And.NotContain("key", "Settings also opens for a local index that was never downloaded");

        Read("src/MediaMatch.App/Pages/HomePage.xaml.cs").Should()
            .Contain("SetMenuItemHint(clearItem, UiText.Get(\"HomeClearPresetHint\"));")
            .And.Contain("SetMenuItemHint(editItem, UiText.Get(\"HomeEditPresetsHint\"));")
            .And.Match("*private static void SetMenuItemHint(MenuFlyoutItem item, string hint)*" +
                "AutomationProperties.SetHelpText(item, hint);*ToolTipService.SetToolTip(item, hint);*");
        UiText.Get("HomeClearPresetHint").Should().NotBe(UiText.Get("HomeClearPreset")).And.Contain("defaults");
        UiText.Get("HomeEditPresetsHint").Should().NotBe(UiText.Get("HomeEditPresets"));
    }

    [Fact]
    public void HomePage_MoreOptionsButtonGetsFluentButtonChromeAndName()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var document = XDocument.Parse(xaml);
        var x = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var style = document.Descendants().Single(element =>
            (string?)element.Attribute(x + "Key") == "CommandBarMoreButtonStyle");
        ((string?)style.Attribute("BasedOn")).Should().Be("{StaticResource DefaultButtonStyle}");
        var commandBar = document.Descendants().Single(element =>
            (string?)element.Attribute(x + "Name") == "FileMatchingCommandBar");
        ((string?)commandBar.Attribute("Loaded")).Should().Be("FileMatchingCommandBar_Loaded");
        ((string?)commandBar.Attribute("Opening")).Should().Be("FileMatchingCommandBar_Opening");
        ((string?)commandBar.Attribute("Closed")).Should().Be("FileMatchingCommandBar_Closed");

        Read("src/MediaMatch.App/Pages/HomePage.xaml.cs").Should()
            .Contain("button.Name == \"MoreButton\"")
            .And.Contain("more.Style = (Style)Resources[\"CommandBarMoreButtonStyle\"];")
            .And.Contain("more.VerticalAlignment = VerticalAlignment.Center;")
            .And.Contain("ToolTipService.SetToolTip(more, moreOptions);")
            .And.Contain("AutomationProperties.SetName(more, moreOptions);")
            .And.Contain("more.Height = more.ActualHeight;");
        UiText.Get("HomeMoreOptions").Should().Be("More options");
    }

    [Fact]
    public void HomePage_CompletedBatchActionsStayInlineAndExposeStableContracts()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var document = XDocument.Parse(xaml);
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var strip = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") ==
                "CompletedBatchActionStrip");
        var actionIds = strip.Descendants()
            .Select(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId"))
            .Where(id => id is not null)
            .ToList();

        actionIds.Should().Equal([
            "RevertBatchButton",
            "OpenCompletedFolderButton",
            "ClearCompletedButton"
        ]);
        strip.Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .Should().OnlyContain(button =>
                (string?)button.Attribute("AutomationProperties.Name") != null);
        strip.Attribute("Visibility")!.Value.Should().Contain(
            "ViewModel.HasCompletedBatch");
        xaml.Should().Contain("Command=\"{x:Bind ViewModel.UndoLastCommand}\"");
        xaml.Should().NotContain("Label=\"Undo last apply\"");
        xaml.Should().Contain("{StaticResource ReviewStatusBadgeStyle}");
        xaml.Should().Contain("{ThemeResource SystemFillColorSuccessBackgroundBrush}");
        xaml.Should().Contain("{x:Bind DisplayDestinationFileName, Mode=OneWay}");
        xaml.Should().Contain("{x:Bind CurrentFileName, Mode=OneWay}");
    }

    [Fact]
    public void ConsoleToggle_WiresAcceleratorAndFooterButtonContracts()
    {
        var pane = XDocument.Parse(
            Read("src/MediaMatch.App/Controls/CommandConsolePane.xaml"));
        pane.Descendants().Should().NotContain(element =>
            element.Name.LocalName == "KeyboardAccelerator" &&
            (string?)element.Attribute("Key") == "C" &&
            (string?)element.Attribute("Modifiers") == "Control,Shift");
        var paneCode = Read("src/MediaMatch.App/Controls/CommandConsolePane.xaml.cs");
        paneCode.Should()
            .Match(
                "*args.Key != VirtualKey.Enter || MainWindow.IsKeyDown(VirtualKey.Control)*return;*ViewModel.ExecuteCommand.ExecuteAsync(null)*")
            .And.NotContain("CommandConsoleToggleAccelerator_Invoked");

        var mainDocument = XDocument.Parse(Read("src/MediaMatch.App/MainWindow.xaml"));
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var consoleButton = mainDocument.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId")
                    == "MainNavigationConsole");
        consoleButton.Name.LocalName.Should().Be("Button");
        ((string?)consoleButton.Attribute(xamlNamespace + "Name")).Should().Be("ConsoleFooterButton");
        ((string?)consoleButton.Attribute("Click")).Should().Be("CommandConsoleButton_Click");
        ((string?)consoleButton.Attribute("ToolTipService.ToolTip")).Should()
            .Be("Show or hide command console (Ctrl+Shift+C)");
        ((string?)consoleButton.Attribute("MinWidth")).Should().Be("32");
        ((string?)consoleButton.Attribute("MinHeight")).Should().Be("32");
        ((string?)consoleButton.Attribute("AutomationProperties.Name"))
            .Should().Be("Toggle command console");
        var footer = consoleButton.Ancestors()
            .Single(element => (string?)element.Attribute("Grid.Row") == "2");
        footer.Ancestors()
            .Single(element => element.Name.LocalName == "Grid")
            .Element(footer.GetDefaultNamespace() + "Grid.RowDefinitions")!
            .Elements()
            .ElementAt(2)
            .Attribute("MinHeight")!
            .Value.Should().Be("40");

        var mainCode = Read("src/MediaMatch.App/MainWindow.xaml.cs");
        mainCode.Should()
            .Contain("ConsolePane.ToggleRequested += (_, _) => ToggleConsoleVisibility()")
            .And.Contain("VirtualKey.C")
            .And.Contain("ShellAccelerator_Invoked")
            .And.Contain("private void CommandConsoleButton_Click")
            .And.Contain("DispatcherQueue.TryEnqueue(ConsolePane.FocusInput)")
            .And.NotContain("ConsoleNavigationItem")
            .And.NotContain("_consoleNavigationGate")
            .And.NotContain("_lastPageNavigationSelection");
        mainCode.Should().NotMatch(
            "*AddShellAccelerator(*VirtualKey.C*VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift*");
        mainCode.Should().NotMatch(
            "*ShellAccelerator_Invoked*sender.Key == VirtualKey.C*sender.Modifiers*Control*Shift*");
        var previewStart = mainCode.IndexOf(
            "private async void Shell_PreviewKeyDown",
            StringComparison.Ordinal);
        previewStart.Should().BeGreaterThan(-1);
        var previewEnd = mainCode.IndexOf(
            "public bool HasOpenModalDialog()",
            previewStart,
            StringComparison.Ordinal);
        previewEnd.Should().BeGreaterThan(previewStart);
        var previewHandler = mainCode[previewStart..previewEnd];
        previewHandler.Should()
            .Contain("KeyboardShortcutPolicy.IsConsoleToggleChord")
            .And.Contain("args.Key == VirtualKey.C")
            .And.Contain("KeyboardShortcutPolicy.CanToggleConsole(HasOpenModalDialog())")
            .And.Contain("args.Handled = true;")
            .And.Contain("if (!args.KeyStatus.WasKeyDown)")
            .And.Contain("ToggleConsoleVisibility();")
            .And.Contain("return;");
        var toggleRouteEnd = previewHandler.IndexOf(
            "// A focused button",
            StringComparison.Ordinal);
        toggleRouteEnd.Should().BeGreaterThan(0);
        previewHandler[..toggleRouteEnd].Should().NotContain("IsTextEntryFocused");
        previewHandler.Split("ToggleConsoleVisibility();").Length.Should().Be(2);
        previewHandler.IndexOf("args.Handled = true;", StringComparison.Ordinal)
            .Should().BeLessThan(
                previewHandler.IndexOf(
                    "ToggleConsoleVisibility();",
                    StringComparison.Ordinal));
        Read("src/MediaMatch.App/MediaMatch.App.csproj").Should()
            .NotContain(@"..\Shared\Uno\ConsoleNavigationActivationGate.cs");

        var shortcuts = XDocument.Parse(
            Read("src/MediaMatch.App/Dialogs/KeyboardShortcutsDialog.xaml"));
        shortcuts.Descendants().Should().Contain(element =>
            element.Name.LocalName == "TextBlock"
            && (string?)element.Attribute("Text") == "Ctrl + Shift + C");
    }

    [Theory]
    [InlineData("MediaMatch.App.Linux")]
    [InlineData("MediaMatch.App.macOS")]
    public void MainWindow_ConsoleFooterUsesSemanticInvocationWithoutChangingPageSelection(string project)
    {
        var document = XDocument.Parse(Read($"src/{project}/MainWindow.xaml"));
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var item = document.Descendants()
            .Single(element => (string?)element.Attribute("AutomationProperties.AutomationId")
                == "MainNavigationConsole");
        var navigation = item.Ancestors()
            .Single(element => element.Name.LocalName == "NavigationView");

        ((string?)item.Attribute(xamlNamespace + "Name")).Should().Be("ConsoleNavigationItem");
        ((string?)item.Attribute("SelectsOnInvoked")).Should().Be("False");
        item.Attribute("Tapped").Should().BeNull("keyboard and automation activation must also work");
        ((string?)navigation.Attribute("ItemInvoked")).Should().Be("NavView_ItemInvoked");

        var codeBehind = Read($"src/{project}/MainWindow.xaml.cs");
        codeBehind.Should()
            .Contain("if (ReferenceEquals(args.InvokedItemContainer, ConsoleNavigationItem)")
            .And.Contain("&& _consoleNavigationGate.TryBeginActivation())")
            .And.Contain("DispatcherQueue.TryEnqueue(() => release())")
            .And.Contain("CurrentSourcePageType != pageType")
            .And.Contain("DispatcherQueue.TryEnqueue(ConsolePane.FocusInput)")
            .And.NotContain("ConsoleNavigationItem_Tapped")
            .And.NotContain("ConsolePane.ViewModel.IsExpanded = false");
        Read($"src/{project}/{project}.csproj").Should()
            .Contain(@"..\Shared\Uno\ConsoleNavigationActivationGate.cs");
    }

    [Fact]
    public void MainWindow_ConsoleTeardownAndReopen_DoNotLeakSubscriptions()
    {
        var mainWindow = Read("src/MediaMatch.App/MainWindow.xaml.cs");
        mainWindow.Should()
            .Contain("ConsolePane.ViewModel.Dispose();")
            .And.Contain("_windowContent.Loaded -= Content_Loaded")
            .And.Contain("_observedXamlRoot.Changed -= XamlRoot_Changed")
            .And.Contain("_observedXamlRoot.Changed += XamlRoot_Changed");
        mainWindow.Should()
            .Contain("if (_observedXamlRoot is not null)")
            .And.Contain("_observedXamlRoot.Changed -= XamlRoot_Changed");

        var pane = Read("src/MediaMatch.App/Controls/CommandConsolePane.xaml.cs");
        pane.Should()
            .Contain("ViewModel.Entries.CollectionChanged -= _entriesChangedHandler")
            .And.Contain("ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler")
            .And.Contain("ViewModel.Entries.CollectionChanged += _entriesChangedHandler")
            .And.Contain("ViewModel.PropertyChanged += _viewModelPropertyChangedHandler");
    }

    [Theory]
    [InlineData("MediaMatch.App")]
    [InlineData("MediaMatch.App.Linux")]
    [InlineData("MediaMatch.App.macOS")]
    public void CommandConsolePane_ScrollsOutputToBottomOnlyAfterLayout(string project)
    {
        var pane = Read($"src/{project}/Controls/CommandConsolePane.xaml.cs");

        pane.Should()
            .Contain("private readonly ConsoleOutputFollowState _outputFollow = new();")
            .And.Contain("_outputScroller.LayoutUpdated += OutputScroller_LayoutUpdated;")
            .And.Contain("_outputScroller.LayoutUpdated -= OutputScroller_LayoutUpdated;")
            .And.Contain("switch (_outputFollow.OnLayoutUpdated(")
            .And.Contain("_outputFollow.OnViewChanged(")
            .And.Contain("_outputFollow.MarkFollowOwnedScroll();")
            .And.Contain("ViewModel.IsBusy && _outputFollow.OnCommandSubmitted()")
            .And.Contain("_outputFollow.OnUserScrollInput();")
            .And.Contain("UIElement.PointerWheelChangedEvent");
        pane.Should()
            .NotContain("_followOutput", "follow mode must not be decided from raw ViewChanged offsets")
            .And.NotContain("ScrollOutputToBottom", "the pre-layout dispatcher scroll used a stale ScrollableHeight");

        // Scroll provenance comes from the visible content position on every view change and layout pass, on every head.
        Regex.IsMatch(
                pane,
                @"var topEntry = GetTopEntryPosition\(\);\s*if \(_outputFollow\.OnViewChanged\(\s*scroller\.VerticalOffset,\s*scroller\.ScrollableHeight,\s*args\.IsIntermediate,\s*topEntry\.Index,\s*topEntry\.Inset\)\)")
            .Should().BeTrue();
        Regex.IsMatch(
                pane,
                @"var topEntry = GetTopEntryPosition\(\);\s*switch \(_outputFollow\.OnLayoutUpdated\(\s*scroller\.VerticalOffset,\s*scroller\.ScrollableHeight,\s*topEntry\.Index,\s*topEntry\.Inset\)\)")
            .Should().BeTrue();
        pane.Should()
            .Contain("list.IndexFromContainer(container)")
            .And.Contain("container.TransformToVisual(scroller).TransformPoint(new Point(0, 0)).Y")
            .And.Contain(": (_trimmedOutputEntries + topIndex, topInset);")
            .And.Contain("_trimmedOutputEntries = 0;")
            .And.NotContain(".FirstVisibleIndex", "Uno0001 fails the warnings-as-errors build on the Uno heads")
            .And.NotContain("GetAbsoluteTopEntryIndex", "every head must report a content position");

        // A trim leaves the position stale until layout; the state ignores it until OnLayoutUpdated.
        Regex.IsMatch(
                pane,
                @"_trimmedOutputEntries \+= args\.OldItems\?\.Count \?\? 1;\s*_outputFollow\.OnEntriesTrimmed\(\);")
            .Should().BeTrue();

        // ChangeView may only run from the post-layout handler.
        var layoutHandler = pane.IndexOf("private void OutputScroller_LayoutUpdated", StringComparison.Ordinal);
        var nextMember = pane.IndexOf("private bool IsWithinScrollBar", StringComparison.Ordinal);
        layoutHandler.Should().BePositive();
        nextMember.Should().BeGreaterThan(layoutHandler);
        var changeViews = Regex.Matches(pane, @"\.ChangeView\(").Select(match => match.Index).ToList();
        changeViews.Should().NotBeEmpty()
            .And.OnlyContain(index => index > layoutHandler && index < nextMember);

        Read($"src/{project}/{project}.csproj").Should()
            .Contain(@"..\Shared\Uno\ConsoleOutputFollowState.cs");
    }

    [Fact]
    public void MainWindow_TitleBarUsesThePackagedBrandMark()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/MainWindow.xaml"));
        var icon = document.Descendants()
            .Single(element => element.Name.LocalName == "TitleBar.IconSource")
            .Elements()
            .Single();

        icon.Name.LocalName.Should().Be("BitmapIconSource");
        ((string?)icon.Attribute("UriSource")).Should()
            .Be("ms-appx:///Assets/StoreLogo.png");
        ((string?)icon.Attribute("ShowAsMonochrome")).Should().Be("False");
    }

    [Fact]
    public void MainWindow_TitleBarIsNotATabStopAndCaptionColorsRespectHighContrast()
    {
        var xaml = XDocument.Parse(Read("src/MediaMatch.App/MainWindow.xaml"));
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var titleBar = xaml.Descendants()
            .Single(element =>
                element.Name.LocalName == "TitleBar" &&
                (string?)element.Attribute(xamlNamespace + "Name") == "AppTitleBar");
        ((string?)titleBar.Attribute("IsTabStop")).Should().Be("False");

        var settings = Read("src/MediaMatch.App/ViewModels/SettingsViewModel.cs");
        settings.Should()
            .Contain("TitleBarColorPolicy.Apply(")
            .And.Contain("() => App.IsHighContrastEnabled")
            .And.Contain("target.ButtonForegroundColor = null")
            .And.Contain("target.ButtonInactiveBackgroundColor = null");

        var app = Read("src/MediaMatch.App/App.xaml.cs");
        app.Should()
            .Contain("ThemeSettings.CreateForWindowId(MainWindow.AppWindow.Id)")
            .And.Contain("_themeSettings.Changed += OnThemeSettingsChanged")
            .And.Contain("_themeSettings.Changed -= OnThemeSettingsChanged")
            .And.Contain("_themeSettings?.HighContrast ?? false")
            .And.NotContain("AccessibilitySettings");
        var changedHandler = app[
            app.IndexOf("private static void OnThemeSettingsChanged", StringComparison.Ordinal)..
            app.IndexOf("private static void OnMainWindowClosed", StringComparison.Ordinal)];
        changedHandler.Should()
            .Contain("TitleBarThemeRefresh.Dispatch(")
            .And.Contain("MainWindow.DispatcherQueue.TryEnqueue")
            .And.Contain("SettingsViewModel.UpdateTitleBarColors");
    }

    [Fact]
    public void SettingsLifetime_ProductionWiringFlushesNavigationAndAppClose()
    {
        var app = Read("src/MediaMatch.App/App.xaml.cs");
        var page = Read("src/MediaMatch.App/Pages/SettingsPage.xaml.cs");
        var registration =
            Read("src/MediaMatch.App/Services/WorkflowServiceRegistration.cs");
        var coordinator =
            Read("src/MediaMatch.App/Services/CoordinatedSettingsRepository.cs");

        app.Should()
            .Contain("MainWindow.AppWindow.Closing += OnMainWindowClosing")
            .And.Contain("args.Cancel = true")
            .And.Contain("GetRequiredService<SettingsPersistenceCoordinator>()")
            .And.Contain(".FlushAsync()")
            .And.Contain("_settingsCloseFlushGate.AllowClose()")
            .And.Contain("MainWindow.Close()");
        page.Should()
            .Contain("override async void OnNavigatedFrom")
            .And.Contain("await ViewModel.WaitForPendingSettingsSavesAsync()");
        registration.Should().Contain(
            "TryAddSingleton<SettingsPersistenceCoordinator>()");
        coordinator.Should().Contain(
            "await _coordinator.FlushAsync().ConfigureAwait(false)");

        var smoke = Read("scripts/release/smoke-windows.ps1");
        smoke.Should()
            .Contain("\"SettingsTmdbApiKey\"")
            .And.Contain("\"SettingsSaveTmdbApiKey\"")
            .And.NotContain("\"SettingsSaveButton\"");
    }

    [Fact]
    public void HomePage_RoutesBothDropTargetsThroughTheDiscoveryBatch()
    {
        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");

        codeBehind.Should().Contain("AddDroppedPathsAsync(paths)");
        codeBehind.Should().Contain("StandardDataFormats.StorageItems");
        codeBehind.Should().NotContain("ScanDroppedFolderAsync(folder.Path)");
        codeBehind.Should().Contain("e.AcceptedOperation = DataPackageOperation.None");
        codeBehind.Should().Contain("await AddDroppedItemsAsync(e, requireRenameMode: true)")
            .And.Contain("await AddDroppedItemsAsync(e, requireRenameMode: false)");
        codeBehind.Should().Contain("var deferral = e.GetDeferral()");
        codeBehind.Should().Contain("deferral.Complete()");
        Read("src/MediaMatch.App/Pages/HomePage.xaml").Should()
            .Contain("AutomationProperties.AutomationId=\"PairedReviewDropArea\"");
    }

    [Fact]
    public void HomePage_LiveConfigurationPairsLoadedAttachWithUnloadedDetach()
    {
        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        var loadedStart = codeBehind.IndexOf(
            "private void HomePage_Loaded",
            StringComparison.Ordinal);
        var unloadedStart = codeBehind.IndexOf(
            "private void HomePage_Unloaded",
            StringComparison.Ordinal);
        var nextMember = codeBehind.IndexOf(
            "private void HomeContentGrid_LayoutUpdated",
            StringComparison.Ordinal);

        loadedStart.Should().BePositive();
        unloadedStart.Should().BeGreaterThan(loadedStart);
        nextMember.Should().BeGreaterThan(unloadedStart);

        var loaded = codeBehind[loadedStart..unloadedStart];
        var unloaded = codeBehind[unloadedStart..nextMember];
        var constructor = codeBehind[..loadedStart];

        constructor.Should().Contain("Loaded += HomePage_Loaded")
            .And.Contain("Unloaded += HomePage_Unloaded");
        loaded.Should().Contain("EpisodesPanel.ViewModel.AttachToLiveConfiguration()");
        unloaded.Should().Contain("EpisodesPanel.ViewModel.DetachFromLiveConfiguration()");
    }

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
    public void MatchSelection_ProviderIdHelpUsesSecondaryThemeBrush()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Dialogs/MatchSelectionDialog.xaml"));
        var help = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "TextBlock" &&
                (string?)element.Attribute("Text") ==
                "{x:Bind ViewModel.ProviderIdLocationHelp, Mode=OneWay}");

        ((string?)help.Attribute("Foreground")).Should()
            .Be("{ThemeResource TextFillColorSecondaryBrush}");
        ((string?)help.Attribute("Style")).Should().Be("{StaticResource CaptionTextBlockStyle}");
    }

    [Fact]
    public void MatchSelection_MediaTypeAccessibleNameContainsVisibleHeader()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Dialogs/MatchSelectionDialog.xaml"));
        var comboBox = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "ComboBox" &&
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "ProviderIdMediaType");

        var header = (string?)comboBox.Attribute("Header");
        var accessibleName = (string?)comboBox.Attribute("AutomationProperties.Name");

        header.Should().Be("Match type");
        accessibleName.Should().StartWith(header);
        ((string?)comboBox.Attribute("ItemsSource")).Should().Be("{x:Bind ViewModel.MediaTypeLabels, Mode=OneTime}");
        ((string?)comboBox.Attribute("SelectedIndex")).Should().Be("{x:Bind ViewModel.SelectedMediaTypeIndex, Mode=TwoWay}");
    }

    [Fact]
    public void MatchSelection_CandidatesAndProviderSearchExposeStableAccessibleNames()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Dialogs/MatchSelectionDialog.xaml"));
        var candidate = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "Grid" &&
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "{x:Bind AutomationId, Mode=OneTime}");
        var searchLink = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "HyperlinkButton" &&
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "ProviderIdSearchLink");

        ((string?)candidate.Attribute("AutomationProperties.Name")).Should()
            .Be("{x:Bind AccessibleName, Mode=OneTime}");
        ((string?)searchLink.Attribute("AutomationProperties.Name")).Should()
            .Be("{x:Bind ViewModel.ProviderSearchAccessibleName, Mode=OneWay}");
        Read("src/MediaMatch.App/Dialogs/MatchSelectionDialog.xaml").Should()
            .Contain("IsPrimaryButtonEnabled=\"{x:Bind ViewModel.CanUsePrimaryButton, Mode=OneWay}\"");
    }

    [Fact]
    public void MatchSelection_ArtworkFailureKeepsFallbackAndCompactDetailsReachable()
    {
        var xaml = Read("src/MediaMatch.App/Dialogs/MatchSelectionDialog.xaml");
        var console = Read("src/Shared/Uno/NativeConsoleInteraction.cs");

        xaml.Should().Contain("ImageFailed=\"ArtworkImage_Failed\"")
            .And.Contain("<ScrollViewer")
            .And.NotContain("MinWidth=\"440\"");
        console.Should().Contain("image.ImageFailed")
            .And.NotContain("MinWidth = 440");
        xaml.Should().NotContain("TextTrimming=\"CharacterEllipsis\"");
    }

    [Fact]
    public void MatchSelection_LargeText_WrapsCardsAndUsesOneScroller()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Dialogs/MatchSelectionDialog.xaml"));
        var list = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "MatchSuggestionsList");
        list.Attribute("MaxHeight").Should().BeNull("a 200% card is taller than any fixed nested viewport");
        ((string?)list.Attribute("ScrollViewer.VerticalScrollMode")).Should().Be("Disabled");
        list.Descendants().Where(element =>
                element.Name.LocalName == "TextBlock" && (string?)element.Attribute("Text") != "{x:Bind ConfidenceText, Mode=OneTime}")
            .Should().OnlyContain(text => (string?)text.Attribute("TextWrapping") == "Wrap");
        document.Descendants().Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == "ApplySeriesChoiceToBatch")
            .Descendants().Single(element => element.Name.LocalName == "TextBlock")
            .Attribute("TextWrapping")!.Value.Should().Be("Wrap");
    }

    [Fact]
    public void HomePage_SourceOnlyRowActionsKeepTheInvokingRowTarget()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");

        // Availability comes from the commands' own rules when the menu opens.
        xaml.Should().Contain("<MenuFlyout Opening=\"PairedReviewRowMenu_Opening\">")
            .And.NotContain("IsEnabled=\"{x:Bind CanEditFormat, Mode=OneWay}\"");
        codeBehind.Should().Contain("ViewModel.GetRowActionAvailability(pair)")
            .And.Contain("pair.Source ?? pair.Review, ViewModel.RevealReviewRowCommand")
            .And.Contain("pair.Source, ViewModel.MoveReviewRowUpCommand")
            .And.Contain("pair.Review, ViewModel.EditReviewDestinationCommand");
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

        xaml.Should().Contain("AutomationProperties.LiveSetting=\"Polite\"");
        xaml.Should().Contain("Text=\"{x:Bind ViewModel.StatusMessage, Mode=OneWay}\"");
        xaml.Should().Contain("TextWrapping=\"WrapWholeWords\"");
        xaml.Should().Contain("Grid.ColumnSpan=\"2\"");
    }

    [Fact]
    public void OwnedWorkflowPanels_BindProductionCommandsAndAccessibleNames()
    {
        var history = Read("src/MediaMatch.App/Pages/HistoryPage.xaml");
        var subtitles = Read("src/MediaMatch.App/Controls/SubtitlePanel.xaml");
        var checksums = Read("src/MediaMatch.App/Controls/SfvPanel.xaml");

        history.Should().Contain("Click=\"RevertSession_Click\"")
            .And.Contain("IsEnabled=\"{x:Bind ViewModel.CanRevertSelected, Mode=OneWay}\"")
            .And.Contain("Click=\"RevertCheckedFiles_Click\"")
            .And.Contain("Label=\"Revert Session\"")
            .And.Contain("Command=\"{x:Bind ViewModel.ClearHistoryCommand}\"");
        history.Should().Contain("AutomationProperties.AutomationId=\"RevertSessionButton\"")
            .And.Contain("AutomationProperties.AutomationId=\"RevertCheckedFilesButton\"")
            .And.Contain("AutomationProperties.AutomationId=\"ClearHistoryButton\"")
            .And.Contain("AutomationProperties.AutomationId=\"HistorySearchBox\"")
            .And.Contain("AutomationProperties.AutomationId=\"RevealHistoryEntryButton\"")
            .And.Contain("AutomationProperties.AutomationId=\"HistoryEntryRevertCheckBox\"");

        subtitles.Should().Contain("Command=\"{x:Bind ViewModel.FindCommand}\"")
            .And.Contain("Command=\"{x:Bind ViewModel.CancelSearchCommand}\"")
            .And.Contain("Command=\"{x:Bind ViewModel.ChooseDestinationCommand}\"")
            .And.Contain("Command=\"{x:Bind ViewModel.DownloadSelectedCommand}\"");
        subtitles.Should().Contain("AutomationProperties.AutomationId=\"FindSubtitlesButton\"")
            .And.Contain("AutomationProperties.AutomationId=\"CancelSubtitleSearchButton\"")
            .And.Contain("AutomationProperties.AutomationId=\"ChooseSubtitleFolderButton\"")
            .And.Contain("AutomationProperties.AutomationId=\"DownloadSelectedSubtitlesButton\"");

        checksums.Should().Contain("Command=\"{x:Bind ViewModel.VerifyAllCommand}\"")
            .And.Contain("Command=\"{x:Bind ViewModel.LoadFilesCommand}\"")
            .And.Contain("Command=\"{x:Bind ViewModel.LoadChecksumFileCommand}\"")
            .And.Contain("Command=\"{x:Bind ViewModel.ClearCommand}\"");
        checksums.Should().Contain("AutomationProperties.AutomationId=\"CalculateChecksumsButton\"")
            .And.Contain("AutomationProperties.AutomationId=\"OpenChecksumManifestButton\"")
            .And.Contain("AutomationProperties.AutomationId=\"ClearChecksumFilesButton\"");
    }

    [Fact]
    public void History_NarrowFailureLayout_UsesOneColumnAndSharesTheSearchRow()
    {
        var page = XDocument.Parse(Read("src/MediaMatch.App/Pages/HistoryPage.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => page.Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == name);
        var narrow = Named("NarrowHistoryLayout").Descendants()
            .Where(element => element.Name.LocalName == "Setter")
            .ToDictionary(element => (string)element.Attribute("Target")!,
                element => (string)element.Attribute("Value")!);

        // At 520 x 640 with the failure InfoBar open, a separate search row
        // left only 40 DIPs for the two-line session item.
        narrow["HistorySearchBox.(Grid.Row)"].Should().Be("0");
        narrow["HistorySearchBox.(Grid.Column)"].Should().Be("1");
        narrow["SessionDetailPanel.(Grid.Row)"].Should().Be("1");
        narrow["SessionDetailPanel.(Grid.Column)"].Should().Be("0");
        narrow["HistoryMasterDetail.ColumnSpacing"].Should().Be("0");
        narrow["DetailColumn.Width"].Should().Be("0");
        Named("DetailColumn").Parent!.Parent!.Should().BeSameAs(Named("HistoryMasterDetail"));
        var header = Named("HistorySearchBox").Parent!;
        header.Elements().Should().Contain(element => (string?)element.Attribute("Text") == "Sessions");
        header.Element(header.GetDefaultNamespace() + "Grid.ColumnDefinitions")!.Elements()
            .Select(column => (string?)column.Attribute("Width")).Should().Equal("Auto", "*");
        int.Parse(narrow["HistoryLayoutRoot.RowSpacing"]).Should().BeLessThanOrEqualTo(8);
    }

    [Fact]
    public void History_DetailActions_LeaveRoomForEllipsizedNamesAndFullPaths()
    {
        var page = XDocument.Parse(Read("src/MediaMatch.App/Pages/HistoryPage.xaml"));
        var check = page.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "HistoryEntryRevertCheckBox");
        ((int?)check.Attribute("MinWidth")).Should().Be(32,
            "the default 120 DIP checkbox crowds out the names and Reveal button");
        var entry = check.Parent!;
        ((string?)entry.Attribute("ToolTipService.ToolTip")).Should().Be("{x:Bind FullPathTooltip, Mode=OneTime}");
        ((string?)entry.Attribute("AutomationProperties.Name")).Should().Contain("AccessibleName");
        foreach (var field in new[] { "OriginalFileName", "NewFileName", "DirectoryLabel" })
        {
            var text = entry.Descendants().Single(element =>
                (string?)element.Attribute("Text") == $"{{x:Bind {field}, Mode=OneTime}}");
            ((string?)text.Attribute("TextWrapping")).Should().Be("NoWrap", field);
            ((string?)text.Attribute("TextTrimming")).Should().Be("CharacterEllipsis", field);
        }
    }

    [Fact]
    public void HistoryConfirmations_StateJournalAndSessionBoundaries()
    {
        var viewModel = Read("src/MediaMatch.App/ViewModels/HistoryViewModel.cs");

        viewModel.Should().Contain("Content = UiText.Get(\"ReviewClearHistoryPrompt\")")
            .And.Contain("UiText.Get(\"ReviewOtherSessionsUnchanged\")")
            .And.Contain("UiText.Get(\"ReviewCheckedScope\")");
        UiText.Get("ReviewClearHistoryPrompt").Should().Contain("This removes history records only.")
            .And.Contain("It will not undo, move, copy, delete, or otherwise change any files.");
        UiText.Get("ReviewOtherSessionsUnchanged").Should().Contain(
            "Files from other history sessions will not be changed.");
        UiText.Get("ReviewCheckedScope").Should().Contain("Unchecked entries in this session will not be changed.");
        UiText.Get("ReviewSessionScope").Should().Contain("Every revertible file listed above is included")
            .And.Contain("even if its checkbox is unchecked");
        var list = XDocument.Parse(Read("src/MediaMatch.App/Dialogs/RevertConfirmation.xaml"))
            .Descendants().Single(element => element.Name.LocalName == "ListView");
        ((int?)list.Attribute("MaxHeight")).Should().BePositive();
        ((string?)list.Attribute("IsTabStop")).Should().Be("True");
        var pair = list.Descendants().Single(element => (string?)element.Attribute("Text") == "{x:Bind FileNamePair, Mode=OneTime}");
        ((string?)pair.Attribute("TextWrapping")).Should().Be("Wrap");
        ((string?)pair.Parent!.Attribute("ToolTipService.ToolTip")).Should().Contain("FullPathTooltip");
        ((string?)pair.Parent.Attribute("AutomationProperties.Name")).Should().Be("{x:Bind ConfirmationAccessibleName, Mode=OneTime}");
        var replacement = pair.Parent.Elements().Single(element =>
            (string?)element.Attribute("Text") == "{x:Bind ReplacementNote, Mode=OneTime}");
        ((string?)replacement.Attribute("Visibility")).Should().Be("{x:Bind RestoresReplacement, Mode=OneTime}");
        ((string?)replacement.Attribute("TextWrapping")).Should().Be("Wrap");
        Read("src/MediaMatch.App/Dialogs/RevertConfirmation.xaml.cs").Should()
            .Contain("AutomationProperties.SetName(args.ItemContainer, entry.ConfirmationAccessibleName)");
        viewModel.Should().Contain("SecondaryButtonText = UiText.Get(\"ReviewClear\")")
            .And.Contain("DefaultButton = ContentDialogButton.Close")
            .And.NotContain("PrimaryButtonText = UiText.Get(\"ReviewClear\")")
            .And.NotContain("PrimaryButtonText = \"Clear\"");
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
        subtitle.Should().Contain("Target=\"FindActions.(Grid.Row)\" Value=\"1\"",
            "Find and its Cancel button move to the second row together");
        subtitle.Should().NotContain("<StackPanel Grid.Row=\"0\" Orientation=\"Horizontal\"");
        var destination = subtitleDocument.Descendants(presentationNamespace + "TextBox")
            .Single(element => (string?)element.Attribute("AutomationProperties.AutomationId") == "SubtitleDestinationPath");
        ((string?)destination.Attribute("TextWrapping")).Should().Be("Wrap",
            "the source-folder default must remain readable beside the two folder actions");
        destination.Attribute("Height").Should().BeNull("the destination needs a second line at minimum width");
        history.Should().NotContain("MaxWidth=\"400\"");
        XDocument.Parse(history).Descendants()
            .Should().Contain(element =>
                element.Name.LocalName == "Grid" &&
                (string?)element.Attribute("Grid.Row") == "0" &&
                (string?)element.Attribute("ColumnSpacing") == "8");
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
            "[RelayCommand(CanExecute = nameof(CanSaveTmdbApiKey))]");
        viewModel.Should().Contain("if (!HasLoadedSettings || IsSavingProvider)");
        viewModel.Should().Contain("UiText.Get(\"ConfigLoadFailed\")");
        UiText.Get("ConfigLoadFailed").Should().Contain("Values shown are not your saved settings");
        viewModel.Should().NotContain("SaveSettingsAsync");
        xaml.Should().NotContain("SettingsDirtyBar")
            .And.NotContain("SettingsSaveButton");
    }

    [Fact]
    public void SettingsRenameHelp_UsesSupportedEngineTokens()
    {
        var xaml = Read("src/MediaMatch.App/Pages/SettingsPage.xaml");

        xaml.Should().Contain("PlaceholderText=\"{}{n} ({y})/");
        xaml.Should().Contain("{n}/Season {s00}/{n} - {s00e00}");
        xaml.Should().Contain("Supported tokens include {n}, {s00}");
        xaml.Should().NotContain("{SeriesName}");
        xaml.Should().NotContain("{Season:D2}");
        xaml.Should().NotContain("Use {Name}, {Year}");
    }

    [Fact]
    public void SettingsPage_FontPreviewWrapsBelowItsHeaderWithoutFixedTextMetrics()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/SettingsPage.xaml"));
        var card = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "SettingsFontPreviewCard");

        ((string?)card.Attribute("ContentAlignment")).Should().Be("Vertical",
            "the localized header and description must not compete with the preview for width");
        ((string?)card.Attribute("HorizontalContentAlignment")).Should().Be("Stretch");
        card.DescendantsAndSelf().Attributes("MinWidth").Should().BeEmpty();

        foreach (var id in new[] { "SettingsFontPreviewText", "SettingsFontPreviewCaption" })
        {
            var text = card.Descendants().Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == id);
            ((string?)text.Attribute("TextWrapping")).Should().Be("Wrap",
                $"{id} must break even a long word at the edge of the viewport");
            text.Attribute("LineHeight").Should().BeNull("Windows text scaling determines the line height");
        }
    }

    [Fact]
    public void SettingsPage_ProviderDeepLinksDoNotWaitForScrollingToRealizeTheirTargets()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/SettingsPage.xaml"));
        XNamespace toolkit = "using:CommunityToolkit.WinUI.Controls";
        var providers = document.Descendants(toolkit + "SettingsExpander").Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "SettingsProvidersGroup");
        var targets = providers.Descendants().Where(element =>
            element.Name.LocalName is "PasswordBox" or "LocalImdbIndexControl").ToList();

        targets.Should().NotBeEmpty();
        foreach (var target in targets)
        {
            target.Ancestors(toolkit + "SettingsExpander.Items").Should().BeEmpty(
                "a virtualized provider field cannot take initial focus and steals it when scrolled into view later");
        }

        Read("src/MediaMatch.App/Pages/SettingsPage.xaml.cs").Should()
            .Match("*_providerFocus.Capture();*await load;*!_providerFocus.TryRelease(request)*" +
                "!request.Policy.ShouldFocusHandoff(*SettingsScrollViewer.ChangeView(*control.Focus(*",
                "a delayed settings read must not scroll or take focus after the user moved on");
    }

    [Fact]
    public void SettingsPage_UsesCardsInstantApplyAndInlineProviderWrites()
    {
        var xaml = Read("src/MediaMatch.App/Pages/SettingsPage.xaml");
        var document = XDocument.Parse(xaml);

        ((string?)document.Root!.Attribute(XNamespace.Xmlns + "toolkit"))
            .Should().Be("using:CommunityToolkit.WinUI.Controls");
        xaml.Should().Contain("<toolkit:SettingsExpander")
            .And.Contain("<toolkit:SettingsCard");
        XNamespace toolkit = "using:CommunityToolkit.WinUI.Controls";
        document.Descendants(toolkit + "SettingsExpander.Items")
            .Elements().Should().NotBeEmpty()
            .And.OnlyContain(item => item.Name == toolkit + "SettingsCard",
                "SettingsExpander applies a SettingsCard style directly to each realized item");
        xaml.Should().NotContain("SettingsDirtyBar")
            .And.NotContain("SettingsSaveButton")
            .And.NotContain("SaveSettingsCommand");
        document.Descendants()
            .Where(element => element.Name.LocalName == "PasswordBox")
            .Should().HaveCount(10)
            .And.OnlyContain(box =>
                (string?)box.Attribute("PasswordRevealMode") == "Peek");
        document.Descendants()
            .Where(element =>
                ((string?)element.Attribute(
                    "AutomationProperties.AutomationId"))?
                    .StartsWith(
                        "SettingsSave",
                        StringComparison.Ordinal) == true)
            .Should().HaveCount(8);

        xaml.IndexOf(
                "SettingsNamingStyleCard",
                StringComparison.Ordinal)
            .Should().BeLessThan(xaml.IndexOf(
                "SettingsMovieRenamePattern",
                StringComparison.Ordinal));
        xaml.IndexOf(
                "SettingsOutputFoldersGroup",
                StringComparison.Ordinal)
            .Should().BeLessThan(xaml.IndexOf(
                "SettingsRenamePreview",
                StringComparison.Ordinal));
        xaml.Should().NotContain("CredentialRecoveryArchivePath")
            .And.NotContain(".dat");
        Read("src/MediaMatch.App/Controls/LocalImdbIndexControl.xaml.cs")
            .Should().Contain("DefaultButton = ContentDialogButton.Primary")
            .And.NotContain("ex.Message");
    }

    [Theory]
    [InlineData("SettingsMovieRenamePattern", "MovieRenamePattern")]
    [InlineData("SettingsSeriesRenamePattern", "SeriesRenamePattern")]
    [InlineData("SettingsAnimeRenamePattern", "AnimeRenamePattern")]
    public void SettingsPage_PatternBox_SharesTheFixedPatternColumnAndShowsTheWholePattern(
        string automationId,
        string property)
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/SettingsPage.xaml"));
        XNamespace controls = "using:MediaMatch.App.Controls";
        var box = document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == automationId);

        box.Ancestors(controls + "FixedColumnPanel").Should().ContainSingle(
                "a self-sizing row makes a short pattern's box narrower than the others")
            .Which.Attribute("Style")!.Value.Should().Be("{StaticResource PatternColumnStyle}");
        ((string?)box.Attribute("ToolTipService.ToolTip")).Should().Be(
            $"{{x:Bind vm:SettingsViewModel.PatternToolTip(ViewModel.{property}), Mode=OneWay}}");
    }

    [Fact]
    public void SettingsPage_FixedColumnGroups_WrapTheirCardsBeforeTheColumnOverflows()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/SettingsPage.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace controls = "using:MediaMatch.App.Controls";
        var threshold = double.Parse(
            document.Descendants(x + "Double")
                .Single(element => (string?)element.Attribute(x + "Key") == "WideContentCardWrapThreshold").Value,
            CultureInfo.InvariantCulture);
        var columns = document.Descendants(controls + "FixedColumnPanel").ToList();

        columns.Should().NotBeEmpty();
        foreach (var column in columns)
        {
            var styleKey = ((string)column.Attribute("Style")!)
                .Replace("{StaticResource ", string.Empty, StringComparison.Ordinal).TrimEnd('}');
            var width = double.Parse(
                (string)document.Descendants()
                    .Single(element => element.Name.LocalName == "Style" && (string?)element.Attribute(x + "Key") == styleKey)
                    .Elements().Single(setter => (string?)setter.Attribute("Property") == "ColumnWidth")
                    .Attribute("Value")!,
                CultureInfo.InvariantCulture);
            var alias = NearestWrapThreshold(column);

            alias.Should().NotBeNull($"the {styleKey} column needs a wrap threshold that fits it");
            alias!.Name.LocalName.Should().Be("StaticResource");
            ((string?)alias.Attribute("ResourceKey")).Should().Be(
                "WideContentCardWrapThreshold",
                $"the card around the {styleKey} column must wrap before the column overflows");
            // Expander items pad 58 on the left and 44 on the right, the header keeps a 24 margin and needs about 150 to stay readable.
            threshold.Should().BeGreaterThanOrEqualTo(
                width + 58 + 44 + 24 + 150,
                $"a card narrower than the {styleKey} column and its header must wrap instead of clipping the column");
        }

        // Resource lookup walks up from the card, so the nearest dictionary that defines the threshold wins, and one that
        // merges the toolkit's SettingsControls dictionary brings back its default 476 unless it overrides it.
        static XElement? NearestWrapThreshold(XElement element)
        {
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var ancestor in element.Ancestors())
            {
                var resources = ancestor.Elements()
                    .SingleOrDefault(child => child.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal));
                if (resources is null)
                    continue;

                var own = resources.Descendants()
                    .FirstOrDefault(child => (string?)child.Attribute(x + "Key") == "SettingsCardWrapThreshold");
                if (own is not null)
                    return own;
                if (resources.Descendants().Any(child =>
                        ((string?)child.Attribute("Source"))?.Contains("CommunityToolkit.WinUI.Controls.SettingsControls", StringComparison.Ordinal) == true))
                    return null;
            }

            return null;
        }
    }

    [Theory]
    [InlineData("tvmaze", "MatchWithTvMazeMenuItem")]
    [InlineData("wikidata", "MatchWithWikidataMenuItem")]
    public void HomePage_ExposesKeylessProviderForOneOffMatching(
        string datasource,
        string automationId)
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var item = document.Descendants()
            .Single(element => element.Name.LocalName == "RadioMenuFlyoutItem"
                && (string?)element.Attribute("CommandParameter") == datasource);

        ((string?)item.Attribute("Command")).Should()
            .Be("{x:Bind ViewModel.MatchWithDatasourceCommand}");
        ((string?)item.Attribute("AutomationProperties.Name")).Should()
            .StartWith((string?)item.Attribute("Text"));
        ((string?)item.Attribute("AutomationProperties.AutomationId")).Should()
            .Be(automationId);
    }

    [Theory]
    [InlineData("MediaMatch.App.Linux")]
    [InlineData("MediaMatch.App.macOS")]
    [InlineData("MediaMatch.App.Web")]
    public void AboutPage_AttributionLinksHaveDynamicNamesAndStableAutomationIds(string project)
    {
        var document = XDocument.Parse(Read($"src/{project}/Pages/AboutPage.xaml"));
        var ids = new[]
        {
            "TvMazeSourceLink",
            "TvMazeLicenseLink",
            "WikidataSourceLink",
            "WikidataLicenseLink",
            "AniListSourceLink",
            "JikanSourceLink",
            "MyAnimeListSourceLink",
            "TmdbSourceLink",
            "OmdbSourceLink",
            "TheTvdbSourceLink",
            "ImdbNonCommercialDatasetsLink"
        };

        foreach (var id in ids)
        {
            var link = document.Descendants()
                .Single(element => (string?)element.Attribute("AutomationProperties.AutomationId") == id);

            link.Name.LocalName.Should().Be("HyperlinkButton");
            ((string?)link.Attribute("NavigateUri")).Should().StartWith("{Binding");
            ((string?)link.Attribute("Content")).Should().StartWith("{Binding");
            ((string?)link.Attribute("AutomationProperties.Name")).Should().StartWith("{Binding");
        }

        var hardCodedColors = document.Descendants()
            .SelectMany(element => element.Attributes())
            .Where(attribute =>
                attribute.Name.LocalName is "Foreground" or "Background" or "BorderBrush")
            .Where(attribute =>
                ((string)attribute).StartsWith('#'))
            .ToList();
        hardCodedColors.Should().BeEmpty(
            "About-page attribution must use theme resources");

        var heading = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "TextBlock" &&
                (string?)element.Attribute("Text") == "Data sources & attribution");
        heading.Should().NotBeNull();
    }

    [Fact]
    public void AboutPage_GroupsAccessibleAttributionsInScrollableNativeExpander()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Pages/AboutPage.xaml"));
        var scrollViewer = document.Descendants()
            .Single(element => element.Name.LocalName == "ScrollViewer");
        var layout = scrollViewer.Elements()
            .Single(element => element.Name.LocalName == "StackPanel");
        var expander = document.Descendants()
            .Single(element => element.Name.LocalName == "SettingsExpander");
        var link = document.Descendants()
            .Single(element => element.Name.LocalName == "HyperlinkButton" &&
                (string?)element.Attribute("NavigateUri") == "{Binding Uri}");

        ((string?)scrollViewer.Attribute("VerticalScrollBarVisibility")).Should().Be("Auto");
        ((string?)layout.Attribute("Margin")).Should().Be("24,16,24,32");
        ((string?)layout.Attribute("MaxWidth")).Should().Be("720");
        ((string?)expander.Attribute("Header")).Should().Be("Data sources & attribution");
        ((string?)expander.Attribute("ItemsSource")).Should()
            .Be("{Binding AttributionSources}");
        ((string?)expander.Attribute("AutomationProperties.AutomationId")).Should()
            .Be("AboutDataSourcesExpander");
        ((string?)link.Attribute("AutomationProperties.AutomationId")).Should()
            .Be("{Binding AutomationId}");
        ((string?)link.Attribute("AutomationProperties.Name")).Should()
            .Be("{Binding AutomationName}");
        ((string?)link.Attribute("ToolTipService.ToolTip")).Should()
            .Be("{Binding Text}");

        var stops = new[] { "CopyVersionEnvironmentButton", "AboutGitHubLink", "AboutDataSourcesExpander" };
        layout.Descendants()
            .Where(element => stops.Contains((string?)element.Attribute("AutomationProperties.AutomationId")))
            .OrderBy(element => (int?)element.Attribute("TabIndex") ?? int.MaxValue)
            .Select(element => (string?)element.Attribute("AutomationProperties.AutomationId"))
            .Should().Equal(stops, "keyboard traversal should follow the visible About actions");

        document.Descendants()
            .Where(element =>
                (string?)element.Attribute("Foreground") is string foreground &&
                foreground.StartsWith('#'))
            .Should().BeEmpty();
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
        var radioMenuItems = document
            .Descendants()
            .Where(element => element.Name.LocalName == "RadioMenuFlyoutItem")
            .ToList();

        menuItems.Concat(radioMenuItems).Should().NotBeEmpty();
        foreach (var menuItem in menuItems)
        {
            var automationName = (string?)menuItem.Attribute("AutomationProperties.Name");
            automationName.Should().NotBeNullOrWhiteSpace();
            if (!automationName!.Contains("{x:Bind", StringComparison.Ordinal))
                automationName.Should().Be((string?)menuItem.Attribute("Text"));
        }
        radioMenuItems.Should().OnlyContain(item =>
            !string.IsNullOrWhiteSpace(
                (string?)item.Attribute("AutomationProperties.Name")) &&
            !string.IsNullOrWhiteSpace(
                (string?)item.Attribute("AutomationProperties.AutomationId")));
        xaml.Should().NotContain("MatchModeBrush");
        xaml.Should().Contain("{ThemeResource AccentFillColorDefaultBrush}");
        xaml.Should().Contain("{ThemeResource SystemFillColorCautionBrush}");
        xaml.Should().Contain("{ThemeResource SystemFillColorCriticalBrush}");
        xaml.Should().Contain("{ThemeResource TextFillColorSecondaryBrush}");
        xaml.Should().NotContain("Color=\"#");
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var modeStates = document.Descendants()
            .Single(element => element.Attribute(xamlNamespace + "Name")?.Value == "MatchModeVisualStates");
        var stateRootName = (string?)modeStates.Parent!.Parent!.Attribute(xamlNamespace + "Name");
        stateRootName.Should().Be("HomeLayoutRoot",
            "GoToState(Page, ...) resolves groups on the page's content root, not the Page");
    }

    [Fact]
    public void HomePage_RowMenu_ExposesEveryIssue221ActionAndStableTarget()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var identifiers = document.Descendants()
            .Where(element => element.Name.LocalName == "MenuFlyoutItem")
            .Select(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId"))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        var expected = new[]
        {
            "EditMatchRowMenuItem",
            "EditDestinationFilenameRowMenuItem",
            "EditRenameFileFormat",
            "RematchReviewRowMenuItem",
            "MoveReviewRowUpMenuItem",
            "MoveReviewRowDownMenuItem",
            "RevealReviewRowMenuItem",
            "InspectRenameFileMediaInfo",
            "RemovePairedFileMenuItem"
        };
        identifiers.Should().Contain(expected);
        var rowMenu = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "MenuFlyout" &&
                (string?)element.Attribute("Opening") == "PairedReviewRowMenu_Opening")
            .Elements()
            .Where(element => element.Name.LocalName == "MenuFlyoutItem")
            .ToArray();
        rowMenu.Select(element => (string?)element.Attribute("AutomationProperties.AutomationId"))
            .Should().Equal(expected, "the row menu follows the issue #221 order");
        rowMenu.Should().OnlyContain(element =>
            element.Elements().Any(child => child.Name.LocalName == "MenuFlyoutItem.Icon") &&
            !string.IsNullOrWhiteSpace((string?)element.Attribute("ToolTipService.ToolTip")));
        // Row-scoped actions resolve by the opaque row key; never by a display path.
        rowMenu.Where(element => (string?)element.Attribute("Click") is not
                ("EditRenameFileFormat_Click" or "InspectMediaInfo_Click"))
            .Should().OnlyContain(element =>
                (string?)element.Attribute("Tag") == "{x:Bind Key, Mode=OneWay}");
        ((string?)rowMenu[1].Attribute("KeyboardAcceleratorTextOverride")).Should().Be("F2");
        ((string?)rowMenu[4].Attribute("KeyboardAcceleratorTextOverride")).Should().Be("Alt+Up");
        ((string?)rowMenu[5].Attribute("KeyboardAcceleratorTextOverride")).Should().Be("Alt+Down");
        ((string?)rowMenu[8].Attribute("KeyboardAcceleratorTextOverride")).Should().Be("Delete");
        var list = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "PairedReviewList");
        list.Descendants()
            .Where(element => element.Name.LocalName == "KeyboardAccelerator")
            .Select(element => ((string?)element.Attribute("Key"), (string?)element.Attribute("Modifiers")))
            .Should().BeEquivalentTo(new (string?, string?)[] { ("F2", null), ("Up", "Menu"), ("Down", "Menu") });
    }

    [Fact]
    public void HomePage_ShortNarrowLayoutPreservesCompleteReviewRowsAtWidthTransitions()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var document = XDocument.Parse(xaml);
        var presentationNamespace = document.Root!.Name.Namespace;
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");

        var narrow = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "NarrowPageLayout");
        var wide = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "WidePageLayout");
        ((string?)narrow.Descendants(presentationNamespace + "AdaptiveTrigger")
            .Single().Attribute("MinWindowWidth")).Should().Be("0");
        ((string?)wide.Descendants(presentationNamespace + "AdaptiveTrigger")
            .Single().Attribute("MinWindowWidth")).Should().Be("900",
            "899 DIP is compact and 900 DIP is the wide transition");

        narrow.ToString().Should().NotContain(".MinHeight");
        AssertLayout("PairedReviewHeader", "PairedSourceHeading", "PairedProposalHeading");
        AssertLayout("PairedReviewRow", "PairedSourceCard", "PairedReviewCard");

        var reviewList = document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == "PairedReviewList");
        ((string?)reviewList.Attribute("ScrollViewer.HorizontalScrollMode")).Should().Be("Disabled");
        ((string?)reviewList.Attribute("ScrollViewer.HorizontalScrollBarVisibility")).Should().Be("Disabled");
        var pageScroller = reviewList.Ancestors(presentationNamespace + "ScrollViewer").Should().ContainSingle(
            "only the page scroll host may wrap the review list").Which;
        ((string?)pageScroller.Attribute(xamlNamespace + "Name")).Should().Be("HomePageScrollViewer");
        var contentGrid = pageScroller.Elements(presentationNamespace + "Grid").Should().ContainSingle().Which;
        ((string?)contentGrid.Attribute(xamlNamespace + "Name")).Should().Be("HomeContentGrid");
        ((string?)contentGrid.Attribute("Height")).Should().Be("0",
            "an explicit finite content height keeps list virtualization bounded inside the page scroll host");
        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        codeBehind.Should().Contain("PairedReviewLayout ReviewLayout => ViewModel.ReviewLayout;")
            .And.Match("*HomeContentGrid.LayoutUpdated += HomeContentGrid_LayoutUpdated;*" +
                "void HomeContentGrid_LayoutUpdated(*XamlRoot is { } root*ReviewLayout.UpdateWidth(root.Size.Width);*");
        codeBehind.Should().Contain("HomeContentGrid.Height = target");
        codeBehind.Should().Contain("minimumListArea = SubtitlesPanel.MinHeight");
        codeBehind.Should().Contain("activeFlexibleRow?.Margin.Top ?? 0")
            .And.Contain("activeFlexibleRow?.Margin.Bottom ?? 0");
        var subtitles = XDocument.Parse(Read("src/MediaMatch.App/Controls/SubtitlePanel.xaml"));
        ((double?)subtitles.Root!.Attribute("MinHeight")).Should().BeGreaterThan(440,
            "the keyless notice and download controls must scroll together above the status row");
        codeBehind.Should().Contain("HomePageLayoutMetrics.ContentHeight(");
        document.Descendants(presentationNamespace + "CheckBox")
            .Where(element => (string?)element.Attribute("MinHeight") is not null)
            .Should().HaveCountGreaterThanOrEqualTo(2)
            .And.OnlyContain(element => (string?)element.Attribute("MinHeight") == "32");

        void AssertLayout(string gridName, string sourceName, string proposalName)
        {
            XElement Named(string name) => document.Descendants().Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == name);
            var grid = Named(gridName);
            grid.Descendants(presentationNamespace + "AdaptiveTrigger").Should().BeEmpty();
            grid.Element(presentationNamespace + "Grid.ColumnDefinitions")!.Elements()
                .Select(column => (string?)column.Attribute("Width")).Should().Equal("*", "*");
            grid.Element(presentationNamespace + "Grid.ColumnDefinitions")!.Elements()
                .Select(column => (string?)column.Attribute("MaxWidth")).Should().Equal(
                    ["{StaticResource PairedSourceColumnMaxWidth}", null],
                    "the matched name stays next to its source on a wide window, and the headings stay over their columns");
            grid.Element(presentationNamespace + "Grid.RowDefinitions")!.Elements().Take(2)
                .Select(row => (string?)row.Attribute("Height")).Should().Equal("Auto", "Auto");
            var source = Named(sourceName);
            var proposal = Named(proposalName);
            new[] { source, proposal }.Should().OnlyContain(element => element.Parent == grid);
            ((string?)source.Attribute("Grid.ColumnSpan")).Should().Be("{x:Bind ReviewLayout.CardSpan, Mode=OneWay}");
            ((string?)proposal.Attribute("Grid.ColumnSpan")).Should().Be("{x:Bind ReviewLayout.CardSpan, Mode=OneWay}");
            ((string?)proposal.Attribute("Grid.Column")).Should().Be("{x:Bind ReviewLayout.ProposalColumn, Mode=OneWay}");
            ((string?)proposal.Attribute("Grid.Row")).Should().Be("{x:Bind ReviewLayout.ProposalRow, Mode=OneWay}");
            ((string?)proposal.Attribute("Margin")).Should().Be("40,0,0,0", "the artwork, or the checkbox above it, fills the indent");
        }
    }

    [Fact]
    public void HomePage_CompactEmptyStateAndReviewHeaderDoNotExposeClippedControls()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var document = XDocument.Parse(xaml);
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var emptyStateContent = document.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "EmptyStateContent");
        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");

        var emptyStateActions = emptyStateContent.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "EmptyStateActions");
        emptyStateActions.Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .Select(element => (string?)element.Attribute("AutomationProperties.AutomationId"))
            .Should().Equal("EmptyStateAddFilesButton", "EmptyStateAddFolderButton");
        codeBehind.Should().Contain("HomePageLayoutMetrics.ShowEmptyStateControls(")
            .And.Contain("EmptyStateActions.Visibility =")
            .And.NotContain("EmptyStateAddFilesButton.Visibility =");
        emptyStateContent.Descendants().Should().Contain(element =>
            element.Name.LocalName == "TextBlock" &&
            (string?)element.Attribute("Text") ==
                "Add media files or a folder, or drop them here");

        var header = document.Descendants().Single(element =>
            (string?)element.Attribute(xamlNamespace + "Name") == "PairedReviewHeader");
        header.Descendants().Where(element => element.Name.LocalName == "TextBlock")
            .Select(element => (string?)element.Attribute("Text")).Should().Equal("Source Files", "Matched Names");
        var matchedNames = header.Descendants()
            .Single(element =>
                element.Name.LocalName == "TextBlock" &&
                (string?)element.Attribute("Text") == "Matched Names");
        ((string?)matchedNames.Attribute("TextWrapping")).Should().Be("NoWrap");
        var selectAll = document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "SelectAllIncludedFilesCheckBox");
        ((string?)selectAll.Attribute("Content")).Should().Be("Select all");
    }

    [Fact]
    public void HomePage_ModePanelsUseOneFluentGapInsteadOfCollapsedRowSpacing()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var contentGrid = document.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "HomeContentGrid");
        ((string?)contentGrid.Attribute("RowSpacing")).Should().Be("0");

        foreach (var panelName in new[]
        {
            "FileMatchingCommandBar",
            "RenamePanel",
            "EpisodesPanel",
            "SubtitlesPanel",
            "SfvPanel",
            "FilterPanel",
            "ListPanel"
        })
        {
            var panel = document.Descendants()
                .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == panelName);
            ((string?)panel.Attribute("Margin")).Should().Be("0,8,0,0");
        }

        var shortState = document.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "ShortPageHeight");
        shortState.Descendants().Should().NotContain(element =>
            element.Name.LocalName == "Setter" &&
            (string?)element.Attribute("Target") == "HomeContentGrid.RowSpacing");
        var shortMargins = shortState.Descendants()
            .Where(element => element.Name.LocalName == "Setter")
            .ToDictionary(
                element => (string)element.Attribute("Target")!,
                element => (string)element.Attribute("Value")!);
        foreach (var target in new[]
        {
            "FileMatchingCommandBar.Margin",
            "RenamePanel.Margin",
            "EpisodesPanel.Margin",
            "SubtitlesPanel.Margin",
            "SfvPanel.Margin",
            "FilterPanel.Margin",
            "ListPanel.Margin",
            "RenameBatchProgressArea.Margin",
            "RenameModeSummary.Margin"
        })
        {
            shortMargins[target].Should().Be("0,4,0,0");
        }
        shortMargins["NotificationBar.Margin"].Should().Be("0,0,0,4");

        foreach (var elementName in new[]
        {
            "NotificationBar",
            "RenameBatchProgressArea",
            "RenameModeSummary"
        })
        {
            var gapElement = document.Descendants()
                .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == elementName);
            ((string?)gapElement.Attribute("Margin")).Should().Be(
                elementName == "NotificationBar" ? "0,0,0,8" : "0,8,0,0");
        }
    }

    [Fact]
    public void HomePage_ActivePanelOwnsShellChromeStatusAndKeyboard()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var shell = XDocument.Parse(Read("src/MediaMatch.App/MainWindow.xaml"));
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");

        var modeIds = shell.Descendants()
            .Where(element => element.Name.LocalName == "NavigationViewItem" &&
                element.Attribute("Tag") is not null)
            .Select(element => (string?)element.Attribute("AutomationProperties.AutomationId"))
            .ToList();
        modeIds.Should().ContainInOrder(
            "MainNavigationHome",
            "MainNavigationEpisodes",
            "MainNavigationSubtitles",
            "MainNavigationChecksums",
            "MainNavigationFilter",
            "MainNavigationList",
            "MainNavigationHistory",
            "MainNavigationAbout");
        modeIds.Should().OnlyHaveUniqueItems().And.NotContainNulls();

        var commandBar = document.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") ==
                "FileMatchingCommandBar");
        var primaryActions = commandBar.Descendants()
            .Where(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") is
                    "AddFilesButton" or "AddFolderButton" or "MatchPreviewButton" or
                    "RenameApplyButton" or "TestPlanButton" or
                    "RenameActionSelector")
            .ToList();
        primaryActions.Select(action =>
                (string?)action.Attribute("AutomationProperties.AutomationId"))
            .Should().Equal(
                "AddFilesButton",
                "AddFolderButton",
                "MatchPreviewButton",
                "RenameApplyButton",
                "TestPlanButton",
                "RenameActionSelector");
        ((string?)commandBar.Attribute("IsDynamicOverflowEnabled")).Should().Be("True");

        var statusMessage = shell.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") ==
                "StatusMessageText");
        statusMessage.Attribute("AutomationProperties.LiveSetting")?.Value.Should().Be("Polite");
        codeBehind.Should().Contain("ActivePanelStatusProvider()")
            .And.Contain("App.MainWindow.UpdateShellStatus(")
            .And.Contain("App.MainWindow.AnnounceShellStatus(announcement)");

        foreach (var shellName in new[]
                 {
                     "PresetsPanel",
                     "FileMatchingCommandBar",
                     "RenameBatchProgressArea",
                     "RenameModeSummary"
                 })
        {
            codeBehind.Should().Contain($"{shellName}.Visibility = renameVisibility");
        }
        codeBehind.Should().Contain("IsRenameModeActive ? string.Empty : provider.ShellStatusMessage")
            .And.NotContain("WorkflowGuidanceArea");

        codeBehind.Should().Contain("if (!IsRenameModeActive)")
            .And.Contain("PageKeyboardAccelerator_Invoked")
            .And.Contain("Page_DragOver");
        codeBehind.Should().Contain("requireRenameMode: true");
        codeBehind.Should().Contain("SubscribeToPanelStatus()");
        codeBehind.Should().Contain("UnsubscribeFromPanelStatus()");
    }

    [Fact]
    public void HomePage_CompactGuidanceUsesThemeResourcesAndRemainsReadable()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var notification = document.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") ==
                "NotificationBar");
        notification.Attribute("Title").Should().BeNull("an unconditional binding can overwrite a newer operation");
        notification.Attribute("Message").Should().BeNull();
        var code = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        code.Should().Contain("NotificationBar.Title = ViewModel.WorkflowStepTitle;")
            .And.Contain("NotificationBar.Message = ViewModel.WorkflowGuidance;")
            .And.Contain("_notificationState.IsWelcomeActive || _notificationService.HasActiveNotification");
        ((string?)notification.Attribute("AutomationProperties.AutomationId"))
            .Should().Be("WorkflowGuidanceBar");
        ((string?)notification.Attribute("IsClosable")).Should().Be("True",
            "the native Fluent close glyph must reserve space for the InfoBar message");
        document.ToString().Should().NotContain("Text=\"Close\"");
    }

    [Fact]
    public void HomePage_Issue219_UsesOneCtaOneInclusionAndResponsivePairedCards()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var code = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        var document = XDocument.Parse(xaml);
        var app = XDocument.Parse(Read("src/MediaMatch.App/App.xaml"));
        var accentDictionary = XDocument.Parse(
            Read("src/MediaMatch.App/Styles/AccentSplitButton.xaml"));
        var winUiTheme = LoadWinUiThemeXaml();
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var commandBar = document.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") ==
                "FileMatchingCommandBar");

        commandBar.Descendants()
            .Where(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") is
                    "AddFilesButton" or "MatchPreviewButton" or "RenameApplyButton")
            .Should().HaveCount(3);
        code.Should().Contain("Application.Current.Resources.TryGetValue(")
            .And.Contain("\"AccentButtonStyle\"")
            .And.Contain("ViewModel.PrimaryAction == RenamePrimaryAction.AddFiles")
            .And.Contain("ViewModel.PrimaryAction == RenamePrimaryAction.Match")
            .And.Contain("ViewModel.PrimaryAction == RenamePrimaryAction.Apply");
        app.ToString().Replace('\\', '/').Should().NotContain("Styles/AccentSplitButton.xaml",
            "the Match state dictionary cannot also be parented by the application");

        var accentSplitStyle = app.Descendants()
            .SingleOrDefault(element =>
                element.Name.LocalName == "Style" &&
                (string?)element.Attribute(xamlNamespace + "Key") ==
                    "AccentSplitButtonStyle");
        accentSplitStyle.Should().NotBeNull(
            "Match must resolve an app-owned SplitButton accent style at runtime");
        ((string?)accentSplitStyle!.Attribute("TargetType")).Should().Be("SplitButton");
        ((string?)accentSplitStyle.Attribute("BasedOn")).Should()
            .Be("{StaticResource SplitButtonStyle}");
        accentDictionary.ToString().Should().NotContain("Color=\"",
            "accent states must resolve semantic theme brushes rather than hard-coded colors");
        winUiTheme.Descendants()
            .Should().Contain(element =>
                element.Name.LocalName == "Style" &&
                (string?)element.Attribute(xamlNamespace + "Key") == "SplitButtonStyle",
                "the SplitButton style inherited by the app resource must resolve in WinUI");
        code.Should().Contain("ms-appx:///Styles/AccentSplitButton.xaml")
            .And.Contain("MatchPreviewButton.Resources.MergedDictionaries.Add")
            .And.Contain("MatchPreviewButton.Resources.MergedDictionaries.Remove")
            .And.NotContain("MergedDictionaries.Clear()");

        var requiredStateResources = new[]
        {
            "SplitButtonBackground",
            "SplitButtonBackgroundPointerOver",
            "SplitButtonBackgroundPressed",
            "SplitButtonBackgroundDisabled",
            "SplitButtonForeground",
            "SplitButtonForegroundPointerOver",
            "SplitButtonForegroundPressed",
            "SplitButtonForegroundDisabled",
            "SplitButtonForegroundSecondary",
            "SplitButtonForegroundSecondaryPressed",
            "SplitButtonBorderBrush",
            "SplitButtonBorderBrushPointerOver",
            "SplitButtonBorderBrushPressed",
            "SplitButtonBorderBrushDisabled",
            "SplitButtonBorderBrushDivider"
        };
        var accentResources = accentDictionary.Root!.Elements()
            .Single(element => element.Name.LocalName == "ResourceDictionary.ThemeDictionaries");
        foreach (var themeName in new[] { "Light", "Dark", "HighContrast" })
        {
            var theme = accentResources.Descendants()
                .Single(element =>
                    element.Name.LocalName == "ResourceDictionary" &&
                    (string?)element.Attribute(xamlNamespace + "Key") == themeName);
            theme.Elements().Select(element =>
                    (string?)element.Attribute(xamlNamespace + "Key"))
                .Should().BeEquivalentTo(requiredStateResources);
            foreach (var resource in theme.Elements())
            {
                var target = (string?)resource.Attribute("ResourceKey");
                target.Should().NotBeNullOrWhiteSpace();
                WinUiResourceResolvesInTheme(winUiTheme, themeName, target!)
                    .Should().BeTrue(
                        $"the {themeName} accent alias {resource.Attribute(xamlNamespace + "Key")?.Value} " +
                        $"must resolve to {target}");
            }
        }
        var baseSplitStyle = winUiTheme.Descendants()
            .Single(element =>
                element.Name.LocalName == "Style" &&
                (string?)element.Attribute(xamlNamespace + "Key") == "SplitButtonStyle");
        baseSplitStyle.Descendants()
            .Should().Contain(element =>
                element.Name.LocalName == "Setter" &&
                (string?)element.Attribute("Property") == "UseSystemFocusVisuals" &&
                (string?)element.Attribute("Value") == "True",
                "the accent style must retain the native keyboard focus visual");

        var pair = document.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") ==
                "PairedReviewRow");
        pair.Descendants()
            .Where(element => element.Name.LocalName == "CheckBox")
            .Should().ContainSingle()
            .Which.Attribute("AutomationProperties.AutomationId")!.Value
            .Should().Be("PairedInclusionCheckBox");
        var layout = new PairedReviewLayout();
        foreach (var width in new[] { 760d, 780d / 1.5, 900d, 759.99, 0d, 760d })
        {
            layout.UpdateWidth(width);
            (layout.IsWide, layout.CardSpan, layout.ProposalColumn, layout.ProposalRow).Should().Be(
                width >= 760 ? (true, 1, 1, 0) : (false, 2, 0, 1), $"window width {width} DIP");
        }
        pair.Descendants()
            .Should().Contain(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "RemovePairedFileButton");
        var commandIds = commandBar.Descendants()
            .Where(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") is
                    "AddFilesButton" or "AddFolderButton" or "MatchPreviewButton" or
                    "RenameApplyButton" or "TestPlanButton" or "RenameActionSelector")
            .Select(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId"))
            .ToArray();
        commandIds.Take(4).Should().Equal([
            "AddFilesButton",
            "AddFolderButton",
            "MatchPreviewButton",
            "RenameApplyButton"
        ], "all stage CTAs precede Test Plan, Action and dynamic overflow");

        var matchModeStates = document.Descendants()
            .Where(element =>
                element.Name.LocalName == "VisualState" &&
                (string?)element.Attribute(xamlNamespace + "Name") is
                    "EpisodeMatchMode" or "MovieMatchMode" or "MusicMatchMode" or "SmartMatchMode")
            .ToDictionary(
                element => (string)element.Attribute(xamlNamespace + "Name")!,
                element => element.Descendants()
                    .Where(setter => setter.Name.LocalName == "Setter")
                    .ToDictionary(
                        setter => (string)setter.Attribute("Target")!,
                        setter => (string?)setter.Attribute("Value")));
        matchModeStates["EpisodeMatchMode"]["MatchModeIcon.Foreground"]
            .Should().Be("{ThemeResource TextOnAccentFillColorPrimaryBrush}");
        matchModeStates["EpisodeMatchMode"]["MatchModeText.Foreground"]
            .Should().Be("{ThemeResource TextOnAccentFillColorPrimaryBrush}");
        matchModeStates["SmartMatchMode"]["MatchModeIcon.Foreground"]
            .Should().Be("{ThemeResource TextOnAccentFillColorPrimaryBrush}");
        matchModeStates["SmartMatchMode"]["MatchModeText.Foreground"]
            .Should().Be("{ThemeResource TextOnAccentFillColorPrimaryBrush}");
        matchModeStates["MovieMatchMode"]["MatchModeBannerBackground.Background"]
            .Should().Be("{ThemeResource SystemFillColorCautionBackgroundBrush}");
        matchModeStates["MusicMatchMode"]["MatchModeBannerBackground.Background"]
            .Should().Be("{ThemeResource SystemFillColorCriticalBackgroundBrush}");
    }

    [Fact]
    public void HomePage_PageAcceleratorsUseExplicitInvocationAndPreserveTextEditing()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        var mainCode = Read("src/MediaMatch.App/MainWindow.xaml.cs");
        var document = XDocument.Parse(xaml);
        var accelerators = document.Descendants()
            .Where(element => element.Name.LocalName == "KeyboardAccelerator")
            .Where(element =>
                element.Ancestors().Any(ancestor => ancestor.Name.LocalName == "Page.KeyboardAccelerators"))
            .ToList();

        accelerators.Should().HaveCount(10);
        accelerators.Should().OnlyContain(element =>
            (string?)element.Attribute("Invoked") == "PageKeyboardAccelerator_Invoked");
        accelerators.Select(element =>
                ((string?)element.Attribute("Modifiers"), (string?)element.Attribute("Key")))
            .Should().BeEquivalentTo(
            [
                ("Control", "A"),
                (null, "Delete"),
                ("Control", "Delete"),
                ("Control,Shift", "Delete"),
                ("Control", "Z"),
                (null, "F5"),
                ("Control", "O"),
                ("Control", "M"),
                ("Control,Shift", "T"),
                ("Control", "P")
            ]);
        codeBehind.Should().Contain("PageKeyboardAccelerator_Invoked");
        codeBehind.Should().Contain("IsTextEntryFocused");
        codeBehind.Should().Contain("FocusManager.GetFocusedElement");
        codeBehind.Should().NotContain("override void OnKeyboardAcceleratorInvoked");
        codeBehind.Should().Contain("UiText.Get(\"HomeNothingToRevert\")");
        UiText.Get("HomeNothingToRevert").Should().Be("Nothing to revert.");
        xaml.Should().Contain("AutomationProperties.AutomationId=\"RevertBatchButton\"");
        xaml.Should().Contain("Command=\"{x:Bind ViewModel.UndoLastCommand}\"");
        mainCode.Should().Contain("VirtualKey.Number1")
            .And.Contain("VirtualKey.Number6")
            .And.Contain("NavigateToHome(HomeModeKey(");
    }

    [Fact]
    public void WorkspaceShortcuts_FocusTheNewPageNotTheShellOrAPreviousMode()
    {
        var main = Read("src/MediaMatch.App/MainWindow.xaml.cs");
        var shortcuts = main[main.IndexOf("private async void ShellAccelerator_Invoked", StringComparison.Ordinal)
            ..main.IndexOf("private bool IsTextEntryFocused()", StringComparison.Ordinal)];

        shortcuts.Should().Match("*NavigateToSettings();*FocusShortcutDestination();*args.Handled = true;*")
            .And.Match("*NavigateToHome(HomeModeKey(*FocusShortcutDestination();*args.Handled = true;*")
            .And.Match("*if (page.IsLoaded)*QueueFocus();*else*page.Loaded += DestinationLoaded;*page.Loaded -= DestinationLoaded;*QueueFocus();*",
                "a new page can load later than the next dispatcher turn")
            .And.Contain("!ReferenceEquals(NavFrame.Content, page)")
            .And.Contain("!ReferenceEquals(NavView.SelectedItem, selection)", "Home is cached across mode changes")
            .And.Contain("IsCommandConsoleOpen || HasOpenModalDialog()")
            .And.Contain("FocusManager.FindFirstFocusableElement(page)")
            .And.Contain("target.Focus(FocusState.Keyboard)");
    }

    [Fact]
    public void ShellShortcutsAndShortcutReferenceShareOneDocumentedCommandPath()
    {
        var main = Read("src/MediaMatch.App/MainWindow.xaml.cs");
        var home = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        var reference = Read("src/MediaMatch.App/Dialogs/KeyboardShortcutsDialog.xaml");

        main.Should().Contain("VirtualKey.F1")
            .And.Contain("(VirtualKey)188")
            .And.Contain("KeyboardShortcutPolicy.IsConsoleToggleChord")
            .And.Contain("IsKeyDown(VirtualKey.Control)")
            .And.Contain("IsKeyDown(VirtualKey.Shift)")
            .And.Contain("NavigateToSettings();")
            .And.Contain("ShowAsync(new KeyboardShortcutsDialog())");
        main.Should().NotContain("ConsoleAccelerator_Invoked");
        main.Should().Match("*PreviewKeyDown += Shell_PreviewKeyDown*VirtualKey.Enter*args.Handled = true*args.KeyStatus.WasKeyDown*home.ApplyReviewedShortcutAsync()*");

        home.Should().Contain("ViewModel.MatchCommand.ExecuteAsync(null)")
            .And.Contain("ViewModel.RenameCommand.ExecuteAsync(null)")
            .And.Contain("ViewModel.TestPlanCommand.ExecuteAsync(null)")
            .And.Contain("PresetsFlyout.ShowAt(PresetsDropDown)")
            .And.NotContain("SelectModeByShortcut");
        main.Should().Contain("HomeModeKey");
        home.Should().NotContain("ShowKeyboardShortcutsAsync");

        foreach (var label in new[]
        {
            "Ctrl + M",
            "Ctrl + Enter",
            "Ctrl + Shift + T",
            "Ctrl + P",
            "Ctrl + 1 through 6",
            "Ctrl + ,",
            "F1",
            "Ctrl + Shift + C"
        })
        {
            reference.Should().Contain($"Text=\"{label}\"");
        }
        reference.Should().NotContain(">Tab<")
            .And.Contain("ControlFillColorSecondaryBrush")
            .And.Contain("ShortcutKeycapStyle")
            .And.Contain("inactive while typing")
            .And.Contain("Apply runs only when a reviewed plan is eligible");
    }

    [Fact]
    public void AboutPage_ExposesSanitizedCopyEnvironmentContract()
    {
        var xaml = XDocument.Parse(Read("src/MediaMatch.App/Pages/AboutPage.xaml"));
        var code = Read("src/MediaMatch.App/ViewModels/AboutViewModel.cs");
        var button = xaml.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "CopyVersionEnvironmentButton");

        ((string?)button.Attribute("Content")).Should()
            .Be("Copy Version & Environment");
        ((string?)button.Attribute("Command")).Should()
            .Be("{x:Bind ViewModel.CopyVersionAndEnvironmentCommand}");
        code.Should().Contain("AppEnvironmentReport.Format")
            .And.Contain("RuntimeInformation.OSDescription")
            .And.Contain("package.SetText(EnvironmentSummary)")
            .And.NotContain("UserProfile")
            .And.NotContain("MachineName")
            .And.NotContain("Environment.UserName")
            .And.NotContain("Settings");
        code.Should().Contain(
            "AppVersionFormatter.GetInformationalVersion(GetType().Assembly)");
    }

    [Theory]
    [InlineData("MediaMatch.App")]
    [InlineData("MediaMatch.App.Linux")]
    [InlineData("MediaMatch.App.macOS")]
    public void CommandConsole_HeaderAlignsTitleAndExposesCriticalStatus(string project)
    {
        var document = XDocument.Parse(
            Read($"src/{project}/Controls/CommandConsolePane.xaml"));
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var header = document.Descendants()
            .Single(element => element.Name.LocalName == "CommandBar")
            .Element(document.Root!.GetDefaultNamespace() + "CommandBar.Content")!
            .Elements()
            .Single();
        var title = header.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Uid") ==
                    (project == "MediaMatch.App" ? "ConsolePaneTitle" : "ConsolePane.Title"));
        var status = header.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "CommandConsoleStatus");
        var errorIcon = header.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "CommandConsoleStatusErrorIcon");
        var criticalState = document
            .Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "CriticalStatus");
        var trigger = criticalState.Descendants()
            .Single(element => element.Name.LocalName == "StateTrigger");
        var setters = criticalState.Descendants()
            .Where(element => element.Name.LocalName == "Setter")
            .ToArray();

        title.Attribute("VerticalAlignment")!.Value.Should().Be("Center");
        status.Attribute("VerticalAlignment")!.Value.Should().Be("Center");
        ((string?)trigger.Attribute("IsActive")).Should()
            .Be("{x:Bind ViewModel.IsStatusError, Mode=OneWay}");
        setters.Should().Contain(setter =>
            (string?)setter.Attribute("Target") == "CommandConsoleStatus.Foreground" &&
            (string?)setter.Attribute("Value") ==
            "{ThemeResource SystemFillColorCriticalBrush}");
        setters.Should().Contain(setter =>
            (string?)setter.Attribute("Target") ==
            "CommandConsoleStatusErrorIcon.Visibility" &&
            (string?)setter.Attribute("Value") == "Visible");
        errorIcon.Attribute("Glyph")!.Value.Should().Be("\uEA39");
        errorIcon.Attribute("Foreground")!.Value.Should()
            .Be("{ThemeResource SystemFillColorCriticalBrush}");
        if (project == "MediaMatch.App")
        {
            errorIcon.Attribute("AutomationProperties.AccessibilityView")!.Value
                .Should().Be("Raw");
        }
        else
        {
            errorIcon.Attribute("AutomationProperties.Name").Should().NotBeNull();
        }

        status.Attribute("AutomationProperties.Name")!.Value.Should()
            .Be("{x:Bind ViewModel.StatusAccessibilityName, Mode=OneWay}");
    }

    [Theory]
    [InlineData("MediaMatch.App")]
    [InlineData("MediaMatch.App.Linux")]
    [InlineData("MediaMatch.App.macOS")]
    [InlineData("MediaMatch.App.Web")]
    public void ShortcutReference_ScrollViewerKeepsFocusClearOfContent(string project)
    {
        var document = XDocument.Parse(
            Read($"src/{project}/Dialogs/KeyboardShortcutsDialog.xaml"));
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var scroller = document.Descendants()
            .Where(element =>
                element.Name.LocalName == "ScrollViewer")
            .Should()
            .ContainSingle(project)
            .Subject;

        ((string?)scroller.Attribute(xamlNamespace + "Name")).Should()
            .Be("ShortcutScrollViewer");
        ((string?)scroller.Attribute("IsTabStop")).Should().Be("True");
        ((string?)scroller.Attribute("UseSystemFocusVisuals")).Should().Be("True");
        ((string?)scroller.Attribute("Padding")).Should().Be("4");
        ((string?)scroller.Attribute("AutomationProperties.Name")).Should()
            .Be("Keyboard shortcut list");
        ((string?)scroller.Attribute("AutomationProperties.AutomationId")).Should()
            .Be("ShortcutScrollViewer");
    }

    [Fact]
    public void TextOnlyScrollViewersProvideNamedKeyboardFocus()
    {
        var focusableElements = new HashSet<string>(
            [
                "AppBarButton",
                "AutoSuggestBox",
                "Button",
                "CalendarDatePicker",
                "CheckBox",
                "ComboBox",
                "DatePicker",
                "Expander",
                "HyperlinkButton",
                "ItemsView",
                "ListBox",
                "ListView",
                "NumberBox",
                "PasswordBox",
                "RadioButton",
                "RichEditBox",
                "SelectorBar",
                "SelectorBarItem",
                "TextBox",
                "TimePicker",
                "ToggleButton",
                "ToggleSwitch",
                "WebView2"
            ]);
        var exceptions = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        // Intentionally empty: every audited text-only scroller must be a named tab stop.
        var sourceDirectory = Path.Combine(FindRepositoryRoot(), "src");
        var auditedHeads = new HashSet<string>(
            [
                "MediaMatch.App",
                "MediaMatch.App.Linux",
                "MediaMatch.App.macOS",
                "MediaMatch.App.Web"
            ],
            StringComparer.Ordinal);
        var scannedHeads = new HashSet<string>(StringComparer.Ordinal);
        var auditedTextOnly = new List<string>();

        foreach (var file in SourceXamlFiles(sourceDirectory)
                     .Where(path => auditedHeads.Contains(
                         Path.GetRelativePath(sourceDirectory, path)
                             .Split(Path.DirectorySeparatorChar)[0])))
        {
            var relativePath = Path.GetRelativePath(FindRepositoryRoot(), file);
            var document = XDocument.Parse(File.ReadAllText(file));
            foreach (var scroller in document.Descendants()
                         .Where(element => element.Name.LocalName == "ScrollViewer"))
            {
                scannedHeads.Add(Path.GetRelativePath(sourceDirectory, file)
                    .Split(Path.DirectorySeparatorChar)[0]);
                var hasReachableFocusTarget = scroller.Descendants()
                    .Any(element =>
                        (focusableElements.Contains(element.Name.LocalName) ||
                            (string?)element.Attribute("IsTabStop") == "True") &&
                        !StaticKeyboardFocusBlockers(element, scroller).Any());
                if (hasReachableFocusTarget)
                    continue;

                var automationId =
                    (string?)scroller.Attribute("AutomationProperties.AutomationId");
                var identity = $"{relativePath}|{automationId ?? "unnamed"}";
                auditedTextOnly.Add(identity);
                if (exceptions.TryGetValue(identity, out var reason))
                {
                    reason.Should().NotBeNullOrWhiteSpace(
                        $"{identity} has a documented keyboard-focus exception");
                    continue;
                }

                ((string?)scroller.Attribute("IsTabStop")).Should().Be(
                    "True",
                    $"{relativePath} must give keyboard-only users a route into text-only overflow");
                ((string?)scroller.Attribute("UseSystemFocusVisuals")).Should().Be(
                    "True",
                    $"{relativePath} must expose a system focus indicator");
                ((string?)scroller.Attribute("AutomationProperties.Name"))
                    .Should().NotBeNullOrWhiteSpace(
                        $"{relativePath} must expose an accessible name for its focus stop");
                automationId.Should().NotBeNullOrWhiteSpace(
                    $"{relativePath} must expose a stable automation identity");
            }
        }

        scannedHeads.Should().BeEquivalentTo(
            auditedHeads,
            "the keyboard audit must inspect real ScrollViewers in every head");
        auditedTextOnly.Should().NotBeEmpty(
            "the keyboard audit must not pass vacuously");
    }

    [Fact]
    public void EpisodesResults_ProvideNamedKeyboardScrollStop()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Controls/EpisodesPanel.xaml"));
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var scroller = document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "EpisodeResultsScrollViewer");
        var border = scroller.Ancestors()
            .Single(element => element.Name.LocalName == "Border");

        ((string?)scroller.Attribute(xamlNamespace + "Name")).Should()
            .Be("EpisodeResultsScrollViewer");
        ((string?)scroller.Attribute(xamlNamespace + "Uid")).Should()
            .Be("EpisodeResultsScrollViewer");
        ((string?)scroller.Attribute("IsTabStop")).Should().Be("True");
        ((string?)scroller.Attribute("UseSystemFocusVisuals")).Should().Be("True");
        ((string?)scroller.Attribute("AutomationProperties.Name")).Should()
            .Be("Episode results");
        ((string?)scroller.Attribute("Padding")).Should().Be("8,8,8,24");
        scroller.Attribute("Margin").Should().BeNull(
            "the result scroller must remain inside the rounded results border");
        border.Attribute("CornerRadius").Should().NotBeNull();
    }

    [Fact]
    public void EpisodesResults_SearchAndSeriesSelection_KeepFocusInThePanelWithoutStealingItBack()
    {
        var panel = XDocument.Parse(Read("src/MediaMatch.App/Controls/EpisodesPanel.xaml"));
        var buttons = panel.Descendants().Where(element =>
            element.Name.LocalName == "Button" &&
            (string?)element.Attribute("AutomationProperties.AutomationId") is
                "FindEpisodesButton" or "{x:Bind AutomationId, Mode=OneTime}").ToArray();
        buttons.Should().HaveCount(2).And.OnlyContain(button =>
            (string?)button.Attribute("Click") == "LoadEpisodes_Click" && button.Attribute("Command") == null,
            "both paths must await a single command before handing off keyboard focus");

        var code = Read("src/MediaMatch.App/Controls/EpisodesPanel.xaml.cs");
        var handler = code[code.IndexOf("private async void LoadEpisodes_Click", StringComparison.Ordinal)..];
        var steps = new[]
        {
            "FindEpisodesButton.Focus(FocusState.Keyboard)",
            "await command.ExecuteAsync(candidate)",
            "DispatcherQueue.TryEnqueue",
            "ViewModel.HasEpisodes",
            "ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), FindEpisodesButton)",
            "EpisodeResultsScrollViewer.Focus(FocusState.Keyboard)"
        };
        steps.Select(step => handler.IndexOf(step, StringComparison.Ordinal)).Should()
            .OnlyContain(index => index >= 0).And.BeInAscendingOrder();
    }

    [Fact]
    public void EpisodesResults_ScrollStopIsReachableAndItsUidKeepsTheAccessibleName()
    {
        const string uid = "EpisodeResultsScrollViewer";
        const string automationPrefix = "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.";
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Controls/EpisodesPanel.xaml"));
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var scroller = document.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == uid);

        ((string?)scroller.Attribute("IsTabStop")).Should().Be("True");
        StaticKeyboardFocusBlockers(scroller, boundary: null).Should().BeEmpty(
            "keyboard users must be able to tab to the episode results whenever they are shown");
        new[] { "VerticalScrollMode", "VerticalScrollBarVisibility" }
            .Select(property => (string?)scroller.Attribute(property))
            .Should().NotContain(
                value => string.Equals(value, "Disabled", StringComparison.OrdinalIgnoreCase),
                "arrow and page keys must still scroll the focused results");

        // x:Uid entries in Resources.resw override the inline markup values at run time.
        ((string?)scroller.Attribute(xamlNamespace + "Uid")).Should().Be(uid);
        var inlineName = (string?)scroller.Attribute("AutomationProperties.Name");
        var resourceFiles = Directory.GetFiles(
            Path.Combine(FindRepositoryRoot(), "src", "MediaMatch.App", "Strings"),
            "Resources.resw",
            SearchOption.AllDirectories);
        resourceFiles.Should().NotBeEmpty();
        foreach (var resourceFile in resourceFiles)
        {
            var language = Path.GetFileName(Path.GetDirectoryName(resourceFile))!;
            var overrides = XDocument.Load(resourceFile).Descendants("data")
                .Select(data => (Name: (string?)data.Attribute("name") ?? string.Empty, Value: (string?)data.Element("value")))
                .Where(entry => entry.Name.StartsWith(uid + ".", StringComparison.Ordinal))
                .ToDictionary(entry => entry.Name[(uid.Length + 1)..], entry => entry.Value, StringComparer.Ordinal);

            overrides.Keys.Should().BeSubsetOf(
                [automationPrefix + "Name", automationPrefix + "HelpText"],
                $"{language} x:Uid entries must use the attached-property form for a ScrollViewer or they fail at run time");
            var effectiveName = overrides.TryGetValue(automationPrefix + "Name", out var localizedName)
                ? localizedName
                : inlineName;
            effectiveName.Should().NotBeNullOrWhiteSpace(
                $"the {language} x:Uid lookup must leave the focus stop with an accessible name");
            if (language == "en-US")
                effectiveName.Should().Be("Episode results");
        }
    }

    // Literal attribute values only: bound visibility or enablement is runtime state.
    private static IEnumerable<string> StaticKeyboardFocusBlockers(XElement element, XElement? boundary)
    {
        if (string.Equals((string?)element.Attribute("IsTabStop"), "False", StringComparison.OrdinalIgnoreCase))
            yield return $"{element.Name.LocalName} sets IsTabStop=False";

        foreach (var node in element.AncestorsAndSelf().TakeWhile(node => node != boundary))
        {
            if (string.Equals((string?)node.Attribute("Visibility"), "Collapsed", StringComparison.OrdinalIgnoreCase))
                yield return $"{node.Name.LocalName} is Collapsed";
            if (string.Equals((string?)node.Attribute("IsEnabled"), "False", StringComparison.OrdinalIgnoreCase))
                yield return $"{node.Name.LocalName} is disabled";
        }
    }

    [Theory]
    [InlineData("MediaMatch.App")]
    [InlineData("MediaMatch.App.Linux")]
    [InlineData("MediaMatch.App.macOS")]
    [InlineData("MediaMatch.App.Web")]
    public void XamlUserVisibleBrandStringsUseMediaMatchWithSpace(string project)
    {
        var repoRoot = FindRepositoryRoot();
        var root = Path.Combine(repoRoot, "src", project);
        var generatedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bin",
            "obj"
        };
        var userVisibleAttributes = new HashSet<string>(StringComparer.Ordinal)
        {
            "Title",
            "Text",
            "Content",
            "Label",
            "PlaceholderText",
            "AutomationProperties.Name",
            "AutomationProperties.HelpText",
            "ToolTipService.ToolTip"
        };

        var sourceFiles = Directory
            .EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories)
            .Where(file => Path.GetRelativePath(root, file)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .All(segment => !generatedDirectories.Contains(segment)));
        foreach (var file in sourceFiles)
        {
            var document = XDocument.Load(file);
            document.Descendants()
                .SelectMany(element => element.Attributes())
                .Where(attribute => userVisibleAttributes.Contains(attribute.Name.LocalName) ||
                    userVisibleAttributes.Contains(attribute.Name.ToString()))
                .Should().OnlyContain(
                    attribute => !attribute.Value.Contains(
                        "MediaMatch",
                        StringComparison.Ordinal),
                    $"user-visible XAML in {Path.GetRelativePath(repoRoot, file)} must say Media Match");
        }
    }

    [Fact]
    public void DialogScrollViewers_KeepKeyboardAccessToOverflowContent()
    {
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var paths = new[]
        {
            "src/MediaMatch.App/Dialogs/KeyboardShortcutsDialog.xaml",
            "src/MediaMatch.App/Dialogs/ExpressionEditorDialog.xaml",
            "src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml"
        };
        var focusableElements = new HashSet<string>(
            ["Button", "ComboBox", "Expander", "ListView", "RadioButton", "TextBox"]);

        foreach (var path in paths)
        {
            var document = XDocument.Parse(Read(path));
            var scroller = document.Descendants()
                .Where(element => element.Name.LocalName == "ScrollViewer")
                .Should()
                .ContainSingle(path).Subject;
            var hasFocusableScroller = (string?)scroller.Attribute("IsTabStop") == "True";
            var hasFocusableContent = scroller.Descendants()
                .Any(element => focusableElements.Contains(element.Name.LocalName));
            (hasFocusableScroller || hasFocusableContent).Should().BeTrue(
                $"{path} must provide a keyboard route into scrollable content");
            ((string?)scroller.Attribute(xamlNamespace + "Name")).Should()
                .NotBeNullOrWhiteSpace();
        }

        var shortcuts = XDocument.Parse(Read(paths[0]));
        var dialogRootPaths = Directory
            .EnumerateFiles(
                Path.Combine(FindRepositoryRoot(), "src", "MediaMatch.App", "Dialogs"),
                "*.xaml")
            .Where(path => XDocument.Load(path).Root?.Name.LocalName == "ContentDialog");
        foreach (var dialogPath in dialogRootPaths)
        {
            var dialogRoot = XDocument.Load(dialogPath).Root!;
            dialogRoot.Attribute("Height").Should().BeNull(
                $"{Path.GetFileName(dialogPath)} must not constrain the popup-sized ContentDialog");
            dialogRoot.Attribute("MaxHeight").Should().BeNull(
                $"{Path.GetFileName(dialogPath)} must not clip its smoke layer or popup bounds");
        }

        var shortcutScroller = shortcuts.Descendants()
            .Single(element => element.Name.LocalName == "ScrollViewer");
        ((string?)shortcutScroller.Attribute("IsTabStop")).Should().Be("True");
        ((string?)shortcutScroller.Attribute("UseSystemFocusVisuals")).Should().Be("True");
        shortcutScroller.Attribute("MaxHeight").Should().BeNull();
    }

    [Fact]
    public void SettingsHistoryAndFilterLayoutsPreserveGroupingAtNarrowAndWideSizes()
    {
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var settings = XDocument.Parse(Read(
            "src/MediaMatch.App/Pages/SettingsPage.xaml"));
        var heading = settings.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId")
                    == "SettingsHeading");
        ((string?)heading.Parent!.Attribute("MaxWidth")).Should().Be("1000");
        ((string?)heading.Parent.Attribute("HorizontalAlignment")).Should()
            .Be("Stretch");
        settings.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "SettingsScrollViewer")
            .Elements().Should().ContainSingle()
            .Which.Name.LocalName.Should().Be(
                "Grid", "a ScrollViewer misplaces a stretched child whose MaxWidth is below its own width");

        var history = XDocument.Parse(Read(
            "src/MediaMatch.App/Pages/HistoryPage.xaml"));
        var directory = history.Descendants()
            .Single(element =>
                (string?)element.Attribute("Text") ==
                "{x:Bind DirectoryLabel, Mode=OneTime}");
        ((string?)directory.Attribute("MaxWidth")).Should().Be("520");
        var historyColumns = directory.Parent!
            .Element(directory.Parent.GetDefaultNamespace() + "Grid.ColumnDefinitions")!
            .Elements()
            .ToList();
        historyColumns.Select(column => (string?)column.Attribute("Width"))
            .Should().Equal(["*", "*"], "long operation labels must not squeeze out the folder");
        directory.Parent.Elements().Single(element => (string?)element.Attribute("Grid.Column") == "1")
            .Attribute("TextWrapping")!.Value.Should().Be("Wrap");

        var filter = XDocument.Parse(Read(
            "src/MediaMatch.App/Controls/FilterPanel.xaml"));
        var compact = filter.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "Compact");
        compact.Descendants().Should().Contain(element =>
            (string?)element.Attribute("Target") == "DetailRow.MinHeight" &&
            (string?)element.Attribute("Value") == "220");
        filter.Descendants()
            .Where(element =>
                (string?)element.Attribute(xamlNamespace + "Name") is
                    "FilePane" or "DetailsPane")
            .Should().OnlyContain(element =>
                (string?)element.Attribute("Background") ==
                "{ThemeResource CardBackgroundFillColorDefaultBrush}");
    }

    [Fact]
    public void Filter_StackedPanes_ReserveCompleteFileRowsBelowTheMeasuredToolbar()
    {
        var filter = XDocument.Parse(Read("src/MediaMatch.App/Controls/FilterPanel.xaml"));
        var x = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var rows = filter.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "DetailRow")
            .Parent!.Elements().ToArray();
        var filePaneHeight = (double?)rows[0].Attribute("MinHeight") ?? 0;

        // At 144 DPI we measured 66 px per file, but only 33 px for the entire compact list.
        HomePageLayoutMetrics.ListViewportHeight(filePaneHeight, 24, 4, 2).Should().BeGreaterThanOrEqualTo(2 * 44);
        HomePageLayoutMetrics.ListViewportHeight(filePaneHeight, 48, 4, 2).Should().BeGreaterThanOrEqualTo(96,
            "a larger text setting must still leave room for a complete filename and folder");
        Read("src/MediaMatch.App/Controls/FilterPanel.xaml.cs").Should()
            .Match("*MinimumContentHeight*ToolbarRow.ActualHeight*FileRow.MinHeight*DetailRow.MinHeight*");
        Read("src/MediaMatch.App/Pages/HomePage.xaml.cs").Should()
            .Contain("minimumListArea = FilterPanel.MinimumContentHeight;");
    }

    [Fact]
    public void HomePage_MatchSplitAndPairedRowsExposeSingleResponsiveInputSurfaces()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var code = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        var document = XDocument.Parse(xaml);
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");

        var commandBar = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") ==
                "FileMatchingCommandBar");
        ((string?)commandBar.Attribute("HorizontalAlignment")).Should().Be("Left");
        ((string?)commandBar.Attribute("HorizontalContentAlignment")).Should().Be("Left");

        var match = commandBar.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "MatchPreviewButton");
        match.Name.LocalName.Should().Be("SplitButton");
        ((string?)match.Attribute("IsEnabled")).Should().Be("{x:Bind ViewModel.CanEditInput, Mode=OneWay}",
            "the flyout must stay discoverable before files are added so Auto-match on drop can be opted into");
        match.Descendants()
            .Where(element => element.Name.LocalName == "ToggleMenuFlyoutItem")
            .Select(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId"))
            .Should().Equal(
                "AutoMatchOnDropMenuItem",
                "AutoMatchOnDatasourceSwitchMenuItem");
        match.Descendants()
            .Where(element => element.Name.LocalName == "ToggleMenuFlyoutItem")
            .Should().OnlyContain(element =>
                (string?)element.Attribute("IsChecked") != null &&
                ((string)element.Attribute("IsChecked")!).EndsWith(", Mode=TwoWay}"));

        var shortState = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "ShortPageHeight");
        shortState.Descendants().Should().NotContain(element =>
            element.Name.LocalName == "Setter" &&
            (string?)element.Attribute("Target") == "MatchModeBannerBackground.Visibility");

        var row = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "PairedReviewRow");
        foreach (var binding in new[] { "CurrentFileName", "DisplayDestinationFileName", "CompactPreviewWarning", "PreviewNote" })
        {
            var text = row.Descendants().Single(element =>
                element.Name.LocalName == "TextBlock" &&
                (string?)element.Attribute("Text") == $"{{x:Bind {binding}, Mode=OneWay}}");
            ((string?)text.Attribute("TextWrapping")).Should().Be("Wrap", binding);
            ((string?)text.Attribute("TextTrimming")).Should().Be("None", binding);
            text.Attribute("MaxLines").Should().BeNull($"the last season, extension or warning must survive wrapping: {binding}");
            text.Attribute("MaxHeight").Should().BeNull();
        }
        var caption = row.Descendants().Single(element =>
            (string?)element.Attribute(xamlNamespace + "Name") == "DestinationSecondaryText");
        ((string?)caption.Attribute("TextWrapping")).Should().Be("NoWrap",
            "CaptionTextBlockStyle otherwise wraps the folder to three lines (72 px at 144 DPI)");
        ((int?)caption.Attribute("MaxLines")).Should().Be(1);
        ((string?)caption.Attribute("TextTrimming")).Should().Be("CharacterEllipsis");
        foreach (var attribute in new[] { "Text", "ToolTipService.ToolTip", "AutomationProperties.Name" })
            ((string?)caption.Attribute(attribute)).Should().Be("{x:Bind DestinationSecondaryDisplay, Mode=OneWay}");
        var destinationName = row.Descendants().Single(element =>
            (string?)element.Attribute(xamlNamespace + "Name") == "DestinationFileNameText");
        ((string?)destinationName.Attribute("ToolTipService.ToolTip")).Should().Be("{x:Bind PreviewDestination, Mode=OneWay}");
        ((string?)destinationName.Attribute("AutomationProperties.Name")).Should().Be("{x:Bind DestinationAutomationName, Mode=OneWay}");
        row.Descendants().Single(element => (string?)element.Attribute("Text") == "{x:Bind CompactPreviewWarning, Mode=OneWay}")
            .Attribute("Visibility")!.Value.Should().Be("{x:Bind HasPreviewWarning, Mode=OneWay, Converter={StaticResource BoolToVisibility}}");
        ((string?)row.Descendants().Single(element => (string?)element.Attribute("Text") == "{x:Bind CompactPreviewWarning, Mode=OneWay}")
            .Attribute("Foreground")).Should().Be("{ThemeResource SystemFillColorCriticalBrush}", "blocking errors keep the error style");
        var notePanel = row.Descendants().Single(element =>
            (string?)element.Attribute(xamlNamespace + "Name") == "PreviewNotePanel");
        ((string?)notePanel.Attribute("Visibility")).Should().Be(
            "{x:Bind HasPreviewNote, Mode=OneWay, Converter={StaticResource BoolToVisibility}}");
        // Hover and keyboard focus both show the original value, the new value and the reason.
        ((string?)notePanel.Attribute("IsTabStop")).Should().Be("True");
        ((string?)notePanel.Attribute("UseSystemFocusVisuals")).Should().Be("True");
        ((string?)notePanel.Attribute("Background")).Should().Be("Transparent", "the whole note must be a hover target");
        ((string?)notePanel.Attribute("ToolTipService.ToolTip")).Should().Be("{x:Bind PreviewNoteDetails, Mode=OneWay}");
        ((string?)notePanel.Attribute("AutomationProperties.Name")).Should().Be("{x:Bind PreviewNote, Mode=OneWay}");
        ((string?)notePanel.Attribute("AutomationProperties.HelpText")).Should().Be("{x:Bind PreviewNoteDetails, Mode=OneWay}");
        var noteIcon = notePanel.Elements().Single(element => element.Name.LocalName == "FontIcon");
        ((string?)noteIcon.Attribute("Glyph")).Should().Be("\uE946", "an Info glyph marks the note without relying on color");
        ((string?)noteIcon.Attribute("Foreground")).Should().Be("{ThemeResource TextFillColorSecondaryBrush}");
        ((string?)noteIcon.Attribute("AutomationProperties.AccessibilityView")).Should().Be("Raw");
        var noteText = notePanel.Elements().Single(element => element.Name.LocalName == "TextBlock");
        ((string?)noteText.Attribute("Text")).Should().Be("{x:Bind PreviewNote, Mode=OneWay}");
        ((string?)noteText.Attribute("Foreground")).Should().Be("{ThemeResource TextFillColorSecondaryBrush}");
        notePanel.Descendants().Should().NotContain(element =>
            ((string?)element.Attribute("Foreground") ?? string.Empty).Contains("Critical"));
        foreach (var attribute in new[] { "ToolTipService.ToolTip", "AutomationProperties.Name" })
            ((string?)row.Descendants().Single(element =>
                    (string?)element.Attribute("Text") == "{x:Bind CompactPreviewWarning, Mode=OneWay}")
                .Attribute(attribute)).Should().Be("{x:Bind PreviewWarning, Mode=OneWay}", "the full path stays available");
        var badge = row.Descendants().Single(element =>
            (string?)element.Attribute(xamlNamespace + "Name") == "ReviewStatusBadge");
        badge.Attribute("Visibility").Should().BeNull("every state needs text and an icon, not only a color");
        ((string?)badge.Attribute("Tag")).Should().Be("{x:Bind ReviewStateGlyph, Mode=OneWay}");
        badge.Elements().Single().Attribute("Text")!.Value.Should().Be("{x:Bind ReviewStatusLabel, Mode=OneWay}");
        ((string?)badge.Elements().Single().Attribute("Style")).Should().Be(
            "{StaticResource BodyTextBlockStyle}", "the status is one text size step above a caption");
        var rail = row.Elements().Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "PairedReviewRail");
        new[] { badge, rail }.Should().OnlyContain(element =>
            (string?)element.Attribute("Tone") == "{x:Bind ReviewTone, Mode=OneWay}");
        foreach (var key in new[] { "ReviewRailStyle", "ReviewStatusBadgeStyle" })
            document.Descendants().Single(element => (string?)element.Attribute(xamlNamespace + "Key") == key)
                .Descendants().Where(element => element.Name.LocalName == "VisualState")
                .Select(element => (string?)element.Attribute(xamlNamespace + "Name"))
                .Should().BeEquivalentTo(Enum.GetNames<ProviderStatusTone>(), "a missing state would keep the previous row's color");
        row.Descendants().Where(element => (string?)element.Attribute("Glyph") == "\uE72A")
            .Should().ContainSingle("only the operation pill may show a direction")
            .Which.Ancestors().Should().Contain(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "OperationPill");
        row.Parent!.Name.LocalName.Should().Be("DataTemplate", "keyboard invocation looks at ContentTemplateRoot.ContextFlyout");
        var flyout = row.Element(row.Name.Namespace + "Grid.ContextFlyout");
        flyout.Should().NotBeNull();
        var menuItems = flyout!.Descendants().Where(element => element.Name.LocalName == "MenuFlyoutItem").ToArray();
        menuItems.Select(element => (string?)element.Attribute("AutomationProperties.AutomationId"))
            .Should().Equal(
                "EditMatchRowMenuItem",
                "EditDestinationFilenameRowMenuItem",
                "EditRenameFileFormat",
                "RematchReviewRowMenuItem",
                "MoveReviewRowUpMenuItem",
                "MoveReviewRowDownMenuItem",
                "RevealReviewRowMenuItem",
                "InspectRenameFileMediaInfo",
                "RemovePairedFileMenuItem");
        document.Descendants().Should().NotContain(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") ==
            "HomeStatusBar");
        code.Should().Contain("TryRemoveFocusedPair()")
            .And.Contain("RemoveContextPair_Click")
            .And.NotContain("RemoveSelectedCommand.Execute(null)");
    }

    [Fact]
    public void HomePage_KeyboardSelectAllUsesTheCurrentWorkflowStage()
    {
        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");

        codeBehind.Should().Contain("if (ViewModel.HasReviewRows || IsWithinReviewRegion())");
        codeBehind.Should().Contain("ViewModel.SelectAllReviewedCommand.Execute(null)");
        codeBehind.Should().Contain("ViewModel.SelectAllCommand.Execute(null)");
        xaml.Should().Contain("Tag=\"source\"");
        xaml.Should().Contain("Tag=\"review\"");
        xaml.Should().Contain(
            "ItemsSource=\"{x:Bind ViewModel.VisiblePairedReviewRows, Mode=OneWay}\"");
        xaml.Split("AutomationProperties.AutomationId=\"PairedReviewList\"").Should().HaveCount(2);
    }

    [Fact]
    public void HomePage_ReviewFiltersAreNamedKeyboardChipsThatOnlyChangeVisibleRows()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var filters = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "ReviewFilters");

        filters.Ancestors().Should().Contain(element =>
            (string?)element.Attribute(xamlNamespace + "Name") == "RenameModeSummary",
            "the fixed Rename rows above the list already reserve this height");
        ((string?)filters.Attribute("Visibility")).Should().Be(
            "{x:Bind ViewModel.HasReviewRows, Mode=OneWay, Converter={StaticResource BoolToVisibility}}");
        ((string?)filters.Attribute("AutomationProperties.Name")).Should().NotBeNullOrWhiteSpace();
        var chips = filters.Descendants().Where(element => element.Name.LocalName == "ToggleButton").ToList();
        chips.Select(chip => (string?)chip.Attribute("Tag")).Should().Equal(Enum.GetNames<ReviewRowFilter>());
        foreach (var chip in chips)
        {
            var filter = (string)chip.Attribute("Tag")!;
            var stem = filter.EndsWith("Review", StringComparison.Ordinal) ? filter : filter + "Review";
            ((string?)chip.Attribute("IsChecked")).Should().Be($"{{x:Bind ViewModel.Is{stem}Filter, Mode=OneWay}}");
            ((string?)chip.Attribute("Content")).Should().Be($"{{x:Bind ViewModel.{stem}FilterLabel, Mode=OneWay}}");
            ((string?)chip.Attribute("AutomationProperties.Name")).Should().Be((string?)chip.Attribute("Content"));
            ((string?)chip.Attribute("AutomationProperties.HelpText")).Should().Contain("Apply still uses every checked row");
            ((string?)chip.Attribute("Click")).Should().Be("ReviewFilterChip_Click");
        }

        codeBehind.Should().Match("*ViewModel.SetReviewRowFilter(filter);*" +
            "ReviewFilterAllChip.IsChecked = ViewModel.IsAllReviewFilter;*" +
            "ReviewFilterReadyChip.IsChecked = ViewModel.IsReadyReviewFilter;*" +
            "ReviewFilterNeedsReviewChip.IsChecked = ViewModel.IsNeedsReviewFilter;*");
        var empty = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "ReviewFilterEmptyText");
        ((string?)empty.Attribute("Visibility")).Should().Be(
            "{x:Bind ViewModel.ShowEmptyReviewFilter, Mode=OneWay, Converter={StaticResource BoolToVisibility}}");
        ((string?)empty.Attribute("Foreground")).Should().StartWith("{ThemeResource ");
    }

    [Fact]
    public void HomePage_PairedRowsUseCheckboxSelectionWithKeyboardToggle()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        var document = XDocument.Parse(xaml);
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var pairedList = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "PairedReviewList");
        var selectionCheckBoxes = pairedList.Descendants()
            .Where(element => element.Name.LocalName == "CheckBox")
            .ToList();
        var itemStyle = pairedList.Descendants()
            .Single(element =>
                element.Name.LocalName == "Style" &&
                (string?)element.Attribute("TargetType") == "ListViewItem");

        ((string?)pairedList.Attribute("SelectionMode")).Should().Be("None");
        ((string?)pairedList.Attribute("KeyDown")).Should().Be("PairedReviewList_KeyDown");
        selectionCheckBoxes.Should().ContainSingle();
        ((string?)selectionCheckBoxes[0].Attribute("IsChecked"))
            .Should().Be("{x:Bind IsIncluded, Mode=TwoWay}");
        itemStyle.Descendants()
            .Should().Contain(element =>
                (string?)element.Attribute("Property") == "UseSystemFocusVisuals" &&
                (string?)element.Attribute("Value") == "True");
        codeBehind.Should().Contain("args.Key != VirtualKey.Space");
        codeBehind.Should().Contain("pair.IsIncluded = !pair.IsIncluded");
        codeBehind.Should().Contain(
            "element is CheckBox or TextBox or PasswordBox or RichEditBox or AutoSuggestBox");
    }

    [Fact]
    public void ContentDialogsUseCentralServiceForCurrentRootAndTheme()
    {
        var service = Read("src/MediaMatch.App/Services/DialogService.cs");
        service.Should().Contain("Func<FrameworkElement?> _getRootElement");
        service.Should().Contain("var rootElement = _getRootElement()");
        service.Should().Contain("rootElement.XamlRoot");
        service.Should().Contain("!new AccessibilitySettings().HighContrast");
        service.Should().Contain("dialog.XamlRoot = xamlRoot");
        service.Should().Contain("dialog.RequestedTheme = rootElement.ActualTheme");
        service.Should().Contain("dialog.ShowAsync()");

        service.IndexOf("dialog.XamlRoot = xamlRoot", StringComparison.Ordinal).Should()
            .BeLessThan(service.IndexOf("dialog.ShowAsync()", StringComparison.Ordinal));
        service.IndexOf(
                "dialog.RequestedTheme = rootElement.ActualTheme",
                StringComparison.Ordinal)
            .Should().BeLessThan(service.IndexOf("dialog.ShowAsync()", StringComparison.Ordinal));

        var helper = Read("src/MediaMatch.App/Services/ContentDialogExtensions.cs");
        helper.Should().Contain("App.GetService<IDialogService>().ShowAsync(dialog)");

        var console = Read("src/Shared/Uno/NativeConsoleInteraction.cs");
        console.Should().Contain("await ShowDialogAsync(dialog)", Exactly.Twice(),
            "both confirmation and candidate selection must use the platform dialog helper");
        console.Should().Contain("return await _dialogService.ShowAsync(dialog);");
        console.Should().Contain("ConsoleInteractionPresentation.ConfirmationTitle(prompt)");
        console.Should().Match("*CreateDialog(*Text(\"ConsoleSelectMatch\", \"Select a match\"),*null, *Text(\"ConsoleCancel\", \"Cancel\"), content)*");

        var callSites = new[]
        {
            "src/MediaMatch.App/MainWindow.xaml.cs",
            "src/MediaMatch.App/Pages/HomePage.xaml.cs",
            "src/MediaMatch.App/Dialogs/PresetManagerDialog.xaml.cs",
            "src/MediaMatch.App/ViewModels/HomeViewModel.cs",
            "src/MediaMatch.App/ViewModels/HistoryViewModel.cs"
        };
        foreach (var callSite in callSites)
        {
            var source = Read(callSite);
            source.Should().Contain("IDialogService", callSite);
            if (!callSite.EndsWith("MainWindow.xaml.cs", StringComparison.Ordinal))
                source.Should().NotContain("XamlRoot =", callSite);
            source.Should().NotContain("dialog.ShowAsync()", callSite);
        }
    }

    [Fact]
    public void CommandConsoleSplitter_IsResizableAccessibleAndClamped()
    {
        var window = XDocument.Parse(Read("src/MediaMatch.App/MainWindow.xaml"));
        var splitter = window.Descendants()
            .Single(element => element.Name.LocalName == "GridSplitter");
        var pane = window.Descendants()
            .Single(element => element.Name.LocalName == "CommandConsolePane");
        var code = Read("src/MediaMatch.App/MainWindow.xaml.cs");
        var splitterCode = Read("src/MediaMatch.App/Controls/GridSplitter.cs");
        var paneXaml = Read("src/MediaMatch.App/Controls/CommandConsolePane.xaml");

        ((string?)splitter.Attribute("ResizeRequested")).Should()
            .Be("ConsoleSplitter_ResizeRequested");
        ((string?)splitter.Attribute("Visibility")).Should().Be("Collapsed");
        splitter.Attributes().Should().Contain(attribute =>
            attribute.Value == "Resize command console");
        splitter.Attributes().Should().Contain(attribute =>
            attribute.Value == "CommandConsoleSplitter");
        pane.Attributes().Should().Contain(attribute =>
            attribute.Name.LocalName == "Grid.Row" &&
            attribute.Value == "2");
        splitterCode.Should().Contain("ManipulationMode = ManipulationModes.TranslateY");
        splitterCode.Should().Contain("case VirtualKey.Up:");
        splitterCode.Should().Contain("case VirtualKey.Down:");
        splitterCode.Should().Contain("case VirtualKey.Home:");
        splitterCode.Should().Contain("case VirtualKey.End:");
        code.Should().Contain("ConsolePaneLayoutPolicy.MinimumConsoleHeight");
        code.Should().Contain("ConsolePaneLayoutPolicy.AvailableConsoleHeight");
        code.Should().Contain("ConsolePaneHeightState");
        var resizeHandler = code[
            code.IndexOf("private void ConsoleSplitter_ResizeRequested", StringComparison.Ordinal)..
            code.IndexOf("private void ToggleConsoleHeight", StringComparison.Ordinal)];
        resizeHandler.Should().Contain("ApplySplitterTarget");
        resizeHandler.Should().NotContain("_consoleHeightState.Resize");
        resizeHandler.Should().NotContain("_consoleHeightState.Expand");
        code.Should().Contain("ToggleConsoleHeight()");
        code.Should().Contain("SetHeightExpansionState");
        paneXaml.Should().Contain("CommandConsoleExpandButton");
        paneXaml.Should().NotContain("MaxHeight=\"260\"");
    }

    [Fact]
    public void DialogServiceFailsClosedAndSetsAccessibleIdentity()
    {
        var service = Read("src/MediaMatch.App/Services/DialogService.cs");
        service.Should().Contain("UiText.Get(\"ReviewDialogContentUnavailable\")")
            .And.Contain("UiText.Get(\"ReviewDialogRootUnavailable\")");
        UiText.Get("ReviewDialogContentUnavailable").Should().Contain(
            "main window content is unavailable",
            "a missing root must be explicit instead of falling back to another window");
        UiText.Get("ReviewDialogRootUnavailable").Should().Contain("main window XamlRoot is unavailable");
        service.Should().Contain("AutomationProperties.SetName(dialog, title)");
        service.Should().Contain("AutomationProperties.SetAutomationId(dialog, id)");
        service.IndexOf("SetAutomationProperties(dialog)", StringComparison.Ordinal).Should()
            .BeLessThan(service.IndexOf("dialog.ShowAsync()", StringComparison.Ordinal));
    }

    [Fact]
    public void ExpressionEditor_SeparatesStandaloneSaveCopyFromEmbeddedApply()
    {
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var dialog = XDocument.Parse(
            Read("src/MediaMatch.App/Dialogs/ExpressionEditorDialog.xaml")).Root!;

        dialog.Attribute("PrimaryButtonText").Should().BeNull(
            "the dialog configures actions from its standalone or embedded mode");
        dialog.Attribute("SecondaryButtonText").Should().BeNull();
        dialog.Attribute("DefaultButton").Should().BeNull();
        ((string?)dialog.Attribute("CloseButtonText")).Should().Be("Close");
        ((double?)dialog.Attribute("MaxWidth")).Should().Be(780);
        dialog.Descendants()
            .Should().Contain(element =>
                (string?)element.Attribute(xamlNamespace + "Key") ==
                    "ContentDialogMaxWidth" &&
                element.Value == "780",
                "the WinUI template otherwise caps the dialog at its 548 DIP resource");
        ((string?)dialog.Attribute("PrimaryButtonStyle"))
            .Should().Be("{ThemeResource AccentButtonStyle}");
        var previewTarget = dialog.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                    "ExpressionPreviewTargetSelector");
        previewTarget.Attribute("SelectionChanged").Should().BeNull();
        previewTarget.Descendants()
            .Should().OnlyContain(element =>
                element.Attribute("IsSelected") == null);

        var help = dialog.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "ExpressionEditorHelpText");
        ((string?)help.Attribute("TextWrapping")).Should().Be("Wrap");

        var codeBehind = Read("src/MediaMatch.App/Dialogs/ExpressionEditorDialog.xaml.cs");
        codeBehind.Should().Contain("bool applyMode = false");
        codeBehind.Should().Contain("applyMode ? UiText.Get(\"ConfigApply\") : UiText.Get(\"ConfigSaveSettings\")");
        codeBehind.Should().Contain("applyMode ? string.Empty : UiText.Get(\"ConfigCopyExpression\")");
        UiText.Get("ConfigSaveSettings").Should().Be("Save to Settings…");
        UiText.Get("ConfigCopyExpression").Should().Be("Copy Expression");
        ((string?)help.Attribute("AutomationProperties.LiveSetting")).Should().Be("Polite");
        codeBehind.Should().Match(
            "*args.Cancel = true;*Clipboard.SetContent(package)*catch (COMException)*LiveRegionAnnouncer.Raise*");
        codeBehind.Should().Contain("CloseButtonText = UiText.Get(\"ConfigCancel\")");
        codeBehind.Should().Contain("ExpressionEditorSaveDestination.Visibility = Visibility.Collapsed");
        codeBehind.Should().Contain("public string Expression => ViewModel.Expression");
        codeBehind.Should().Contain("public string? InvokingFilePath => ViewModel.InvokingFilePath");
        codeBehind.Should().Contain("string? invokingFilePath = null");
        codeBehind.Should().Contain("DefaultButton = ContentDialogButton.Primary");
        codeBehind.Should().Contain(
            "PrimaryButtonClick += ExpressionEditorDialog_PrimaryButtonClick");
        codeBehind.Should().Match(
            "*ExpressionEditorDialog_PrimaryButtonClick*ViewModel.TryValidateForCommit()*args.Cancel = true*");
        var attachPreviewHandler = codeBehind.IndexOf(
            "PreviewTargetSelector.SelectionChanged +=",
            StringComparison.Ordinal);
        attachPreviewHandler.Should().BeGreaterThan(
            codeBehind.IndexOf("InitializeComponent();", StringComparison.Ordinal));
        attachPreviewHandler.Should().BeGreaterThan(
            codeBehind.IndexOf("LoadedFilePreviewTarget.IsSelected = true", StringComparison.Ordinal));

        var presetEditor = Read(
            "src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml.cs");
        presetEditor.Should().Contain("applyMode: true");
        presetEditor.Should().Contain("TryGetAppliedExpression");
        presetEditor.Should().Contain("ViewModel.RenamePattern = expression");

        var homeViewModel = Read("src/MediaMatch.App/ViewModels/HomeViewModel.cs");
        var start = homeViewModel.IndexOf("private Task EditFormatAsync()", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        var end = homeViewModel.IndexOf("[RelayCommand]", start, StringComparison.Ordinal);
        var editFormat = homeViewModel[start..end];
        editFormat.Should().Contain("ContentDialogResult.Primary");
        editFormat.Should().Contain("SaveToSettings(settings.RenamePatterns)");
        editFormat.Should().Contain("InvalidateApprovedPlan()");
        editFormat.Should().Contain("UiText.Format(\"HomeExpressionSaved\", dialog.ViewModel.SaveTarget)");
        UiText.Format("HomeExpressionSaved", "Movies").Should().Be("Saved expression to Settings > Patterns > Movies.");

        var home = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var button = home.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == "EditFormatButton");
        ((string?)button.Attribute("Label")).Should().Be("Expression sandbox");
        ((string?)button.Attribute("AutomationProperties.Name"))
            .Should().Be("Open expression sandbox");
    }

    [Fact]
    public void ExpressionEditor_ExamplesRequireExplicitUseAndHomeSharesFileAndSamplePreview()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Dialogs/ExpressionEditorDialog.xaml"));
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var examples = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "ExamplesListView");

        ((string?)examples.Attribute("SelectionMode")).Should().Be("None");
        examples.Attribute("SelectionChanged").Should().BeNull();
        var usePattern = document.Descendants()
            .Single(element =>
                (string?)element.Attribute("Click") == "UsePatternButton_Click");
        ((string?)usePattern.Attribute("Content")).Should().Be("Use pattern");
        ((string?)usePattern.Attribute("AutomationProperties.Name")).Should().Be(
            "{x:Bind UseAutomationName, Mode=OneTime}");
        ((string?)usePattern.Attribute("Tag")).Should().Be(
            "{x:Bind Expression, Mode=OneTime}");
        var copyableText = examples.Descendants()
            .Where(element =>
                element.Name.LocalName == "TextBlock" &&
                ((string?)element.Attribute("Text") == "{x:Bind Expression, Mode=OneTime}" ||
                 (string?)element.Attribute("Text") == "{x:Bind Preview, Mode=OneTime}"));
        copyableText.Should().HaveCount(2).And.OnlyContain(element =>
                (string?)element.Attribute("TextWrapping") == "Wrap" &&
                (string?)element.Attribute("IsTextSelectionEnabled") == "True");
        ((string?)usePattern.Attribute("AutomationProperties.AutomationId"))
            .Should().Be("{x:Bind UseAutomationId, Mode=OneTime}");
        examples.Descendants()
            .Where(element =>
                element.Name.LocalName == "TextBlock" &&
                (((string?)element.Attribute("Text")) == "→" ||
                 ((string?)element.Attribute("Text")) == "{x:Bind Preview, Mode=OneTime}"))
            .Should().HaveCount(2).And.OnlyContain(element =>
                (string?)element.Attribute("Foreground") ==
                    "{ThemeResource TextFillColorSecondaryBrush}" &&
                element.Attribute("Opacity") == null);
        document.Descendants()
            .Where(element => (string?)element.Attribute("Click") == "TokenButton_Click")
            .Should().OnlyContain(element =>
                (string?)element.Attribute("AutomationProperties.HelpText") ==
                "{x:Bind Description, Mode=OneTime}");

        var codeBehind = Read("src/MediaMatch.App/Dialogs/ExpressionEditorDialog.xaml.cs");
        codeBehind.Should().Contain("UsePatternButton_Click");
        codeBehind.Should().NotContain("ExamplesListView_SelectionChanged");

        var home = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var menu = home.Descendants().Single(element =>
            (string?)element.Attribute(xamlNamespace + "Name") == "PairedReviewRow")
            .Elements().Single(element => element.Name.LocalName == "Grid.ContextFlyout");
        var edit = menu.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "EditRenameFileFormat");
        ((string?)edit.Attribute("Tag")).Should().Be("{x:Bind}");
        ((string?)edit.Attribute("Click")).Should().Be("EditRenameFileFormat_Click");
        var page = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        page.Should().Match(
            "*EditRenameFileFormat_Click*Tag: PairedReviewItemViewModel row*PairedReviewRows.Contains(row)*" +
            "ContainerFromItem(row)*item.Focus(FocusState.Keyboard)*await ViewModel.EditFormatCoreAsync(row.CurrentPath)*");

        var homeViewModel = Read("src/MediaMatch.App/ViewModels/HomeViewModel.cs");
        homeViewModel.Should().Contain("private Task EditFormatAsync() =>");
        homeViewModel.Should().Contain(
            "EditFormatCoreAsync(invokingFilePath: null)");
        homeViewModel.Should().Contain(
            "internal async Task EditFormatCoreAsync(string? invokingFilePath)");
        homeViewModel.Should().Contain(
            "new ExpressionEditorDialog(expressionEngine, SelectedPreset?.RenamePattern, invokingFilePath: invokingFilePath)");
        homeViewModel.Should().NotContain("EditFormatForRowAsync");
    }

    [Fact]
    public void ContentDialogs_SecondDialogOnSameRootIsDeclinedAndF1IsObserved()
    {
        var service = Read("src/MediaMatch.App/Services/DialogService.cs");
        service.Should().Contain("IsAnotherDialogOpen(dialog, xamlRoot)");
        service.Should().Contain("VisualTreeHelper.GetOpenPopupsForXamlRoot(root)");
        service.Should().Contain("popup.Child is ContentDialog other && !ReferenceEquals(other, dialog)");
        service.IndexOf("IsAnotherDialogOpen(dialog, xamlRoot)", StringComparison.Ordinal).Should()
            .BeLessThan(service.IndexOf("dialog.ShowAsync()", StringComparison.Ordinal));
        service.Should().Contain("return ContentDialogResult.None;");

        var mainWindow = Read("src/MediaMatch.App/MainWindow.xaml.cs");
        var shortcut = mainWindow[mainWindow.IndexOf(
            "private async void ShellAccelerator_Invoked",
            StringComparison.Ordinal)..];
        shortcut.Should().Contain("try")
            .And.Contain("catch (Exception ex)")
            .And.Contain("Log.Warning(ex,");
    }

    [Fact]
    public void LogViewer_LevelBadgesUseThemeDictionariesAndRowsHaveAccessibleNames()
    {
        var xaml = Read("src/MediaMatch.App/Dialogs/LogViewerDialog.xaml");
        var codeBehind = Read("src/MediaMatch.App/Dialogs/LogViewerDialog.xaml.cs");
        var entries = Read("src/MediaMatch.App/Dialogs/LogViewerEntries.cs");
        var document = XDocument.Parse(xaml);
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");

        foreach (var control in new[] { "TabSelector", "LevelFilter" })
        {
            var selector = document.Descendants().Single(e => (string?)e.Attribute(xamlNamespace + "Name") == control);
            selector.Attribute("SelectionChanged").Should().BeNull(
                "the default selection fires before the diagnostics lists and footer are initialized");
            codeBehind.IndexOf($"{control}.SelectionChanged +=", StringComparison.Ordinal)
                .Should().BeGreaterThan(codeBehind.IndexOf("InitializeComponent();", StringComparison.Ordinal));
        }

        xaml.Should().NotContain("Foreground=\"White\"");
        xaml.Should().NotContain("Tapped=");
        xaml.Should().NotContain("Click to filter");
        (codeBehind + entries).Should().NotContain("SolidColorBrush").And.NotContain("FromArgb");

        var themes = document.Descendants()
            .Where(element => element.Parent?.Name.LocalName == "ResourceDictionary.ThemeDictionaries")
            .ToDictionary(element => (string)element.Attribute(xamlNamespace + "Key")!);
        themes.Keys.Should().BeEquivalentTo(["Dark", "Light", "HighContrast"]);
        string BrushColor(string theme, string key) => (string)themes[theme].Elements()
            .Single(brush => (string?)brush.Attribute(xamlNamespace + "Key") == key)
            .Attribute("Color")!;
        foreach (var kind in new[] { "Neutral", "Attention", "Caution", "Critical" })
        {
            BrushColor("Light", $"LogBadge{kind}BackgroundBrush").Should()
                .Be($"{{ThemeResource SystemFillColor{kind}Background}}");
            BrushColor("Dark", $"LogBadge{kind}BackgroundBrush").Should()
                .Be($"{{ThemeResource SystemFillColor{kind}Background}}");
            BrushColor("HighContrast", $"LogBadge{kind}BackgroundBrush").Should()
                .Be("{ThemeResource SystemColorWindowColor}");
        }

        BrushColor("Light", "LogBadgeForegroundBrush").Should().Be("{ThemeResource TextFillColorPrimary}");
        BrushColor("HighContrast", "LogBadgeForegroundBrush").Should().Be("{ThemeResource SystemColorWindowTextColor}");
        BrushColor("HighContrast", "LogBadgeBorderBrush").Should().Be("{ThemeResource SystemColorWindowTextColor}");

        var badges = document.Descendants()
            .Where(element => element.Name.LocalName == "Border" &&
                              ((string?)element.Attribute("Background"))?.StartsWith("{ThemeResource LogBadge", StringComparison.Ordinal) == true)
            .ToList();
        badges.Should().HaveCount(4);
        badges.Should().OnlyContain(border =>
            (string?)border.Attribute("BorderBrush") == "{ThemeResource LogBadgeBorderBrush}" &&
            border.Descendants().Any(text =>
                text.Name.LocalName == "TextBlock" &&
                (string?)text.Attribute("Foreground") == "{ThemeResource LogBadgeForegroundBrush}"));

        foreach (var listName in new[] { "LogListView", "TraceListView" })
        {
            var list = document.Descendants()
                .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == listName);
            ((string?)list.Attribute("ContainerContentChanging")).Should().Be($"{listName}_ContainerContentChanging");
        }

        codeBehind.Should().Contain("args.Item is LogEntryViewModel");
        codeBehind.Should().Contain("args.Item is TraceEntryViewModel");
        codeBehind.Split("AutomationProperties.SetName(args.ItemContainer, entry.AutomationName)").Should().HaveCount(3);
    }

    [Fact]
    public void LogViewer_TraceTagsCanUseTheFullRowAtMinimumWidth()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Dialogs/LogViewerDialog.xaml"));
        var tags = document.Descendants().Single(element =>
            ((string?)element.Attribute("Text"))?.StartsWith("{x:Bind Tags,", StringComparison.Ordinal) == true);
        var grid = tags.Parent!;
        var columns = grid.Element(grid.Name.Namespace + "Grid.ColumnDefinitions")!.Elements().Count();
        var row = (int?)tags.Attribute("Grid.Row") ?? 0;

        ((int?)tags.Attribute("Grid.Column") ?? 0).Should().Be(0);
        ((int?)tags.Attribute("Grid.ColumnSpan") ?? 1).Should().Be(columns,
            "a single star column clips provider.id=tvmaze at the minimum window width");
        grid.Elements().Where(element => element != tags && element.Name.LocalName == "TextBlock")
            .Should().NotContain(element => ((int?)element.Attribute("Grid.Row") ?? 0) == row);
        ((string?)tags.Attribute("TextWrapping")).Should().Be("WrapWholeWords");
    }

    [Fact]
    public void LogViewer_UsesOneResponsiveToolbarAndSuccessfulExportOnlyOpenAction()
    {
        var xaml = Read("src/MediaMatch.App/Dialogs/LogViewerDialog.xaml");
        var code = Read("src/MediaMatch.App/Dialogs/LogViewerDialog.xaml.cs");
        var document = XDocument.Parse(xaml);

        document.Descendants()
            .Where(element => element.Name.LocalName == "CommandBar")
            .Should().ContainSingle();
        xaml.Should().Contain("IsDynamicOverflowEnabled=\"True\"")
            .And.Contain("DiagnosticsOpenExportedFileButton")
            .And.Contain("TextWrapping=\"WrapWholeWords\"")
            .And.Contain("ContentDialogMaxWidth");
        xaml.Should().NotContain("FullSizeDesired=\"True\"");
        code.Should().Contain("ViewModel.CanOpenExportedFile")
            .And.Contain("StorageFile.GetFileFromPathAsync(path)")
            .And.Contain("Launcher.LaunchFileAsync(file)")
            .And.Contain("ContentDialogLayoutPolicy.DiagnosticsContentWidth")
            .And.Contain("XamlRoot_Changed");

        var widthResource = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(XName.Get("Key",
                    "http://schemas.microsoft.com/winfx/2006/xaml")) ==
                "ContentDialogMaxWidth");
        widthResource.Name.LocalName.Should().Be("Double");
        widthResource.Value.Should().Be("960");
        document.Descendants()
            .Single(element =>
                (string?)element.Attribute(XName.Get("Name",
                    "http://schemas.microsoft.com/winfx/2006/xaml")) == "ContentRoot")
            .Attribute("MaxWidth")!.Value.Should().Be("908");

        var footerStatus = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(XName.Get("Name",
                    "http://schemas.microsoft.com/winfx/2006/xaml")) == "ExportStatusText");
        ((string?)footerStatus.Attribute("Grid.Column")).Should().Be("1");
        var footerGrid = footerStatus.Parent!;
        footerGrid.Descendants()
            .Single(element =>
                (string?)element.Attribute(XName.Get("Name",
                    "http://schemas.microsoft.com/winfx/2006/xaml")) ==
                "OpenExportedFileButton")
            .Attribute("Grid.Column")!.Value.Should().Be("2");
        footerGrid.Descendants()
            .Single(element =>
                element.Name.LocalName == "ColumnDefinition" &&
                (string?)element.Attribute("Width") == "*")
            .Should().NotBeNull();
    }

    [Fact]
    public void KeyboardShortcuts_PresetKeycapFitsBothEndpointsAndKeepsTheSpokenRange()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Dialogs/KeyboardShortcutsDialog.xaml"));
        var description = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "ShortcutPresetRange");
        var keycap = description.ElementsBeforeSelf().Single(element =>
            element.Name.LocalName == "Border" &&
            (string?)element.Attribute("Grid.Row") == (string?)description.Attribute("Grid.Row"));
        var label = keycap.Elements().Single();

        ((string?)label.Attribute("Text")).Should().Be("Ctrl + Shift + 1–9",
            "the expanded phrase clips the final digit in the fixed key column");
        ((string?)label.Attribute("AutomationProperties.Name")).Should().Be("Ctrl + Shift + 1 through 9");
    }

    [Fact]
    public void KeyboardShortcuts_RemovesScrollerFocusOutlineAndBoundsToViewport()
    {
        var xaml = Read("src/MediaMatch.App/Dialogs/KeyboardShortcutsDialog.xaml");
        var code = Read("src/MediaMatch.App/Dialogs/KeyboardShortcutsDialog.xaml.cs");

        xaml.Should().Contain("IsTabStop=\"True\"")
            .And.Contain("BorderThickness=\"0\"")
            .And.Contain("UseSystemFocusVisuals=\"True\"");
        code.Should().Contain("ShortcutScrollViewer.MaxHeight")
            .And.Contain("ContentDialogLayoutPolicy.ShortcutsContentMaxHeight")
            .And.Contain("XamlRoot.Changed +=")
            .And.Contain("XamlRoot.Changed -=")
            .And.Contain("VirtualKey.Home")
            .And.Contain("VirtualKey.End");
    }

    [Fact]
    public void App_LightDismissFallbackUsesThemeSafeBrushes()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/App.xaml"));

        LightDismissFallbackContractErrors(document).Should().BeEmpty(
            "the native WinUI 2.7 light-dismiss fallback must preserve modal contrast in each theme");
    }

    [Theory]
    [InlineData("drop-HighContrast")]
    [InlineData("add-Default")]
    [InlineData("change-Key")]
    [InlineData("change-DarkBrush")]
    [InlineData("nest-all-before-XamlControlsResources")]
    [InlineData("nest-all-after-XamlControlsResources")]
    [InlineData("nest-Light-before-XamlControlsResources")]
    [InlineData("nest-Dark-before-XamlControlsResources")]
    [InlineData("nest-HighContrast-before-XamlControlsResources")]
    public void App_LightDismissFallbackContractRejectsMutations(string mutation)
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/App.xaml"));
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var themeDictionaries = document.Descendants()
            .Where(element => element.Parent?.Name.LocalName == "ResourceDictionary.ThemeDictionaries")
            .ToList();

        if (mutation == "drop-HighContrast")
        {
            themeDictionaries.Single(
                element => (string?)element.Attribute(xamlNamespace + "Key") ==
                    "HighContrast").Remove();
        }
        else if (mutation == "add-Default")
        {
            var defaultTheme = new XElement(themeDictionaries[0]);
            defaultTheme.Attribute(xamlNamespace + "Key")!.Value = "Default";
            themeDictionaries[0].Parent!.Add(defaultTheme);
        }
        else if (mutation == "change-Key")
        {
            themeDictionaries[0].Elements().Single()
                .Attribute(xamlNamespace + "Key")!.Value =
                "ContentDialogLightDismissOverlayBackground";
        }
        else if (mutation == "change-DarkBrush")
        {
            var dark = themeDictionaries.Single(
                element => (string?)element.Attribute(xamlNamespace + "Key") == "Dark");
            dark.Elements().Single().Attribute("ResourceKey")!.Value =
                "SystemControlPageBackgroundMediumAltMediumBrush";
        }
        else if (mutation.StartsWith("nest-", StringComparison.Ordinal))
        {
            var parts = mutation.Split('-');
            var presentationNamespace = document.Root!.Name.Namespace;
            var controlsResources = document.Descendants()
                .Single(element => element.Name.LocalName == "XamlControlsResources");
            XElement movedThemes;
            if (parts[1] == "all")
            {
                movedThemes = themeDictionaries[0].Parent!;
                movedThemes.Remove();
            }
            else
            {
                var theme = themeDictionaries.Single(
                    element => (string?)element.Attribute(xamlNamespace + "Key") == parts[1]);
                theme.Remove();
                movedThemes = new XElement(
                    presentationNamespace + "ResourceDictionary.ThemeDictionaries",
                    theme);
            }

            var nested = new XElement(
                presentationNamespace + "ResourceDictionary",
                movedThemes);
            if (parts[2] == "before")
                controlsResources.AddBeforeSelf(nested);
            else
                controlsResources.AddAfterSelf(nested);
        }

        LightDismissFallbackContractErrors(document).Should().NotBeEmpty(
            "each tested structural mutation must violate the resource contract");
    }

    [Fact]
    public void HomePage_SourceAndMatchedRowsBindListSpecificAccessibleNames()
    {
        var xaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        xaml.Should().Contain("AutomationProperties.Name=\"{x:Bind SourceAutomationName, Mode=OneWay}\"");
        xaml.Should().Contain("AutomationProperties.Name=\"{x:Bind InclusionAutomationName, Mode=OneWay}\"");
        xaml.Should().Contain("AutomationProperties.Name=\"{x:Bind ReviewAutomationName, Mode=OneWay}\"");
        xaml.Should().NotContain("{x:Bind SelectionAutomationName");

        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        codeBehind.Should().Match("*HomePageLayoutMetrics.ListViewportMinimum(*MeasureFirstReviewRowHeight(),*" +
            "isStacked: ViewModel.HasFiles && !ReviewLayout.IsWide)*");
        codeBehind.Should().Contain("HomePageLayoutMetrics.PaneMinimumHeight(");
        codeBehind.Should().Contain("PairedReviewList.ContainerFromIndex(0)");
    }

    [Fact]
    public void ExpressionEditor_UsesOneOuterScrollerWithoutClippedChildControls()
    {
        var xaml = Read("src/MediaMatch.App/Dialogs/ExpressionEditorDialog.xaml");
        var document = XDocument.Parse(xaml);
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var examples = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "ExamplesListView");
        var filterSelector = document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "TokenFilterSelector");

        AssertDialogBodyScrolls(document, "ExpressionEditorScrollViewer");
        examples.Attribute("MaxHeight").Should().BeNull();
        document.Descendants()
            .Where(element => element.Name.LocalName == "ScrollViewer")
            .Should().ContainSingle();
        document.Descendants().Should()
            .Contain(element => element.Name.LocalName == "ItemsRepeater");
        filterSelector.Name.LocalName.Should().Be("SelectorBar");
        filterSelector.Descendants()
            .Where(element => element.Name.LocalName == "SelectorBarItem")
            .Should().HaveCount(5)
            .And.OnlyContain(element =>
                !string.IsNullOrWhiteSpace(
                    (string?)element.Attribute("AutomationProperties.Name")));
        xaml.Should().Contain("PlaceholderText=\"Search tokens...\"");
        xaml.Should().Contain("AutomationProperties.AutomationId=\"ExpressionPreviewTargetSelector\"");
        document.Descendants()
            .Where(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value is
                    "ExpressionPreview" or "ExpressionPreviewTargetStatus")
            .Should().HaveCount(2).And.OnlyContain(element =>
                (string?)element.Attribute("TextWrapping") == "Wrap");
        document.Descendants()
            .Where(element =>
                element.Name.LocalName == "TextBlock" &&
                element.Attribute("TextTrimming") is not null)
            .Should().BeEmpty();
    }

    [Fact]
    public void MediaInfoInspector_ProvidesResponsiveAccessibleEmptyState()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Dialogs/MediaInfoInspectorDialog.xaml"));
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var root = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "InspectorRoot");
        var openButton = document.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "OpenFileButton");

        ((string?)root.Attribute("MinWidth")).Should().Be("0");
        ((int?)root.Attribute("MaxWidth")).Should().BeLessThanOrEqualTo(760);
        ((int?)openButton.Attribute("MinHeight")).Should().BeGreaterThanOrEqualTo(32);
        ((string?)openButton.Attribute("AutomationProperties.AutomationId")).Should()
            .Be("OpenFileButton");
        ((string?)openButton.Attribute("AutomationProperties.Name")).Should().Be("Open file");
        ((string?)document.Root!.Attribute("DefaultButton")).Should().Be("Close");
        document.Descendants().Should().NotContain(element =>
            (string?)element.Attribute("Style") == "{ThemeResource AccentButtonStyle}",
            "Close is already the dialog's accent action");
        document.Descendants()
            .Should().Contain(element =>
                element.Name.LocalName == "TextBlock" &&
                (string?)element.Attribute("Text") == "No media file selected");
        document.Descendants().Should().Contain(
            element => element.Name.LocalName == "TabView" &&
                (string?)element.Attribute("IsAddTabButtonVisible") == "False",
            "WinUI media inspection must use supported non-closable tabs");
        document.Descendants()
            .Where(element => element.Name.LocalName == "TabViewItem")
            .Should().HaveCount(4)
            .And.OnlyContain(element =>
                (string?)element.Attribute("IsClosable") == "False");
        document.Descendants().Should().Contain(element =>
            element.Name.LocalName == "ToggleSwitch" &&
            (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "ShowRawMediaInfoToggle");
    }

    [Fact]
    public void MediaInfoContextMenus_UseTheConcreteFileFromAllWorkflowLists()
    {
        AssertMediaInfoContextMenu(
            "src/MediaMatch.App/Pages/HomePage.xaml",
            "InspectRenameFileMediaInfo",
            "CurrentPath");
        AssertMediaInfoContextMenu(
            "src/MediaMatch.App/Controls/FilterPanel.xaml",
            "InspectFilterFileMediaInfo",
            "FilePath");
        var checksumMenu = XDocument.Parse(Read("src/MediaMatch.App/Controls/SfvPanel.xaml"))
            .Descendants().Single(element => element.Name.LocalName == "Grid.ContextFlyout");
        var actions = checksumMenu.Descendants().Where(element => element.Name.LocalName == "MenuFlyoutItem").ToArray();
        actions.Select(element => (string?)element.Attribute("Click"))
            .Should().Equal("CopyHash_Click", "RevealFile_Click", "RemoveFile_Click");
        actions.Should().OnlyContain(element => (string?)element.Attribute("Tag") == "{x:Bind}");
        AssertMediaInfoContextMenu(
            "src/MediaMatch.App/Controls/ListPanel.xaml",
            "InspectListFileMediaInfo",
            "FilePath");
    }

    private static void AssertMediaInfoContextMenu(string path, string automationId, string tagPath)
    {
        var document = XDocument.Parse(Read(path));
        var menuItem = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "MenuFlyoutItem" &&
                (string?)element.Attribute("AutomationProperties.AutomationId") == automationId);

        ((string?)menuItem.Attribute("Click")).Should().Be("InspectMediaInfo_Click");
        ((string?)menuItem.Attribute("Tag")).Should()
            .Be($"{{x:Bind {tagPath}, Mode=OneWay}}");
    }

    [Fact]
    public void FilterPanel_ProvidesSelectedDetailsAndNamesFileRows()
    {
        var xaml = Read("src/MediaMatch.App/Controls/FilterPanel.xaml");
        var codeBehind = Read("src/MediaMatch.App/Controls/FilterPanel.xaml.cs");
        var document = XDocument.Parse(xaml);
        var fileList = document.Descendants()
            .Single(element => element.Name.LocalName == "ListView" &&
                               (string?)element.Attribute("AutomationProperties.Name") ==
                               "Filtered file list");

        ((string?)fileList.Attribute("ContainerContentChanging")).Should()
            .Be("FileListView_ContainerContentChanging");
        codeBehind.Should().Contain(
            "AutomationProperties.SetName(args.ItemContainer, file.AutomationName)");
        xaml.Should().Contain("ViewModel.DetailEntries");
        xaml.Should().Contain("ViewModel.DetailMessage");
        xaml.Should().NotContain("Text=\"Select a file to view details.\"",
            "the selection-aware state belongs in the view model");
    }

    [Fact]
    public void FilterPanel_InitializesViewModelBeforeXamlAndGuardsInitialTabEvent()
    {
        var codeBehind = Read("src/MediaMatch.App/Controls/FilterPanel.xaml.cs");
        var viewModelInitialization = codeBehind.IndexOf(
            "ViewModel = new FilterPanelViewModel();",
            StringComparison.Ordinal);
        var xamlInitialization = codeBehind.IndexOf(
            "InitializeComponent();",
            StringComparison.Ordinal);

        viewModelInitialization.Should().BeGreaterThanOrEqualTo(0);
        xamlInitialization.Should().BeGreaterThan(viewModelInitialization);
        codeBehind.Should().Contain(
            "if (ViewModel.SelectedTabIndex == index)");
        codeBehind.Should().NotContain("catch (Exception ex)");
    }

    [Fact]
    public void HomePage_FilterHandoffMakesFilteredPathsTheExplicitRenameSelection()
    {
        var codeBehind = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");

        codeBehind.Should().Contain("ViewModel.AddFiles(paths);");
        codeBehind.Should().Contain("ViewModel.SetOriginalFilesSelected(false);");
        codeBehind.Should().Contain(
            "file.IsSelected = selectedPaths.Contains(file.FilePath);");
        codeBehind.Should().Contain("_renameHandoff.SendFiltered(FilterPanel.ViewModel)")
            .And.Contain("ListPanel.RenameHandoffRequested += _renameHandoff.SendList;")
            .And.Contain("() => App.MainWindow.NavigateToHome(\"rename\"), FocusSentFiles")
            .And.Match("*ViewModel.TryReplaceInput(selectedPaths,*if (!accepted) return Unavailable;*showRename();*focusFiles?.Invoke(selectedPaths);*");
        var start = codeBehind.IndexOf("private void FocusSentFiles(", StringComparison.Ordinal);
        var end = codeBehind.IndexOf("\n    private ", start + 1, StringComparison.Ordinal);
        codeBehind[start..end].Should().Match(
            "*QueueRenameHandoffFocus(*CaptureRenameHandoffFocus(),*pair.Source*IsSelected: true*selectedPaths.Contains(*MatchPreviewButton*",
            "Filter and List must land on a sent row, not the footer or the first unrelated file");
    }

    [Fact]
    public void PresetEditor_ResizingKeepsTheLastFieldInsideTheScrollableBody()
    {
        var editor = XDocument.Parse(Read("src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml"));
        var body = AssertDialogBodyScrolls(editor, "PresetEditorScrollViewer");
        ((string?)editor.Root!.Attribute("FullSizeDesired")).Should().NotBeEquivalentTo("True",
            "the full-size dialog can measure its body behind the command row");
        editor.Descendants().Count(element => element.Name.LocalName == "ScrollViewer")
            .Should().Be(1);
        ((string?)body.Parent!.Attribute("VerticalScrollMode")).Should().Be("Enabled");
        ((string?)body.Parent.Attribute("BringIntoViewOnFocusChange")).Should().Be("True");
        body.Parent.Attribute("Height").Should().BeNull("the viewport must follow its measured slot");
        var ids = body.Descendants().Attributes("AutomationProperties.AutomationId")
            .Select(attribute => attribute.Value).ToList();
        ids.Should().ContainInOrder("PresetOptionsExpander", "PresetKeyboardShortcut",
            "PresetOutputFolder", "BrowsePresetOutputFolder");
        ((string?)body.Attribute("Margin")).Should().Be("0,0,16,16",
            "clearance after Output Folder must be part of the scroll extent");
        editor.Descendants().Attributes("IsTextScaleFactorEnabled")
            .Should().NotContain(attribute => attribute.Value.Equals("False", StringComparison.OrdinalIgnoreCase));

        var code = Read("src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml.cs");
        code.Should().NotContain("PresetEditorScrollViewer.MaxHeight")
            .And.NotContain("ChangeView(");
    }

    [Fact]
    public void PresetEditor_ScaledTitleAndCommandsAreMeasuredBeforeTheForm()
    {
        var editor = XDocument.Parse(Read("src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml"));
        var dialog = editor.Root!;
        ((string?)dialog.Attribute("PrimaryButtonText")).Should().Be("Save");
        ((string?)dialog.Attribute("CloseButtonText")).Should().Be("Cancel");
        ((string?)dialog.Attribute("IsPrimaryButtonEnabled")).Should()
            .Be("{x:Bind ViewModel.CanSave, Mode=OneWay}");

        // Check the actual SDK template selected by the derived dialog, not an estimated
        // height for its title, padding and buttons at a particular text scale.
        var style = PresetEditorStyle(dialog, "PresetEditorDialog", "DefaultContentDialogStyle");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Part(string name) => style.Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == name);
        static IEnumerable<string?> Rows(XElement grid) => grid
            .Element(grid.Name.Namespace + "Grid.RowDefinitions")!.Elements()
            .Select(row => (string?)row.Attribute("Height"));

        Rows(Part("DialogSpace")).Should().Equal("*", "Auto");
        ((string?)Part("CommandSpace").Attribute("Grid.Row")).Should().Be("1");
        var outer = Part("ContentScrollViewer");
        ((string?)outer.Attribute("VerticalScrollBarVisibility")).Should().Be("Disabled",
            "the dialog must pass a finite height to the form, not scroll the title");
        var content = Part("Content");
        content.Parent.Should().BeSameAs(Part("Title").Parent);
        content.Parent!.Parent.Should().BeSameAs(outer);
        Rows(content.Parent!).Should().Equal("Auto", "*");
        ((string?)content.Attribute("Grid.Row")).Should().Be("1");
    }

    [Fact]
    public void PresetEditor_OffscreenComboBoxFacesStayInTheScrollPlane()
    {
        var editor = XDocument.Parse(Read("src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml"));
        var selectors = editor.Descendants().Where(element => element.Attribute("SelectedIndex") != null)
            .ToList();
        selectors.Select(element => (string?)element.Attribute("AutomationProperties.AutomationId"))
            .Should().BeEquivalentTo("PresetLanguage", "PresetEpisodeOrder", "PresetMatchMode",
                "PresetRenameAction", "PresetKeyboardShortcut");
        var comboBox = editor.Root!.GetNamespaceOfPrefix("local")! + "PresetEditorComboBox";
        selectors.Should().OnlyContain(element => element.Name == comboBox,
            "both the shortcut and the expanded options can be outside the viewport");

        var style = PresetEditorStyle(editor.Root, "PresetEditorComboBox", "DefaultComboBoxStyle");
        var face = style.Descendants().Where(element => element.Attribute("Translation") != null)
            .Should().ContainSingle("review the depth workaround when the SDK template changes").Which;
        face.Name.LocalName.Should().Be("Border");
        ((string?)face.Attribute(XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml") + "Name"))
            .Should().Be("Background");

        var code = Read("src/MediaMatch.App/Dialogs/PresetEditorComboBox.cs");
        code.Should().Contain("base.OnApplyTemplate()")
            .And.Contain("GetTemplateChild(\"Background\")")
            .And.Contain("background.Translation = background.Translation with { Z = 0 }");
    }

    private static XElement PresetEditorStyle(XElement dialog, string type, string key)
    {
        var ns = dialog.Name.Namespace;
        var style = dialog.Elements(ns + "ContentDialog.Resources").Elements(ns + "Style")
            .Where(element => (string?)element.Attribute("TargetType") == $"local:{type}")
            .Should().ContainSingle($"{type} needs its native WinUI template").Which;
        ((string?)style.Attribute("BasedOn")).Should().Be($"{{StaticResource {key}}}");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        style.Attribute(x + "Key").Should().BeNull("the derived control needs an implicit style");
        return LoadWinUiThemeXaml().Descendants(ns + "Style")
            .Single(element => (string?)element.Attribute(x + "Key") == key);
    }

    [Fact]
    public void PresetDialogs_ShrinkWithoutHidingActionsOrFields()
    {
        var editor = XDocument.Parse(
            Read("src/MediaMatch.App/Dialogs/PresetEditorDialog.xaml"));
        var editorRoot = AssertDialogBodyScrolls(editor, "PresetEditorScrollViewer");

        ((string?)editorRoot.Attribute("MinWidth")).Should().Be("0");
        ((int?)editorRoot.Attribute("MaxWidth")).Should().BeLessThanOrEqualTo(760);
        var browseButtons = editor.Descendants()
            .Where(element =>
                element.Name.LocalName == "Button" &&
                (string?)element.Attribute("AutomationProperties.Name") is
                    "Browse input folder" or "Browse output folder")
            .ToList();
        browseButtons
            .Should().HaveCount(2);
        browseButtons.Should().OnlyContain(element =>
            (int?)element.Attribute("MinWidth") >= 32 &&
            (int?)element.Attribute("MinHeight") >= 32);
        editor.Descendants().Should().Contain(element =>
            element.Name.LocalName == "TextBox" &&
            (string?)element.Attribute("AutomationProperties.Name") ==
            "Excluded directory names",
            "the approved R3 exclude-directory field must remain in the responsive editor");
    }

    [Fact]
    public void StartupNavigation_HasOneAuthoritativeRecoveryRoute()
    {
        var mainXaml = XDocument.Parse(Read("src/MediaMatch.App/MainWindow.xaml"));
        var mainCode = Read("src/MediaMatch.App/MainWindow.xaml.cs");
        var appCode = Read("src/MediaMatch.App/App.xaml.cs");
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var homeItem = mainXaml.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "HomeNavigationItem");

        homeItem.Attribute("IsSelected").Should().BeNull(
            "a late default-selection event must not overwrite the App-selected startup route");
        mainCode.Should().Contain("NavigateToHome");
        mainCode.Should().Contain("NavigateToSettings");
        mainCode.Should().Contain("_isProgrammaticSelection");
        appCode.Should().Contain("MainWindow.NavigateToSettings();");
        appCode.Should().Contain("MainWindow.NavigateToHome(firstRun: true);");
        appCode.Should().NotContain("MainWindow.NavigateToSettings(firstRun: true);");
        appCode.Should().Contain("MainWindow.NavigateToHome();");
    }

    [Fact]
    public void ShellNavigation_UnifiesHomeModesAndPreservesCachedBackState()
    {
        var xaml = XDocument.Parse(Read("src/MediaMatch.App/MainWindow.xaml"));
        var code = Read("src/MediaMatch.App/MainWindow.xaml.cs");
        var homeXaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");

        var rename = xaml.Descendants()
            .Single(element => (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "MainNavigationHome");
        ((string?)rename.Attribute("Content")).Should().Be("Rename");
        ((string?)rename.Attribute(xamlNamespace + "Name")).Should().Be("HomeNavigationItem");

        var tools = xaml.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") ==
                "ToolsNavigationItem");
        ((string?)tools.Attribute("SelectsOnInvoked")).Should().Be("False");
        tools.Descendants()
            .Where(element => element.Name.LocalName == "NavigationViewItem")
            .Select(element => (string?)element.Attribute("Content"))
            .Should().Equal("Checksums", "Filter", "List");

        xaml.Descendants().Should().ContainSingle(element =>
            element.Name.LocalName == "NavigationViewItemSeparator");
        homeXaml.Should().NotContain("SelectorBar");
        homeXaml.Should().Contain("NavigationCacheMode=\"Required\"");

        var frame = xaml.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "NavFrame");
        ((string?)frame.Attribute("AutomationProperties.AutomationId")).Should().Be("NavFrame");
        ((int?)frame.Attribute("CacheSize")).Should().Be(4);
        code.Should().Contain("NavFrame.GoBack()")
            .And.Contain("NavFrame_Navigated")
            .And.Contain("NavigationMode.Back")
            .And.Contain("selected.Focus(FocusState.Programmatic)")
            .And.Contain("FocusManager.FindFirstFocusableElement(NavFrame)")
            .And.Contain("pageTarget.Focus(FocusState.Programmatic)")
            .And.NotContain("NavFrame.Focus(FocusState.Programmatic)")
            .And.Contain("!firstRun &&")
            .And.Contain("string.Equals(_currentHomeMode, mode, StringComparison.Ordinal)");
    }

    [Fact]
    public void FirstRunWelcome_UsesHomeInfoBarAndPersistsDismissal()
    {
        var app = Read("src/MediaMatch.App/App.xaml.cs");
        var homeXaml = Read("src/MediaMatch.App/Pages/HomePage.xaml");
        var homeCode = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        var settingsXaml = Read("src/MediaMatch.App/Pages/SettingsPage.xaml");
        var homeDocument = XDocument.Parse(homeXaml);
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var welcomeSettingsButton = homeDocument.Descendants()
            .Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") == "WelcomeSettingsButton");
        welcomeSettingsButton.Attribute("Style").Should().BeNull(
            "the welcome Settings action must remain secondary");

        app.Should().Contain("MainWindow.NavigateToHome(firstRun: true);")
            .And.NotContain("NavigateToSettings(firstRun:");
        var walkthroughRoute = app[app.IndexOf("WalkthroughStartup.ShouldStart(", StringComparison.Ordinal)..
            app.IndexOf("MainWindow.OfferWalkthroughAfterSplash();", StringComparison.Ordinal)];
        walkthroughRoute.Should().Contain("MainWindow.NavigateToHome(firstRun: !settingsExist);",
            "the welcome must be available on a fresh install even if the tour cannot start");
        homeCode.Should().Contain("SetAutomationId(NotificationBar, \"HomeNotificationBar\")");
        homeXaml.Should().Contain("AutomationProperties.AutomationId=\"WorkflowGuidanceBar\"")
            .And.Contain("CloseButtonClick=\"NotificationBar_CloseButtonClick\"")
            .And.Contain("AutomationProperties.AutomationId=\"WelcomeOpenSettingsButton\"");
        homeCode.Should().Contain("InfoBarSeverity.Informational")
            .And.Contain("BYOK")
            .And.Contain("BeginWelcomeDismissal()")
            .And.Contain("PersistWelcomeDismissalAsync(dismissal.Value)")
            .And.Contain("UpdateAsync(_ => { })")
            .And.Contain("_notificationContentChangedHandler")
            .And.Contain("ConsumeForOperationNotification()")
            .And.Contain("AddFilesButton.Focus(FocusState.Programmatic)");

        var normalizedHomeCode = homeCode
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        Regex.Matches(normalizedHomeCode,
                @"\bClearNotificationForNavigation\s*\(\s*\)\s*;")
            .Count.Should().Be(2,
                "the navigation and mode-switch paths must clear the notification");

        var navigatingFromStart = normalizedHomeCode.IndexOf(
            "protected override void OnNavigatingFrom",
            StringComparison.Ordinal);
        var showWelcomeStart = normalizedHomeCode.IndexOf(
            "private void ShowFirstRunWelcome",
            StringComparison.Ordinal);
        navigatingFromStart.Should().BeGreaterThanOrEqualTo(0);
        showWelcomeStart.Should().BeGreaterThan(navigatingFromStart);
        normalizedHomeCode.Substring(
                navigatingFromStart,
                showWelcomeStart - navigatingFromStart)
            .Should().Contain("ClearNotificationForNavigation();");

        var setActiveModeStart = normalizedHomeCode.IndexOf(
            "private void SetActiveMode",
            StringComparison.Ordinal);
        var applyActiveModeStart = normalizedHomeCode.IndexOf(
            "private void ApplyActiveMode",
            StringComparison.Ordinal);
        setActiveModeStart.Should().BeGreaterThanOrEqualTo(0);
        applyActiveModeStart.Should().BeGreaterThan(setActiveModeStart);
        normalizedHomeCode.Substring(
                setActiveModeStart,
                applyActiveModeStart - setActiveModeStart)
            .Should().Contain("ClearNotificationForNavigation();");

        settingsXaml.Should().NotContain("SettingsWelcomeBanner");
    }

    [Fact]
    public void Branding_UsesTransparentMarkAndThemeAwareNativeText()
    {
        var splash = Read("src/MediaMatch.App/MainWindow.xaml");
        var about = Read("src/MediaMatch.App/Pages/AboutPage.xaml");
        splash.Should().Contain("Assets/MediaMatch_Mark.png")
            .And.Contain("TextFillColorPrimaryBrush")
            .And.Contain("AutomationProperties.AccessibilityView=\"Raw\"")
            .And.NotContain("AccentTextFillColorPrimaryBrush")
            .And.NotContain("MinWidth=\"540\"");
        about.Should().Contain("Assets/MediaMatch_Mark.png")
            .And.Contain("TextFillColorPrimaryBrush")
            .And.Contain("AutomationProperties.AccessibilityView=\"Raw\"")
            .And.NotContain("AccentTextFillColorPrimaryBrush");

        var markPath = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "MediaMatch.App",
            "Assets",
            "MediaMatch_Mark.png");
        var header = File.ReadAllBytes(markPath).Take(26).ToArray();
        header.Should().StartWith([0x89, 0x50, 0x4e, 0x47]);
        new byte[] { 4, 6 }.Should().Contain(header[25],
            "the extracted mark must include an alpha channel");
        var (_, _, pixels) = ReadRgbaPng(markPath);
        var darkFringePixels = 0;
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            var alpha = pixels[offset + 3];
            if (alpha <= 64 || alpha >= 250)
                continue;

            if (Math.Max(
                    Math.Max(pixels[offset], pixels[offset + 1]),
                    pixels[offset + 2]) < 80)
            {
                darkFringePixels++;
            }
        }
        darkFringePixels.Should().Be(0,
            "partially transparent edge pixels must retain the neighboring brand color");
    }

    [Fact]
    public void ShellStatus_HasOneOwnerAndSelectableVersionLinkOutsideThePageFrame()
    {
        var shell = Read("src/MediaMatch.App/MainWindow.xaml");
        var home = Read("src/MediaMatch.App/Pages/HomePage.xaml");

        Regex.Matches(shell, "AutomationProperties.AutomationId=\"HomeStatusBar\"")
            .Should().ContainSingle();
        home.Should().NotContain("HomeStatusBar")
            .And.NotContain("StatusMessageText");
        var footer = XDocument.Parse(shell).Descendants()
            .Single(element => (string?)element.Attribute("AutomationProperties.AutomationId") == "HomeStatusBar");
        var version = footer.Elements().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "FooterVersion");
        version.Attribute("IsTextSelectionEnabled")!.Value.Should().Be("True");
        version.Attribute("HorizontalAlignment")!.Value.Should().Be("Center");
        version.Attribute("ToolTipService.ToolTip")!.Value.Should().Be("{x:Bind VersionDetails, Mode=OneTime}");
        version.Descendants().Single(element => element.Name.LocalName == "Hyperlink")
            .Attribute("Click")!.Value.Should().Be("FooterVersion_Click");
        footer.Elements().Where(element => element.Name.LocalName == "TextBlock")
            .Should().OnlyContain(element => (string?)element.Attribute("TextWrapping") == "Wrap");
        shell.Should().NotContain("MaxWidth=\"280\"")
            .And.Contain("ToolTipService.ToolTip=\"Logs &amp; Diagnostics\"")
            .And.Contain("ToolTipService.Placement=\"Left\"")
            .And.Contain("Glyph=\"&#xE9D9;\"");
    }

    [Fact]
    public void BrowserPickerSmoke_UsesRenameRouteWithoutWeakeningWorkflow()
    {
        var smoke = Read("scripts/smoke/browser-picker-preview.py");

        smoke.Should().Contain(
                "control(page, \"MainNavigationHome\", \"Rename page\")")
            .And.Contain(
                "to_have_attribute(\"aria-label\", \"Rename page\")")
            .And.Contain("activate(rename)")
            .And.Contain("chooser_info.value.set_files(sample_path)")
            .And.Contain("activate(preview)")
            .And.Contain("No match found from any provider")
            .And.Contain("Browser preview failed:")
            .And.Contain("os.unlink(sample_path)")
            .And.NotContain("Home page");
    }

    [Theory]
    [InlineData("MediaMatch.App.macOS")]
    [InlineData("MediaMatch.App.Linux")]
    [InlineData("MediaMatch.App.Web")]
    public void UnoNavigation_ExposesStableContractAndSelectsInitializedHome(string appName)
    {
        var xaml = XDocument.Parse(Read($"src/{appName}/MainWindow.xaml"));
        var codeBehind = Read($"src/{appName}/MainWindow.xaml.cs");
        var normalizedCodeBehind = codeBehind.Replace("\r\n", "\n", StringComparison.Ordinal);
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var items = xaml.Descendants()
            .Where(element => element.Name.LocalName == "NavigationViewItem")
            .ToList();
        var home = items.Single(element => (string?)element.Attribute("Tag") == "home");
        var history = items.Single(element => (string?)element.Attribute("Tag") == "history");

        ((string?)home.Attribute(xamlNamespace + "Name")).Should().Be("HomeNavigationItem");
        ((string?)home.Attribute("AutomationProperties.Name")).Should().Be("Rename page");
        ((string?)home.Attribute("AutomationProperties.AutomationId")).Should()
            .Be("MainNavigationHome");
        ((string?)history.Attribute("AutomationProperties.Name")).Should().Be("History page");
        ((string?)history.Attribute("AutomationProperties.AutomationId")).Should()
            .Be("MainNavigationHistory");
        home.Attribute("IsSelected").Should().BeNull(
            "startup selection must wait until InitializeComponent has created the frame");

        codeBehind.IndexOf("InitializeComponent();", StringComparison.Ordinal)
            .Should().BeLessThan(
                codeBehind.IndexOf("NavigateToHome();", StringComparison.Ordinal));
        codeBehind.Should().Contain("SetSelectedItem(HomeNavigationItem);");
        codeBehind.Should().Contain("SetSelectedItem(NavView.SettingsItem);");
        codeBehind.Should().Contain("if (_isProgrammaticSelection)");
        normalizedCodeBehind.Should().Contain("SetSelectedItem(HomeNavigationItem);")
            .And.Contain("ContentFrame.Navigate(typeof(HomePage));")
            .And.Contain("home.ShowFirstRunWelcome();");
        codeBehind.Should().Contain("NavView.SelectedItem = item;");

        var appCode = Read($"src/{appName}/App.xaml.cs");
        appCode.Should().Contain("MainWindow.NavigateToHome(firstRun: true);");
        var homeXaml = Read($"src/{appName}/Pages/HomePage.xaml");
        homeXaml.Should().Contain("AutomationProperties.AutomationId=\"HomeWelcomeInfoBar\"");
    }

    [Fact]
    public void RuntimeChangingLiveRegions_UseSharedAnnouncementEventPath()
    {
        var xamlFiles = Directory.GetFiles(
                Path.Combine(FindRepositoryRoot(), "src", "MediaMatch.App"),
                "*.xaml",
                SearchOption.AllDirectories)
            .Where(path =>
                !path.Contains(
                    $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                    StringComparison.Ordinal))
            .Where(path => File.ReadAllText(path).Contains(
                "AutomationProperties.LiveSetting",
                StringComparison.Ordinal))
            .ToArray();
        var code = string.Concat(
            Directory.GetFiles(
                    Path.Combine(FindRepositoryRoot(), "src", "MediaMatch.App"),
                    "*.cs",
                    SearchOption.AllDirectories)
                .Where(path =>
                    !path.Contains(
                        $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                        StringComparison.Ordinal))
                .Select(File.ReadAllText));
        var normalizedCode = System.Text.RegularExpressions.Regex.Replace(
            code,
            @"\s+",
            string.Empty);
        var indirectRegions = new HashSet<string>(
        [
            "TmdbKeyTestResult",
            "OmdbKeyTestResult",
            "TvdbKeyTestResult",
            "OpenSubtitlesKeyTestResult",
            "PlexServerTestResult",
            "JellyfinServerTestResult"
        ]);
        var liveRegions = xamlFiles
            .SelectMany(path =>
                XDocument.Parse(File.ReadAllText(path))
                    .Descendants()
                    .Where(element =>
                        element.Attribute("AutomationProperties.LiveSetting") is not null))
            .ToList();
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");

        liveRegions.Should().HaveCount(38);
        liveRegions.Select(region =>
                (string?)region.Attribute(xamlNamespace + "Name"))
            .Should().OnlyContain(name => name != null,
                "each runtime-changing live region must have an event source");

        foreach (var region in liveRegions)
        {
            var regionName = (string?)region.Attribute(xamlNamespace + "Name");
            regionName.Should().NotBeNull();

            if (region.Name.LocalName == "InfoBar")
            {
                normalizedCode.Should().NotContain(
                    $"LiveRegionAnnouncer.Raise({regionName},",
                    $"{regionName} is an InfoBar, so WinUI owns its notification");
                continue;
            }

            code.Should().Contain(
                regionName,
                $"{regionName} must be wired to the shared announcer");
            if (indirectRegions.Contains(regionName))
            {
                (normalizedCode.Contains(
                        "LiveRegionAnnouncer.Raise(region,",
                        StringComparison.Ordinal) ||
                    normalizedCode.Contains(
                        "LiveRegionAnnouncer.Raise(liveRegion,",
                        StringComparison.Ordinal))
                    .Should().BeTrue(
                        $"{regionName} uses a selected-region event path");
            }
            else
            {
                normalizedCode.Should().Contain(
                    $"LiveRegionAnnouncer.Raise({regionName},",
                    $"{regionName} must raise LiveRegionChanged after its text changes");
            }
        }

        var helper = Read("src/MediaMatch.App/Services/LiveRegionAnnouncer.cs");
        helper.Should().Contain("IsLoadedAndVisible(region)")
            .And.Contain("region.DispatcherQueue.TryEnqueue")
            .And.Contain("FrameworkElementAutomationPeer.FromElement(region)")
            .And.Contain("AutomationEvents.LiveRegionChanged")
            .And.Contain("region is InfoBar")
            .And.Contain("policy.TryGetAnnouncement")
            .And.Contain("IsLoadedAndVisible(region),");

        Read("src/MediaMatch.App/Services/NotificationService.cs").Should().Contain(
            "InfoBar owns the accessibility notification when IsOpen and LiveSetting change.");
        Read("src/MediaMatch.App/Controls/LocalImdbIndexControl.xaml.cs")
            .Should().NotContain("LiveRegionAnnouncer.Raise(" +
                "LocalImdbIndexError,");
        Read("src/MediaMatch.App/Dialogs/MatchSelectionDialog.xaml.cs")
            .Should().NotContain("ProviderIdValidationInfoBar");
    }

    [Fact]
    public void HomeStatusAnnouncements_UseTheSingleInfoBarNativeNotification()
    {
        var code = Regex.Replace(
            Read("src/MediaMatch.App/Pages/HomePage.xaml.cs"),
            @"\s+",
            string.Empty);

        code.Should()
            .Contain("App.MainWindow.UpdateShellStatus(")
            .And.Contain(
                "if(!_statusAnnouncementPolicy.TryGetAnnouncement(provider,provider.ShellIsBusy,provider.ShellIsLoading||IsRenameModeActive,provider.ShellStatusMessage,outvarannouncement))")
            .And.Contain("if(IsRenameModeActive)AnnounceRenameStatus(announcement);elseApp.MainWindow.AnnounceShellStatus(announcement);")
            .And.Contain("FrameworkElementAutomationPeer.CreatePeerForElement(NotificationBar)?.RaiseNotificationEvent(")
            .And.NotContain("if(IsRenameModeActive)return;if(_statusAnnouncementPolicy")
            .And.NotContain(
                "App.MainWindow.AnnounceShellStatus(provider.ShellStatusMessage);");
    }

    [Fact]
    public void BulkLoads_CoalesceHomeStatusAndReuseResolvedStrings()
    {
        var page = Regex.Replace(Read("src/MediaMatch.App/Pages/HomePage.xaml.cs"), @"\s+", string.Empty);

        // Native validation: a 500-file refresh blocked the UI thread for about 11 s when each
        // notification rebuilt the localized shell status through uncached MRT lookups.
        page.Should()
            .Contain("UpdatePrimaryCallToAction();QueueActiveToolStatus();};")
            .And.Contain("_shellStatusPropertyChangedHandler=(_,_)=>QueueActiveToolStatus();")
            .And.Contain("if(_activeToolStatusQueued)return;");
        Read("src/MediaMatch.App/UiText.cs").Should().Contain(
            "Resolved.GetOrAdd(key, static name => Strings.Value.GetValue(name).ValueAsString)");
    }

    [Fact]
    public void ShellStatusName_OmitsTheBlankRenameMessage()
    {
        var window = Regex.Replace(Read("src/MediaMatch.App/MainWindow.xaml.cs"), @"\s+", string.Empty);

        // Rename keeps its message in the InfoBar, so the footer name read "Rename status: . 500 file(s)".
        window.Should().Contain(
            "AutomationProperties.SetName(StatusBarGrid," +
            "HomeShellStatusLayoutPolicy.GetAccessibleName(panelName,message,metrics));");
        // Subtitles leaves its message to the key InfoBar; the message text read "Subtitles: ".
        window.Should().Contain(
            "AutomationProperties.SetName(StatusMessageText," +
            "string.IsNullOrWhiteSpace(message)?panelName:$\"{panelName}:{message}\");");
        foreach (var language in new[] { "en-US", "de-DE", "es-ES", "fr-FR", "ja-JP" })
        {
            var value = XDocument.Parse(Read($"src/MediaMatch.App/Strings/{language}/Resources.resw"))
                .Root!.Elements("data")
                .Single(data => (string?)data.Attribute("name") == "ShellPanelStatusMetricsOnly")
                .Element("value")!.Value;
            value.Should().Contain("{0}").And.Contain("{1}").And.NotContain("{2}", language);
            string.Format(CultureInfo.InvariantCulture, value, "Rename", "500 file(s)")
                .Should().NotContain(": .", language).And.EndWith("500 file(s)", language);
        }
    }

    [Fact]
    public void ExplorerLaunch_StartsLoadingAfterHomeSubscribesToItsStatus()
    {
        var app = Regex.Replace(Read("src/MediaMatch.App/App.xaml.cs"), @"\s+", string.Empty);
        var window = Regex.Replace(
            Read("src/MediaMatch.App/MainWindow.xaml.cs"),
            @"\s+",
            string.Empty);

        // A startup load that settles before HomePage.Loaded is baselined, not announced.
        app.Should().Contain(
            "awaitMainWindow.WhenCurrentPageLoadedAsync();" +
            "awaitGetService<HomeViewModel>().AddExplorerSelectionAsync(paths);");
        window.Should()
            .Contain("if(NavFrame.ContentisnotFrameworkElementpage||page.IsLoaded)return;")
            .And.Contain("newTaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)")
            .And.Contain("page.Loaded+=OnLoaded;")
            .And.Contain("page.Loaded-=OnLoaded;");
    }

    [Fact]
    public void HomeStatusAnnouncements_HaveOneExplicitLiveRegionOwner()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/MainWindow.xaml"));
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var statusMessage = document.Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") ==
                "StatusMessageText");
        var status = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml")).Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") ==
                "NotificationBar");

        ((string?)statusMessage.Attribute("AutomationProperties.LiveSetting")).Should().Be(
            "Polite",
            "the explicit raise pairs with a polite live region");
        Regex.Matches(
                Read("src/MediaMatch.App/Pages/HomePage.xaml.cs"),
                @"App\.MainWindow\.AnnounceShellStatus\(\s*announcement\)")
            .Should()
            .ContainSingle();
        ((string?)status.Attribute("AutomationProperties.LiveSetting")).Should().Be(
            "Assertive",
            "the single InfoBar owns operation and workflow announcements");
        Read("src/MediaMatch.App/Pages/HomePage.xaml.cs").Should()
            .NotContain("LiveRegionAnnouncer.Raise(\n                NotificationBar,");
    }

    [Fact]
    public void SubtitlePanel_UsesOneHomeStatusLineAndCriticalFailureInfoBar()
    {
        var xaml = Read("src/MediaMatch.App/Controls/SubtitlePanel.xaml");
        var document = XDocument.Parse(xaml);
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var failure = document.Descendants().Single(element =>
                (string?)element.Attribute(xamlNamespace + "Name") ==
                "SubtitleFailureInfoBar");

        xaml.Should().NotContain("SubtitleStatusMessage",
                "the Home status bar is the only visible workflow status line");
        ((string?)failure.Attribute("Severity")).Should().Be("Error");
        xaml.Should().NotContain("SubtitleDownloadSummaryInfoBar",
            "a duplicate panel-local completion notification must not appear below the Home status line");
        Regex.Matches(
                Read("src/MediaMatch.App/Controls/SubtitlePanel.xaml.cs"),
                @"LiveRegionAnnouncer\.Raise\(\s*SubtitleDownloadSummaryInfoBar,")
            .Should().BeEmpty(
                "InfoBar owns its native announcement");
    }

    // The ContentDialog's built-in ContentScrollViewer did not scroll in preview.7 (Kobayashi r2 B3/B4),
    // so each dialog body must own an unbounded vertical ScrollViewer.
    private static XElement AssertDialogBodyScrolls(XDocument document, string scrollViewerName)
    {
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var scroller = document.Root!.Elements()
            .Where(element => !element.Name.LocalName.Contains('.'))
            .Should().ContainSingle("the dialog content must be a single ScrollViewer").Subject;

        scroller.Name.LocalName.Should().Be("ScrollViewer");
        ((string?)scroller.Attribute(xamlNamespace + "Name")).Should().Be(scrollViewerName);
        ((string?)scroller.Attribute("VerticalScrollBarVisibility")).Should().Be("Auto");
        ((string?)scroller.Attribute("HorizontalScrollBarVisibility")).Should().Be("Disabled");
        scroller.Attribute("MaxHeight").Should().BeNull(
            "a fixed height cap taller than the dialog reintroduces clipping");
        ((string?)scroller.Attribute("AutomationProperties.Name")).Should().NotBeNullOrWhiteSpace();

        var body = scroller.Elements().Should().ContainSingle().Which;
        body.Name.LocalName.Should().Be("StackPanel");
        return body;
    }

    [Fact]
    public void ItemsControlsAndRepeatersNeverIntroduceUnnamedTabStops()
    {
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var sourceDirectory = Path.Combine(FindRepositoryRoot(), "src");
        var files = SourceXamlFiles(sourceDirectory).ToList();
        var expectedHeadCounts = new Dictionary<string, (int Xaml, int Items)>
        {
            ["MediaMatch.App"] = (25, 13),
            ["MediaMatch.App.Linux"] = (19, 5),
            ["MediaMatch.App.macOS"] = (19, 5),
            ["MediaMatch.App.Web"] = (18, 5)
        };
        files.Select(path => Path.GetRelativePath(sourceDirectory, path).Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries)[0])
            .Should().OnlyContain(head => expectedHeadCounts.ContainsKey(head),
                "the D-20 guard must not silently ignore a new shipped XAML head");
        foreach (var (head, expected) in expectedHeadCounts)
        {
            files.Where(path => Path.GetRelativePath(sourceDirectory, path)
                    .StartsWith(head + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                .Should().HaveCount(expected.Xaml, $"{head} XAML inventory must remain non-empty and exact");
        }

        var itemsControls = files
            .SelectMany(file =>
                XDocument.Parse(
                        File.ReadAllText(file),
                        LoadOptions.PreserveWhitespace)
                    .Descendants()
                    .Where(element =>
                        element.Name.LocalName is "ItemsControl" or "ItemsRepeater")
                    .Select(element => (file, element)))
            .ToList();

        foreach (var (head, expected) in expectedHeadCounts)
        {
            itemsControls.Count(entry => Path.GetRelativePath(sourceDirectory, entry.file)
                    .StartsWith(head + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                .Should().Be(expected.Items, $"{head} must keep its exact collection-control inventory");
        }

        foreach (var (file, element) in itemsControls)
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, file);
            if (element.Name.LocalName == "ItemsRepeater")
            {
                ((string?)element.Attribute("IsTabStop")).Should().NotBe(
                    "True",
                    $"{relativePath} must keep the repeater itself out of tab order");
                continue;
            }

            ((string?)element.Attribute("IsTabStop")).Should().Be(
                "False",
                $"{relativePath}:{element.Attribute(xamlNamespace + "Name")} " +
                "must explicitly keep the ItemsControl itself out of tab order");
        }
    }

    [Fact]
    public void KeyboardFocusableCustomControlsExposeATemplateFocusVisual()
    {
        var sourceDirectory = Path.Combine(FindRepositoryRoot(), "src");
        var splitters = SourceXamlFiles(sourceDirectory)
            .Select(file => (
                file,
                document: XDocument.Parse(
                    File.ReadAllText(file),
                    LoadOptions.PreserveWhitespace)))
            .SelectMany(item => item.document.Descendants()
                .Where(element =>
                    element.Name.LocalName == "GridSplitter")
                .Select(element => (item.file, element)))
            .ToList();

        splitters.Should().ContainSingle(
            "the native Windows head owns the only resizable command console splitter");
        foreach (var (file, splitter) in splitters)
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, file);
            var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
            var controlTemplate = splitter.Descendants()
                .Single(element => element.Name.LocalName == "ControlTemplate");
            var focusTarget = controlTemplate.Elements()
                .First(element => !element.Name.LocalName.Contains(
                    '.',
                    StringComparison.Ordinal));
            var hasSystemFocusVisual =
                (string?)splitter.Attribute("UseSystemFocusVisuals") == "True" &&
                focusTarget.Attributes().Any(attribute =>
                attribute.Name.LocalName.EndsWith(
                    "IsTemplateFocusTarget",
                    StringComparison.Ordinal) &&
                attribute.Value == "True");
            var focusedState = controlTemplate.Descendants()
                .SingleOrDefault(element =>
                    element.Name.LocalName == "VisualState" &&
                    (string?)element.Attribute(xamlNamespace + "Name") == "Focused");
            var hasFocusedStateStroke =
                focusedState is not null &&
                focusedState.Descendants().SelectMany(element => element.Attributes())
                    .Any(attribute =>
                        attribute.Value.Contains(
                            "FocusStrokeColor",
                            StringComparison.Ordinal));
            (hasSystemFocusVisual || hasFocusedStateStroke).Should().BeTrue(
                $"{relativePath} must either use the system focus visual on the template root " +
                "or draw a Focused VisualState with a system focus-stroke brush");
            if (hasSystemFocusVisual)
            {
                ((string?)focusTarget.Attribute("FocusVisualMargin")).Should().Be(
                    "-2",
                    $"{relativePath} must draw the system focus ring outside the 4 px divider");
                focusTarget.Ancestors()
                    .Where(element =>
                        element.Name.LocalName == "ControlTemplate" ||
                        element.Name.LocalName == "Border")
                    .Should()
                    .OnlyContain(element => element.Attribute("Clip") == null,
                        "the expanded focus visual must not be clipped by its immediate template");
            }
            double.Parse(
                    splitter.Attribute("Height")?.Value ?? "0",
                    System.Globalization.CultureInfo.InvariantCulture)
                .Should().BeGreaterThanOrEqualTo(
                    8,
                    $"{relativePath} must retain an at-least 8 px hit target");
            double.Parse(
                    focusTarget.Attribute("MinHeight")?.Value ?? "0",
                    System.Globalization.CultureInfo.InvariantCulture)
                .Should().BeGreaterThanOrEqualTo(
                    4,
                    $"{relativePath} must retain a visible 4 px divider");
        }
    }

    [Fact]
    public void InformationalTextDoesNotUseLowContrastTertiaryForeground()
    {
        var sourceDirectory = Path.Combine(FindRepositoryRoot(), "src");
        var allowedUses = new Dictionary<string, string>
        {
            ["MediaMatch.App/Controls/EpisodesPanel.xaml|Glyph=\uE8B7"] =
                "decorative empty-state icon with adjacent secondary text",
            ["MediaMatch.App/Controls/ListPanel.xaml|Glyph=\uE8A5"] =
                "decorative empty-state icon with adjacent secondary text",
            ["MediaMatch.App/Controls/SfvPanel.xaml|Glyph=\uE73E"] =
                "decorative checksum icon with an adjacent status label",
            ["MediaMatch.App/Dialogs/MediaInfoInspectorDialog.xaml|Glyph=\uE8B7"] =
                "decorative empty-state icon with adjacent secondary text",
            ["MediaMatch.App/Dialogs/MatchSelectionDialog.xaml|Glyph=\uE8B9"] =
                "decorative artwork fallback with adjacent title and metadata",
            ["MediaMatch.App/Pages/HomePage.xaml|Name=EmptyStateIcon"] =
                "decorative empty-state icon with adjacent secondary text",
            ["MediaMatch.App.Linux/Dialogs/MatchSelectionDialog.xaml|Glyph=\uE8B9"] =
                "decorative artwork fallback with adjacent title and metadata",
            ["MediaMatch.App.macOS/Dialogs/MatchSelectionDialog.xaml|Glyph=\uE8B9"] =
                "decorative artwork fallback with adjacent title and metadata",
            ["MediaMatch.App.Web/Dialogs/MatchSelectionDialog.xaml|Glyph=\uE8B9"] =
                "decorative artwork fallback with adjacent title and metadata"
        };
        var encountered = new List<string>();

        foreach (var file in SourceXamlFiles(sourceDirectory))
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, file)
                .Replace('\\', '/');
            var document = XDocument.Parse(File.ReadAllText(file));
            foreach (var identity in TertiaryForegroundIdentities(document))
            {
                var key = $"{relativePath}|{identity}";
                allowedUses.Should().ContainKey(
                    key,
                    $"{relativePath} uses tertiary foreground for {identity}; " +
                    "essential text must use TextFillColorSecondaryBrush or add " +
                    "a documented decorative/disabled exemption in this test");
                encountered.Add(key);
            }
        }

        encountered.Should().BeEquivalentTo(allowedUses.Keys);
    }

    private static IEnumerable<string> TertiaryForegroundIdentities(XDocument document)
    {
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        foreach (var element in document.Descendants())
        {
            foreach (var attribute in element.Attributes())
            {
                if (attribute.Name.LocalName == "Foreground" &&
                    IsTertiaryBrushReference(attribute.Value))
                {
                    yield return TertiaryIdentity(element);
                }
            }

            foreach (var propertyElement in element.Elements()
                         .Where(child => child.Name.LocalName.EndsWith(
                             ".Foreground",
                             StringComparison.Ordinal) &&
                             IsTertiaryBrushReference(child.Value)))
            {
                yield return TertiaryIdentity(element);
            }

            if (element.Name.LocalName != "Setter")
                continue;

            var value = (string?)element.Attribute("Value");
            if (!IsTertiaryBrushReference(value))
                continue;

            var target = (string?)element.Attribute("Target");
            if (target?.EndsWith(".Foreground", StringComparison.Ordinal) == true)
            {
                var targetName = target[..^".Foreground".Length];
                var targetElement = document.Descendants()
                    .FirstOrDefault(candidate =>
                        (string?)candidate.Attribute(xamlNamespace + "Name") == targetName);
                yield return targetElement is null
                    ? $"Target={target}"
                    : TertiaryIdentity(targetElement);
                continue;
            }

            if (!string.Equals(
                    (string?)element.Attribute("Property"),
                    "Foreground",
                    StringComparison.Ordinal))
            {
                continue;
            }

            var style = element.Ancestors()
                .FirstOrDefault(ancestor => ancestor.Name.LocalName == "Style");
            if (style is null)
            {
                yield return "Setter=Foreground";
                continue;
            }

            var styleKey = (string?)style.Attribute(xamlNamespace + "Key");
            var targetType = (string?)style.Attribute("TargetType");
            var styledElements = document.Descendants().Where(candidate =>
            {
                if (styleKey is not null)
                {
                    var reference = (string?)candidate.Attribute("Style");
                    return reference is not null &&
                        IsResourceReference(reference, styleKey);
                }

                var candidateType = candidate.Name.LocalName;
                return targetType is not null &&
                    string.Equals(
                        candidateType,
                        targetType.Split(':').Last(),
                        StringComparison.Ordinal);
            }).ToList();

            if (styledElements.Count == 0)
            {
                yield return $"Style={styleKey ?? targetType ?? "unknown"}";
                continue;
            }

            foreach (var styledElement in styledElements)
                yield return TertiaryIdentity(styledElement);
        }
    }

    private static bool IsTertiaryBrushReference(string? value) =>
        value is not null &&
        Regex.IsMatch(
            value,
            @"\{\s*(?:ThemeResource|StaticResource)\s+TextFillColorTertiaryBrush\s*\}");

    private static bool IsResourceReference(string value, string key) =>
        Regex.IsMatch(
            value,
            $@"\{{\s*(?:ThemeResource|StaticResource)\s+{Regex.Escape(key)}\s*\}}");

    private static IReadOnlyList<string> LightDismissFallbackContractErrors(
        XDocument document)
    {
        const string fallbackKey = "SystemControlPageBackgroundMediumAltMediumBrush";
        const string deprecatedKey = "ContentDialogLightDismissOverlayBackground";
        var xamlNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var themeDictionaries = document.Descendants()
            .Where(element => element.Parent?.Name.LocalName == "ResourceDictionary.ThemeDictionaries")
            .ToList();
        // WinUI resolves a dictionary's own theme resources before any merged dictionary, so only
        // top-level ownership makes each override win over XamlControlsResources in every theme.
        var topLevelThemeBlocks = document.Root?.Name.LocalName == "Application"
            ? document.Root.Elements()
                .Where(element => element.Name.LocalName == "Application.Resources")
                .Elements()
                .Where(element => element.Name.LocalName == "ResourceDictionary")
                .Elements()
                .Where(element =>
                    element.Name.LocalName == "ResourceDictionary.ThemeDictionaries")
                .ToList()
            : [];
        var topLevelThemeDictionaries =
            topLevelThemeBlocks.Count == 1 ? topLevelThemeBlocks[0] : null;
        var errors = new List<string>();
        var expectedThemes = new[] { "Light", "Dark", "HighContrast" };
        var themes = themeDictionaries
            .Select(element => (string?)element.Attribute(xamlNamespace + "Key"))
            .ToList();
        var fallbackResources = document.Descendants()
            .Where(element =>
                (string?)element.Attribute(xamlNamespace + "Key") == fallbackKey)
            .ToList();
        var deprecatedResources = document.Descendants()
            .Where(element =>
                (string?)element.Attribute(xamlNamespace + "Key") == deprecatedKey)
            .ToList();

        if (!themes.Order().SequenceEqual(expectedThemes.Order()))
            errors.Add($"Theme keys were {string.Join(", ", themes)}.");
        if (fallbackResources.Count != expectedThemes.Length)
            errors.Add($"Fallback resource count was {fallbackResources.Count}.");
        if (deprecatedResources.Count != 0)
            errors.Add($"Deprecated resource count was {deprecatedResources.Count}.");

        foreach (var theme in expectedThemes)
        {
            var matchingDictionaries = themeDictionaries
                .Where(element =>
                    (string?)element.Attribute(xamlNamespace + "Key") == theme)
                .ToList();
            if (matchingDictionaries.Count != 1)
            {
                errors.Add($"{theme} dictionary count was {matchingDictionaries.Count}.");
                continue;
            }

            if (!ReferenceEquals(matchingDictionaries[0].Parent, topLevelThemeDictionaries))
            {
                errors.Add(
                    $"{theme} overlay alias must be owned by the top-level Application.Resources " +
                    "ThemeDictionaries so it takes precedence over XamlControlsResources.");
            }

            var resources = matchingDictionaries[0].Elements().ToList();
            var aliases = resources
                .Where(element =>
                    (string?)element.Attribute(xamlNamespace + "Key") == fallbackKey)
                .ToList();
            if (resources.Count != 1)
                errors.Add($"{theme} resource count was {resources.Count}.");
            if (aliases.Count != 1)
            {
                errors.Add($"{theme} overlay alias count was {aliases.Count}.");
                continue;
            }

            if (theme is "Light" or "Dark" &&
                (aliases[0].Name.LocalName != "StaticResource" ||
                 (string?)aliases[0].Attribute("ResourceKey") !=
                    "SmokeFillColorDefaultBrush"))
            {
                errors.Add(
                    $"{theme} fallback must reference SmokeFillColorDefaultBrush.");
            }
            else if (theme == "HighContrast" &&
                (aliases[0].Name.LocalName != "SolidColorBrush" ||
                 (string?)aliases[0].Attribute("Color") !=
                    "{ThemeResource SystemColorWindowColor}" ||
                 (string?)aliases[0].Attribute("Opacity") != "0.6"))
            {
                errors.Add(
                    "HighContrast fallback must use SystemColorWindowColor at opacity 0.6.");
            }
        }

        return errors;
    }

    private static IEnumerable<string> SourceXamlFiles(string sourceDirectory) =>
        Directory.GetFiles(sourceDirectory, "*.xaml", SearchOption.AllDirectories)
            .Where(path =>
                !path.Split(
                        [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                        StringSplitOptions.RemoveEmptyEntries)
                    .Any(segment =>
                        segment.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                        segment.Equals("bin", StringComparison.OrdinalIgnoreCase)));

    private static string TertiaryIdentity(XElement element)
    {
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var name = (string?)element.Attribute(xamlNamespace + "Name");
        if (name is not null)
            return $"Name={name}";

        var glyph = (string?)element.Attribute("Glyph");
        if (glyph is not null)
            return $"Glyph={glyph}";

        var text = (string?)element.Attribute("Text");
        return $"Text={text}";
    }

    private static (int Width, int Height, byte[] Pixels) ReadRgbaPng(string path)
    {
        using var stream = File.OpenRead(path);
        var signature = new byte[8];
        stream.ReadExactly(signature);
        signature.AsSpan()
            .SequenceEqual(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a })
            .Should().BeTrue();

        var width = 0;
        var height = 0;
        using var compressed = new MemoryStream();
        Span<byte> lengthBytes = stackalloc byte[4];
        Span<byte> chunkType = stackalloc byte[4];
        while (true)
        {
            stream.ReadExactly(lengthBytes);
            stream.ReadExactly(chunkType);
            var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(lengthBytes));
            var data = new byte[length];
            stream.ReadExactly(data);
            stream.Position += 4;

            if (chunkType.SequenceEqual("IHDR"u8))
            {
                width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(0, 4)));
                height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4, 4)));
                data[8].Should().Be(8);
                data[9].Should().Be(6);
                data[12].Should().Be(0);
            }
            else if (chunkType.SequenceEqual("IDAT"u8))
            {
                compressed.Write(data);
            }
            else if (chunkType.SequenceEqual("IEND"u8))
            {
                break;
            }
        }

        var stride = checked(width * 4);
        var filtered = new byte[checked((stride + 1) * height)];
        compressed.Position = 0;
        using (var zlib = new ZLibStream(compressed, CompressionMode.Decompress))
            zlib.ReadExactly(filtered);

        var pixels = new byte[checked(stride * height)];
        for (var row = 0; row < height; row++)
        {
            var filter = filtered[row * (stride + 1)];
            var source = row * (stride + 1) + 1;
            var target = row * stride;
            for (var column = 0; column < stride; column++)
            {
                var left = column >= 4 ? pixels[target + column - 4] : (byte)0;
                var above = row > 0 ? pixels[target + column - stride] : (byte)0;
                var upperLeft = row > 0 && column >= 4
                    ? pixels[target + column - stride - 4]
                    : (byte)0;
                var predictor = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => above,
                    3 => (left + above) / 2,
                    4 => Paeth(left, above, upperLeft),
                    _ => throw new InvalidDataException($"Unsupported PNG filter {filter}.")
                };
                pixels[target + column] = (byte)(filtered[source + column] + predictor);
            }
        }

        return (width, height, pixels);
    }

    private static byte Paeth(byte left, byte above, byte upperLeft)
    {
        var estimate = left + above - upperLeft;
        var leftDistance = Math.Abs(estimate - left);
        var aboveDistance = Math.Abs(estimate - above);
        var upperLeftDistance = Math.Abs(estimate - upperLeft);
        if (leftDistance <= aboveDistance && leftDistance <= upperLeftDistance)
            return left;
        return aboveDistance <= upperLeftDistance ? above : upperLeft;
    }

    private static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(FindRepositoryRoot(), relativePath));

    private static XDocument LoadWinUiThemeXaml()
    {
        var project = XDocument.Parse(
            Read("src/MediaMatch.App/MediaMatch.App.csproj"));
        var version = project.Descendants("PackageReference")
            .Single(element =>
                (string?)element.Attribute("Include") == "Microsoft.WindowsAppSDK.WinUI")
            .Attribute("Version")!
            .Value;
        var packageRoot = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".nuget",
                "packages");
        var packageDirectory = Path.Combine(
            packageRoot,
            "microsoft.windowsappsdk.winui",
            version);
        var themePath = Directory.EnumerateFiles(
                packageDirectory,
                "generic.xaml",
                SearchOption.AllDirectories)
            .Single(path =>
                path.Replace('\\', '/')
                    .Contains(
                        "/lib/net6.0-windows10.0.17763.0/",
                        StringComparison.Ordinal));
        return XDocument.Load(themePath);
    }

    private static bool WinUiResourceResolvesInTheme(
        XDocument winUiTheme,
        string themeName,
        string resourceKey)
    {
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var themeNames = new HashSet<string>(
            ["Light", "Dark", "HighContrast"],
            StringComparer.Ordinal);

        return winUiTheme.Descendants()
            .Where(element =>
                (string?)element.Attribute(xamlNamespace + "Key") == resourceKey)
            .Any(element =>
            {
                var declaredTheme = element.Ancestors()
                    .Where(ancestor => ancestor.Name.LocalName == "ResourceDictionary")
                    .Select(ancestor =>
                        (string?)ancestor.Attribute(xamlNamespace + "Key"))
                    .FirstOrDefault(value =>
                        value is not null &&
                        themeNames.Contains(value));
                return declaredTheme is null ||
                    string.Equals(
                        declaredTheme,
                        themeName,
                        StringComparison.Ordinal);
            });
    }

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
