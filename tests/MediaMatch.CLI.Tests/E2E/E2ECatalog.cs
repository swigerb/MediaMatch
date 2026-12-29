using MediaMatch.Application.Services;
using MediaMatch.CLI.Tests.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Paths;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Sqlite;
using Microsoft.Extensions.Caching.Memory;

namespace MediaMatch.CLI.Tests.E2E;

/// <summary>One process-level exit-code case. Arguments may use {placeholders} from <see cref="CliE2EHost.Expand"/>.</summary>
/// <param name="Name">Stable case name; also the error-snapshot key.</param>
/// <param name="Feature">Command path (from the command tree) or flag the case covers.</param>
/// <param name="Arguments">Arguments before the automatically appended <c>-o json</c>.</param>
/// <param name="ExitCode">Expected exit code.</param>
internal sealed record E2ECase(string Name, string Feature, string[] Arguments, int ExitCode)
{
    /// <summary>Gets the expected envelope <c>command</c>; defaults to <see cref="Feature"/>.</summary>
    public string? EnvelopeCommand { get; init; }

    /// <summary>Gets whether <c>-o json</c> is appended (false for text outputs such as completion scripts).</summary>
    public bool Json { get; init; } = true;

    /// <summary>Gets whether the command may try to reach the network (the proxy still blocks it).</summary>
    public bool Network { get; init; }

    /// <summary>Gets whether a failure message is stable enough to snapshot (false for OS socket text).</summary>
    public bool Snapshot { get; init; } = true;

    /// <summary>Gets the schema for <c>items</c>, if any.</summary>
    public string? ItemsSchema { get; init; }

    /// <summary>Gets extra environment variables for the process.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>Gets setup run before the process starts.</summary>
    public Func<CliE2EHost, Task>? Arrange { get; init; }

    public override string ToString() => Name;
}

internal static class E2ECatalog
{
    /// <summary>
    /// Commands whose published success path needs a live service. CI runs the named
    /// production CLI integrations with offline substitutes instead, not the apphost.
    /// <c>cli-release-verify.yml</c> runs <c>index update</c> and <c>upgrade --check</c> live
    /// against every published apphost; <c>subtitle</c> needs an OpenSubtitles API key.
    /// </summary>
    public static IReadOnlyDictionary<string, string> NetworkOnlySuccess { get; } = new Dictionary<string, string>
    {
        ["subtitle"] = nameof(ProductionEntrypointTests.SubtitleJson_AvailableProductionProvider_MockedHandlerResolvesOpenSubtitles),
        ["index update"] = nameof(ProductionEntrypointTests.IndexCommands_StatusUpdateAndRemoveUseSharedEngineAndSettings),
        ["upgrade"] = nameof(ProductionEntrypointTests.UpgradeCheck_OfflineReleaseResponse_ReportsAvailability)
    };

    /// <summary>Flags and environment variables added by #55-#58 that need their own cases.</summary>
    public static IReadOnlyList<string> Flags { get; } =
    [
        "-o json-compact", "--format/--output-format", "MEDIAMATCH_OUTPUT", "MEDIAMATCH_<KEY>",
        "--no-input", "--confirm", "rename --output-root", "--skill"
    ];

