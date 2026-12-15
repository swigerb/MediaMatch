using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.CLI.Commands;
using Xunit;

namespace MediaMatch.CLI.Tests.Commands;

public sealed class KeylessLiveJsonAcceptanceTests
{
    [Fact]
    public void RecordedLiveJsonFixtures_MatchDocumentedEnvelopeSchema()
    {
        foreach (var fixtureName in new[]
                 {
                     "live-success.json",
                     "live-nonmatch.json",
                     "live-partial.json"
                 })
        {
            var fixturePath = Path.Combine(
                AppContext.BaseDirectory,
                "Fixtures",
                "CliJson",
                fixtureName);
            using var document = JsonDocument.Parse(File.ReadAllText(fixturePath));
            AssertDocumentedMatchEnvelope(document.RootElement);
        }

        var partial = ReadFixture("live-partial.json");
        using (partial)
        {
            var items = partial.RootElement.GetProperty("items").EnumerateArray().ToArray();
            items.Should().Contain(item => item.GetProperty("matched").GetBoolean());
            items.Should().Contain(item => !item.GetProperty("matched").GetBoolean());
        }
    }

    [KeylessLiveJsonFact]
    public async Task LiveKeylessProviders_SuccessNonmatchAndPartialBatch_ParseAndExitByContract()
    {
        using var fixture = new LiveCliFixture();

        var successFile = Path.Combine(fixture.Root, "Breaking.Bad.S01E01.1080p.mkv");
        var nonmatchFile = Path.Combine(
            fixture.Root,
            "Totally-Unmatched-Live-Artifact-439281.mkv");
        await File.WriteAllTextAsync(successFile, "live keyless TVMaze synthetic file");
        await File.WriteAllTextAsync(nonmatchFile, "live keyless nonmatch synthetic file");

        var success = await fixture.RunAsync(
            "match", "--path", successFile, "--format", "json");
        await SaveRecordedJsonAsync("live-success.json", success, fixture.Root);
        using var successDocument = AssertLiveSuccess(success, successFile);

        var nonmatch = await fixture.RunAsync(
            "match", "--path", nonmatchFile, "--format", "json");
        nonmatch.ExitCode.Should().Be(0, nonmatch.StandardOutput + nonmatch.StandardError);
        using var nonmatchDocument = JsonDocument.Parse(nonmatch.StandardOutput);
        nonmatchDocument.RootElement.GetProperty("items").EnumerateArray()
            .Should().ContainSingle()
            .Which.GetProperty("matched").GetBoolean().Should().BeFalse();
        await SaveRecordedJsonAsync("live-nonmatch.json", nonmatch, fixture.Root);

        var mixed = Directory.CreateDirectory(Path.Combine(fixture.Root, "mixed")).FullName;
        var mixedSuccess = Path.Combine(mixed, "Breaking.Bad.S01E01.1080p.mkv");
        var mixedNonmatch = Path.Combine(
            mixed,
            "Totally-Unmatched-Live-Artifact-439281.mkv");
        await File.WriteAllBytesAsync(
            mixedSuccess,
            await File.ReadAllBytesAsync(successFile));
        await File.WriteAllBytesAsync(
            mixedNonmatch,
            await File.ReadAllBytesAsync(nonmatchFile));

        var partial = await fixture.RunAsync(
            "match", "--path", mixed, "--recursive", "--format", "json");
        partial.ExitCode.Should().Be(0, partial.StandardOutput + partial.StandardError);
        using var partialDocument = JsonDocument.Parse(partial.StandardOutput);
        var partialItems = partialDocument.RootElement.GetProperty("items").EnumerateArray().ToArray();
        partialItems.Should().Contain(item => item.GetProperty("matched").GetBoolean());
        partialItems.Should().Contain(item => !item.GetProperty("matched").GetBoolean());
        await SaveRecordedJsonAsync("live-partial.json", partial, fixture.Root);

        AssertDocumentedMatchEnvelope(successDocument.RootElement);
        AssertDocumentedMatchEnvelope(nonmatchDocument.RootElement);
        AssertDocumentedMatchEnvelope(partialDocument.RootElement);
    }

    private static JsonDocument AssertLiveSuccess(ProcessResult result, string source)
    {
        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        var document = JsonDocument.Parse(result.StandardOutput);
        var item = document.RootElement.GetProperty("items").EnumerateArray()
            .Should().ContainSingle().Which;
        item.GetProperty("file").GetString().Should().Be(source);
        item.GetProperty("matched").GetBoolean().Should().BeTrue();
        item.GetProperty("provider").GetString().Should().BeOneOf("TVmaze", "Wikidata");
        return document;
    }

