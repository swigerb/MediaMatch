using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediaMatch.Tests;

namespace MediaMatch.CLI.Tests.E2E;

/// <summary>
/// End-to-end safety contract: read-only commands never touch the media tree, reviewed plans are the
/// only non-interactive apply path, and undo restores the exact tree with a matching audit trail.
/// </summary>
public sealed class CliSafetyE2ETests
{
    [Fact]
    public async Task Context_OverridesAllKeysForOneInvocationAndResetsSavedValues()
    {
        using var host = new CliE2EHost();
        var initial = await ReadContextAsync();
        var set = await host.RunAsync("context", "set", "provider.episode", "tvmaze", "-o", "json");
        set.ExitCode.Should().Be(0, set.ToString());
        E2EContract.Envelope(set, "save episode provider");
        var saved = E2EContract.Envelope(
            await host.RunAsync("context", "get", "provider.episode", "-o", "json"), "saved episode provider")
            .GetProperty("items");
        E2EContract.ShouldMatchSchema(saved, "context-get", "provider.episode");
        saved.GetProperty("value").GetString().Should().Be("tvmaze");

        var overrides = new Dictionary<string, string>
        {
            ["MEDIAMATCH_PROVIDER_MOVIE"] = "wikidata",
            ["MEDIAMATCH_PROVIDER_EPISODE"] = "tvdb",
            ["MEDIAMATCH_FORMAT_MOVIE"] = "Movie {n}",
            ["MEDIAMATCH_FORMAT_EPISODE"] = "Episode {n}",
            ["MEDIAMATCH_ROOT_MOVIE"] = host.Library,
            ["MEDIAMATCH_ROOT_EPISODE"] = host.Media,
            ["MEDIAMATCH_MEDIA_DIR"] = host.Root,
            ["MEDIAMATCH_ACTION"] = "copy",
            ["MEDIAMATCH_LANGUAGE"] = "de"
        };
        var effective = await ReadContextAsync(overrides);
        effective.EnumerateArray().Select(item => item.GetProperty("environmentVariable").GetString())
            .Should().BeEquivalentTo(overrides.Keys);
        foreach (var item in effective.EnumerateArray())
        {
            var variable = item.GetProperty("environmentVariable").GetString()!;
            item.GetProperty("source").GetString().Should().Be("environment", variable);
            item.GetProperty("value").GetString().Should().Be(overrides[variable], variable);
        }

        var persisted = await ReadContextAsync();
        persisted.EnumerateArray().Single(item => item.GetProperty("key").GetString() == "provider.episode")
            .GetProperty("value").GetString().Should().Be("tvmaze");
        var unset = await host.RunAsync("context", "unset", "--all", "-o", "json");
        unset.ExitCode.Should().Be(0, unset.ToString());
        E2EContract.Envelope(unset, "reset context");
        JsonElement.DeepEquals(initial, await ReadContextAsync()).Should().BeTrue();
        host.NetworkAttempts.Should().Be(0);

        async Task<JsonElement> ReadContextAsync(IReadOnlyDictionary<string, string>? environment = null)
        {
            var run = await host.RunAsync(["context", "get", "-o", "json"], environment);
            run.ExitCode.Should().Be(0, run.ToString());
            var items = E2EContract.Envelope(run, "context get").GetProperty("items");
            E2EContract.ShouldMatchSchema(items, "context-get", "all context keys");
            return items;
        }
    }

