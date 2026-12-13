using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.CLI.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Persistence;
using MediaMatch.Infrastructure.Unix.Persistence;
using Microsoft.Extensions.Caching.Memory;

namespace MediaMatch.CLI.Tests.Commands;

public sealed class ProductionEntrypointTests
{
    [Fact]
    public async Task MatchJson_EmptyDirectory_ReturnsValidSuccessEnvelope()
    {
        using var fixture = new CliProcessFixture();
        var result = await fixture.RunAsync("match", "--path", fixture.Root, "--format", "json");

        result.ExitCode.Should().Be(0);
        result.StandardError.Should().NotContain("SYNTHETIC");
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("command").GetString().Should().Be("match");
        document.RootElement.GetProperty("status").GetString().Should().Be("success");
        document.RootElement.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task MatchJson_UnsupportedMode_ReturnsUsageJson()
    {
        using var fixture = new CliProcessFixture();
        var result = await fixture.RunAsync(
            "match",
            "--path",
            fixture.Root,
            "--mode",
            "music",
            "--format",
            "json");

        result.ExitCode.Should().Be(2);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("status").GetString().Should().Be("error");
        document.RootElement.GetProperty("errors")[0].GetString().Should().Contain("mode");
    }

    [Fact]
    public async Task ConfigCommands_UseProductionCompositionAndNeverLeakDefaultSecret()
    {
        const string marker = "SYNTHETIC-TMDB-MARKER";
        using var fixture = new CliProcessFixture();

        var set = await fixture.RunAsync(
            "config",
            "set",
            "tmdb_api_key",
            marker,
            "--format",
            "json");
        var get = await fixture.RunAsync(
            "config",
            "get",
            "tmdb_api_key",
            "--format",
            "json");
        var list = await fixture.RunAsync("config", "list", "--format", "json");
        var check = await fixture.RunAsync("config", "check", "--format", "json");

        set.ExitCode.Should().Be(0);
        get.ExitCode.Should().Be(0);
        list.ExitCode.Should().Be(0);
        check.ExitCode.Should().Be(0);
        using var getDocument = JsonDocument.Parse(get.StandardOutput);
        getDocument.RootElement.GetProperty("items").GetProperty("value").GetString()
            .Should().Be("****");
        using var checkDocument = JsonDocument.Parse(check.StandardOutput);
        checkDocument.RootElement.GetProperty("items")[0]
            .GetProperty("configured").GetBoolean().Should().BeTrue();

        string.Join(
                Environment.NewLine,
                set.StandardOutput,
                set.StandardError,
                get.StandardOutput,
                get.StandardError,
                list.StandardOutput,
                list.StandardError,
                check.StandardOutput,
                check.StandardError,
                await File.ReadAllTextAsync(Path.Combine(fixture.SettingsDirectory, "settings.json")),
                fixture.ReadAllLogs())
            .Should()
            .NotContain(marker);
    }

    [Fact]
    public async Task ConfigSet_IsolatedSettingsDirectory_ClearsOnlyThatProfileCache()
    {
        using var profile = new CliProcessFixture();
        using var otherProfile = new CliProcessFixture();
        var key = new MetadataCacheKey("tmdb", "movie-search", "profile-isolation", "en-US", "1");
        foreach (var fixture in new[] { profile, otherProfile })
        {
            using var memory = new MemoryCache(new MemoryCacheOptions());
            var cache = new MetadataCache(
                memory,
                persistentCacheDirectory: Path.Combine(fixture.SettingsDirectory, "cache"));
            await cache.GetOrCreateAsync(key, _ => Task.FromResult("cached"));
        }

        var result = await profile.RunAsync(
            "config", "set", "tmdb_api_key", "SYNTHETIC-PROFILE-KEY", "--format", "json");

        result.ExitCode.Should().Be(0, result.StandardError);
        (await ReadCacheAsync(profile)).Should().Be("refreshed");
        (await ReadCacheAsync(otherProfile)).Should().Be("cached");

        async Task<string> ReadCacheAsync(CliProcessFixture fixture)
        {
            using var memory = new MemoryCache(new MemoryCacheOptions());
            var cache = new MetadataCache(
                memory,
                persistentCacheDirectory: Path.Combine(fixture.SettingsDirectory, "cache"));
            return await cache.GetOrCreateAsync(key, _ => Task.FromResult("refreshed"));
        }
    }

    [Fact]
    public async Task ConfigGet_RevealIsExplicitAndShowsSecret()
    {
        const string marker = "EXPLICIT-REVEAL-MARKER";
        using var fixture = new CliProcessFixture();
        await fixture.RunAsync("config", "set", "tmdb_api_key", marker);

        var result = await fixture.RunAsync(
            "config",
            "get",
            "tmdb_api_key",
            "--reveal",
            "--format",
            "json");

        result.ExitCode.Should().Be(0);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("items").GetProperty("value").GetString()
            .Should().Be(marker);
    }

    [Fact]
    public async Task LegacyConfig_IsMigratedAndRemoved()
    {
        const string marker = "LEGACY-TMDB-MARKER";
        using var fixture = new CliProcessFixture();
        Directory.CreateDirectory(fixture.SettingsDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "config.json"),
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["tmdb_api_key"] = marker,
                ["rename_pattern"] = "{n}"
            }));

        var result = await fixture.RunAsync("config", "check", "--format", "json");

        result.ExitCode.Should().Be(0);
        File.Exists(Path.Combine(fixture.SettingsDirectory, "config.json")).Should().BeFalse();
        var settingsJson = await File.ReadAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "settings.json"));
        settingsJson.Should().NotContain(marker);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("items")[0]
            .GetProperty("configured").GetBoolean().Should().BeTrue();
        string.Join(Environment.NewLine, result.StandardOutput, result.StandardError, fixture.ReadAllLogs())
            .Should()
            .NotContain(marker);
    }

    [Fact]
    public async Task LegacyConfig_DoesNotOverrideExistingTypedSecret()
    {
        using var fixture = new CliProcessFixture();
        var initial = await fixture.RunAsync(
            "config",
            "set",
            "tmdb_api_key",
            "TYPED-WINS-MARKER");
        initial.ExitCode.Should().Be(0);
        await File.WriteAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "config.json"),
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["tmdb_api_key"] = "LEGACY-LOSES-MARKER"
            }));

        var result = await fixture.RunAsync(
            "config",
            "get",
            "tmdb_api_key",
            "--reveal",
            "--format",
            "json");

        result.ExitCode.Should().Be(0);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("items").GetProperty("value").GetString()
            .Should().Be("TYPED-WINS-MARKER");
        File.Exists(Path.Combine(fixture.SettingsDirectory, "config.json")).Should().BeFalse();

        var recoveryMasked = await fixture.RunAsync(
            "config",
            "recovery",
            "show",
            "--format",
            "json");
        recoveryMasked.ExitCode.Should().Be(0);
        recoveryMasked.StandardOutput.Should().Contain("\"value\": \"****\"");
        recoveryMasked.StandardOutput.Should().NotContain("LEGACY-LOSES-MARKER");

        var recoveryRevealed = await fixture.RunAsync(
            "config",
            "recovery",
            "show",
            "--reveal",
            "--format",
            "json");
        recoveryRevealed.ExitCode.Should().Be(0);
        recoveryRevealed.StandardOutput.Should().Contain("LEGACY-LOSES-MARKER");
        string.Join(
                Environment.NewLine,
                result.StandardOutput,
                result.StandardError,
                recoveryMasked.StandardOutput,
                recoveryMasked.StandardError,
                fixture.ReadAllLogs())
            .Should()
            .NotContain("LEGACY-LOSES-MARKER");
    }

    [Fact]
    public async Task LegacyConfig_CustomRenamePatternConflict_PreservesEncryptedRecovery()
    {
        const string marker = "LEGACY-CUSTOM-SERIES-PATTERN";
        using var fixture = new CliProcessFixture();
        var typedSetup = await fixture.RunAsync(
            "config",
            "set",
            "movies_root",
            Path.Combine(fixture.Root, "typed-movies"));
        typedSetup.ExitCode.Should().Be(0);
        await File.WriteAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "config.json"),
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["rename_pattern"] = marker
            }));

        var result = await fixture.RunAsync(
            "config",
            "get",
            "series_pattern",
            "--format",
            "json");

        result.ExitCode.Should().Be(0);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("items").GetProperty("value").GetString()
            .Should().NotBe(marker);
        File.Exists(Path.Combine(fixture.SettingsDirectory, "config.json")).Should().BeFalse();
        var recovery = Directory
            .GetFiles(fixture.SettingsDirectory, "config.json.*.recovery.json")
            .Should()
            .ContainSingle()
            .Subject;
        var recoveryJson = await File.ReadAllTextAsync(recovery);
        recoveryJson.Should().NotContain(marker);
        var retained = DecryptRecovery(recoveryJson, fixture.SettingsDirectory);
        retained.Should().Contain("rename_pattern", marker);
        var recoveryShow = await fixture.RunAsync(
            "config",
            "recovery",
            "show",
            "--format",
            "json");
        recoveryShow.ExitCode.Should().Be(0);
        using var recoveryDocument = JsonDocument.Parse(recoveryShow.StandardOutput);
        var recoveryItem = recoveryDocument.RootElement.GetProperty("items")[0];
        recoveryItem.GetProperty("key").GetString().Should().Be("rename_pattern");
        recoveryItem.GetProperty("value").GetString().Should().Be(marker);
        result.StandardError.Should()
            .Contain("rename_pattern")
            .And.Contain("conflicts with typed series_pattern")
            .And.Contain("No legacy values were written to logs");
        string.Join(Environment.NewLine, result.StandardError, recoveryJson, fixture.ReadAllLogs())
            .Should().NotContain(marker);
    }

    [Fact]
    public async Task LegacyConfig_UnknownKey_DoesNotBlockHelp()
    {
        const string secretMarker = "LEGACY-SECRET-MARKER";
        const string unsupportedMarker = "UNSUPPORTED-LEGACY-VALUE";
        using var fixture = new CliProcessFixture();
        await File.WriteAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "config.json"),
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["tmdb_api_key"] = secretMarker,
                ["future_option"] = unsupportedMarker
            }));

        var result = await fixture.RunAsync("--help");

        result.ExitCode.Should().Be(0);
        result.StandardOutput.Should().Contain("USAGE");
        File.Exists(Path.Combine(fixture.SettingsDirectory, "config.json")).Should().BeFalse();
        var settingsJson = await File.ReadAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "settings.json"));
        settingsJson.Should().NotContain(secretMarker);
        var recovery = Directory
            .GetFiles(fixture.SettingsDirectory, "config.json.*.recovery.json")
            .Should()
            .ContainSingle()
            .Subject;
        var recoveryJson = await File.ReadAllTextAsync(recovery);
        recoveryJson.Should().NotContain(unsupportedMarker);
        var retained = DecryptRecovery(recoveryJson, fixture.SettingsDirectory);
        retained.Should().Contain("future_option", unsupportedMarker);
        var recoveryShow = await fixture.RunAsync(
            "config",
            "recovery",
            "show",
            "--reveal",
            "--format",
            "json");
        recoveryShow.ExitCode.Should().Be(0);
        using var recoveryDocument = JsonDocument.Parse(recoveryShow.StandardOutput);
        var recoveryItem = recoveryDocument.RootElement.GetProperty("items")
            .EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "future_option");
        recoveryItem.GetProperty("value").GetString().Should().Be("****");
        recoveryItem.GetProperty("secret").GetBoolean().Should().BeTrue();
        result.StandardError.Should()
            .Contain("migrated 1 key(s) [tmdb_api_key]")
            .And.Contain("future_option (unsupported)");
        string.Join(
                Environment.NewLine,
                result.StandardOutput,
                result.StandardError,
                settingsJson,
                recoveryJson,
                recoveryShow.StandardOutput,
                fixture.ReadAllLogs())
            .Should()
            .NotContain(secretMarker)
            .And.NotContain(unsupportedMarker);
    }

    [Theory]
    [InlineData(false, "error")]
    [InlineData(true, "partial")]
    public async Task RenameJson_UnmatchedFilesReturnHonestStatusAndExitCode(
        bool includeMatch,
        string expectedStatus)
    {
        using var fixture = new CliProcessFixture();
        var matched = Path.Combine(fixture.Root, "Matched.Movie.2020.mkv");
        var missed = Path.Combine(fixture.Root, "No.Match.mkv");
        await File.WriteAllTextAsync(matched, string.Empty);
        await File.WriteAllTextAsync(missed, string.Empty);
        if (includeMatch)
        {
            await File.WriteAllTextAsync(
                Path.Combine(fixture.Root, "Matched.Movie.2020.nfo"),
                "<movie><title>Matched Movie</title><year>2020</year></movie>");
        }

        var output = Path.Combine(fixture.Root, "library");
        var result = await fixture.RunAsync(
            "rename",
            "--path",
            fixture.Root,
            "--pattern",
            "{n} ({y})",
            "--output",
            output,
            "--dry-run",
            "--format",
            "json");

        result.ExitCode.Should().Be(1);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("status").GetString().Should().Be(expectedStatus);
        var items = document.RootElement.GetProperty("items");
        items.EnumerateArray().Should().HaveCount(2);
        items.EnumerateArray().Single(item => item.GetProperty("original").GetString() == matched)
            .GetProperty("success").GetBoolean().Should().Be(includeMatch);
        items.EnumerateArray().Single(item => item.GetProperty("original").GetString() == missed)
            .GetProperty("success").GetBoolean().Should().BeFalse();
        File.Exists(matched).Should().BeTrue();
        File.Exists(missed).Should().BeTrue();
        Directory.Exists(output).Should().BeFalse();
    }

    [Fact]
    public void RenameJson_MixedResultsUsePartialStatus()
    {
        var results = new[]
        {
            new FileOrganizationResult("one.mkv", "one-renamed.mkv", 1, Core.Enums.MediaType.Movie, [], true),
            FileOrganizationResult.Failed("two.mkv", "No match")
        };

        RenameCommand.GetJsonStatus(results).Should().Be("partial");
    }

    [Fact]
    public void RenameJson_PostActionFailureMakesResultUnsuccessful()
    {
        var result = new FileOrganizationResult(
            "one.mkv",
            "one-renamed.mkv",
            1,
            Core.Enums.MediaType.Movie,
            [],
            true);

        var execution = RenameCommand.ApplyPostActionOutcomes(
            result,
            [
                new PostProcessActionOutcome("plex-refresh", false),
                new PostProcessActionOutcome("thumbnail", true)
            ]);

        execution.Organization.Success.Should().BeTrue();
        execution.OverallSuccess.Should().BeFalse();
        execution.PostActionsSucceeded.Should().BeFalse();
        execution.Organization.NewPath.Should().Be(result.NewPath);
        execution.EffectivePostActionWarnings.Should().ContainSingle()
            .Which.Should().Contain("plex-refresh");
        var jsonItem = RenameCommand.CreateJsonItem(execution, dryRun: false);
        jsonItem.Success.Should().BeFalse();
        jsonItem.RenameSucceeded.Should().BeTrue();
        jsonItem.PostActionsSucceeded.Should().BeFalse();
        RenameCommand.GetJsonStatus([execution]).Should().Be("error");
    }

    [Fact]
    public async Task RenameJson_UnsupportedPostAction_IsRejectedBeforeProcessing()
    {
        using var fixture = new CliProcessFixture();
        var result = await fixture.RunAsync(
            "rename",
            "--path",
            fixture.Root,
            "--apply",
            "unsupported-action",
            "--format",
            "json");

        result.ExitCode.Should().Be(2);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("status").GetString().Should().Be("error");
        document.RootElement.GetProperty("errors")[0].GetString()
            .Should().Contain("Unsupported post-action");
    }

    [Fact]
    public async Task RenameJson_DryRunRejectsPostActions()
    {
        using var fixture = new CliProcessFixture();
        var result = await fixture.RunAsync(
            "rename",
            "--path",
            fixture.Root,
            "--dry-run",
            "--apply",
            "thumbnail",
            "--format",
            "json");

        result.ExitCode.Should().Be(2);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("errors")[0].GetString()
            .Should().Contain("cannot be used");
    }

    private sealed class CliProcessFixture : IDisposable
    {
        public CliProcessFixture()
        {
            Root = Directory.CreateTempSubdirectory("MediaMatch_cli_entry_").FullName;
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
            await process.WaitForExitAsync();
            return new ProcessResult(
                process.ExitCode,
                await stdout,
                await stderr);
        }

        public string ReadAllLogs() => Directory
            .EnumerateFiles(LogDirectory, "*.log")
            .Select(File.ReadAllText)
            .Aggregate(string.Empty, string.Concat);

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private static Dictionary<string, string> DecryptRecovery(
        string recoveryJson,
        string settingsDirectory)
    {
        using var document = JsonDocument.Parse(recoveryJson);
        var payload = document.RootElement.GetProperty("payload").GetString()
            ?? throw new InvalidDataException("Recovery payload was missing.");
        ISettingsEncryption encryption;
        if (OperatingSystem.IsWindows())
        {
#pragma warning disable CA1416
            encryption = new SettingsEncryption();
#pragma warning restore CA1416
        }
        else
        {
            encryption = new AesFileEncryption(
                Path.Combine(settingsDirectory, ".encryption-key"));
        }

        return JsonSerializer.Deserialize<Dictionary<string, string>>(
            encryption.Decrypt(payload)) ?? [];
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
}