    private static void AssertDocumentedMatchEnvelope(JsonElement root)
    {
        root.GetProperty("command").GetString().Should().Be("match");
        root.GetProperty("status").GetString().Should().Be("success");
        root.GetProperty("exitCode").GetInt32().Should().Be(0);
        root.GetProperty("items").ValueKind.Should().Be(JsonValueKind.Array);
        root.GetProperty("errors").ValueKind.Should().Be(JsonValueKind.Array);
        root.TryGetProperty("message", out _).Should().BeTrue();

        foreach (var item in root.GetProperty("items").EnumerateArray())
        {
            item.GetProperty("file").ValueKind.Should().Be(JsonValueKind.String);
            item.GetProperty("type").ValueKind.Should().Be(JsonValueKind.String);
            item.GetProperty("confidence").ValueKind.Should().Be(JsonValueKind.Number);
            item.GetProperty("title").ValueKind.Should().BeOneOf(
                JsonValueKind.String,
                JsonValueKind.Null);
            item.GetProperty("season").ValueKind.Should().BeOneOf(
                JsonValueKind.Number,
                JsonValueKind.Null);
            item.GetProperty("episode").ValueKind.Should().BeOneOf(
                JsonValueKind.Number,
                JsonValueKind.Null);
            item.TryGetProperty("year", out _).Should().BeTrue();
            item.TryGetProperty("provider", out _).Should().BeTrue();
            item.TryGetProperty("providerId", out _).Should().BeTrue();
            item.TryGetProperty("matchIdentity", out _).Should().BeTrue();
            item.GetProperty("matched").ValueKind.Should().BeOneOf(
                JsonValueKind.True,
                JsonValueKind.False);
            item.GetProperty("applyReady").ValueKind.Should().BeOneOf(
                JsonValueKind.True,
                JsonValueKind.False);
            item.GetProperty("candidates").ValueKind.Should().Be(JsonValueKind.Array);
        }
    }

    private static JsonDocument ReadFixture(string name)
    {
        var path = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "CliJson",
            name);
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    private static async Task SaveRecordedJsonAsync(
        string name,
        ProcessResult result,
        string root)
    {
        var rawRedacted = result.StandardOutput.Replace(
            root,
            "<TEMP>",
            StringComparison.Ordinal);
        var escapedRoot = JsonSerializer.Serialize(root);
        escapedRoot = escapedRoot.Substring(1, escapedRoot.Length - 2);
        rawRedacted = rawRedacted.Replace(
            escapedRoot,
            "<TEMP>",
            StringComparison.Ordinal);
        var redacted = JsonSerializer.Serialize(
            JsonSerializer.Deserialize<JsonElement>(rawRedacted),
            new JsonSerializerOptions { WriteIndented = true });

        var fixtureDirectory = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "CliJson");
        await File.WriteAllTextAsync(
            Path.Combine(fixtureDirectory, name),
            redacted);

        var sourceFixtureDirectory = FindSourceFixtureDirectory();
        if (sourceFixtureDirectory is not null)
        {
            await File.WriteAllTextAsync(
                Path.Combine(sourceFixtureDirectory, name),
                redacted);
        }
    }

    private static string? FindSourceFixtureDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var project = Path.Combine(
                directory.FullName,
                "MediaMatch.CLI.Tests.csproj");
            if (File.Exists(project))
                return Path.Combine(directory.FullName, "Fixtures", "CliJson");
            directory = directory.Parent;
        }
        return null;
    }

    private sealed class LiveCliFixture : IDisposable
    {
        public LiveCliFixture()
        {
            Root = Directory.CreateTempSubdirectory("MediaMatch_live_json_").FullName;
            SettingsDirectory = Path.Combine(Root, "settings");
            LogDirectory = Path.Combine(Root, "logs");
            Directory.CreateDirectory(SettingsDirectory);
            Directory.CreateDirectory(LogDirectory);
        }

        public string Root { get; }
        public string SettingsDirectory { get; }
        public string LogDirectory { get; }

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
            startInfo.Environment["MEDIAMATCH_LIVE_TESTS"] = "1";

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("CLI process did not start.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                throw new TimeoutException(
                    "Live keyless CLI process exceeded the two-minute acceptance-test timeout.");
            }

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

public sealed class KeylessLiveJsonFactAttribute : FactAttribute
{
    public KeylessLiveJsonFactAttribute()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("MEDIAMATCH_LIVE_TESTS"),
                "1",
                StringComparison.Ordinal))
        {
            Skip = "Set MEDIAMATCH_LIVE_TESTS=1 to run live keyless JSON acceptance.";
        }
    }
}
