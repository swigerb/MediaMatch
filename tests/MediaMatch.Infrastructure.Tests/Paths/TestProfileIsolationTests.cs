using FluentAssertions;
using MediaMatch.Tests;

namespace MediaMatch.Infrastructure.Tests.Paths;

public sealed class TestProfileIsolationTests
{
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
