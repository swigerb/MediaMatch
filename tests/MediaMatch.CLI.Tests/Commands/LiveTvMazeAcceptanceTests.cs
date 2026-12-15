using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.CLI.Commands;
using MediaMatch.Core.Enums;
using Xunit;

namespace MediaMatch.CLI.Tests.Commands;

public sealed class LiveTvMazeAcceptanceTests
{
    [LiveTvMazeAcceptanceFact]
    public async Task LiveTvMaze_BreakingBadPilot_ReviewAndApplyRealRename()
    {
        using var fixture = new LiveCliProcessFixture();
        var source = Path.Combine(fixture.Root, "Breaking.Bad.S01E01.1080p.mkv");
        var sourceBytes = Encoding.UTF8.GetBytes(
            "MediaMatch live TVMaze synthetic file - not media content");
        await File.WriteAllBytesAsync(source, sourceBytes);

        var match = await fixture.RunAsync(
            "match",
            "--path",
            source,
            "--format",
            "json");

        match.ExitCode.Should().Be(0, match.StandardOutput + match.StandardError);
        using var matchDocument = JsonDocument.Parse(match.StandardOutput);
        var matchItems = matchDocument.RootElement.GetProperty("items").EnumerateArray().ToArray();
        matchItems.Should().ContainSingle();
        var matchItem = matchItems[0];
        matchItem.GetProperty("type").GetString().Should().Be("TvSeries");
        matchItem.GetProperty("title").GetString().Should().Be("Breaking Bad");
        matchItem.GetProperty("season").GetInt32().Should().Be(1);
        matchItem.GetProperty("episode").GetInt32().Should().Be(1);
        matchItem.GetProperty("year").GetInt32().Should().Be(2008);
        matchItem.GetProperty("provider").GetString().Should().Be("TVmaze");
        matchItem.GetProperty("providerId").GetString().Should().Be("169");
        matchItem.GetProperty("matchIdentity").GetString()
            .Should().Contain("Breaking Bad")
            .And.Contain("S01E01")
            .And.Contain("Pilot");
        matchItem.GetProperty("matched").GetBoolean().Should().BeTrue();
        matchItem.GetProperty("applyReady").GetBoolean().Should().BeTrue();

        var output = Path.Combine(fixture.Root, "library");
        var planPath = Path.Combine(fixture.Root, "plans", "breaking-bad-pilot.json");
        var destination = Path.Combine(
            output,
            "Breaking Bad",
            "Season 01",
            "Breaking Bad - S01E01 - Pilot.mkv");

        Directory.Exists(output).Should().BeFalse();
        var saved = await fixture.RunAsync(
            "rename",
            "--path",
            source,
            "--output",
            output,
            "--save-plan",
            planPath,
            "--format",
            "json");

        saved.ExitCode.Should().Be(0, saved.StandardOutput + saved.StandardError);
        File.Exists(planPath).Should().BeTrue();
        using var savedDocument = JsonDocument.Parse(saved.StandardOutput);
        savedDocument.RootElement.GetProperty("status").GetString().Should().Be("success");
        var savedItem = savedDocument.RootElement.GetProperty("items")
            .GetProperty("items")
            .EnumerateArray()
            .Single(item => item.GetProperty("original").GetString() == source);
        savedItem.GetProperty("newPath").GetString().Should().Be(destination);
        savedItem.GetProperty("success").GetBoolean().Should().BeTrue();
        savedItem.GetProperty("renameSucceeded").GetBoolean().Should().BeTrue();
        File.Exists(source).Should().BeTrue();
        File.Exists(destination).Should().BeFalse();
        Directory.Exists(output).Should().BeFalse();

        var planBytes = await File.ReadAllBytesAsync(planPath);
        var planSha256 = Convert.ToHexString(SHA256.HashData(planBytes)).ToLowerInvariant();
        planSha256.Should().NotBeNullOrWhiteSpace();

        using var planDocument = JsonDocument.Parse(planBytes);
        var planRoot = planDocument.RootElement;
        planRoot.GetProperty("action").GetString().Should().Be("Move");
        var planItem = planRoot.GetProperty("items").EnumerateArray().Single();
        var planResult = planItem.GetProperty("result");
        planResult.GetProperty("originalPath").GetString().Should().Be(source);
        planResult.GetProperty("newPath").GetString().Should().Be(destination);
        planResult.GetProperty("success").GetBoolean().Should().BeTrue();
        var identity = planResult.GetProperty("identity");
        identity.GetProperty("mediaType").GetString().Should().Be("TvSeries");
        identity.GetProperty("title").GetString().Should().Be("Breaking Bad");
        identity.GetProperty("year").GetInt32().Should().Be(2008);
        identity.GetProperty("season").GetInt32().Should().Be(1);
        identity.GetProperty("episodeNumber").GetInt32().Should().Be(1);
        identity.GetProperty("episodeTitle").GetString().Should().Be("Pilot");
        identity.GetProperty("providerSource").GetString().Should().Be("TVmaze");
        identity.GetProperty("providerId").GetString().Should().Be("169");
        planItem.GetProperty("sourceSha256").GetString()
            .Should().Be(Convert.ToHexString(SHA256.HashData(sourceBytes)).ToLowerInvariant());

        var dryRun = await fixture.RunAsync(
            "rename",
            "--plan",
            planPath,
            "--dry-run",
            "--format",
            "json");
        dryRun.ExitCode.Should().Be(0, dryRun.StandardOutput + dryRun.StandardError);
        using var dryDocument = JsonDocument.Parse(dryRun.StandardOutput);
        var dryItems = dryDocument.RootElement.GetProperty("items");
        dryItems.GetProperty("applied").GetBoolean().Should().BeFalse();
        dryItems.GetProperty("items").EnumerateArray()
            .Should().ContainSingle(item =>
                item.GetProperty("original").GetString() == source &&
                item.GetProperty("newPath").GetString() == destination &&
                item.GetProperty("renameSucceeded").GetBoolean());
        File.Exists(source).Should().BeTrue();
        File.Exists(destination).Should().BeFalse();
        Directory.Exists(output).Should().BeFalse();
        var postDryRunPlanSha256 = Convert.ToHexString(
            SHA256.HashData(await File.ReadAllBytesAsync(planPath))).ToLowerInvariant();
        postDryRunPlanSha256.Should().Be(planSha256);

        var applied = await fixture.RunAsync(
            "rename",
            "--plan",
            planPath,
            "--yes",
            "--format",
            "json");
        applied.ExitCode.Should().Be(0, applied.StandardOutput + applied.StandardError);
        using var applyDocument = JsonDocument.Parse(applied.StandardOutput);
        var appliedItems = applyDocument.RootElement.GetProperty("items");
        appliedItems.GetProperty("applied").GetBoolean().Should().BeTrue();
        var appliedItem = appliedItems.GetProperty("items").EnumerateArray().Single();
        appliedItem.GetProperty("renameSucceeded").GetBoolean().Should().BeTrue();
        File.Exists(source).Should().BeFalse();
        File.Exists(destination).Should().BeTrue();
        (await File.ReadAllBytesAsync(destination)).Should().Equal(sourceBytes);

        using var journalDocument = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(fixture.SettingsDirectory, "undo.json")));
        var journal = journalDocument.RootElement.EnumerateArray().ToArray();
        journal.Should().ContainSingle();
        var entry = journal[0];
        entry.GetProperty("originalPath").GetString().Should().Be(source);
        entry.GetProperty("newPath").GetString().Should().Be(destination);
        entry.GetProperty("action").GetInt32().Should().Be((int)RenameAction.Move);
        entry.GetProperty("state").GetInt32().Should().Be((int)UndoEntryState.Committed);
        entry.GetProperty("destinationLength").GetInt64().Should().Be(sourceBytes.Length);
        entry.GetProperty("mutationLeaseId").ValueKind.Should().Be(JsonValueKind.Null);
        entry.GetProperty("entryId").GetGuid().Should().NotBe(Guid.Empty);
        entry.GetProperty("sessionId").GetGuid().Should().NotBe(Guid.Empty);
    }

    private sealed class LiveCliProcessFixture : IDisposable
    {
        public LiveCliProcessFixture()
        {
            Root = Directory.CreateTempSubdirectory("MediaMatch_live_tvmaze_").FullName;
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
                    "Live TVMaze CLI process exceeded the two-minute acceptance-test timeout.");
            }

            return new ProcessResult(
                process.ExitCode,
                await stdout,
                await stderr);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
}

public sealed class LiveTvMazeAcceptanceFactAttribute : FactAttribute
{
    public LiveTvMazeAcceptanceFactAttribute()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("MEDIAMATCH_LIVE_TVMAZE_ACCEPTANCE"),
                "1",
                StringComparison.Ordinal))
        {
            Skip = "Set MEDIAMATCH_LIVE_TVMAZE_ACCEPTANCE=1 to run live TVMaze acceptance.";
        }
    }
}
