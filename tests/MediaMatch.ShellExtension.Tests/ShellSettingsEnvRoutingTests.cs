using FluentAssertions;
using MediaMatch.Core.Paths;
using MediaMatch.ShellExtension;

namespace MediaMatch.ShellExtension.Tests;

[Collection("Global diagnostics")]
public sealed class ShellSettingsEnvRoutingTests
{
    [Fact]
    public void Load_RoutesShellPresetsToMediaMatchSettingsOverride()
    {
        var sentinel = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch-Shell-sentinel",
            "settings");
        Directory.CreateDirectory(sentinel);
        var settingsPath = Path.Combine(sentinel, "shell-presets.json");
        var original = Environment.GetEnvironmentVariable(
            MediaMatchPaths.SettingsDirectoryVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                MediaMatchPaths.SettingsDirectoryVariable,
                sentinel);
            File.WriteAllText(
                settingsPath,
                """{"CliPath":"sentinel-cli.exe","LibraryRoot":"D:\\Media Library"}""");

            var settings = ShellSettings.Load();

            settings.CliPath.Should().Be("sentinel-cli.exe");
            settings.LibraryRoot.Should().Be(@"D:\Media Library");
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                MediaMatchPaths.SettingsDirectoryVariable,
                original);
            if (Directory.Exists(sentinel))
                Directory.Delete(sentinel, recursive: true);
        }
    }

}

[CollectionDefinition("Global diagnostics", DisableParallelization = true)]
public sealed class GlobalDiagnosticsCollection;