    public static IReadOnlyList<E2ECase> Cases { get; } =
    [
        // Core workflow.
        new("scan-media", "scan", ["scan", "{media}"], 0),
        new("scan-missing-path", "scan", ["scan", "{missing}"], 2),
        new("match-nfo-offline", "match", ["match", "{movie}"], 0),
        new("match-missing-path", "match", ["match", "{missing}"], 2),
        new("rename-dry-run", "rename", ["rename", "{movie}", "--output-root", "{library}", "--dry-run"], 0),
        new("rename-invalid-action", "rename", ["rename", "{movie}", "--action", "teleport"], 2),
        new("undo-list", "undo", ["undo", "--list"], 0),
        new("undo-last-unconfirmed", "undo", ["undo", "--last"], 2)
        {
            Arrange = host => host.WriteSettingsAsync(settings => settings.CommandDefaults.Batch = true)
        },
        new("undo-unknown-session", "undo", ["undo", "{guid}", "--yes"], 1),

        // Configuration (#43) and providers.
        new("config-set", "config set", ["config", "set", "language", "de"], 0),
        new("config-set-unknown-key", "config set", ["config", "set", "nosuch", "x"], 2),
        new("config-get", "config get", ["config", "get", "language"], 0),
        new("config-get-unknown-key", "config get", ["config", "get", "nosuch"], 2),
        new("config-list", "config list", ["config", "list"], 0),
        new("config-list-unknown-option", "config list", ["config", "list", "--bogus"], 2),
        new("config-check", "config check", ["config", "check"], 0),
        new("config-check-unknown-option", "config check", ["config", "check", "--bogus"], 2),
        new("config-dump", "config dump", ["config", "dump"], 0),
        new("config-dump-unknown-option", "config dump", ["config", "dump", "--bogus"], 2),
        new("config-recovery-show", "config recovery show", ["config", "recovery", "show"], 0),
        new("config-recovery-show-unknown-option", "config recovery show", ["config", "recovery", "show", "--bogus"], 2),
        new("providers-list", "providers list", ["providers", "list"], 0),
        new("providers-list-unknown-option", "providers list", ["providers", "list", "--bogus"], 2),
        new("providers-test-keyless", "providers test", ["providers", "test", "tvmaze"], 0),
        new("providers-test-unknown", "providers test", ["providers", "test", "nosuch"], 2),
        new("subtitle-missing-path", "subtitle", ["subtitle", "--language", "en"], 2),
        new("subtitle-download-preview", "subtitle download",
            ["subtitle", "download", "--path", "{movie}", "--file-id", "123", "--to", "{library}", "--dry-run"], 0),
        new("subtitle-download-unconfirmed", "subtitle download",
            ["subtitle", "download", "--path", "{movie}", "--file-id", "123", "--to", "{library}"], 2),
        new("subtitle-download-no-provider", "subtitle download",
            ["subtitle", "download", "--path", "{movie}", "--file-id", "123", "--to", "{library}", "--confirm"], 2),
        new("cache-status", "cache status", ["cache", "status"], 0),
        new("cache-status-unknown-option", "cache status", ["cache", "status", "--bogus"], 2),
        new("cache-clear", "cache clear", ["cache", "clear"], 0),
        new("cache-clear-unknown-option", "cache clear", ["cache", "clear", "--bogus"], 2),
        new("index-status", "index status", ["index", "status"], 0),
        new("index-status-unknown-option", "index status", ["index", "status", "--bogus"], 2),
        new("index-remove-confirmed", "index remove", ["index", "remove", "--yes"], 0),
        new("index-remove-unknown-option", "index remove", ["index", "remove", "--bogus"], 2),
        new("index-remove-declined", "index remove", ["index", "remove"], 130),
        new("index-update-terms-required", "index update", ["index", "update"], 2),

        // #55 history.
        new("history-list", "history list", ["history", "list"], 0) { Arrange = host => host.RecordBatchAsync() },
        new("history-list-invalid-limit", "history list", ["history", "list", "--limit", "0"], 2),
        new("history-show", "history show", ["history", "show", "{batch}"], 0) { Arrange = host => host.RecordBatchAsync() },
        new("history-show-unknown", "history show", ["history", "show", "{guid}"], 1),
        new("history-export-csv", "history export", ["history", "export", "--export-format", "csv", "--to", "{root}/history.csv"], 0)
        {
            Arrange = host => host.RecordBatchAsync()
        },
        new("history-export-existing-destination", "history export", ["history", "export", "--to", "{existing}"], 1),
        new("history-clear-confirmed", "history clear", ["history", "clear", "--yes"], 0) { Arrange = host => host.RecordBatchAsync() },
        new("history-clear-unconfirmed", "history clear", ["history", "clear"], 2),

        // #56 context.
        new("context-get", "context get", ["context", "get"], 0) { ItemsSchema = "context-get" },
        new("context-get-unknown-key", "context get", ["context", "get", "nosuch"], 2),
        new("context-set", "context set", ["context", "set", "provider.episode", "tvmaze"], 0),
        new("context-set-invalid-provider", "context set", ["context", "set", "provider.movie", "nosuch"], 2),
        new("context-unset", "context unset", ["context", "unset", "language"], 0),
        new("context-unset-nothing", "context unset", ["context", "unset"], 2),
        new("context-clear", "context clear", ["context", "clear"], 0),
        new("context-clear-ignored-config", "context clear", ["context", "clear", "--config-ignore"], 2),
        new("context-clear-unknown-option", "context clear", ["context", "clear", "--bogus"], 2),
        new("context-key-list", "context key list", ["context", "key", "list"], 0),
        new("context-key-list-unknown-option", "context key list", ["context", "key", "list", "--bogus"], 2),
        new("context-env-override", "MEDIAMATCH_<KEY>", ["context", "get", "action"], 0)
        {
            EnvelopeCommand = "context get",
            ItemsSchema = "context-get",
            Environment = new Dictionary<string, string> { ["MEDIAMATCH_ACTION"] = "copy" }
        },
        new("context-env-invalid", "MEDIAMATCH_<KEY>", ["context", "get"], 2)
        {
            EnvelopeCommand = "context get",
            Environment = new Dictionary<string, string> { ["MEDIAMATCH_ACTION"] = "teleport" }
        },

        // #57 template, preset, lookup.
        new("template-test", "template test", ["template", "test", "{n} ({y})", "--sample", "movie"], 0),
        new("template-test-invalid", "template test", ["template", "test", "{n"], 2),
        new("preset-list", "preset list", ["preset", "list"], 0),
        new("preset-list-unknown-option", "preset list", ["preset", "list", "--bogus"], 2),
        new("preset-show", "preset show", ["preset", "show", "Movies"], 0)
        {
            Arrange = host => host.WriteSettingsAsync(settings =>
                settings.Presets = [new PresetDefinitionSettings { Name = "Movies", RenamePattern = "{n} ({y})" }])
        },
        new("preset-show-unknown", "preset show", ["preset", "show", "nosuch"], 2),
        new("lookup-movie-local", "lookup movie", ["lookup", "movie", "Dune"], 0),
        new("lookup-movie-unknown-provider", "lookup movie", ["lookup", "movie", "Dune", "--provider", "nosuch"], 2),
        new("lookup-series-cached", "lookup series", ["lookup", "series", "Offline Show", "--provider", "tvmaze"], 0)
        {
            Arrange = host => host.CacheSeriesAsync()
        },
        new("lookup-series-blocked", "lookup series", ["lookup", "series", "Breaking Bad", "--provider", "tvmaze"], 1)
        {
            Network = true
        },
        new("lookup-episodes-cached", "lookup episodes", ["lookup", "episodes", "169", "--provider", "tvmaze", "--season", "2"], 0)
        {
            Arrange = host => host.CacheSeriesAsync()
        },
        new("lookup-episodes-missing-provider", "lookup episodes", ["lookup", "episodes", "169"], 2),
        new("missing-cached", "missing", ["missing", "{shows}", "--provider", "tvmaze"], 0)
        {
            Arrange = host => host.CacheSeriesAsync()
        },
        new("missing-blocked", "missing", ["missing", "{shows}", "--provider", "tvmaze"], 1) { Network = true },
        new("missing-dvd-order", "missing", ["missing", "{shows}", "--provider", "tvmaze", "--order", "dvd"], 2),

        // #58 discovery and lifecycle.
        new("info", "info", ["info"], 0) { ItemsSchema = "info" },
        new("info-unknown-option", "info", ["info", "--bogus"], 2),
        new("upgrade-check-blocked", "upgrade", ["upgrade", "--check"], 1) { Network = true },
        new("completion-bash", "completion", ["completion", "bash"], 0) { Json = false },
        new("completion-unknown-shell", "completion", ["completion", "tcsh"], 2),
        new("skill", "--skill", ["--skill"], 0) { Json = false },
        new("skill-with-command", "--skill", ["--skill", "nosuch"], 2) { EnvelopeCommand = "mediamatch" },

        // Output and non-interactive flags.
        new("output-json-compact", "-o json-compact", ["info", "-o", "json-compact"], 0) { Json = false, EnvelopeCommand = "info" },
        new("output-format-invalid", "-o json-compact", ["info", "-o", "yaml"], 2) { Json = false, EnvelopeCommand = "info" },
        new("output-format-alias", "--format/--output-format", ["info", "--output-format", "json"], 0) { Json = false, EnvelopeCommand = "info" },
        new("output-format-alias-invalid", "--format/--output-format", ["info", "--format", "xml", "--json"], 2)
        {
            Json = false,
            EnvelopeCommand = "info"
        },
        new("output-env-json", "MEDIAMATCH_OUTPUT", ["info"], 0)
        {
            Json = false,
            EnvelopeCommand = "info",
            Environment = new Dictionary<string, string> { ["MEDIAMATCH_OUTPUT"] = "json" }
        },
        new("output-env-invalid", "MEDIAMATCH_OUTPUT", ["info"], 2)
        {
            Json = false,
            EnvelopeCommand = "info",
            Environment = new Dictionary<string, string> { ["MEDIAMATCH_OUTPUT"] = "yaml" }
        },
        new("output-env-invalid-flag-wins", "MEDIAMATCH_OUTPUT", ["info", "--json"], 0)
        {
            Json = false,
            EnvelopeCommand = "info",
            Environment = new Dictionary<string, string> { ["MEDIAMATCH_OUTPUT"] = "yaml" }
        },
        new("no-input-preview", "--no-input", ["rename", "{movie}", "--dry-run", "--no-input"], 0) { EnvelopeCommand = "rename" },
        new("no-input-clear-refused", "--no-input", ["history", "clear", "--no-input"], 2) { EnvelopeCommand = "history clear" },
        new("confirm-alias-clear", "--confirm", ["history", "clear", "--confirm"], 0) { EnvelopeCommand = "history clear" },
        new("confirm-alias-unknown-batch", "--confirm", ["undo", "{guid}", "--confirm"], 1) { EnvelopeCommand = "undo" },
        new("output-root-preview", "rename --output-root", ["rename", "{movie}", "--output-root", "{library}", "--dry-run"], 0)
        {
            EnvelopeCommand = "rename"
        },
        new("output-root-missing-value", "rename --output-root", ["rename", "{movie}", "-o", "json", "--output-root"], 2)
        {
            Json = false,
            EnvelopeCommand = "rename"
        }
    ];
}

