using FluentAssertions;
using MediaMatch.Core.Paths;

namespace MediaMatch.Infrastructure.Tests.Paths;

public sealed class MediaMatchPathsTests
{
    [Fact]
    public void Constructor_UnsetOverrides_UsesLocalApplicationDataDefaults()
    {
        var paths = new MediaMatchPaths(_ => null);
        var defaultSettingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MediaMatch");

        paths.SettingsDirectory.Should().Be(Path.GetFullPath(defaultSettingsDirectory));
        paths.LogDirectory.Should().Be(
            Path.GetFullPath(Path.Combine(defaultSettingsDirectory, "logs")));
    }

    [Fact]
    public void Constructor_AbsoluteOverrides_UsesConfiguredDirectories()
    {
        var settingsDirectory = Path.Combine(Path.GetTempPath(), "mediamatch-settings");
        var logDirectory = Path.Combine(Path.GetTempPath(), "mediamatch-logs");
        var paths = CreatePaths(settingsDirectory, logDirectory);

        paths.SettingsDirectory.Should().Be(Path.GetFullPath(settingsDirectory));
        paths.LogDirectory.Should().Be(Path.GetFullPath(logDirectory));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_EmptyOrWhitespaceSettingsOverride_PreservesCliFailure(string value)
    {
        Action act = () => CreatePaths(value, null);

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_EmptyOrWhitespaceLogOverride_PreservesCliFailure(string value)
    {
        Action act = () => CreatePaths(
            Path.Combine(Path.GetTempPath(), "mediamatch-settings"),
            value);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_RelativeOverrides_ResolveAgainstCurrentDirectory()
    {
        var paths = CreatePaths(
            "isolated-profile",
            Path.Combine("isolated-profile", "logs"));

        paths.SettingsDirectory.Should().Be(Path.GetFullPath("isolated-profile"));
        paths.LogDirectory.Should().Be(
            Path.GetFullPath(Path.Combine("isolated-profile", "logs")));
    }

    [Fact]
    public void DataPaths_StayUnderSettingsDirectory()
    {
        var paths = new MediaMatchPaths(
            Path.Combine(Path.GetTempPath(), "mediamatch-data"),
            Path.Combine(Path.GetTempPath(), "mediamatch-log"));

        paths.SettingsFilePath.Should().Be(
            Path.Combine(paths.SettingsDirectory, "settings.json"));
        paths.CacheDirectory.Should().Be(
            Path.Combine(paths.SettingsDirectory, "cache"));
        paths.IndexDirectory.Should().Be(
            Path.Combine(paths.SettingsDirectory, "index"));
        paths.CredentialFilePath.Should().Be(
            Path.Combine(paths.SettingsDirectory, "credentials.dat"));
        paths.UndoJournalPath.Should().Be(
            Path.Combine(paths.SettingsDirectory, "undo.json"));
        paths.ShellPresetsPath.Should().Be(
            Path.Combine(paths.SettingsDirectory, "shell-presets.json"));
        paths.EncryptionKeyPath.Should().Be(
            Path.Combine(paths.SettingsDirectory, ".encryption-key"));
    }

    private static MediaMatchPaths CreatePaths(
        string? settingsDirectory,
        string? logDirectory) =>
        new(name => name switch
        {
            MediaMatchPaths.SettingsDirectoryVariable => settingsDirectory,
            MediaMatchPaths.LogDirectoryVariable => logDirectory,
            _ => null
        });
}
