using System.Globalization;
using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class LocalImdbIndexAccessibilityTests
{
    [Fact]
    public void IncludeTvToggle_InsideSettingsCard_ReservesSeparateSpaceForLabelAndState()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Controls/LocalImdbIndexControl.xaml"));
        var toggle = document.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "LocalImdbIncludeTvToggle");

        toggle.Attribute("Header").Should().BeNull("the native header overlapped the switch state");
        ((string?)toggle.Attribute("AutomationProperties.Name")).Should().Be("Include TV series in local IMDb index");
        toggle.Parent!.Name.LocalName.Should().Be("StackPanel");
        ((string?)toggle.Parent.Attribute("Orientation") ?? "Vertical").Should().Be("Vertical");
        var label = toggle.ElementsBeforeSelf().Last();
        label.Name.LocalName.Should().Be("TextBlock");
        ((string?)label.Attribute("Text")).Should().Be("Include TV series");
        ((string?)label.Attribute("TextWrapping")).Should().Be("Wrap");
    }

    [Fact]
    public void LocalImdbIndexControl_LiveRegionsAndDisclaimerKeepAccessibleContracts()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Controls/LocalImdbIndexControl.xaml"));
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");

        foreach (var elementName in new[]
                 {
                     "LocalImdbIndexStatus",
                     "LocalImdbDownloadProgressText",
                     "LocalImdbIndexProgressText",
                     "LocalImdbIndexError"
                 })
        {
            var element = document.Descendants()
                .Single(candidate =>
                    (string?)candidate.Attribute(xamlNamespace + "Name") == elementName);

            ((string?)element.Attribute("AutomationProperties.LiveSetting"))
                .Should().NotBeNullOrWhiteSpace();
            var automationName = (string?)element.Attribute(
                "AutomationProperties.Name");
            if (automationName is not null)
            {
                automationName.Should().StartWith("{x:Bind",
                    "live regions may use dynamic bindings but not static automation names");
            }
        }

        var disclaimer = document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "LocalImdbDisclaimer");
        var disclaimerName = (string?)disclaimer.Attribute(
            "AutomationProperties.Name");
        var disclaimerText = (string?)disclaimer.Attribute("Text");

        if (disclaimerName is not null)
        {
            disclaimerName.Should().Be(disclaimerText,
                "a disclaimer automation name must not differ from its visible text");
        }

        var codeBehind = Read(
            "src/MediaMatch.App/Controls/LocalImdbIndexControl.xaml.cs");
        codeBehind.Should().Contain("LiveRegionAnnouncer.Raise");
        Read("src/MediaMatch.App/Services/LiveRegionAnnouncer.cs")
            .Should().Contain("AutomationEvents.LiveRegionChanged");

        foreach (var elementName in new[]
                 {
                     "LocalImdbIndexStatus",
                     "LocalImdbDownloadProgressText",
                     "LocalImdbIndexProgressText"
                 })
        {
            codeBehind.Should().Contain(elementName);
        }
        codeBehind.Should().NotContain(
            "LiveRegionAnnouncer.Raise(LocalImdbIndexError,",
            "the error InfoBar owns its native notification");
    }

    [Fact]
    public void LocalImdbIndexProgress_DownloadAndIndexUseSeparateExactBars()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Controls/LocalImdbIndexControl.xaml"));
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        XElement ById(string automationId) => document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == automationId);

        var download = ById("LocalImdbDownloadProgress");
        var index = ById("LocalImdbIndexProgress");
        download.Name.LocalName.Should().Be("AccessibleProgressBar");
        index.Name.LocalName.Should().Be("AccessibleProgressBar");
        ((string?)download.Attribute("Value")).Should().Be(
            "{x:Bind ViewModel.DownloadBarValue, Mode=OneWay}",
            "the download range value must stay exact as bytes arrive");
        ((string?)download.Attribute("IsIndeterminate")).Should().Be(
            "{x:Bind ViewModel.IsDownloadIndeterminate, Mode=OneWay}");
        ((string?)index.Attribute("IsIndeterminate")).Should().Be(
            "{x:Bind ViewModel.IsIndexIndeterminate, Mode=OneWay}",
            "indexing has its own bar so it never flips the download bar's state");
        ((string?)download.Attribute("AutomationProperties.Name")).Should().Be(
            "IMDb dataset download progress");
        ((string?)index.Attribute("AutomationProperties.Name")).Should().Be(
            "IMDb title index progress");
        foreach (var textName in new[] { "LocalImdbDownloadProgressText", "LocalImdbIndexProgressText" })
        {
            document.Descendants()
                .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == textName)
                .Attribute("AutomationProperties.Name").Should().BeNull(
                    "the live-region Name must not freeze at an announcement milestone");
        }
        Read("src/MediaMatch.App/Controls/LocalImdbIndexControl.xaml.cs")
            .Should().NotContain(
                "AutomationProperties.SetName(",
                "manual Name updates would lag the exact ProgressBar range value");
    }

    [Fact]
    public void LocalImdbIndexActions_WrapInsteadOfClippingAtMinimumWidth()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Controls/LocalImdbIndexControl.xaml"));
        var actionRows = new[] { "LocalImdbDownloadButton", "LocalImdbCancelButton", "LocalImdbRemoveButton" }
            .Select(automationId => document.Descendants()
                .Single(element =>
                    (string?)element.Attribute("AutomationProperties.AutomationId") == automationId)
                .Parent!)
            .Distinct()
            .ToList();

        // Native validation clipped "Remove Index" at 520 DIP while Cancel was visible.
        actionRows.Should().ContainSingle()
            .Which.Name.LocalName.Should().Be("WrappingPanel");
        var panel = Read("src/MediaMatch.App/Controls/WrappingPanel.cs");
        panel.Should()
            .Contain("if (x > 0 && x + size.Width > availableWidth)")
            .And.Contain("if (child.Visibility == Visibility.Collapsed)");
    }

    [Fact]
    public void LongLocalizedActions_WrapInTheCardAndInDialogs()
    {
        var document = XDocument.Parse(Read("src/MediaMatch.App/Controls/LocalImdbIndexControl.xaml"));
        document.Descendants().Where(element => element.Name.LocalName == "Button")
            .Should().HaveCount(5)
            .And.OnlyContain(button =>
                (string?)button.Attribute("ContentTemplate") == "{StaticResource WrappingButtonContentTemplate}");
        Read("src/MediaMatch.App/App.xaml").Should()
            .Contain("<DataTemplate x:Key=\"WrappingButtonContentTemplate\">");
        Read("src/MediaMatch.App/Services/DialogService.cs").Should()
            .Contain("dialog.Opened += WrapActions;")
            .And.Contain("\"PrimaryButton\" or \"SecondaryButton\" or \"CloseButton\"");
    }

    [Fact]
    public void LocalImdbIndexCancel_HandsFocusToDownloadBeforeItCollapses()
    {
        var document = XDocument.Parse(
            Read("src/MediaMatch.App/Controls/LocalImdbIndexControl.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Button(string automationId) => document.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == automationId);
        ((string?)Button("LocalImdbDownloadButton").Attribute(x + "Name")).Should().Be("LocalImdbDownloadButton");
        var cancel = Button("LocalImdbCancelButton");
        ((string?)cancel.Attribute(x + "Name")).Should().Be("LocalImdbCancelButton");
        // Bindings would collapse and disable the focused Cancel before Download re-enables, so focus
        // fell through to the TMDB API key box and scrolled the Settings page in native validation.
        ((string?)cancel.Attribute("Visibility")).Should().Be("Collapsed");
        cancel.Attribute("IsEnabled").Should().BeNull();

        var code = Read("src/MediaMatch.App/Controls/LocalImdbIndexControl.xaml.cs")
            .ReplaceLineEndings("\n");
        code.Should()
            .Contain("LocalImdbDownloadButton.IsEnabledChanged += (_, _) => ReturnFocusFromCancel();")
            .And.Contain("if (e.PropertyName == nameof(LocalImdbIndexViewModel.IsBusy))\n            UpdateCancelButton();")
            .And.Contain("_cancelFocusToReturn = LocalImdbCancelButton.FocusState;")
            // Busy start: the confirming button hands focus to Cancel before its command disables it.
            .And.Contain("var invokerFocus = LocalImdbDownloadButton.FocusState != FocusState.Unfocused\n                ? LocalImdbDownloadButton.FocusState\n                : LocalImdbRemoveButton.FocusState;")
            .And.Contain("if (LocalImdbCancelButton.FocusState != FocusState.Unfocused)\n                return;")
            .And.Contain("LocalImdbCancelButton.Focus(FocusState.Programmatic);");
        ((string?)Button("LocalImdbRemoveButton").Attribute(x + "Name")).Should().Be("LocalImdbRemoveButton");
        var returnFocus = code[code.IndexOf("private void ReturnFocusFromCancel()", StringComparison.Ordinal)..];
        returnFocus.Should().Contain("!LocalImdbDownloadButton.IsEnabled");
        returnFocus.IndexOf("LocalImdbDownloadButton.Focus(focusState);", StringComparison.Ordinal).Should()
            .BePositive()
            .And.BeLessThan(returnFocus.IndexOf(
                "LocalImdbCancelButton.Visibility = Visibility.Collapsed;",
                StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("BusyIMDb title index progress", "IMDb title index progress", "Busy, IMDb title index progress")]
    [InlineData("Busy IMDb title index progress", "IMDb title index progress", "Busy, IMDb title index progress")]
    [InlineData("Beschäftigt:Fortschritt", "Fortschritt", "Beschäftigt: Fortschritt")]
    [InlineData("IMDb title index progress", "IMDb title index progress", "IMDb title index progress")]
    [InlineData("Busy", "", "Busy")]
    [InlineData("Other name", "IMDb title index progress", "Other name")]
    public void ProgressBarAccessibleName_SeparatesTheWinUiStatePrefix(
        string peerName,
        string authoredName,
        string expected) =>
        ProgressBarAccessibleName.Separate(peerName, authoredName).Should().Be(expected);

    [Fact]
    public void AppXaml_LiveRegionsDoNotUseStaticNames()
    {
        var repositoryRoot = FindRepositoryRoot();
        var appDirectory = Path.Combine(repositoryRoot, "src", "MediaMatch.App");

        var violations = new List<string>();
        var xamlFiles = Directory.EnumerateFiles(
                appDirectory,
                "*.xaml",
                SearchOption.AllDirectories)
            .Where(file =>
            {
                var relativePath = Path.GetRelativePath(repositoryRoot, file);
                var segments = relativePath.Split(
                    [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                    StringSplitOptions.RemoveEmptyEntries);
                return !segments.Any(segment =>
                    segment.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    segment.Equals("bin", StringComparison.OrdinalIgnoreCase));
            })
            .ToList();

        xamlFiles.Should().NotBeEmpty(
            "the scan must find source XAML files");
        var generatedFiles = xamlFiles
            .Where(file =>
                Path.GetRelativePath(repositoryRoot, file)
                    .Split(
                        [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                        StringSplitOptions.RemoveEmptyEntries)
                    .Any(segment =>
                        segment.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                        segment.Equals("bin", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        generatedFiles.Should().BeEmpty(
            "generated obj and bin XAML copies must not be scanned");

        foreach (var file in xamlFiles)
        {
            var document = XDocument.Parse(File.ReadAllText(file));
            var xamlNamespace = XNamespace.Get(
                "http://schemas.microsoft.com/winfx/2006/xaml");

            foreach (var element in document.Descendants())
            {
                var liveSetting = (string?)element.Attribute(
                    "AutomationProperties.LiveSetting");
                var staticName = (string?)element.Attribute(
                    "AutomationProperties.Name");

                if (string.IsNullOrWhiteSpace(liveSetting) ||
                    string.IsNullOrWhiteSpace(staticName) ||
                    staticName.StartsWith("{x:Bind", StringComparison.Ordinal) ||
                    staticName.StartsWith("{Binding", StringComparison.Ordinal))
                {
                    continue;
                }

                var relativePath = Path.GetRelativePath(repositoryRoot, file)
                    .Replace('\\', '/');
                var xName = (string?)element.Attribute(xamlNamespace + "Name");
                var automationId = (string?)element.Attribute(
                    "AutomationProperties.AutomationId");

                string identity;
                if (!string.IsNullOrWhiteSpace(xName))
                {
                    identity = $"Name={xName}";
                }
                else if (!string.IsNullOrWhiteSpace(automationId))
                {
                    identity = $"AutomationId={automationId}";
                }
                else
                {
                    identity = $"Type={element.Name.LocalName}";
                }

                violations.Add(
                    $"{relativePath}|{identity}|StaticName={staticName}");
            }
        }

        violations.Should().BeEmpty(
            "live regions must not use static AutomationProperties.Name values");
    }

    [Fact]
    public void Decide_StatusDownloadIndexAndError_RoutesLiveRegions()
    {
        var policy = new LocalImdbIndexAnnouncementPolicy();

        policy.Decide(nameof(LocalImdbIndexViewModel.StatusText), null, "", "", "")
            .Should().Be(LocalImdbIndexLiveRegion.Status);
        policy.Decide(nameof(LocalImdbIndexViewModel.DownloadText), 0, "Preparing index download...", "Waiting", "")
            .Should().Be(LocalImdbIndexLiveRegion.Download);
        policy.Decide(nameof(LocalImdbIndexViewModel.IndexText), 0, "Preparing index download...", "Waiting", "")
            .Should().Be(LocalImdbIndexLiveRegion.None, "waiting is visual only");
        policy.Decide(nameof(LocalImdbIndexViewModel.IndexText), 5, "Downloading...", "Indexing", "")
            .Should().Be(LocalImdbIndexLiveRegion.Index);
        policy.Decide(nameof(LocalImdbIndexViewModel.ErrorText), 5, "Downloading...", "Indexing", "Download failed")
            .Should().Be(LocalImdbIndexLiveRegion.Error);
        policy.Decide(nameof(LocalImdbIndexViewModel.DownloadPercent), 5, "Downloading...", "Indexing", "")
            .Should().Be(LocalImdbIndexLiveRegion.None);
    }

    [Fact]
    public void Decide_InterleavedDownloadAndIndexing_AnnouncesMilestonesAndStagesOnly()
    {
        var policy = new LocalImdbIndexAnnouncementPolicy();
        var announcements = new List<(LocalImdbIndexLiveRegion Region, string Key)>();

        Observe(nameof(LocalImdbIndexViewModel.DownloadText), 0, "Waiting");
        Observe(nameof(LocalImdbIndexViewModel.IndexText), 0, "Waiting");
        for (var step = 1; step <= 2_000; step++)
        {
            var percent = step / 20d;
            Observe(nameof(LocalImdbIndexViewModel.DownloadText), percent, "Indexing");
            Observe(nameof(LocalImdbIndexViewModel.IndexText), percent, "Indexing");
        }
        Observe(nameof(LocalImdbIndexViewModel.IndexText), 100, "Rebuilding");
        Observe(nameof(LocalImdbIndexViewModel.IndexText), 100, "Finalizing");

        announcements.Where(item => item.Region == LocalImdbIndexLiveRegion.Download)
            .Select(item => item.Key)
            .Should().Equal("0", "10", "20", "30", "40", "50", "60", "70", "80", "90", "100");
        announcements.Where(item => item.Region == LocalImdbIndexLiveRegion.Index)
            .Select(item => item.Key)
            .Should().Equal("Indexing", "Rebuilding", "Finalizing");
        announcements.Should().HaveCount(14, "4,000 streamed updates must not flood the screen reader");

        void Observe(string property, double percent, string stage)
        {
            var region = policy.Decide(property, percent, $"Downloading... {percent}", stage, string.Empty);
            if (region != LocalImdbIndexLiveRegion.None)
            {
                announcements.Add((region, region == LocalImdbIndexLiveRegion.Download
                    ? ((int)percent / 10 * 10).ToString(CultureInfo.InvariantCulture)
                    : stage));
            }
        }
    }

    [Fact]
    public void Decide_DownloadThrottlesNumericValuesUnderGermanCulture()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var policy = new LocalImdbIndexAnnouncementPolicy();

            DecideDownload(policy, 9.99).Should().Be(LocalImdbIndexLiveRegion.Download);
            DecideDownload(policy, 9.999).Should().Be(LocalImdbIndexLiveRegion.None);
            DecideDownload(policy, 10).Should().Be(LocalImdbIndexLiveRegion.Download);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void Decide_AfterProgressClears_ReannouncesNewOperation()
    {
        var policy = new LocalImdbIndexAnnouncementPolicy();

        DecideDownload(policy, 20).Should().Be(LocalImdbIndexLiveRegion.Download);
        policy.Decide(nameof(LocalImdbIndexViewModel.IndexText), 20, "x", "Indexing", "")
            .Should().Be(LocalImdbIndexLiveRegion.Index);
        policy.Decide(nameof(LocalImdbIndexViewModel.DownloadText), null, "", "", "")
            .Should().Be(LocalImdbIndexLiveRegion.None);
        policy.Decide(nameof(LocalImdbIndexViewModel.IndexText), null, "", "", "")
            .Should().Be(LocalImdbIndexLiveRegion.None);
        DecideDownload(policy, 20).Should().Be(LocalImdbIndexLiveRegion.Download);
        policy.Decide(nameof(LocalImdbIndexViewModel.IndexText), 20, "x", "Indexing", "")
            .Should().Be(LocalImdbIndexLiveRegion.Index);
    }

    [Fact]
    public void Decide_Error_ReannouncesSameMessageAfterClear()
    {
        var policy = new LocalImdbIndexAnnouncementPolicy();

        DecideError(policy, "Download failed").Should()
            .Be(LocalImdbIndexLiveRegion.Error);
        DecideError(policy, "Download failed").Should()
            .Be(LocalImdbIndexLiveRegion.None);
        DecideError(policy, string.Empty).Should()
            .Be(LocalImdbIndexLiveRegion.None);
        DecideError(policy, "Download failed").Should()
            .Be(LocalImdbIndexLiveRegion.Error);
    }

    private static LocalImdbIndexLiveRegion DecideDownload(
        LocalImdbIndexAnnouncementPolicy policy,
        double percent) =>
        policy.Decide(
            nameof(LocalImdbIndexViewModel.DownloadText),
            percent,
            $"Downloading... {percent} MB",
            "Indexing",
            string.Empty);

    private static LocalImdbIndexLiveRegion DecideError(
        LocalImdbIndexAnnouncementPolicy policy,
        string error) =>
        policy.Decide(
            nameof(LocalImdbIndexViewModel.ErrorText),
            null,
            string.Empty,
            string.Empty,
            error);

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
                {
                    return directory.FullName;
                }
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate the MediaMatch repository root.");
    }
}
