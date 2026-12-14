using FluentAssertions;
using MediaMatch.Core.Configuration;

namespace MediaMatch.Commands.Tests;

public sealed class ConfigurationFoundationRegressionTests
{
    [Theory]
    [InlineData("--config-path")]
    [InlineData("--config-path:synth.json")]
    [InlineData("@response.rsp")]
    [InlineData("--config-ignore")]
    [InlineData("--config-ignore=true")]
    public void ParseConfiguration_ConfigurationForms_AreParsedBeforeComposition(string form)
    {
        using var invocation = new TestDirectory();
        var args = form switch
        {
            "--config-path" => new[] { "config", "list", "--config-path", "synth.json" },
            "--config-path:synth.json" => new[] { "config", "list", "--config-path:synth.json" },
            "@response.rsp" => new[] { "config", "list", "@response.rsp" },
            "--config-ignore" => new[] { "config", "list", "--config-ignore" },
            _ => new[] { "config", "list", "--config-ignore:true" }
        };
        var response = Path.Combine(invocation.Path, "response.rsp");
        if (form == "@response.rsp")
            File.WriteAllText(response, "--config-path synth.json");

        var parsed = MediaMatchCommandLine.ParseConfiguration(args, invocation.Path);

        parsed.Errors.Should().BeEmpty();
        (form is "--config-ignore" or "--config-ignore=true"
            ? parsed.Configuration.IgnoreConfiguration
            : parsed.Configuration.IgnoreConfiguration == false).Should().BeTrue();
        if (form.StartsWith("--config-path", StringComparison.Ordinal) ||
            form == "@response.rsp")
            parsed.Configuration.ConfigurationPath.Should().Be("synth.json");
    }

    [Fact]
    public void ParseConfiguration_ResponseFileUsesInvocationDirectory()
    {
        using var invocation = new TestDirectory();
        var response = Path.Combine(invocation.Path, "args.rsp");
        File.WriteAllText(response, "--config-path\nsynthetic.json");

        var parsed = MediaMatchCommandLine.ParseConfiguration(
            ["config", "list", "@args.rsp"],
            invocation.Path);

        parsed.Errors.Should().BeEmpty();
        parsed.Configuration.ConfigurationPath.Should().Be("synthetic.json");
    }

    [Fact]
    public void ParseConfiguration_NestedResponseFileUsesInvocationDirectoryWithProcessDecoy()
    {
        using var invocation = new TestDirectory();
        var decoyName = ".config-foundation-decoy-" + Guid.NewGuid().ToString("N");
        var processDecoy = Path.Combine(Directory.GetCurrentDirectory(), decoyName);
        var invocationNested = Path.Combine(invocation.Path, decoyName);
        Directory.CreateDirectory(processDecoy);
        Directory.CreateDirectory(invocationNested);
        try
        {
            var nestedRelative = decoyName + "/nested.rsp";
            var outer = Path.Combine(invocation.Path, "outer.rsp");
            File.WriteAllText(
                outer,
                "@" + nestedRelative);
            File.WriteAllText(
                Path.Combine(invocationNested, "nested.rsp"),
                "--config-path\nsynthetic.json");
            File.WriteAllText(
                Path.Combine(processDecoy, "nested.rsp"),
                "--config-ignore");

            var parsed = MediaMatchCommandLine.ParseConfiguration(
                ["config", "list", "@" + outer],
                invocation.Path);

            parsed.Errors.Should().BeEmpty();
            parsed.Configuration.ConfigurationPath.Should().Be("synthetic.json");
            parsed.Configuration.IgnoreConfiguration.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(processDecoy, recursive: true);
        }
    }

