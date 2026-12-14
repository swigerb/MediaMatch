using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.CLI.Commands;
using MediaMatch.Commands;

namespace MediaMatch.CLI.Tests.Commands;

public sealed class ConfigurationFoundationProcessTests
{
    [Fact]
    public async Task ExplicitAndResponseFiles_SelectSyntheticFileFromDifferentInvocationCwd()
    {
        using var fixture = new ConfigurationProcessFixture();
        var invocation = Directory.CreateDirectory(Path.Combine(fixture.Root, "invocation")).FullName;
        var file = Path.Combine(fixture.Root, "synthetic.json");
        await File.WriteAllTextAsync(file, "{\"tmdb_api_key\":\"SYNTHETIC-FILE-KEY\"}");
        var response = Path.Combine(invocation, "configuration.rsp");
        await File.WriteAllTextAsync(response, $"--config-path\n{file}");

        var direct = await fixture.RunAsync(
            invocation,
            "config", "get", "tmdb_api_key", "--config-path", file, "--format", "json");
        var colon = await fixture.RunAsync(
            invocation,
            "config", "get", "tmdb_api_key", $"--config-path:{file}", "--format", "json");
        var responseResult = await fixture.RunAsync(
            invocation,
            "config", "get", "tmdb_api_key", "@configuration.rsp", "--format", "json");

        direct.ExitCode.Should().Be(0, direct.StandardError);
        colon.ExitCode.Should().Be(0, colon.StandardError);
        responseResult.ExitCode.Should().Be(0, responseResult.StandardError);
        AssertSecretRedacted(direct);
        AssertSecretRedacted(colon);
        AssertSecretRedacted(responseResult);
        string.Join("\n", direct.StandardOutput, colon.StandardOutput, responseResult.StandardOutput)
            .Should().NotContain("SYNTHETIC-FILE-KEY");
    }

    [Fact]
    public async Task Ignore_MalformedPersistedAndLegacyProfileFiles_NoWritesAndNoSecretLeak()
    {
        using var fixture = new ConfigurationProcessFixture();
        var profile = Path.Combine(fixture.SettingsDirectory, "settings.json");
        var legacy = Path.Combine(fixture.SettingsDirectory, "config.json");
        await File.WriteAllTextAsync(profile, "{\"ApiKeys\":{\"OmdbApiKey\":\"SYNTHETIC-PROFILE-SECRET\"}");
        await File.WriteAllTextAsync(legacy, "{\"tmdb_api_key\":\"SYNTHETIC-LEGACY-SECRET\" ");
        var profileBefore = await Sha256Async(profile);
        var legacyBefore = await Sha256Async(legacy);

        var spaced = await fixture.RunAsync(
            fixture.Root,
            "config", "list", "--config-ignore", "--format", "json");
        var boolean = await fixture.RunAsync(
            fixture.Root,
            "config", "list", "--config-ignore=true", "--format", "json");
        var response = Path.Combine(fixture.Root, "ignore.rsp");
        await File.WriteAllTextAsync(response, "--config-ignore=true");
        var responseResult = await fixture.RunAsync(
            fixture.Root,
            "config", "list", "@ignore.rsp", "--format", "json");

        spaced.ExitCode.Should().Be(0, spaced.StandardOutput + spaced.StandardError);
        boolean.ExitCode.Should().Be(0, boolean.StandardOutput + boolean.StandardError);
        responseResult.ExitCode.Should().Be(0, responseResult.StandardOutput + responseResult.StandardError);
        (await Sha256Async(profile)).Should().Be(profileBefore);
        (await Sha256Async(legacy)).Should().Be(legacyBefore);
        string.Join("\n",
                spaced.StandardOutput,
                spaced.StandardError,
                boolean.StandardOutput,
                boolean.StandardError,
                responseResult.StandardOutput,
                responseResult.StandardError)
            .Should().NotContain("SYNTHETIC-PROFILE-SECRET")
            .And.NotContain("SYNTHETIC-LEGACY-SECRET");
    }

    [Fact]
    public async Task ExplicitMissingAndMalformedFiles_ReturnExplicitUsageErrorsAndNoSecretLeak()
    {
        using var fixture = new ConfigurationProcessFixture();
        var malformed = Path.Combine(fixture.Root, "malformed.json");
        await File.WriteAllTextAsync(malformed,
            "{\"tmdb_api_key\":\"SYNTHETIC-SECRET-MUST-NOT-LEAK\",\"cache_duration_minutes\":}");

        var missing = await fixture.RunAsync(
            fixture.Root,
            "config", "list", "--config-path", "missing.json", "--format", "json");
        var invalid = await fixture.RunAsync(
            fixture.Root,
            "config", "list", "--config-path", malformed, "--format", "json");

        missing.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        missing.StandardOutput.Should().Contain("Explicit configuration file not found");
        missing.StandardOutput.Should().NotContain("SYNTHETIC-SECRET-MUST-NOT-LEAK");
        invalid.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        invalid.StandardOutput.Should().Contain("malformed JSON");
        invalid.StandardOutput.Should().NotContain("SYNTHETIC-SECRET-MUST-NOT-LEAK");
    }

