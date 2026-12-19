using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.CLI.Commands;
using MediaMatch.Core.Configuration;

namespace MediaMatch.CLI.Tests.Commands;

public sealed class R3ProductionWiringTests
{
    [Fact]
    public async Task MatchJson_NamedPresetFiltersAndPrunesRelativeDirectories()
    {
        using var fixture = new CliProcessFixture();
        var root = Path.Combine(fixture.Root, "Samples", "Library");
        var show = Directory.CreateDirectory(Path.Combine(root, "Show"));
        var samples = Directory.CreateDirectory(Path.Combine(show.FullName, "Samples"));
        var included = Path.Combine(show.FullName, "Movie.2020.mkv");
        await File.WriteAllTextAsync(included, string.Empty);
        await File.WriteAllTextAsync(
            Path.Combine(show.FullName, "Clip.2020.mp4"),
            string.Empty);
        await File.WriteAllTextAsync(
            Path.Combine(samples.FullName, "Movie.2020.sample.mkv"),
            string.Empty);
        await fixture.WriteSettingsAsync(new AppSettings
        {
            Presets =
            [
                new PresetDefinitionSettings
                {
                    Name = "Movies",
                    IncludeFilter = "*.mkv",
                    ExcludeDirectories = ["Samples"]
                }
            ]
        });

        var result = await fixture.RunAsync(
            "match",
            "--path",
            root,
            "--recursive",
            "--preset",
            "Movies",
            "--format",
            "json");

        result.ExitCode.Should().Be(0);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        items.Should().ContainSingle();
        items[0].GetProperty("file").GetString().Should().Be(included);
    }

    [Fact]
    public async Task RenameJson_NamedPresetPrunesExcludedDirectory()
    {
        using var fixture = new CliProcessFixture();
        var root = Path.Combine(fixture.Root, "Samples", "Library");
        var samples = Directory.CreateDirectory(Path.Combine(root, "Samples"));
        await File.WriteAllTextAsync(
            Path.Combine(samples.FullName, "Movie.2020.sample.mkv"),
            string.Empty);
        await fixture.WriteSettingsAsync(new AppSettings
        {
            Presets =
            [
                new PresetDefinitionSettings
                {
                    Name = "Clean",
                    ExcludeDirectories = ["Samples"]
                }
            ]
        });

        var result = await fixture.RunAsync(
            "rename",
            "--path",
            root,
            "--recursive",
            "--dry-run",
            "--preset",
            "Clean",
            "--format",
            "json");

        result.ExitCode.Should().Be(0);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("items").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async Task RenameJson_ExplicitPresetOutputPrecedesStaleInPlaceFlag()
    {
        using var fixture = new CliProcessFixture();
        var root = Path.Combine(fixture.Root, "incoming");
        var output = Path.Combine(fixture.Root, "library");
        Directory.CreateDirectory(root);
        var movie = Path.Combine(root, "Conflict.Movie.2020.mkv");
        await File.WriteAllTextAsync(movie, "source");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(movie, ".nfo"),
            "<movie><title>Conflict Movie</title><year>2020</year></movie>");
        await fixture.WriteSettingsAsync(new AppSettings
        {
            PresetStarterSeedVersion = PresetStarterCatalog.CurrentSeedVersion,
            Presets =
            [
                new PresetDefinitionSettings
                {
                    Name = "Explicit output",
                    OutputFolder = output,
                    InPlace = true,
                    RenamePattern = "{n} ({y})"
                }
            ]
        });

        var result = await fixture.RunAsync(
            "rename",
            "--path",
            movie,
            "--dry-run",
            "--preset",
            "Explicit output",
            "--format",
            "json");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        items.Should().NotBeEmpty();
        items
            .Should().OnlyContain(item =>
                item.GetProperty("newPath").GetString()!
                    .StartsWith(output, StringComparison.OrdinalIgnoreCase));
        Directory.Exists(output).Should().BeFalse();
    }

