using System.Xml.Linq;
using FluentAssertions;

namespace MediaMatch.App.Tests.Packaging;

public sealed class VelopackBrandingTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void ProjectMetadata_UsesSharedStableVersionAndFriendlyMediaMatchName()
    {
        var buildProperties = XDocument.Load(
            Path.Combine(RepositoryRoot, "Directory.Build.props"));
        var versionProperties = buildProperties.Root!.Element("PropertyGroup")!;
        var project = XDocument.Load(
            Path.Combine(RepositoryRoot, "src", "MediaMatch.App", "MediaMatch.App.csproj"));
        var properties = project.Root!.Element("PropertyGroup")!;

        var version = versionProperties.Element("Version")!.Value;
        version.Should().MatchRegex(@"^[1-9]\d*\.(0|[1-9]\d*)\.(0|[1-9]\d*)$");
        versionProperties.Element("AssemblyVersion")!.Value.Should().Be($"{version}.0");
        versionProperties.Element("FileVersion")!.Value.Should().Be($"{version}.0");
        var manifest = XDocument.Load(
            Path.Combine(RepositoryRoot, "src", "MediaMatch.App", "Package.appxmanifest"));
        manifest.Root!.Element(manifest.Root.Name.Namespace + "Identity")!
            .Attribute("Version")!.Value.Should().Be($"{version}.0");
        var executableManifest = XDocument.Load(
            Path.Combine(RepositoryRoot, "src", "MediaMatch.App", "app.manifest"));
        executableManifest.Root!.Element(executableManifest.Root.Name.Namespace + "assemblyIdentity")!
            .Attribute("version")!.Value.Should().Be($"{version}.0");
        properties.Element("Version").Should().BeNull();
        properties.Element("AssemblyVersion").Should().BeNull();
        properties.Element("FileVersion").Should().BeNull();
        properties.Element("AssemblyTitle")!.Value.Should().Be("Media Match");
        properties.Element("Product")!.Value.Should().Be("Media Match");
        properties.Element("ApplicationIcon")!.Value.Should().Be(@"Assets\AppIcon.ico");

        foreach (var asset in new[] { @"Assets\AppIcon.ico", @"Assets\StoreLogo.png" })
        {
            project
                .Descendants("Content")
                .Single(element => (string?)element.Attribute("Include") == asset)
                .Attribute("CopyToPublishDirectory")!.Value
                .Should().Be("PreserveNewest");
        }
    }

    [Fact]
    public void PackScript_PreservesPerUserSetupWithoutMsiOnlyWizardArguments()
    {
        var script = File.ReadAllText(
            Path.Combine(RepositoryRoot, "scripts", "release", "pack-windows.ps1"));

        script.Should().Contain("'MediaMatch.Desktop'");
        script.Should().Contain("'Media Match'");
        script.Should().Contain("'--splashImage'");
        script.Should().Contain("'--packTitle'");
        script.Should().Contain("'--splashProgressColor'");
        script.Should().NotContain("'--msi'");
        script.Should().NotContain("'--instWelcome'");
        script.Should().NotContain("'--instLicense'");
        script.Should().NotContain("'--instReadme'");
        script.Should().NotContain("'--instConclusion'");
        script.Should().Contain(@"site\assets\media-match-logo.jpg");
        script.Should().Contain("'Assets\\StoreLogo.png' = Join-Path");
        script.Should().Contain("Directory.Build.props");
        script.Should().Contain("docs\\releases\\windows-$projectVersion.md");
        script.Should().NotContain("windows-0.3.0-preview.7.md");

        var storeScript = File.ReadAllText(
            Path.Combine(RepositoryRoot, "scripts", "release", "pack-store.ps1"));
        storeScript.Should().Contain("Directory.Build.props");
        storeScript.Should().Contain("$projectNumericPrefix");
    }

    [Fact]
    public void ImdbData_IsIgnoredAndRejectedFromWindowsPackages()
    {
        var gitignore = File.ReadAllText(
            Path.Combine(RepositoryRoot, ".gitignore"));
        var script = File.ReadAllText(
            Path.Combine(RepositoryRoot, "scripts", "release", "pack-windows.ps1"));
        gitignore.Should().Contain("*.tsv.gz").And.Contain("imdb.db");
        script.Should().Contain("Assert-NoForbiddenImdbData");
        script.Should().Contain("$_.Name -like '*.tsv.gz'");
        script.Should().Contain("$_.Name -eq 'imdb.db'");
        script.Should().Contain("$fileName -like 'imdb.db.*'");

        var excludedRoots = new[] { ".git", "bin", "obj", "artifacts" };
        var forbiddenFiles = Directory
            .EnumerateFiles(RepositoryRoot, "*", SearchOption.AllDirectories)
            .Where(path =>
                excludedRoots.All(root =>
                    !path.Contains(
                        $"{Path.DirectorySeparatorChar}{root}{Path.DirectorySeparatorChar}",
                        StringComparison.OrdinalIgnoreCase)))
            .Where(path =>
                path.EndsWith(".tsv.gz", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path).Equals("imdb.db", StringComparison.OrdinalIgnoreCase));
        forbiddenFiles.Should().BeEmpty(
            "IMDb data must never be redistributed with MediaMatch");
    }

    [Fact]
    public void LocalImdbSettingsCard_ExposesAccessibleOptInControls()
    {
        var xaml = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "src",
            "MediaMatch.App",
            "Controls",
            "LocalImdbIndexControl.xaml"));
        var controlCode = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "src",
            "MediaMatch.App",
            "Controls",
            "LocalImdbIndexControl.xaml.cs"));

        foreach (var automationId in new[]
        {
            "LocalImdbIndexCard",
            "LocalImdbIndexStatus",
            "LocalImdbIncludeTvToggle",
            "LocalImdbDownloadButton",
            "LocalImdbCancelButton",
            "LocalImdbRemoveButton",
            "LocalImdbIndexProgress",
            "LocalImdbDisclaimer"
        })
        {
            xaml.Should().Contain(automationId);
        }
        controlCode.Should().Contain("DefaultButton = ContentDialogButton.Primary");
        controlCode.Should().Contain("LocalImdbIndexTerms.Notice");
    }

    [Fact]
    public void UserVisibleManifestNames_UseMediaMatchWithSpace()
    {
        var manifest = XDocument.Load(
            Path.Combine(RepositoryRoot, "src", "MediaMatch.App", "Package.appxmanifest"));
        var displayNames = manifest
            .Descendants()
            .Where(element => element.Name.LocalName == "DisplayName")
            .Select(element => element.Value);

        displayNames.Should().Contain("Media Match").And.NotContain("MediaMatch");
    }

    [Fact]
    public void SetupBrandingAssets_Exist()
    {
        var files = new[]
        {
            Path.Combine(RepositoryRoot, "src", "MediaMatch.App", "Assets", "AppIcon.ico"),
            Path.Combine(RepositoryRoot, "src", "MediaMatch.App", "Assets", "MediaMatch_Logo.png"),
            Path.Combine(RepositoryRoot, "site", "assets", "media-match-logo.jpg"),
            Path.Combine(RepositoryRoot, "site", "assets", "media-match-mark.png")
        };

        files.All(File.Exists).Should().BeTrue();
    }

    [Fact]
    public void ApplicationIcon_IsMultiResolutionMediaMatchIcon()
    {
        var icon = File.ReadAllBytes(
            Path.Combine(RepositoryRoot, "src", "MediaMatch.App", "Assets", "AppIcon.ico"));

        BitConverter.ToUInt16(icon, 0).Should().Be(0);
        BitConverter.ToUInt16(icon, 2).Should().Be(1);
        BitConverter.ToUInt16(icon, 4).Should().BeGreaterThanOrEqualTo(6);
        icon[6].Should().Be(16);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")) &&
                Directory.Exists(Path.Combine(directory.FullName, "scripts", "release")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the MediaMatch repository root.");
    }
}
