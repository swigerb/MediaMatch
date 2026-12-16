using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;

namespace MediaMatch.Commands.Tests;

public sealed class ConfigurationFoundationRegressionTests
{
    [Theory]
    [InlineData("local_only")]
    [InlineData("legacy")]
    [InlineData("detect_only")]
    public void Unsupported_LocalOnlyConfigurationAlias_RemainsInvocationOnly(string key)
    {
        var settings = new AppSettings();

        var act = () => CommandConfigurationKeys.Set(settings, key, "true");

        act.Should().Throw<ArgumentException>()
            .WithMessage(
                $"Configuration key '{key}' is an invocation-only directive and cannot be a default.*");
    }

    [Fact]
    public void AnimeConfigurationKeys_RoundTripThroughTypedSettings()
    {
        var settings = new AppSettings();

        CommandConfigurationKeys.Set(settings, "anime_title_language", "romaji");
        CommandConfigurationKeys.Set(settings, "anime_api", "jikan");

        CommandConfigurationKeys.Get(settings, "anime_title_language")
            .Should().Be("romaji");
        CommandConfigurationKeys.Get(settings, "anime_api").Should().Be("jikan");
        CommandConfigurationKeys.All.Should()
            .Contain(["anime_title_language", "anime_api"]);
    }

    [Theory]
    [InlineData("movie_pattern")]
    [InlineData("series_pattern")]
    [InlineData("anime_pattern")]
    [InlineData("music_pattern")]
    public void Set_UnbalancedRenamePattern_RejectsWithoutChangingSettings(string key)
    {
        var settings = new AppSettings();
        var original = CommandConfigurationKeys.Get(settings, key);

        var act = () => CommandConfigurationKeys.Set(settings, key, "{n");

        act.Should().Throw<ArgumentException>()
            .WithMessage("*Invalid pattern*Unbalanced*");
        CommandConfigurationKeys.Get(settings, key).Should().Be(original);
    }

    [Theory]
    [InlineData("movie")]
    [InlineData("series")]
    [InlineData("anime")]
    [InlineData("music")]
    public void StoredMalformedRenamePattern_FailsClosedWithoutFallback(string mediaKind)
    {
        var settings = new AppSettings();
        switch (mediaKind)
        {
            case "movie":
                settings.RenamePatterns.MoviePattern = "{n";
                break;
            case "series":
                settings.RenamePatterns.SeriesPattern = "{n";
                break;
            case "anime":
                settings.RenamePatterns.AnimePattern = "{n";
                break;
            case "music":
                settings.MusicRenamePattern = "{n";
                break;
        }

        var errors = CommandRenamePatternValidator.Validate(settings);

        errors.Should().ContainSingle()
            .Which.Should().Contain("Invalid pattern")
            .And.Contain("Unbalanced");
    }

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ParseConfiguration_ResponseCommentsQuotedPathsAndNestedIncludes_AreParsed(bool nested)
    {
        using var invocation = new TestDirectory();
        var response = Path.Combine(invocation.Path, "quoted response.rsp");
        var nestedResponse = Path.Combine(invocation.Path, "nested response.rsp");
        File.WriteAllText(
            response,
            nested
                ? "# response comment\n@\"nested response.rsp\""
                : "# response comment\n--config-path \"synthetic file.json\"");
        if (nested)
        {
            File.WriteAllText(
                nestedResponse,
                "# nested comment\n--config-path \"synthetic file.json\"");
        }

        var parsed = MediaMatchCommandLine.ParseConfiguration(
            ["config", "list", "@" + response],
            invocation.Path);

        parsed.Errors.Should().BeEmpty();
        parsed.Configuration.ConfigurationPath.Should().Be("synthetic file.json");
    }

    [Fact]
    public void ParseConfiguration_ResponseNesting32And33_HaveExactDepthContract()
    {
        using var invocation = new TestDirectory();
        var allowed = CreateResponseChain(invocation.Path, 32);
        var allowedParsed = MediaMatchCommandLine.ParseConfiguration(
            ["config", "list", "@" + allowed],
            invocation.Path);
        allowedParsed.Errors.Should().BeEmpty();
        allowedParsed.Configuration.ConfigurationPath.Should().Be("synthetic.json");

        var rejected = CreateResponseChain(invocation.Path, 33);
        var rejectedParsed = MediaMatchCommandLine.ParseConfiguration(
            ["config", "list", "@" + rejected],
            invocation.Path);
        rejectedParsed.Errors.Should().ContainSingle()
            .Which.Should().Be("Response-file nesting exceeds 32 files.");
    }

