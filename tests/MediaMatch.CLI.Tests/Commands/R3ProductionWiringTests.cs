using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.CLI.Commands;
using MediaMatch.Core.Configuration;

namespace MediaMatch.CLI.Tests.Commands;

public sealed class R3ProductionWiringTests
{
    [Fact]
    public async Task MatchJson_NamedPresetFiltersRealProductionEntryPoint()
    {
        using var fixture = new CliProcessFixture();
        var included = Path.Combine(fixture.Root, "Movie.2020.mkv");
        await File.WriteAllTextAsync(included, string.Empty);
        await File.WriteAllTextAsync(
            Path.Combine(fixture.Root, "Clip.2020.mp4"),
            string.Empty);
        await fixture.WriteSettingsAsync(new AppSettings
        {
            Presets =
            [
                new PresetDefinitionSettings
                {
                    Name = "Movies",
                    IncludeFilter = "*.mkv"
                }
            ]
        });

        var result = await fixture.RunAsync(
            "match",
            "--path",
            fixture.Root,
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