internal sealed partial class CliE2EHost
{
    private readonly Dictionary<string, string> _placeholders = new(StringComparer.Ordinal);

    /// <summary>Creates the default media tree and placeholder values used by catalog cases.</summary>
    public async Task SeedAsync()
    {
        _placeholders["{root}"] = Root;
        _placeholders["{media}"] = Media;
        _placeholders["{library}"] = Library;
        var shows = Directory.CreateDirectory(Path.Combine(Root, "shows")).FullName;
        await File.WriteAllTextAsync(Path.Combine(shows, "Offline Show - S01E01.mkv"), "episode");
        _placeholders["{shows}"] = shows;
        _placeholders["{missing}"] = Path.Combine(Root, "missing");
        _placeholders["{guid}"] = Guid.NewGuid().ToString("D");
        _placeholders["{movie}"] = await CreateMovieAsync();
        var existing = Path.Combine(Root, "existing.json");
        await File.WriteAllTextAsync(existing, "keep");
        _placeholders["{existing}"] = existing;
    }

    public string[] Expand(IEnumerable<string> arguments) =>
        arguments
            .Select(argument => _placeholders.Aggregate(
                argument,
                (current, pair) => current.Replace(pair.Key, pair.Value, StringComparison.Ordinal)))
            .ToArray();

