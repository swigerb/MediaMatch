using System.Xml.Linq;
using FluentAssertions;

namespace MediaMatch.App.Tests.Packaging;

public sealed class VelopackBrandingTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void ProjectMetadata_UsesFriendlyMediaMatchNameAndPreview6()
    {
        var project = XDocument.Load(
            Path.Combine(RepositoryRoot, "src", "MediaMatch.App", "MediaMatch.App.csproj"));
        var properties = project.Root!.Element("PropertyGroup")!;

        properties.Element("Version")!.Value.Should().Be("0.3.0-preview.6");
        properties.Element("AssemblyVersion")!.Value.Should().Be("0.3.0.6");
        properties.Element("FileVersion")!.Value.Should().Be("0.3.0.6");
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
