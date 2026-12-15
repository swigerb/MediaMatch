using System.Xml.Linq;
using FluentAssertions;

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
        codeBehind.Should().Contain("AutomationEvents.LiveRegionChanged");

        foreach (var elementName in new[]
                 {
                     "LocalImdbIndexStatus",
                     "LocalImdbIndexProgressText",
                     "LocalImdbIndexError"
                 })
        {
            codeBehind.Should().Contain(elementName);
        }
    }

    [Fact]
    public void AppXaml_LiveRegionsWithStaticNamesHaveNoNewViolations()
    {
        var repositoryRoot = FindRepositoryRoot();
        var appDirectory = Path.Combine(repositoryRoot, "src", "MediaMatch.App");

        // Pre-existing live-region/static-name violations are tracked for #118.
        // Keep this allow-list exact; new elements or new files must fail.
        var allowList = new HashSet<string>(StringComparer.Ordinal)
        {
            "src/MediaMatch.App/Controls/CommandConsolePane.xaml|AutomationId=CommandConsoleLiveRegion|StaticName=Command console announcements",
            "src/MediaMatch.App/Controls/SubtitlePanel.xaml|Type=InfoBar|StaticName=Subtitle download status",
            "src/MediaMatch.App/Dialogs/LogViewerDialog.xaml|Name=ExportStatusText|StaticName=Diagnostics export status",
            "src/MediaMatch.App/Dialogs/MatchSelectionDialog.xaml|AutomationId=ProviderIdValidation|StaticName=Provider ID validation error",
            "src/MediaMatch.App/Pages/HistoryPage.xaml|Type=Grid|StaticName=Status bar",
            "src/MediaMatch.App/Pages/HomePage.xaml|Name=NotificationBar|StaticName=Notification",
            "src/MediaMatch.App/Pages/HomePage.xaml|Type=StackPanel|StaticName=Batch progress",
            "src/MediaMatch.App/Pages/HomePage.xaml|Name=CompletedBatchActionStrip|StaticName=Completed batch actions",
            "src/MediaMatch.App/Pages/HomePage.xaml|Name=StatusBarGrid|StaticName=Status bar",
            "src/MediaMatch.App/Pages/SettingsPage.xaml|Name=SettingsNotification|StaticName=Settings notification",
            "src/MediaMatch.App/Pages/SettingsPage.xaml|AutomationId=SettingsRenamePreview|StaticName=Rename destination preview"
        };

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

                var key = $"{relativePath}|{identity}|StaticName={staticName}";
                if (!allowList.Contains(key))
                {
                    violations.Add(key);
                }
            }
        }

        violations.Should().BeEmpty(
            "live regions must not use static AutomationProperties.Name values");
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
                {
                    return directory.FullName;
                }
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate the MediaMatch repository root.");
    }
}