    public async Task CacheSeriesAsync()
    {
        var paths = new MediaMatchPaths(SettingsDirectory, LogDirectory);
        using var store = new SqliteMetadataCacheStore(paths.CacheDirectory);
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(memory, store: store);
        await cache.GetOrCreateAsync(
            new MetadataCacheKey("tvmaze", "series-search", "Offline Show", "none", "1"),
            _ => Task.FromResult<IReadOnlyList<SearchResult>>([new("Offline Show", 169)]));
        await cache.GetOrCreateAsync(
            new MetadataCacheKey("tvmaze", "episodes", "169", "none", "1"),
            _ => Task.FromResult<IReadOnlyList<Episode>>(
                [new("Offline Show", 1, 1, "First"), new("Offline Show", 2, 1, "Return", AirDate: new SimpleDate(2020, 1, 1))]));
    }

    /// <summary>Moves a file and records it in the profile's undo journal as one batch.</summary>
    public async Task RecordBatchAsync()
    {
        var sessionId = Guid.NewGuid();
        var original = Path.Combine(Media, "Recorded.2020.mkv");
        var destination = Path.Combine(Library, "Recorded (2020).mkv");
        await File.WriteAllTextAsync(original, "recorded");
        File.Move(original, destination);
        using var undo = new UndoService(
            new PhysicalFileSystem(),
            journalPath: Path.Combine(SettingsDirectory, "undo.json"));
        await undo.RecordAsync(
            [
                new UndoEntry(
                    original,
                    destination,
                    DateTimeOffset.UtcNow,
                    MediaType.Movie,
                    EntryId: Guid.NewGuid(),
                    SessionId: sessionId)
            ],
            sessionId);
        _placeholders["{batch}"] = sessionId.ToString("D");
    }
}