    [Theory]
    [InlineData("movie", "--movie-directory", "Conflict.Movie.2020.mkv")]
    [InlineData("episode", "--episode-directory", "Conflict.Show.S01E02.mkv")]
    public async Task RenameJson_ExplicitMediaDirectoryPrecedesInPlacePreset(
        string mediaType,
        string directoryOption,
        string fileName)
    {
        using var fixture = new CliProcessFixture();
        var incoming = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "incoming")).FullName;
        var output = Path.Combine(fixture.Root, "library");
        var media = Path.Combine(incoming, fileName);
        await WriteLocalMetadataAsync(media, mediaType);
        await fixture.WriteSettingsAsync(CreateInPlaceSettings());

        var result = await fixture.RunAsync(
            "rename",
            "--path",
            media,
            "--media",
            mediaType,
            "--dry-run",
            "--preset",
            "Simple In-Place",
            directoryOption,
            output,
            "--format",
            "json");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        items.Should().NotBeEmpty();
        items.Should().OnlyContain(item =>
            item.GetProperty("newPath").GetString()!
                .StartsWith(output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        Directory.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task RenameJson_InPlacePresetWithoutOverrideUsesSourceRoot()
    {
        using var fixture = new CliProcessFixture();
        var incoming = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "incoming")).FullName;
        var media = Path.Combine(incoming, "Conflict.Movie.2020.mkv");
        await WriteLocalMetadataAsync(media, "movie");
        await fixture.WriteSettingsAsync(CreateInPlaceSettings());

        var result = await fixture.RunAsync(
            "rename",
            "--path",
            media,
            "--media",
            "movie",
            "--dry-run",
            "--preset",
            "Simple In-Place",
            "--format",
            "json");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        items.Should().NotBeEmpty();
        items.Should().OnlyContain(item =>
            item.GetProperty("newPath").GetString()!
                .StartsWith(incoming + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RenameJson_OutputPrecedesInPlacePreset()
    {
        using var fixture = new CliProcessFixture();
        var incoming = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "incoming")).FullName;
        var output = Path.Combine(fixture.Root, "authorized-output");
        var media = Path.Combine(incoming, "Conflict.Movie.2020.mkv");
        await WriteLocalMetadataAsync(media, "movie");
        await fixture.WriteSettingsAsync(CreateInPlaceSettings());

        var result = await fixture.RunAsync(
            "rename",
            "--path",
            media,
            "--media",
            "movie",
            "--dry-run",
            "--preset",
            "Simple In-Place",
            "--output",
            output,
            "--format",
            "json");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        items.Should().NotBeEmpty();
        items.Should().OnlyContain(item =>
            item.GetProperty("newPath").GetString()!
                .StartsWith(output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        Directory.Exists(output).Should().BeFalse();
    }

    private static AppSettings CreateInPlaceSettings() =>
        new()
        {
            PresetStarterSeedVersion = PresetStarterCatalog.CurrentSeedVersion,
            Presets =
            [
                new PresetDefinitionSettings
                {
                    Name = "Simple In-Place",
                    InPlace = true
                }
            ]
        };

    private static async Task WriteLocalMetadataAsync(string media, string mediaType)
    {
        await File.WriteAllTextAsync(media, "source");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(media, ".nfo"),
            mediaType == "movie"
                ? "<movie><title>Conflict Movie</title><year>2020</year></movie>"
                : "<episodedetails><showtitle>Conflict Show</showtitle><season>1</season><episode>2</episode><title>Second</title></episodedetails>");
    }

    private sealed class CliProcessFixture : IDisposable
    {
        public CliProcessFixture()
        {
            Root = Directory.CreateTempSubdirectory("MediaMatch_r3_cli_").FullName;
            SettingsDirectory = Path.Combine(Root, "settings");
            LogDirectory = Path.Combine(Root, "logs");
            Directory.CreateDirectory(SettingsDirectory);
            Directory.CreateDirectory(LogDirectory);
        }

        public string Root { get; }
        public string SettingsDirectory { get; }
        public string LogDirectory { get; }

        public Task WriteSettingsAsync(AppSettings settings) =>
            File.WriteAllTextAsync(
                Path.Combine(SettingsDirectory, "settings.json"),
                JsonSerializer.Serialize(
                    settings,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        public async Task<ProcessResult> RunAsync(params string[] arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add(typeof(MatchCommand).Assembly.Location);
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);
            startInfo.Environment["MEDIAMATCH_SETTINGS_DIR"] = SettingsDirectory;
            startInfo.Environment["MEDIAMATCH_LOG_DIR"] = LogDirectory;

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("CLI process did not start.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return new ProcessResult(
                process.ExitCode,
                await stdout,
                await stderr);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed record ProcessResult(
        int ExitCode,
        string StandardOutput,
        string StandardError);
}