    [Fact]
    public void ParseConfiguration_CyclicAndUnreadableResponseIncludes_ReturnClearErrors()
    {
        using var invocation = new TestDirectory();
        var first = Path.Combine(invocation.Path, "first.rsp");
        var second = Path.Combine(invocation.Path, "second.rsp");
        var missing = Path.Combine(invocation.Path, "missing.rsp");
        var unreadable = Path.Combine(invocation.Path, "unreadable.rsp");
        File.WriteAllText(first, "@second.rsp");
        File.WriteAllText(second, "@first.rsp");
        Directory.CreateDirectory(unreadable);

        var cycle = MediaMatchCommandLine.ParseConfiguration(
            ["config", "list", "@first.rsp"],
            invocation.Path);
        var missingParsed = MediaMatchCommandLine.ParseConfiguration(
            ["config", "list", "@missing.rsp"],
            invocation.Path);
        var unreadableParsed = MediaMatchCommandLine.ParseConfiguration(
            ["config", "list", "@unreadable.rsp"],
            invocation.Path);

        cycle.Errors.Should().ContainSingle()
            .Which.Should().Be("Response files contain a recursive include.");
        missingParsed.Errors.Should().ContainSingle()
            .Which.Should().Be("A response file could not be read or contains an invalid path.");
        unreadableParsed.Errors.Should().ContainSingle()
            .Which.Should().Be("A response file could not be read or contains an invalid path.");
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
        explicitSnapshot.FilePath.Should().Be(explicitFile);
        explicitSnapshot.RequestedPath.Should().Be(explicitFile);
        nearestSnapshot.Settings.ApiKeys.TmdbApiKey.Should().Be("synthetic-nearest");
        nearestSnapshot.Source.Should().Be(CommandConfigurationSource.File);
        nearestSnapshot.FilePath.Should().Be(
            Path.Combine(project, ".mediamatch.json"));
        explicitRelative.Settings.ApiKeys.TmdbApiKey.Should().Be("synthetic-explicit");
        explicitRelative.Source.Should().Be(CommandConfigurationSource.File);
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
        var project = Directory.CreateDirectory(Path.Combine(root.Path, "synthetic-project")).FullName;
        var home = Directory.CreateDirectory(Path.Combine(project, "synthetic-home")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(home, ".mediamatch.json"),
            """{"tmdb_api_key":"synthetic-home"}""");

        var profileLoads = 0;
        var fromHome = await ResolveAsync(null, project, home, () =>
        {
            profileLoads++;
            return Task.FromResult(new AppSettings
            {
                ApiKeys = new ApiKeySettings { TmdbApiKey = "synthetic-profile-never-selected" }
            });
        });
        fromHome.Source.Should().Be(CommandConfigurationSource.File);
        fromHome.FilePath.Should().Be(Path.Combine(home, ".mediamatch.json"));
        fromHome.Settings.ApiKeys.TmdbApiKey.Should().Be("synthetic-home");
        profileLoads.Should().Be(0);

        File.Delete(Path.Combine(home, ".mediamatch.json"));
        var noFile = await ResolveAsync(null, home, home, () =>
        {
            profileLoads++;
            return Task.FromResult(new AppSettings
            {
                ApiKeys = new ApiKeySettings { TmdbApiKey = "synthetic-profile" }
            });
        });
        noFile.Source.Should().Be(CommandConfigurationSource.Persisted);
        noFile.Settings.ApiKeys.TmdbApiKey.Should().Be("synthetic-profile");
        noFile.FilePath.Should().BeNull();
        profileLoads.Should().Be(1);
    }

