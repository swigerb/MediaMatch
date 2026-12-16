using System.Globalization;
using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class LocalImdbIndexAccessibilityTests
{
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
    public void Decide_StatusProgressAndError_RoutesLiveRegions()
    {
        var policy = new LocalImdbIndexAnnouncementPolicy();

        policy.Decide(
                nameof(LocalImdbIndexViewModel.StatusText),
                string.Empty,
                null,
                string.Empty,
                string.Empty)
            .Should().Be(LocalImdbIndexLiveRegion.Status);
        policy.Decide(
                nameof(LocalImdbIndexViewModel.ProgressText),
                "Preparing",
                null,
                "Preparing index download...",
                string.Empty)
            .Should().Be(LocalImdbIndexLiveRegion.Progress);
        policy.Decide(
                nameof(LocalImdbIndexViewModel.ErrorText),
                "Preparing",
                null,
                "Preparing index download...",
                "Download failed")
            .Should().Be(LocalImdbIndexLiveRegion.Error);
    }

    [Fact]
    public void Decide_Progress_ThrottlesNumericValuesUnderGermanCulture()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture =
                CultureInfo.GetCultureInfo("de-DE");
            var policy = new LocalImdbIndexAnnouncementPolicy();

            policy.Decide(
                    nameof(LocalImdbIndexViewModel.ProgressText),
                    "Downloading",
                    9.99,
                    "Downloading... 1.000,0 / 10.000,0 MB",
                    string.Empty)
                .Should().Be(LocalImdbIndexLiveRegion.Progress);
            policy.Decide(
                    nameof(LocalImdbIndexViewModel.ProgressText),
                    "Downloading",
                    9.999,
                    "Downloading... 1.001,0 / 10.000,0 MB",
                    string.Empty)
                .Should().Be(LocalImdbIndexLiveRegion.None);
            policy.Decide(
                    nameof(LocalImdbIndexViewModel.ProgressText),
                    "Downloading",
                    10,
                    "Downloading... 1.100,0 / 11.000,0 MB",
                    string.Empty)
                .Should().Be(LocalImdbIndexLiveRegion.Progress);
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

        DecideProgress(policy, 20).Should()
            .Be(LocalImdbIndexLiveRegion.Progress);
        policy.Decide(
                nameof(LocalImdbIndexViewModel.ProgressText),
                string.Empty,
                null,
                string.Empty,
                string.Empty)
            .Should().Be(LocalImdbIndexLiveRegion.None);
        DecideProgress(policy, 20).Should()
            .Be(LocalImdbIndexLiveRegion.Progress);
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

    private static LocalImdbIndexLiveRegion DecideProgress(
        LocalImdbIndexAnnouncementPolicy policy,
        double percent) =>
        policy.Decide(
            nameof(LocalImdbIndexViewModel.ProgressText),
            "Downloading",
            percent,
            $"Downloading... {percent} MB",
            string.Empty);

    private static LocalImdbIndexLiveRegion DecideError(
        LocalImdbIndexAnnouncementPolicy policy,
        string error) =>
        policy.Decide(
            nameof(LocalImdbIndexViewModel.ErrorText),
            string.Empty,
            null,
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
