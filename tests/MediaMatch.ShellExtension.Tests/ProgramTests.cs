using System.Text.Json;
using FluentAssertions;
using MediaMatch.ShellExtension;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MediaMatch.ShellExtension.Tests;

public sealed class ProgramTests
{
    [Fact]
    public void BuildCliArguments_PreservesWeirdPathsAsArgumentBoundaries()
    {
        var paths = new[]
        {
            @"C:\Media Library\A ""Quoted"".mkv",
            @"D:\Trailing Backslash\"
        };

        var rename = Program.BuildCliArguments("rename", paths, dryRun: true);
        var match = Program.BuildCliArguments("match", paths, dryRun: false);

        rename.Should().Equal(
            "rename",
            "--path",
            paths[0],
            "--path",
            paths[1],
            "--dry-run");
        match.Should().Equal(
            "match",
            "--path",
            paths[0],
            "--path",
            paths[1]);
    }

    [Fact]
    public void BuildPresetArguments_UsesSupportedPatternOutputAndActionOptions()
    {
        var preset = new PresetDefinition
        {
            RenamePattern = "{n} \"{y}\"",
            OutputFolder = @"D:\TV Library\",
            PostActions = ["plex-refresh", "thumbnail"]
        };

        var arguments = Program.BuildPresetArguments(preset, [@"C:\Input\Show.mkv"]);

        arguments.Should().Equal(
            "rename",
            "--path",
            @"C:\Input\Show.mkv",
            "--pattern",
            "{n} \"{y}\"",
            "--output",
            @"D:\TV Library\",
            "--dry-run");
    }

    [Fact]
    public void BuildPresetArguments_InPlacePresetSelectsNamedPresetAndStaysDryRun()
    {
        var preset = new PresetDefinition
        {
            Name = "Simple In-Place",
            InPlace = true
        };

        Program.BuildPresetArguments(preset, [@"C:\Input\Movie.mkv"])
            .Should().Equal(
                "rename",
                "--path",
                @"C:\Input\Movie.mkv",
                "--preset",
                "Simple In-Place",
                "--dry-run");
    }