    [Fact]
    public async Task Rename_ExplicitOptionsOverrideEnvironmentAndSavedDestinations()
    {
        using var host = new CliE2EHost();
        var movie = await host.CreateMovieAsync();
        var episode = await CreateEpisodeAsync(host);
        var savedRoot = Path.Combine(host.Root, "saved");
        await host.WriteSettingsAsync(settings =>
        {
            settings.OutputFolders.MoviesRoot = settings.OutputFolders.SeriesRoot = savedRoot;
            settings.RenamePatterns.MoviePattern = settings.RenamePatterns.SeriesPattern = "Saved-{n}";
            settings.CommandDefaults.MediaDirectory = host.Library;
        });
        var before = Trees(host);
        foreach (var (type, path, title) in new[] { ("movie", movie, "The Matrix"), ("episode", episode, "Offline Show") })
        {
            var suffix = type.ToUpperInvariant();
            var environment = new Dictionary<string, string>
            {
                [$"MEDIAMATCH_FORMAT_{suffix}"] = "Environment-{n}",
                [$"MEDIAMATCH_ROOT_{suffix}"] = Path.Combine(host.Root, "environment"),
                ["MEDIAMATCH_MEDIA_DIR"] = host.Media,
                ["MEDIAMATCH_ACTION"] = "copy"
            };
            var plan = Path.Combine(host.Root, $"{type}.json");
            var run = await host.RunAsync(
                ["rename", path, "--media", type, $"--{type}-format", "Explicit-{n}",
                    $"--{type}-directory", host.Library, "--action", "move", "--save-plan", plan, "-o", "json"],
                environment);
            run.ExitCode.Should().Be(0, run.ToString());
            var envelope = E2EContract.Envelope(run, $"explicit {type} settings");
            envelope.TryGetProperty("context", out _).Should().BeFalse();
            var review = envelope.GetProperty("items");
            review.GetProperty("action").GetString().Should().Be("Move");
            review.GetProperty("outputRoot").GetString().Should().Be(host.Library);
            var primary = review.GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("original").GetString() == path);
            primary.GetProperty("newPath").GetString().Should().Be(Path.Combine(host.Library, $"Explicit-{title}.mkv"));
        }