    [Fact]
    public async Task ConfigSetExplicitAndIgnoreAreRejectedWithoutProfileWrites()
    {
        using var fixture = new ConfigurationProcessFixture();
        var file = Path.Combine(fixture.Root, "synthetic.json");
        await File.WriteAllTextAsync(file, "{\"tmdb_api_key\":\"synthetic\"}");
        var settingsBefore = await SnapshotFilesAsync(fixture.SettingsDirectory);

        var explicitResult = await fixture.RunAsync(
            fixture.Root,
            "config", "set", "tmdb_api_key", "synthetic-new",
            "--config-path", file, "--format", "json");
        var ignored = await fixture.RunAsync(
            fixture.Root,
            "config", "set", "tmdb_api_key", "synthetic-new",
            "--config-ignore", "--format", "json");

        explicitResult.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        ignored.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        explicitResult.StandardOutput.Should().Contain("--config-path");
        ignored.StandardOutput.Should().Contain("--config-ignore");
        (await SnapshotFilesAsync(fixture.SettingsDirectory)).Should().BeEquivalentTo(settingsBefore);
    }

    [Fact]
    public async Task DiscoveredFileConfigSet_WritesPersistedOnlyAndWarnsAboutShadowing()
    {
        using var fixture = new ConfigurationProcessFixture();
        var file = Path.Combine(fixture.Root, ".mediamatch.json");
        await File.WriteAllTextAsync(file, "{\"tmdb_api_key\":\"synthetic-file-key\"}");
        var fileBefore = await File.ReadAllTextAsync(file);

        var result = await fixture.RunAsync(
            fixture.Root,
            "config", "set", "omdb_api_key", "SYNTHETIC-PERSISTED-NEW",
            "--format", "json");
        var get = await fixture.RunAsync(
            fixture.Root,
            "config", "get", "tmdb_api_key", "--format", "json");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        result.StandardOutput.Should().Contain("discovered .mediamatch.json")
            .And.Contain("overrides");
        get.ExitCode.Should().Be(0, get.StandardError);
        get.StandardOutput.Should().NotContain("synthetic-file-key");
        (await File.ReadAllTextAsync(file)).Should().Be(fileBefore);
        File.Exists(Path.Combine(fixture.SettingsDirectory, "settings.json")).Should().BeTrue();
    }

    [Fact]
    public async Task FileOverlayUsesDefaultsNotPersistedProfile()
    {
        using var fixture = new ConfigurationProcessFixture();
        var settings = Path.Combine(fixture.SettingsDirectory, "settings.json");
        await File.WriteAllTextAsync(settings,
            "{\"ApiKeys\":{\"OmdbApiKey\":\"SYNTHETIC-PERSISTED-KEY\"},\"OutputFolders\":{\"MoviesRoot\":\"persisted-root\"}}");
        var file = Path.Combine(fixture.Root, "file.json");
        await File.WriteAllTextAsync(file,
            "{\"plex_sections\":\"Movies,TV\",\"movies_root\":\"synthetic-file-root\"}");

        var result = await fixture.RunAsync(
            fixture.Root,
            "config", "list", "--config-path", file, "--format", "json");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        result.StandardOutput.Should().NotContain("SYNTHETIC-PERSISTED-KEY");
        result.StandardOutput.Should().Contain("synthetic-file-root");
    }

    private static void AssertSecretRedacted(ProcessResult result)
    {
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("items").GetProperty("value").GetString()
            .Should().Be("****");
    }

    private static async Task<string> Sha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        var bytes = await SHA256.HashDataAsync(stream);
        return Convert.ToHexString(bytes);
    }

    private static async Task<Dictionary<string, string>> SnapshotFilesAsync(string directory)
    {
        var snapshot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directory))
            return snapshot;
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            snapshot[Path.GetRelativePath(directory, file)] = await Sha256Async(file);
        }
        return snapshot;
    }

    private sealed class ConfigurationProcessFixture : IDisposable
    {
        public ConfigurationProcessFixture()
        {
            Root = Directory.CreateTempSubdirectory("MediaMatch_config_foundation_").FullName;
            SettingsDirectory = Path.Combine(Root, "settings");
            LogDirectory = Path.Combine(Root, "logs");
            Directory.CreateDirectory(SettingsDirectory);
            Directory.CreateDirectory(LogDirectory);
        }

        public string Root { get; }
        public string SettingsDirectory { get; }
        public string LogDirectory { get; }

        public async Task<ProcessResult> RunAsync(
            string workingDirectory,
            params string[] arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = workingDirectory,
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
            return new ProcessResult(process.ExitCode, await stdout, await stderr);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
}