    [Fact]
    public void ResolveCliPath_UsesInstallRootInsteadOfDecoyWorkingDirectory()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch_shell_root_");
        var decoy = Directory.CreateTempSubdirectory("MediaMatch_shell_decoy_");
        try
        {
            var installed = Path.Combine(root.FullName, "custom-cli.exe");
            var wrong = Path.Combine(decoy.FullName, "custom-cli.exe");
            File.WriteAllText(installed, "installed");
            File.WriteAllText(wrong, "decoy");

            var resolved = Program.ResolveCliPath("custom-cli.exe", root.FullName);

            resolved.Should().Be(Path.GetFullPath(installed));
            resolved.Should().NotBe(Path.GetFullPath(wrong));
        }
        finally
        {
            root.Delete(recursive: true);
            decoy.Delete(recursive: true);
        }
    }

    [Fact]
    public void TryBuildOrganizeArguments_WithoutLibraryRoot_RejectsMutation()
    {
        var success = Program.TryBuildOrganizeArguments(
            new ShellSettings(),
            [@"C:\Input\Show.mkv"],
            out var arguments,
            out var error);

        success.Should().BeFalse();
        arguments.Should().BeEmpty();
        error.Should().Contain("configured LibraryRoot");
        error.Should().Contain("no files were modified");
    }

    [Fact]
    public void Run_OrganizeWithoutLibraryRoot_RejectsBeforeLaunchingCli()
    {
        var exitCode = Program.Run(
            ["organize", @"C:\Input\Show.mkv"],
            new ShellSettings { CliPath = "missing-cli.exe" });

        exitCode.Should().Be(1);
    }

    [Fact]
    public void TryBuildOrganizeArguments_UsesConfiguredRootAndDryRun()
    {
        var settings = new ShellSettings { LibraryRoot = @"D:\Media Library" };

        var success = Program.TryBuildOrganizeArguments(
            settings,
            [@"C:\Input\Show.mkv"],
            out var arguments,
            out var error);

        success.Should().BeTrue();
        error.Should().BeEmpty();
        arguments.Should().Equal(
            "rename",
            "--path",
            @"C:\Input\Show.mkv",
            "--output",
            Path.GetFullPath(settings.LibraryRoot),
            "--dry-run");
    }

    [Fact]
    public void TryBuildOrganizeArguments_InvalidLibraryRoot_RejectsMutation()
    {
        var success = Program.TryBuildOrganizeArguments(
            new ShellSettings { LibraryRoot = "\0invalid" },
            [@"C:\Input\Show.mkv"],
            out var arguments,
            out var error);

        success.Should().BeFalse();
        arguments.Should().BeEmpty();
        error.Should().Contain("LibraryRoot is invalid");
    }

    [Fact]
    public void TryBuildOrganizeArguments_RelativeLibraryRoot_RejectsMutation()
    {
        var success = Program.TryBuildOrganizeArguments(
            new ShellSettings { LibraryRoot = @"library\tv" },
            [@"C:\Input\Show.mkv"],
            out var arguments,
            out var error);

        success.Should().BeFalse();
        arguments.Should().BeEmpty();
        error.Should().Contain("absolute path");
    }

    [Fact]
    public void BuildPresetCommand_EscapesQuotesWithoutCreatingNewArguments()
    {
        var exe = @"C:\Program Files\MediaMatch\MediaMatch.ShellExtension.exe";
        var name = "TV \"Plex\" & --apply dangerous\\";

        var command = RegistryManager.BuildPresetCommand(exe, name);

        command.Should().Be(
            "\"C:\\Program Files\\MediaMatch\\MediaMatch.ShellExtension.exe\" " +
            "\"preset\" \"--name\" \"TV \\\"Plex\\\" & --apply dangerous\\\\\" \"%1\"");
    }

    [Fact]
    public void QuoteWindowsArgument_ControlCharactersAreRejected()
    {
        var action = () => RegistryManager.QuoteWindowsArgument("preset\r\nmalicious");

        action.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void LaunchCli_ReturnsFailureWhenProcessCannotStart()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.exe");

        Program.LaunchCli(missing, []).Should().Be(1);
    }

    [Theory]
    [InlineData("match")]
    [InlineData("rename")]
    [InlineData("organize")]
    [InlineData("preset")]
    public async Task GeneratedArguments_AreAcceptedByProductionCliInDryRunMode(string shellVerb)
    {
        using var fixture = new ShellProcessFixture();
        var source = Path.Combine(fixture.Root, "library with spaces", "Sample.Movie.2020.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllTextAsync(source, string.Empty);
        await File.WriteAllTextAsync(
            Path.ChangeExtension(source, ".nfo"),
            "<movie><title>Sample Movie</title><year>2020</year></movie>");

        IReadOnlyList<string> arguments = shellVerb switch
        {
            "match" => Program.BuildCliArguments("match", [source], dryRun: false),
            "rename" => Program.BuildCliArguments("rename", [source], dryRun: true),
            "organize" => BuildOrganizeArguments(source, fixture.Root),
            "preset" => Program.BuildPresetArguments(
                new PresetDefinition
                {
                    RenamePattern = "{n} ({y})",
                    OutputFolder = Path.Combine(fixture.Root, "preset output")
                },
                [source]),
            _ => throw new InvalidOperationException()
        };

        var productionArguments = new List<string> { fixture.CliAssemblyPath };
        productionArguments.AddRange(arguments);
        productionArguments.Add("--format");
        productionArguments.Add("json");

        var result = await fixture.RunAsync(productionArguments);

        result.ExitCode.Should().NotBe(2, $"the generated parser contract must be accepted: {result.StandardOutput}");
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("status").GetString()
            .Should().BeOneOf("success", "error", "partial");
    }

    [Fact]
    public async Task GeneratedArguments_MultiplePathsAndTrailingSeparatorReachProductionParser()
    {
        using var fixture = new ShellProcessFixture();
        var directory = Path.Combine(fixture.Root, "folder with spaces & symbols");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "Sample & Movie.mkv");
        await File.WriteAllTextAsync(file, string.Empty);
        var directoryWithTrailingSeparator = directory + Path.DirectorySeparatorChar;

        var shellArguments = Program.BuildCliArguments(
            "match",
            [file, directoryWithTrailingSeparator],
            dryRun: false);
        var productionArguments = new List<string> { fixture.CliAssemblyPath };
        productionArguments.AddRange(shellArguments);
        productionArguments.AddRange(["--format", "json"]);

        var result = await fixture.RunAsync(productionArguments);

        result.ExitCode.Should().Be(
            0,
            $"the production parser rejected generated argv: {result.StandardOutput}{result.StandardError}");
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("status").GetString().Should().Be("success");
        document.RootElement.GetProperty("items").GetArrayLength().Should().BeGreaterThan(0);
    }

    private static IReadOnlyList<string> BuildOrganizeArguments(string source, string root)
    {
        Program.TryBuildOrganizeArguments(
            new ShellSettings { LibraryRoot = root },
            [source],
            out var arguments,
            out var error).Should().BeTrue(error);
        return arguments;
    }

    [Fact]
    public async Task LaunchCli_UsesArgumentListForTrailingBackslashAndQuotes()
    {
        using var fixture = new ShellProcessFixture();
        var directory = Path.Combine(fixture.Root, "folder with spaces");
        Directory.CreateDirectory(directory);
        var inputWithTrailingSeparator = directory + Path.DirectorySeparatorChar;
        var arguments = new List<string>
        {
            fixture.CliAssemblyPath,
            "match",
            "--path",
            inputWithTrailingSeparator,
            "--format",
            "json"
        };
        fixture.ApplyEnvironmentIsolation();

        Program.LaunchCli("dotnet", arguments).Should().Be(0);
    }

    private sealed class ShellProcessFixture : IDisposable
    {
        private readonly string? _oldSettingsDirectory;
        private readonly string? _oldLogDirectory;

        public ShellProcessFixture()
        {
            Root = Directory.CreateTempSubdirectory("MediaMatch_shell_parser_").FullName;
            SettingsDirectory = Path.Combine(Root, "settings");
            LogDirectory = Path.Combine(Root, "logs");
            Directory.CreateDirectory(SettingsDirectory);
            Directory.CreateDirectory(LogDirectory);
            _oldSettingsDirectory = Environment.GetEnvironmentVariable("MEDIAMATCH_SETTINGS_DIR");
            _oldLogDirectory = Environment.GetEnvironmentVariable("MEDIAMATCH_LOG_DIR");
            CliAssemblyPath = Path.Combine(AppContext.BaseDirectory, "MediaMatch.CLI.dll");
            File.Exists(CliAssemblyPath).Should().BeTrue();
        }

        public string Root { get; }
        public string SettingsDirectory { get; }
        public string LogDirectory { get; }
        public string CliAssemblyPath { get; }

        public void ApplyEnvironmentIsolation()
        {
            Environment.SetEnvironmentVariable("MEDIAMATCH_SETTINGS_DIR", SettingsDirectory);
            Environment.SetEnvironmentVariable("MEDIAMATCH_LOG_DIR", LogDirectory);
        }

        public async Task<ShellProcessResult> RunAsync(IReadOnlyList<string> arguments)
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);
            startInfo.Environment["MEDIAMATCH_SETTINGS_DIR"] = SettingsDirectory;
            startInfo.Environment["MEDIAMATCH_LOG_DIR"] = LogDirectory;

            using var process = System.Diagnostics.Process.Start(startInfo)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return new ShellProcessResult(
                process.ExitCode,
                await stdout,
                await stderr);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("MEDIAMATCH_SETTINGS_DIR", _oldSettingsDirectory);
            Environment.SetEnvironmentVariable("MEDIAMATCH_LOG_DIR", _oldLogDirectory);
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed record ShellProcessResult(
        int ExitCode,
        string StandardOutput,
        string StandardError);
}