    [Fact]
    public async Task ResolveAsync_ExplicitNearestAndHomePrecedence_UsesSyntheticPaths()
    {
        using var root = new TestDirectory();
        var home = Directory.CreateDirectory(Path.Combine(root.Path, "home")).FullName;
        var project = Directory.CreateDirectory(Path.Combine(root.Path, "project")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(project, "child")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(project, ".mediamatch.json"),
            """{"tmdb_api_key":"synthetic-nearest"}""");
        await File.WriteAllTextAsync(
            Path.Combine(home, ".mediamatch.json"),
            """{"tmdb_api_key":"synthetic-home"}""");
        var explicitFile = Path.Combine(root.Path, "explicit.json");
        await File.WriteAllTextAsync(explicitFile, """{"tmdb_api_key":"synthetic-explicit"}""");
        var persistedLoads = 0;

        var explicitSnapshot = await ResolveAsync(explicitFile, child, home, () =>
        {
            persistedLoads++;
            return Task.FromResult(new AppSettings());
        });
        var nearestSnapshot = await ResolveAsync(null, child, home, () =>
        {
            persistedLoads++;
            return Task.FromResult(new AppSettings());
        });
        var explicitRelative = await ResolveAsync(
            "explicit.json",
            root.Path,
            home,
            () => Task.FromResult(new AppSettings()));

        explicitSnapshot.Source.Should().Be(CommandConfigurationSource.File);
        explicitSnapshot.Settings.ApiKeys.TmdbApiKey.Should().Be("synthetic-explicit");
        nearestSnapshot.Settings.ApiKeys.TmdbApiKey.Should().Be("synthetic-nearest");
        explicitRelative.Settings.ApiKeys.TmdbApiKey.Should().Be("synthetic-explicit");
        persistedLoads.Should().Be(0);
    }

    [Fact]
    public async Task ResolveAsync_IgnoreAndNoDiscoveredFile_LoadNeitherProfileNorLegacy()
    {
        using var root = new TestDirectory();
        var profileLoads = 0;

        var ignored = await ResolveAsync(null, root.Path, root.Path, () =>
        {
            profileLoads++;
            return Task.FromResult(new AppSettings());
        }, ignore: true);
        var persisted = await ResolveAsync(null, root.Path, root.Path, () =>
        {
            profileLoads++;
            return Task.FromResult(new AppSettings
            {
                ApiKeys = new ApiKeySettings { TmdbApiKey = "synthetic-persisted" }
            });
        });

        ignored.Source.Should().Be(CommandConfigurationSource.Defaults);
        ignored.Settings.ApiKeys.TmdbApiKey.Should().BeEmpty();
        persisted.Source.Should().Be(CommandConfigurationSource.Persisted);
        persisted.Settings.ApiKeys.TmdbApiKey.Should().Be("synthetic-persisted");
        profileLoads.Should().Be(1);
    }

    [Fact]
    public async Task ResolveAsync_HomeFileAndVisitedHomeWorkWithoutRealHome()
    {
        using var root = new TestDirectory();
        var home = Directory.CreateDirectory(Path.Combine(root.Path, "synthetic-home")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(home, ".mediamatch.json"),
            """{"tmdb_api_key":"synthetic-home"}""");

        var fromHomeDescendant = await ResolveAsync(null, home, home, () =>
            Task.FromResult(new AppSettings()));
        var visitedHome = await ResolveAsync(null, home, home, () =>
            Task.FromResult(new AppSettings()));
        visitedHome.Settings.ApiKeys.TmdbApiKey.Should().Be("synthetic-home");

        File.Delete(Path.Combine(home, ".mediamatch.json"));
        var noFile = await ResolveAsync(null, home, home, () =>
            Task.FromResult(new AppSettings
            {
                ApiKeys = new ApiKeySettings { TmdbApiKey = "synthetic-profile" }
            }));

        fromHomeDescendant.Settings.ApiKeys.TmdbApiKey.Should().Be("synthetic-home");
        noFile.Source.Should().Be(CommandConfigurationSource.Persisted);
    }