    [Theory]
    [InlineData("""{"unknown_SENTINEL_key":"VALUE_SENTINEL"}""", "Unsupported configuration key 'unknown_SENTINEL_key'.")]
    [InlineData("""{"tmdb_api_key":"SECRET_SENTINEL","tmdb-api-key":"duplicate"}""", "defines 'tmdb_api_key' more than once")]
    [InlineData("""{"movies_root":{"bad":"OBJECT_SENTINEL"}}""", "Configuration key 'movies_root' must contain a string or number")]
    [InlineData("""{"plex_sections":["bad","array"]}""", "Configuration key 'plex_sections' must contain a string or number")]
    [InlineData("""{"plex_url":true}""", "Configuration key 'plex_url' must contain a string or number")]
    [InlineData("""{"cache_duration_minutes":0}""", "invalid key 'cache_duration_minutes'")]
    [InlineData("""{"cache_duration_minutes":"many"}""", "invalid key 'cache_duration_minutes'")]
    [InlineData("{\"tmdb_api_key\":\"SECRET_SENTINEL\",", "contains malformed JSON")]
    [InlineData("[\"NOT\",\"AN\",\"OBJECT_SENTINEL\"]", "must contain a JSON object")]
    public async Task ResolveAsync_InvalidFile_HasExplicitErrorAndNoSecretLeak(
        string json,
        string expectedCategory)
    {
        using var root = new TestDirectory();
        var file = Path.Combine(root.Path, "invalid.json");
        await File.WriteAllTextAsync(file, json);

        var action = () => ResolveAsync(file, root.Path, root.Path,
            () => Task.FromResult(new AppSettings()));

        var exception = await action.Should().ThrowAsync<SettingsPersistenceException>();
        exception.WithMessage("*" + expectedCategory + "*");
        exception.Which.Message.Should().NotContain("SECRET_SENTINEL");
        exception.Which.Message.Should().NotContain("VALUE_SENTINEL");
        exception.Which.Message.Should().NotContain("OBJECT_SENTINEL");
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

    private static string CreateResponseChain(string root, int count)
    {
        for (var index = 0; index < count - 1; index++)
        {
            var current = Path.Combine(root, $"response-{index:D2}.rsp");
            File.WriteAllText(
                current,
                $"@response-{index + 1:D2}.rsp");
        }

        var final = Path.Combine(root, $"response-{count - 1:D2}.rsp");
        File.WriteAllText(final, "--config-path synthetic.json");
        return Path.Combine(root, "response-00.rsp");
    }

    [Fact]
    public void ApplyExplicitOptions_FalseAndReplacementArrays_OverrideDefaults()
    {
        var defaults = new CommandDefaultSettings
        {
            Recursive = true,
            Ignore = ["Default1", "Default2"],
            MediaType = "episode",
            Hits = 25,
            Language = "fr",
            Lowercase = true,
            Scene = true,
            NoGuess = true,
            NoOverwrite = true,
            RenameAction = RenameAction.Copy,
            DryRun = true,
            PostActions = ["script-a", "script-b"],
            ReplacementsBefore = [ReplacementRule.Parse("Default=Wrong")],
            ReplacementsAfter = [ReplacementRule.Parse("Default=Wrong")]
        };
        var request = new RenameRequest(
            Paths: [@"C:\synthetic"],
            Pattern: null,
            MovieFormat: null,
            EpisodeFormat: null,
            OutputRoot: null,
            MovieOutputRoot: null,
            EpisodeOutputRoot: null,
            DryRun: false,
            Recursive: false,
            NoCache: false,
            Preset: null,
            Mask: null,
            IgnorePatterns: [],
            MediaType: null,
            Action: RenameAction.Move,
            PostActions: null,
            SavePlanPath: null,
            PlanPath: null,
            Confirmed: false,
            NoGuess: false,
            NoOverwrite: false,
            Lowercase: false,
            Scene: false,
            Language: "de",
            ReplacementsBefore: [ReplacementRule.Parse("Matrixx=Matrix")],
            ReplacementsAfter: [ReplacementRule.Parse("Release=Final")],
            ProviderSelection: null,
            Hits: 10,
            HitsSpecified: false,
            Output: new CommandOutputOptions())
        {
            ExplicitOptions = CommandOptionPresence.Exact(
                [
                    "recursive",
                    "ignore",
                    "dry_run",
                    "rename_action",
                    "post_actions",
                    "no_guess",
                    "no_overwrite",
                    "lower",
                    "scene",
                    "language",
                    "replace_before",
                    "replace_after"
                ])
        };

        var applied = CommandDefaultsMerger.Apply(
            request,
            new AppSettings { CommandDefaults = defaults })
            .Should().BeOfType<RenameRequest>().Which;

        applied.Recursive.Should().BeFalse();
        applied.IgnorePatterns.Should().BeEmpty();
        applied.DryRun.Should().BeFalse();
        applied.Action.Should().Be(RenameAction.Move);
        applied.PostActions.Should().BeNull();
        applied.NoGuess.Should().BeFalse();
        applied.NoOverwrite.Should().BeFalse();
        applied.Lowercase.Should().BeFalse();
        applied.Scene.Should().BeFalse();
        applied.Language.Should().Be("de");
        applied.ReplacementsBefore.Should().Equal(ReplacementRule.Parse("Matrixx=Matrix"));
        applied.ReplacementsAfter.Should().Equal(ReplacementRule.Parse("Release=Final"));
    }

    [Fact]
    public void Apply_MixedAutoMedia_ComposesBothConfiguredDomainProviders()
    {
        var request = new MatchRequest(
            Paths: ["synthetic"],
            Recursive: false,
            NoCache: false,
            Preset: null,
            Mask: null,
            IgnorePatterns: [],
            MediaType: null,
            ProviderSelection: null,
            Hits: 10,
            DetectOnly: false,
            Language: null,
            Output: new CommandOutputOptions())
        {
            ExplicitOptions = CommandOptionPresence.Exact([])
        };
        var defaults = new AppSettings
        {
            CommandDefaults = new CommandDefaultSettings
            {
                MovieApi = "MovieConfigured",
                EpisodeApi = "EpisodeConfigured"
            }
        };

        var applied = CommandDefaultsMerger.Apply(request, defaults)
            .Should().BeOfType<MatchRequest>().Which;

        applied.ProviderSelection.Should().NotBeNull();
        applied.ProviderSelection!.MovieProvider.Should().Be("MovieConfigured");
        applied.ProviderSelection.EpisodeProvider.Should().Be("EpisodeConfigured");
    }

    [Fact]
    public void ApplyReviewedPlan_PreviewIsGlobalAndMutationDefaults_AreNotInherited()
    {
        using var directory = new TestDirectory();
        var plan = Path.Combine(directory.Path, "reviewed.json");
        File.WriteAllText(plan, "{}");
        var request = new RenameRequest(
            Paths: [],
            Pattern: null,
            MovieFormat: null,
            EpisodeFormat: null,
            OutputRoot: null,
            MovieOutputRoot: null,
            EpisodeOutputRoot: null,
            DryRun: false,
            Recursive: false,
            NoCache: false,
            Preset: null,
            Mask: null,
            IgnorePatterns: [],
            MediaType: null,
            Action: RenameAction.Move,
            PostActions: null,
            SavePlanPath: null,
            PlanPath: plan,
            Confirmed: false,
            NoGuess: false,
            NoOverwrite: true,
            Lowercase: false,
            Scene: false,
            Language: null,
            ReplacementsBefore: [],
            ReplacementsAfter: [],
            ProviderSelection: null,
            Hits: 10,
            HitsSpecified: false,
            Output: new CommandOutputOptions())
        {
            ExplicitOptions = CommandOptionPresence.Exact([])
        };
        var defaults = new AppSettings
        {
            CommandDefaults = new CommandDefaultSettings
            {
                MovieApi = "MovieConfigured",
                EpisodeApi = "EpisodeConfigured",
                DryRun = true,
                NoGuess = true,
                NoOverwrite = false,
                Lowercase = true,
                Scene = true,
                RenameAction = RenameAction.Test,
                PostActions = ["synthetic-post-action"],
                ReplacementsBefore = [ReplacementRule.Parse("Matrixx=Wrong")],
                ReplacementsAfter = [ReplacementRule.Parse("Matrix=Wrong")]
            }
        };

        var applied = CommandDefaultsMerger.Apply(request, defaults)
            .Should().BeOfType<RenameRequest>().Which;

        applied.DryRun.Should().BeTrue();
        applied.NoGuess.Should().BeFalse();
        applied.NoOverwrite.Should().BeTrue();
        applied.ProviderSelection.Should().BeNull();
        applied.Action.Should().Be(RenameAction.Move);
        applied.PostActions.Should().BeNull();
        applied.ReplacementsBefore.Should().BeEmpty();
        applied.ReplacementsAfter.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("=x")]
    [InlineData("foo")]
    public void ReplacementRule_LegacyStringInputs_ParseOrLoadWithoutImplicitLoss(string value)
    {
        if (value.Length == 0)
        {
            var constructor = () => new ReplacementRule("", "x");
            constructor.Should().Throw<ArgumentException>()
                .WithMessage("*SEARCH cannot be empty*");
        }
        else
        {
            var action = () => ReplacementRule.Parse(value);
            action.Should().Throw<ArgumentException>();
        }

        var json = System.Text.Json.JsonSerializer.Serialize(value);
        var rule = System.Text.Json.JsonSerializer.Deserialize<ReplacementRule>(json);
        rule.Should().NotBeNull();
        rule!.ToDelimitedString().Should().Be(value);
        System.Text.Json.JsonSerializer.Serialize(rule).Should().Be(json);
    }

    [Fact]
    public void ReplacementRule_ObjectAndLookbehind_AreTypedAndRoundTrippable()
    {
        var rules = new[]
        {
            new ReplacementRule(@"(?<=Season )0", ""),
            new ReplacementRule("A=B", "C")
        };
        var json = System.Text.Json.JsonSerializer.Serialize(rules);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var values = document.RootElement.EnumerateArray().ToArray();
        values.Should().HaveCount(2);
        values[0].EnumerateObject()
            .Single(property => property.Name == "search").Value.GetString()
            .Should().Be(@"(?<=Season )0");
        values[0].EnumerateObject()
            .Single(property => property.Name == "replace").Value.GetString()
            .Should().Be("");
        values[1].EnumerateObject()
            .Single(property => property.Name == "search").Value.GetString()
            .Should().Be("A=B");
        values[1].EnumerateObject()
            .Single(property => property.Name == "replace").Value.GetString()
            .Should().Be("C");
    }

    [Fact]
    public void SetJsonReplacementObject_SearchContainingEquals_IsAcceptedAndTyped()
    {
        var settings = new AppSettings
        {
            CommandDefaults = new CommandDefaultSettings
            {
                ReplacementsBefore = [ReplacementRule.Parse("Existing=Keep")]
            }
        };
        using var document = System.Text.Json.JsonDocument.Parse(
            """{"A=B":"C"}""");

        CommandConfigurationKeys.SetJson(
            settings,
            "replace_before",
            document.RootElement);

        settings.CommandDefaults.ReplacementsBefore
            .Should().ContainSingle()
            .Which.Should().Be(new ReplacementRule("A=B", "C"));
    }

    [Fact]
    public void SetJsonReplacementObject_EncodedEqualsSearch_IsAccepted()
    {
        var settings = new AppSettings();
        using var document = System.Text.Json.JsonDocument.Parse(
            """{"A\\x3D":"C"}""");

        CommandConfigurationKeys.SetJson(
            settings,
            "replace_before",
            document.RootElement);

        settings.CommandDefaults.ReplacementsBefore
            .Should().Equal(ReplacementRule.Parse(@"A\x3D=C"));
        RenamePathTransformer.ValidateReplacementRules(
                settings.CommandDefaults.ReplacementsBefore)
            .Should().BeEmpty();

        using var arrayDocument = System.Text.Json.JsonDocument.Parse(
            """["B\\x3D=D"]""");
        CommandConfigurationKeys.SetJson(
            settings,
            "replace_before",
            arrayDocument.RootElement);

        settings.CommandDefaults.ReplacementsBefore
            .Should().Equal(ReplacementRule.Parse(@"B\x3D=D"));
        RenamePathTransformer.ValidateReplacementRules(
                settings.CommandDefaults.ReplacementsBefore)
            .Should().BeEmpty();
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
