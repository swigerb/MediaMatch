using FluentAssertions;
using MediaMatch.Tests;

namespace MediaMatch.Infrastructure.Tests.Paths;

public sealed class TestProfileIsolationTests
{
    [Fact]
    public void ResolveLinkTarget_SymlinkTarget_IsResolvedBeforeOverlapCheck()
    {
        var realProfile = Directory.CreateTempSubdirectory(
            "MediaMatch-real-profile-");
        var linkParent = Directory.CreateTempSubdirectory(
            "MediaMatch-link-parent-");
        var linkPath = Path.Combine(linkParent.FullName, "profile-link");
        try
        {
            Directory.CreateSymbolicLink(linkPath, realProfile.FullName);
            var resolved = TestProfileIsolation.ResolveLinkTarget(linkPath);

            resolved.Should().Be(
                TestProfileIsolation.ResolveLinkTarget(realProfile.FullName));
            Action act = () => TestProfileIsolation.ValidateConfiguredPath(
                TestProfileIsolation.SettingsDirectoryVariable,
                linkPath,
                realProfile.FullName);
            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*overlaps the real MediaMatch profile*");
        }
        finally
        {
            if (Directory.Exists(linkPath))
                Directory.Delete(linkPath);
            realProfile.Delete(recursive: true);
            linkParent.Delete(recursive: true);
        }
    }

    [Fact]
    public void ValidateCurrentEnvironment_AfterChangeToRealProfile_Throws()
    {
        var original = Environment.GetEnvironmentVariable(
            TestProfileIsolation.SettingsDirectoryVariable);
        var realProfile = TestProfileIsolation.GetRealProfileDirectories()[0];
        try
        {
            Environment.SetEnvironmentVariable(
                TestProfileIsolation.SettingsDirectoryVariable,
                realProfile);

            Action act = TestProfileIsolation.ValidateCurrentEnvironment;

            act.Should().Throw<InvalidOperationException>();
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                TestProfileIsolation.SettingsDirectoryVariable,
                original);
        }
    }

    [Fact]
    public void ModuleInitializer_CurrentPinnedEnvironment_PassesPerTestValidation()
    {
        Action act = TestProfileIsolation.ValidateCurrentEnvironment;

        act.Should().NotThrow();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/home/test/.config")]
    public void GetXdgProfileDirectory_DefaultAndOverride_RoutesExpectedPath(
        string? xdgConfig)
    {
        var expected = string.IsNullOrWhiteSpace(xdgConfig)
            ? Path.Combine("/home/test", ".config", "MediaMatch")
            : Path.Combine(xdgConfig, "MediaMatch");
        TestProfileIsolation.GetXdgProfileDirectory(
                "/home/test",
                xdgConfig)
            .Should().Be(expected);
    }

    [Fact]
    public void GetMacOsProfileDirectory_UsesLibraryApplicationSupport()
    {
        TestProfileIsolation.GetMacOsProfileDirectory("/Users/test")
            .Should().Be(
                Path.Combine(
                    "/Users/test",
                    "Library",
                    "Application Support",
                    "MediaMatch"));
    }

    [Fact]
    public void ModuleInitializer_SetsIsolatedMediaMatchTestProfile()
    {
        var settingsDirectory =
            Environment.GetEnvironmentVariable(TestProfileIsolation.SettingsDirectoryVariable);
        var logDirectory =
            Environment.GetEnvironmentVariable(TestProfileIsolation.LogDirectoryVariable);

        settingsDirectory.Should().NotBeNullOrWhiteSpace();
        logDirectory.Should().NotBeNullOrWhiteSpace();
        settingsDirectory.Should().Contain(
            "MediaMatch",
            Exactly.Once());
        logDirectory.Should().Contain(
            "MediaMatch",
            Exactly.Once());
        Path.GetFullPath(settingsDirectory!).Should().NotStartWith(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) +
            Path.DirectorySeparatorChar +
            "MediaMatch");
        Path.GetFullPath(logDirectory!).Should().NotStartWith(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) +
            Path.DirectorySeparatorChar +
            "MediaMatch");
    }

    [Theory]
    [InlineData("")]
    [InlineData("child")]
    public void ValidateConfiguredPath_EqualOrDescendantRealProfile_Throws(string suffix)
    {
        var realProfile = Path.Combine(Path.GetTempPath(), "MediaMatch", "real");
        var configured = string.IsNullOrEmpty(suffix)
            ? realProfile
            : Path.Combine(realProfile, suffix);

        Action act = () => TestProfileIsolation.ValidateConfiguredPath(
            TestProfileIsolation.SettingsDirectoryVariable,
            configured,
            realProfile);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*overlaps the real MediaMatch profile*");
    }

    [Fact]
    public void ValidateConfiguredPath_AncestorOfRealProfile_Throws()
    {
        var parent = Path.Combine(Path.GetTempPath(), "MediaMatch", "parent");
        var realProfile = Path.Combine(parent, "real");

        Action act = () => TestProfileIsolation.ValidateConfiguredPath(
            TestProfileIsolation.LogDirectoryVariable,
            parent,
            realProfile);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ValidateConfiguredPath_UnrelatedTempPath_IsAllowed()
    {
        var realProfile = Path.Combine(Path.GetTempPath(), "MediaMatch", "real");
        var configured = Path.Combine(Path.GetTempPath(), "MediaMatch-tests", "settings");

        Action act = () => TestProfileIsolation.ValidateConfiguredPath(
            TestProfileIsolation.SettingsDirectoryVariable,
            configured,
            realProfile);

        act.Should().NotThrow();
    }
}