    [Theory]
    [InlineData("""{"unknown_SENTINEL_key":"value"}""", "unknown_SENTINEL_key")]
    [InlineData("""{"tmdb_api_key":"SECRET_SENTINEL","tmdb-api-key":"duplicate"}""", "SECRET_SENTINEL")]
    [InlineData("""{"movies_root":{"bad":"object"}}""", "movies_root")]
    [InlineData("""{"plex_sections":["bad","array"]}""", "plex_sections")]
    [InlineData("""{"plex_url":true}""", "plex_url")]
    [InlineData("""{"cache_duration_minutes":0}""", "cache_duration_minutes")]
    [InlineData("""{"cache_duration_minutes":"many"}""", "cache_duration_minutes")]
    [InlineData("{\"tmdb_api_key\":\"SECRET_SENTINEL\",", "SECRET_SENTINEL")]
    [InlineData("[\"not\",\"an\",\"object\"]", "SECRET_SENTINEL")]
    public async Task ResolveAsync_InvalidFile_HasExplicitErrorAndNoSecretLeak(
        string json,
        string secret)
    {
        using var root = new TestDirectory();
        var file = Path.Combine(root.Path, "invalid.json");
        await File.WriteAllTextAsync(file, json);

        var action = () => ResolveAsync(file, root.Path, root.Path,
            () => Task.FromResult(new AppSettings()));

        var exception = await action.Should().ThrowAsync<SettingsPersistenceException>();
        exception.WithMessage("*" + (json.TrimStart().StartsWith('[')
            ? "must contain a JSON object"
            : secret == "unknown_SENTINEL_key" || secret == "movies_root" ||
              secret == "plex_sections" || secret == "plex_url" ||
              secret == "cache_duration_minutes"
                ? secret
                : "invalid") + "*");
        exception.Which.Message.Should().NotContain("SECRET_SENTINEL");
    }

    [Fact]
    public async Task ResolveAsync_MissingExplicitFile_ReturnsExplicitError()
    {
        using var root = new TestDirectory();
        var action = () => ResolveAsync(
            "missing.json",
            root.Path,
            root.Path,
            () => Task.FromResult(new AppSettings()));

        await action.Should().ThrowAsync<SettingsPersistenceException>()
            .WithMessage("*Explicit configuration file not found*missing.json*");
    }

    [Fact]
    public async Task ResolveAsync_SupportedValuesAndRelativeRoots_AreNormalized()
    {
        using var root = new TestDirectory();
        var file = Path.Combine(root.Path, "supported.json");
        await File.WriteAllTextAsync(file, """
            {
              "tmdb_api_key": "synthetic-key",
              "cache_duration_minutes": 45,
              "plex_sections": "Movies,TV",
              "movies_root": "library/movies",
              "series_root": "library/series"
            }
            """);

        var snapshot = await ResolveAsync(file, root.Path, root.Path,
            () => Task.FromResult(new AppSettings()));

        snapshot.Settings.ApiKeys.TmdbApiKey.Should().Be("synthetic-key");
        snapshot.Settings.CacheDurationMinutes.Should().Be(45);
        snapshot.Settings.Plex.LibrarySectionIds.Should().Equal("Movies", "TV");
        snapshot.Settings.OutputFolders.MoviesRoot
            .Should().Be(Path.Combine(root.Path, "library", "movies"));
        snapshot.Settings.OutputFolders.SeriesRoot
            .Should().Be(Path.Combine(root.Path, "library", "series"));
    }

    [Fact]
    public void Validate_ConfigSetAndIgnoreCombos_AreRejected()
    {
        CommandConfigurationResolver.Validate(
            "explicit.json", false, "config set")
            .Should().Contain("--config-path");
        CommandConfigurationResolver.Validate(
            null, true, "config set")
            .Should().Contain("--config-ignore");
        CommandConfigurationResolver.Validate(
            "explicit.json", true, "config list")
            .Should().Contain("cannot be combined");
    }

    private static Task<CommandConfigurationSnapshot> ResolveAsync(
        string? path,
        string workingDirectory,
        string home,
        Func<Task<AppSettings>> load,
        bool ignore = false) =>
        CommandConfigurationResolver.ResolveAsync(
            path,
            ignore,
            workingDirectory,
            _ => load(),
            homeDirectory: home);

    private sealed class TestDirectory : IDisposable
    {
        public TestDirectory()
        {
            Path = Directory.CreateTempSubdirectory("MediaMatch_config_test_").FullName;
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
