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
        await File.WriteAllTextAsync(file,
            "{\"tmdb_api_key\":\"SYNTHETIC-FILE-KEY\",\"movie_pattern\":\"SYNTHETIC-FILE-PATTERN\"}");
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

        var directPattern = await fixture.RunAsync(
            invocation,
            "config", "get", "movie_pattern", "--config-path", file, "--format", "json");
        directPattern.ExitCode.Should().Be(0, directPattern.StandardError);
        GetJsonValue(directPattern).Should().Be("SYNTHETIC-FILE-PATTERN");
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

        foreach (var result in new[] { spaced, boolean, responseResult })
        {
            using var document = JsonDocument.Parse(result.StandardOutput);
            var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
            items.Should().Contain(item =>
                item.GetProperty("key").GetString() == "omdb_api_key" &&
                item.GetProperty("value").GetString() == "<not set>");
        }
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

    [Theory]
    [InlineData("""{"unknown_SENTINEL_key":"VALUE_SENTINEL"}""", "Unsupported configuration key")]
    [InlineData("""{"tmdb_api_key":"SECRET_SENTINEL","tmdb-api-key":"duplicate"}""", "more than once")]
    [InlineData("""{"movies_root":{"bad":"OBJECT_SENTINEL"}}""", "must be a string or number")]
    [InlineData("""{"cache_duration_minutes":0}""", "invalid key 'cache_duration_minutes'")]
    [InlineData("{\"tmdb_api_key\":\"SECRET_SENTINEL\",", "malformed JSON")]
    [InlineData("[\"NOT\",\"AN\",\"OBJECT_SENTINEL\"]", "must contain a JSON object")]
    public async Task StrictInvalidFiles_ReturnExactCategoryAndNoSentinelValues(
        string json,
        string expectedCategory)
    {
        using var fixture = new ConfigurationProcessFixture();
        var file = Path.Combine(fixture.Root, "strict-invalid.json");
        await File.WriteAllTextAsync(file, json);

        var result = await fixture.RunAsync(
            fixture.Root,
            "config", "list", "--config-path", file, "--format", "json");

        result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        (result.StandardOutput + result.StandardError).Should().Contain(expectedCategory);
        (result.StandardOutput + result.StandardError)
            .Should().NotContain("SECRET_SENTINEL")
            .And.NotContain("VALUE_SENTINEL")
            .And.NotContain("OBJECT_SENTINEL");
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
        await File.WriteAllTextAsync(file,
            "{\"tmdb_api_key\":\"synthetic-file-key\",\"movie_pattern\":\"synthetic-file-pattern\"}");
        var fileBefore = await Sha256Async(file);

        var result = await fixture.RunAsync(
            fixture.Root,
            "config", "set", "movie_pattern", "synthetic-persisted-pattern",
            "--format", "json");
        var getPersisted = await fixture.RunAsync(
            fixture.Root,
            "config", "get", "movie_pattern", "--format", "json");
        var getShadowed = await fixture.RunAsync(
            fixture.Root,
            "config", "get", "omdb_api_key", "--config-ignore", "--format", "json");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        result.StandardOutput.Should().Contain("discovered .mediamatch.json")
            .And.Contain("overrides");
        getPersisted.ExitCode.Should().Be(0, getPersisted.StandardError);
        GetJsonValue(getPersisted).Should().Be("synthetic-file-pattern");
        getShadowed.ExitCode.Should().Be(0, getShadowed.StandardError);
        GetJsonValue(getShadowed).Should().Be("<not set>");
        (await Sha256Async(file)).Should().Be(fileBefore);
        var settingsFile = Path.Combine(fixture.SettingsDirectory, "settings.json");
        File.Exists(settingsFile).Should().BeTrue();
        using var settingsDocument = JsonDocument.Parse(await File.ReadAllTextAsync(settingsFile));
        settingsDocument.RootElement
            .GetProperty("renamePatterns")
            .GetProperty("moviePattern")
            .GetString()
            .Should().Be("synthetic-persisted-pattern");
    }

    [Fact]
    public async Task FileOverlayUsesDefaultsNotPersistedProfile()
    {
        using var fixture = new ConfigurationProcessFixture();
        var settings = Path.Combine(fixture.SettingsDirectory, "settings.json");
        await File.WriteAllTextAsync(settings,
            "{\"ApiKeys\":{\"OmdbApiKey\":\"SYNTHETIC-PERSISTED-KEY\"},\"RenamePatterns\":{\"MoviePattern\":\"synthetic-persisted-pattern\"},\"OutputFolders\":{\"MoviesRoot\":\"persisted-root\"}}");
        var file = Path.Combine(fixture.Root, "file.json");
        await File.WriteAllTextAsync(file,
            "{\"plex_sections\":\"Movies,TV\",\"movies_root\":\"synthetic-file-root\",\"movie_pattern\":\"synthetic-file-pattern\"}");
        var settingsBefore = await Sha256Async(settings);
        var fileBefore = await Sha256Async(file);

        var result = await fixture.RunAsync(
            fixture.Root,
            "config", "list", "--config-path", file, "--format", "json");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        result.StandardOutput.Should().NotContain("SYNTHETIC-PERSISTED-KEY");
        result.StandardOutput.Should().Contain("synthetic-file-root")
            .And.Contain("synthetic-file-pattern");
        result.StandardOutput.Should().NotContain("synthetic-persisted-pattern");
        (await Sha256Async(settings)).Should().Be(settingsBefore);
        (await Sha256Async(file)).Should().Be(fileBefore);
    }

    [Fact]
    public async Task RenameExplicitMovieFormatAndDirectoryOverrideConfiguredAndProfile()
    {
        using var fixture = new ConfigurationProcessFixture();
        var input = Directory.CreateDirectory(Path.Combine(fixture.Root, "input")).FullName;
        var movie = Path.Combine(input, "The.Matrix.1999.1080p.mkv");
        var nfo = Path.ChangeExtension(movie, ".nfo");
        await File.WriteAllBytesAsync(movie, [0x43, 0x4c, 0x49, 0x2d, 0x4d, 0x45, 0x44, 0x49, 0x41]);
        await File.WriteAllTextAsync(
            nfo,
            "<movie><title>The Matrix</title><year>1999</year></movie>");

        var explicitOutput = Path.Combine(fixture.Root, "CLI-MOVIE-ROOT");
        var configuredFile = Path.Combine(fixture.Root, "precedence.json");
        await File.WriteAllTextAsync(
            configuredFile,
            """{"movie_pattern":"FILE-{n}-{y}","movies_root":"FILE-MOVIE-ROOT"}""");
        var profile = Path.Combine(fixture.SettingsDirectory, "settings.json");
        await File.WriteAllTextAsync(
            profile,
            """{"renamePatterns":{"moviePattern":"PROFILE-{n}-{y}"},"outputFolders":{"moviesRoot":"PROFILE-MOVIE-ROOT"}}""");

        var movieBefore = await File.ReadAllBytesAsync(movie);
        var nfoBefore = await File.ReadAllBytesAsync(nfo);
        var configBefore = await Sha256Async(configuredFile);
        var profileBefore = await Sha256Async(profile);
        var journal = Path.Combine(fixture.SettingsDirectory, "undo.json");
        var journalBefore = File.Exists(journal) ? await Sha256Async(journal) : null;

        var result = await fixture.RunAsync(
            fixture.Root,
            "rename",
            "--path", movie,
            "--config-path", configuredFile,
            "--movie-format", "CLI-{n}-{y}",
            "--movie-directory", explicitOutput,
            "--dry-run",
            "--format", "json");

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success,
            result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        var movieItem = items.Should().ContainSingle(item =>
            item.GetProperty("original").GetString() == movie &&
            item.GetProperty("success").GetBoolean()).Which;
        movieItem.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        movieItem.GetProperty("newPath").GetString()
            .Should().Be(Path.Combine(explicitOutput, "CLI-The Matrix-1999.mkv"));

        (await File.ReadAllBytesAsync(movie)).Should().Equal(movieBefore);
        (await File.ReadAllBytesAsync(nfo)).Should().Equal(nfoBefore);
        (await Sha256Async(configuredFile)).Should().Be(configBefore);
        (await Sha256Async(profile)).Should().Be(profileBefore);
        Directory.Exists(explicitOutput).Should().BeFalse();
        if (journalBefore is null)
            File.Exists(journal).Should().BeFalse();
        else
            (await Sha256Async(journal)).Should().Be(journalBefore);
    }

    [Fact]
    public async Task NestedResponseAndInvocationCwd_SelectFileNotProcessCwdDecoy()
    {
        using var fixture = new ConfigurationProcessFixture();
        var invocation = Directory.CreateDirectory(Path.Combine(fixture.Root, "invocation")).FullName;
        var file = Path.Combine(invocation, "synthetic file.json");
        await File.WriteAllTextAsync(file,
            "{\"movie_pattern\":\"SYNTHETIC-INVOCATION-PATTERN\"}");
        var decoyName = ".media-match-process-decoy-" + Guid.NewGuid().ToString("N");
        var processDecoy = Path.Combine(Directory.GetCurrentDirectory(), decoyName);
        var invocationNested = Directory.CreateDirectory(
            Path.Combine(invocation, decoyName)).FullName;
        Directory.CreateDirectory(processDecoy);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(invocation, "outer.rsp"),
                "@" + decoyName + "/nested.rsp");
            await File.WriteAllTextAsync(
                Path.Combine(invocationNested, "nested.rsp"),
                "# comment\n--config-path \"synthetic file.json\"");
            await File.WriteAllTextAsync(
                Path.Combine(processDecoy, "nested.rsp"),
                "--config-ignore");

            var nested = await fixture.RunAsync(
                invocation,
                "config", "get", "movie_pattern", "@outer.rsp", "--format", "json");

            nested.ExitCode.Should().Be(0, nested.StandardOutput + nested.StandardError);
            GetJsonValue(nested).Should().Be("SYNTHETIC-INVOCATION-PATTERN");
        }
        finally
        {
            Directory.Delete(processDecoy, recursive: true);
        }
    }

    [Fact]
    public async Task CyclicAndMissingResponseFiles_ReturnExitTwoBeforeExecution()
    {
        using var fixture = new ConfigurationProcessFixture();
        var first = Path.Combine(fixture.Root, "first.rsp");
        var second = Path.Combine(fixture.Root, "second.rsp");
        await File.WriteAllTextAsync(first, "@second.rsp");
        await File.WriteAllTextAsync(second, "@first.rsp");

        var cycle = await fixture.RunAsync(
            fixture.Root,
            "config", "list", "@first.rsp", "--format", "json");
        var missing = await fixture.RunAsync(
            fixture.Root,
            "config", "list", "@missing.rsp", "--format", "json");

        cycle.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        (cycle.StandardOutput + cycle.StandardError).Should().Contain("recursive include");
        missing.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        (missing.StandardOutput + missing.StandardError).Should().Contain("could not be read");
    }

    private static string GetJsonValue(ProcessResult result)
    {
        using var document = JsonDocument.Parse(result.StandardOutput);
        return document.RootElement.GetProperty("items").GetProperty("value").GetString()!;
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