        Trees(host).Should().Be(before);
        host.NetworkAttempts.Should().Be(0);
    }

    [SymlinkFact]
    public async Task SavePlan_LinkedOutputRoot_ExplainsRefusalWithoutWriting()
    {
        using var host = new CliE2EHost();
        var movie = await host.CreateMovieAsync();
        var linked = Path.Combine(host.Root, "linked");
        Directory.CreateSymbolicLink(linked, host.Library);
        var plan = Path.Combine(host.Root, "plan.json");
        var before = Trees(host);

        var run = await host.RunAsync("rename", movie, "--output-root", linked, "--save-plan", plan, "-o", "json");

        run.ExitCode.Should().Be(2, run.ToString());
        E2EContract.Envelope(run, "linked output root").GetProperty("errors")[0]
            .GetString().Should().Contain("symbolic link or reparse point");
        File.Exists(plan).Should().BeFalse();
        File.Exists(host.AuditLogPath).Should().BeFalse();
        Trees(host).Should().Be(before);
        host.NetworkAttempts.Should().Be(0);
    }

    [Fact]
    public async Task Scan_OutputAliasesAndContext_PreserveOneJsonDocument()
    {
        using var host = new CliE2EHost();
        await host.SeedAsync();
        var canonical = await host.RunAsync("scan", host.Media, "-o", "json");
        canonical.ExitCode.Should().Be(0, canonical.ToString());
        var expected = E2EContract.Envelope(canonical, "scan -o json");
        foreach (var run in new[]
                 {
                     await host.RunAsync("scan", host.Media, "--format", "json"),
                     await host.RunAsync("scan", host.Media, "--json"),
                     await host.RunAsync(["scan", host.Media], new Dictionary<string, string> { ["MEDIAMATCH_OUTPUT"] = "json" })
                 })
        {
            run.StandardOutput.Should().Be(canonical.StandardOutput);
            E2EContract.Envelope(run, "JSON alias");
        }

        var compact = await host.RunAsync("scan", host.Media, "-o", "json-compact");
        compact.StandardOutput.TrimEnd().Should().NotContainAny("\r", "\n");
        JsonElement.DeepEquals(expected, E2EContract.Envelope(compact, "compact scan")).Should().BeTrue();

        var set = await host.RunAsync("context", "set", "media_dir", host.Media, "-o", "json");
        set.ExitCode.Should().Be(0, set.ToString());
        E2EContract.Envelope(set, "context set media_dir");
        var inferred = E2EContract.Envelope(await host.RunAsync("scan", "-o", "json"), "pathless scan");
        inferred.GetProperty("context").GetProperty("mediaDir").GetString().Should().Be(host.Media);
        JsonElement.DeepEquals(inferred.GetProperty("items"), expected.GetProperty("items")).Should().BeTrue();
        var explicitPath = E2EContract.Envelope(await host.RunAsync("scan", host.Library, "-o", "json"), "explicit scan");
        explicitPath.TryGetProperty("context", out _).Should().BeFalse();
        explicitPath.GetProperty("items").GetArrayLength().Should().Be(0);
        host.NetworkAttempts.Should().Be(0);
    }

    [Theory]
    [InlineData(true, "partial")]
    [InlineData(false, "error")]
    public async Task RenameDryRun_UnsafeDestination_ReportsFileFailuresWithoutChanges(bool includeMovie, string status)
    {
        using var host = new CliE2EHost();
        var movie = includeMovie ? await host.CreateMovieAsync() : null;
        var episode = await CreateEpisodeAsync(host);
        var before = Trees(host);

        var run = await host.RunAsync("rename", host.Media, "--output-root", host.Library,
            "--episode-format", "../{n}", "--dry-run", "-o", "json");

        run.ExitCode.Should().Be(1, run.ToString());
        var envelope = E2EContract.Envelope(run, "unsafe episode destination");
        envelope.GetProperty("status").GetString().Should().Be(status);
        envelope.GetProperty("errors").GetArrayLength().Should().Be(0);
        var rows = envelope.GetProperty("items").EnumerateArray()
            .ToDictionary(row => row.GetProperty("original").GetString()!);
        if (movie is not null)
            rows[movie].GetProperty("success").GetBoolean().Should().BeTrue();
        rows[episode].GetProperty("success").GetBoolean().Should().BeFalse();
        rows[episode].GetProperty("warnings").EnumerateArray().Select(warning => warning.GetString())
            .Should().Contain("Destination contains a traversal segment '..'.");
        File.Exists(host.AuditLogPath).Should().BeFalse();
        Trees(host).Should().Be(before);
        host.NetworkAttempts.Should().Be(0);
    }

    [Fact]
    public async Task ReadOnlyCommands_LeaveMediaAndLibraryTreesUnchanged()
    {
        using var host = new CliE2EHost();
        await host.SeedAsync();
        await host.RecordBatchAsync();
        var movie = host.Expand(["{movie}"])[0];
        var before = Trees(host);

        foreach (var arguments in new[]
                 {
                     new[] { "scan", host.Media },
                     ["match", movie],
                     ["subtitle", "download", "--path", movie, "--file-id", "123", "--to", host.Library, "--dry-run"],
                     ["rename", movie, "--output-root", host.Library, "--dry-run"],
                     ["rename", movie, "--output-root", host.Library, "--save-plan", Path.Combine(host.Root, "plan.json")],
                     ["undo", host.Expand(["{batch}"])[0]],
                     ["history", "list"],
                     ["context", "get"],
                     ["info"]
                 })
        {
            var run = await host.RunAsync([.. arguments, "-o", "json"], environment: null);
            run.ExitCode.Should().Be(0, run.ToString());
            E2EContract.Envelope(run, string.Join(' ', arguments.Take(2)));
            Trees(host).Should().Be(before, $"'{string.Join(' ', arguments.Take(2))}' is read-only");
        }

        host.NetworkAttempts.Should().Be(0);
        File.Exists(Path.Combine(host.Root, "plan.json")).Should().BeTrue("--save-plan writes only the plan file");
    }

    [Fact]
    public async Task ReviewedPlan_AppliesOnlyWithYes_RefusesTampering_AndUndoRestoresTheTree()
    {
        using var host = new CliE2EHost();
        await host.SeedAsync();
        var movie = host.Expand(["{movie}"])[0];
        var plan = Path.Combine(host.Root, "plan.json");
        var original = Trees(host);

        var saved = await host.RunAsync(
            ["rename", movie, "--output-root", host.Library, "--save-plan", plan, "-o", "json"],
            environment: null);
        saved.ExitCode.Should().Be(0, saved.ToString());
        E2EContract.Envelope(saved, "rename --save-plan");

        var unconfirmed = await host.RunAsync(["rename", "--plan", plan, "-o", "json"], environment: null);
        unconfirmed.ExitCode.Should().Be(2, unconfirmed.ToString());
        E2EContract.Envelope(unconfirmed, "rename --plan without --yes");
        Trees(host).Should().Be(original, "a reviewed plan needs explicit --yes");

        var tampered = Path.Combine(host.Root, "tampered.json");
        await File.WriteAllTextAsync(tampered, RedirectFirstDestination(await File.ReadAllTextAsync(plan), host.Root));
        var refused = await host.RunAsync(["rename", "--plan", tampered, "--yes", "-o", "json"], environment: null);
        refused.ExitCode.Should().Be(2, refused.ToString());
        E2EContract.Envelope(refused, "plan destination outside the output root");
        Trees(host).Should().Be(original, "an edited plan that escapes the output root is refused before any mutation");
        File.Exists(Path.Combine(host.Root, "escaped.mkv")).Should().BeFalse();

        await File.WriteAllTextAsync(tampered, RedirectFirstDestination(await File.ReadAllTextAsync(plan), host.Library));
        var redirected = await host.RunAsync("rename", "--plan", tampered, "--yes", "-o", "json");
        redirected.ExitCode.Should().Be(2, redirected.ToString());
        E2EContract.Envelope(redirected, "edited destination inside the output root");
        Trees(host).Should().Be(original, "a different in-root file was not reviewed");

        var applied = await host.RunAsync(["rename", "--plan", plan, "--yes", "-o", "json"], environment: null);
        applied.ExitCode.Should().Be(0, applied.ToString());
        E2EContract.Envelope(applied, "rename --plan --yes");
        File.Exists(movie).Should().BeFalse("the reviewed move was applied");
        Directory.EnumerateFiles(host.Library, "*.mkv", SearchOption.AllDirectories).Should().ContainSingle();

        var history = E2EContract.Envelope(
            await host.RunAsync(["history", "list", "-o", "json"], environment: null),
            "history list");
        var batchId = history.GetProperty("items")[0].GetProperty("batchId").GetString()!;
        var undone = await host.RunAsync(["undo", batchId, "--yes", "-o", "json"], environment: null);
        undone.ExitCode.Should().Be(0, undone.ToString());
        E2EContract.Envelope(undone, "undo --yes");
        Trees(host).Should().Be(original, "undo restores the exact media and library trees");

        var reverted = E2EContract.Envelope(
            await host.RunAsync("history", "list", "-o", "json"), "history list after undo");
        var batch = reverted.GetProperty("items").EnumerateArray().Single();
        batch.GetProperty("batchId").GetString().Should().Be(batchId);
        batch.GetProperty("undoableCount").GetInt32().Should().Be(0);
        var details = E2EContract.Envelope(
            await host.RunAsync("history", "show", batchId, "-o", "json"), "history show after undo");
        details.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("state").GetString())
            .Should().Equal("undone", "undone");

        var again = await host.RunAsync(["undo", batchId, "--yes", "-o", "json"], environment: null);
        again.ExitCode.Should().Be(0, "a repeated undo is a no-op");
        E2EContract.Envelope(again, "repeated undo");
        Trees(host).Should().Be(original);

        var lines = AuditLines(host);
        lines.Select(line => line.GetProperty("event").GetString())
            .Should().Equal("plan", "apply", "undo");
        foreach (var line in lines)
        {
            E2EContract.ShouldMatchSchema(line, "audit-line", "rename-audit.jsonl");
            line.GetProperty("host").GetString().Should().Be("cli");
            foreach (var item in line.GetProperty("items").EnumerateArray())
            {
                item.GetProperty("from").GetString().Should().NotContainAny("/", "\\");
                item.GetProperty("to").GetString().Should().NotContainAny("/", "\\");
            }
        }
        lines.Select(line => line.GetProperty("batchId").GetString())
            .Should().AllBe(batchId, "the audit batch is the undo session");
        var undo = lines.Last(line => line.GetProperty("event").GetString() == "undo");
        var undoItems = undo.GetProperty("items").EnumerateArray().ToArray();
        undoItems.Select(item => item.GetProperty("result").GetString()).Should().AllBe("undone");
        undoItems.Select(item => item.GetProperty("to").GetString())
            .Should().BeEquivalentTo(
                [Path.GetFileName(movie), Path.GetFileName(Path.ChangeExtension(movie, ".nfo"))],
                "audit from/to must be file names only");
        host.NetworkAttempts.Should().Be(0);
    }

    [Fact]
    public async Task ReviewedPlan_RefusesSourceChangedAfterReview()
    {
        using var host = new CliE2EHost();
        await host.SeedAsync();
        var movie = host.Expand(["{movie}"])[0];
        var plan = Path.Combine(host.Root, "plan.json");
        var saved = await host.RunAsync("rename", movie, "--output-root", host.Library, "--save-plan", plan, "-o", "json");
        saved.ExitCode.Should().Be(0, saved.ToString());
        E2EContract.Envelope(saved, "save before source change");
        await File.AppendAllTextAsync(movie, " replaced after review");
        var changed = Trees(host);

        var run = await host.RunAsync(["rename", "--plan", plan, "--yes", "-o", "json"], environment: null);

        run.ExitCode.Should().Be(2, run.ToString());
        E2EContract.Envelope(run, "plan with a changed source");
        Trees(host).Should().Be(changed, "a changed source invalidates the reviewed plan");
    }

    [Fact]
    public async Task Undo_RefusesAfterExternalModification()
    {
        using var host = new CliE2EHost();
        await host.SeedAsync();
        var movie = host.Expand(["{movie}"])[0];
        var plan = Path.Combine(host.Root, "plan.json");
        var saved = await host.RunAsync("rename", movie, "--output-root", host.Library, "--save-plan", plan, "-o", "json");
        saved.ExitCode.Should().Be(0, saved.ToString());
        E2EContract.Envelope(saved, "save before external modification");
        var applied = await host.RunAsync("rename", "--plan", plan, "--confirm", "-o", "json");
        applied.ExitCode.Should().Be(0, applied.ToString());
        E2EContract.Envelope(applied, "rename --plan --confirm");
        var batchId = E2EContract.Envelope(
                await host.RunAsync(["history", "list", "-o", "json"], environment: null),
                "history list")
            .GetProperty("items")[0].GetProperty("batchId").GetString()!;
        var destination = Directory.EnumerateFiles(host.Library, "*.mkv", SearchOption.AllDirectories).Single();
        await File.AppendAllTextAsync(destination, " edited elsewhere");
        var edited = await File.ReadAllBytesAsync(destination);

        var run = await host.RunAsync(["undo", batchId, "--yes", "-o", "json"], environment: null);

        run.ExitCode.Should().Be(1, run.ToString());
        E2EContract.Envelope(run, "undo after external modification");
        File.Exists(movie).Should().BeFalse("undo never moves a modified file back");
        (await File.ReadAllBytesAsync(destination)).Should().Equal(edited, "undo never overwrites a modified file");
    }

    [Fact]
    public async Task UndoLast_BatchModeRequiresConsent_WhileJsonAloneStillPreviews()
    {
        using var host = new CliE2EHost();
        await host.SeedAsync();
        await host.RecordBatchAsync();
        var before = Trees(host);

        var preview = await host.RunAsync("undo", "--last", "-o", "json");
        preview.ExitCode.Should().Be(0, preview.ToString());
        E2EContract.Envelope(preview, "undo preview").GetProperty("items")[0]
            .GetProperty("preview").GetBoolean().Should().BeTrue();
        foreach (var option in new[] { "--non-interactive", "--batch", "--no-input" })
        {
            var refused = await host.RunAsync("undo", "--last", option, "-o", "json");
            refused.ExitCode.Should().Be(2, refused.ToString());
            var envelope = E2EContract.Envelope(refused, $"undo --last {option}");
            E2EContract.ShouldMatchErrorSnapshot("undo-last-unconfirmed", envelope.GetProperty("errors")[0].GetString()!);
            Trees(host).Should().Be(before);
            File.Exists(host.AuditLogPath).Should().BeFalse();
        }

        var applied = await host.RunAsync("undo", "--last", "--non-interactive", "--confirm", "-o", "json");
        applied.ExitCode.Should().Be(0, applied.ToString());
        E2EContract.Envelope(applied, "batch undo").GetProperty("items")[0]
            .GetProperty("succeeded").GetBoolean().Should().BeTrue();
        (await File.ReadAllTextAsync(Path.Combine(host.Media, "Recorded.2020.mkv"))).Should().Be("recorded");
        var repeated = await host.RunAsync("undo", "--last", "--non-interactive", "--confirm", "-o", "json");
        repeated.ExitCode.Should().Be(0, repeated.ToString());
        E2EContract.Envelope(repeated, "repeat batch undo").GetProperty("items").GetArrayLength().Should().Be(0);
        AuditLines(host).Should().ContainSingle();
        host.NetworkAttempts.Should().Be(0);
    }

    [Fact]
    public async Task RequireConfirmNonInteractive_RefusesDirectApplyAndUnconfirmedUndo()
    {
        using var host = new CliE2EHost();
        await host.SeedAsync();
        await host.RecordBatchAsync();
        var strict = await host.RunAsync("config", "set", "require_confirm_noninteractive", "true", "-o", "json");
        strict.ExitCode.Should().Be(0, strict.ToString());
        E2EContract.Envelope(strict, "configure strict consent");
        var movie = host.Expand(["{movie}"])[0];
        var before = Trees(host);

        var rename = await host.RunAsync(["rename", movie, "--output-root", host.Library, "-o", "json"], environment: null);
        var undo = await host.RunAsync(["undo", host.Expand(["{batch}"])[0], "-o", "json"], environment: null);

        rename.ExitCode.Should().Be(2, rename.ToString());
        E2EContract.Envelope(rename, "rename direct apply");
        undo.ExitCode.Should().Be(2, undo.ToString());
        E2EContract.Envelope(undo, "undo without --yes");
        Trees(host).Should().Be(before, "nothing changes without a reviewed plan or --yes");
        var preview = await host.RunAsync(
            ["rename", movie, "--output-root", host.Library, "--dry-run", "-o", "json"],
            environment: null);
        preview.ExitCode.Should().Be(0, "previews stay available");
        E2EContract.Envelope(preview, "strict rename preview");

        var last = await host.RunAsync("undo", "--last", "-o", "json");
        last.ExitCode.Should().Be(2, last.ToString());
        E2EContract.Envelope(last, "unconfirmed last undo");
        Trees(host).Should().Be(before);
        var applied = await host.RunAsync("undo", "--last", "--yes", "-o", "json");
        applied.ExitCode.Should().Be(0, applied.ToString());
        E2EContract.Envelope(applied, "confirmed last undo");
        (await File.ReadAllTextAsync(Path.Combine(host.Media, "Recorded.2020.mkv"))).Should().Be("recorded");
        Directory.EnumerateFileSystemEntries(host.Library).Should().BeEmpty();
        var restored = Trees(host);
        var repeated = await host.RunAsync("undo", "--last", "--yes", "-o", "json");
        repeated.ExitCode.Should().Be(0, repeated.ToString());
        E2EContract.Envelope(repeated, "repeat of the only undo").GetProperty("items").GetArrayLength().Should().Be(0);
        Trees(host).Should().Be(restored);
        var line = AuditLines(host).Should().ContainSingle().Which;
        E2EContract.ShouldMatchSchema(line, "audit-line", "confirmed last undo");
        line.GetProperty("event").GetString().Should().Be("undo");
        line.GetProperty("batchId").GetString().Should().Be(host.Expand(["{batch}"])[0]);
        host.NetworkAttempts.Should().Be(0);
    }

    [Fact]
    public async Task RenameOutputAlias_WarnsOnStderrAndKeepsStdoutClean()
    {
        using var host = new CliE2EHost();
        await host.SeedAsync();
        var movie = host.Expand(["{movie}"])[0];

        var table = await host.RunAsync(["rename", movie, "--output", host.Library, "--dry-run"], environment: null);
        var json = await host.RunAsync(["rename", movie, "--output", host.Library, "--dry-run", "-o", "json"], environment: null);

        table.ExitCode.Should().Be(0, table.ToString());
        table.StandardError.Should().Contain("'rename --output' is deprecated; use '--output-root'");
        table.StandardOutput.Should().NotContain("deprecated");
        json.ExitCode.Should().Be(0, json.ToString());
        var canonical = await host.RunAsync("rename", movie, "--output-root", host.Library, "--dry-run", "-o", "json");
        canonical.ExitCode.Should().Be(0, canonical.ToString());
        var expected = E2EContract.Envelope(canonical, "rename --output-root -o json").GetProperty("items");
        var actual = E2EContract.Envelope(json, "rename --output -o json").GetProperty("items");
        JsonElement.DeepEquals(expected, actual).Should().BeTrue("both spellings preview the same operations");
        host.NetworkAttempts.Should().Be(0);
    }

    private static async Task<string> CreateEpisodeAsync(CliE2EHost host)
    {
        var episode = Path.Combine(host.Media, "Offline.Show.S01E01.mkv");
        await File.WriteAllTextAsync(episode, "synthetic");
        await File.WriteAllTextAsync(Path.ChangeExtension(episode, ".nfo"),
            "<episodedetails><showtitle>Offline Show</showtitle><season>1</season><episode>1</episode><title>Pilot</title></episodedetails>");
        return episode;
    }

    private static string Trees(CliE2EHost host) =>
        "media:\n" + CliE2EHost.TreeHash(host.Media) + "library:\n" + CliE2EHost.TreeHash(host.Library);

    /// <summary>Substitutes a different destination without changing the reviewed source.</summary>
    private static string RedirectFirstDestination(string planJson, string root)
    {
        var document = JsonNode.Parse(planJson)!;
        var target = Find(document) ?? throw new InvalidOperationException("The plan has no newPath.");
        target.Parent!["newPath"] = Path.Combine(root, "escaped.mkv");
        return document.ToJsonString();

        static JsonNode? Find(JsonNode? node) => node switch
        {
            JsonObject obj when obj.ContainsKey("newPath") => obj["newPath"],
            JsonObject obj => obj.Select(pair => Find(pair.Value)).FirstOrDefault(found => found is not null),
            JsonArray array => array.Select(Find).FirstOrDefault(found => found is not null),
            _ => null
        };
    }

    private static IReadOnlyList<JsonElement> AuditLines(CliE2EHost host) =>
        File.ReadAllLines(host.AuditLogPath)
            .Where(line => line.Length > 0)
            .Select(line =>
            {
                using var document = JsonDocument.Parse(line);
                return document.RootElement.Clone();
            })
            .ToArray();
}
