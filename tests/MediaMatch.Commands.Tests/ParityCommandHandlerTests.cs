using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Services;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.Commands.Tests;

public sealed class ParityCommandHandlerTests : IDisposable
{
    private const string Secret = "tmdb-secret-value-0123456789";
    private readonly string _root = Directory.CreateTempSubdirectory("MediaMatch-parity-handlers-").FullName;

    [Theory]
    [InlineData(123, "en", true)]
    [InlineData(456, "en", false)]
    [InlineData(123, "de", false)]
    [InlineData(123, "en", false, true)]
    public async Task SubtitleDownload_OnlySavesTheExactSearchResultAndPreservesExistingFiles(
        int id, string language, bool expected, bool duplicate = false)
    {
        var selected = new SubtitleDescriptor("Film", "en", SubtitleFormat.SubRip,
            "OpenSubtitles", "123", FileName: "Film.srt");
        var provider = new Mock<ISubtitleProvider>(MockBehavior.Strict);
        provider.SetupGet(p => p.Name).Returns("OpenSubtitles");
        provider.SetupGet(p => p.IsAvailable).Returns(true);
        provider.Setup(p => p.SearchAsync("Film", language, It.IsAny<CancellationToken>()))
            .ReturnsAsync(duplicate ? [selected, selected with { FileName = "Other.srt" }] : [selected]);
        provider.Setup(p => p.DownloadAsync(selected, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream("new subtitle"u8.ToArray()));
        var downloads = new SubtitleDownloadService([provider.Object], NullLogger<SubtitleDownloadService>.Instance);
        var handler = new SubtitleDownloadCommandHandler([provider.Object], downloads);
        var existing = Path.Combine(_root, "Film.en.srt");
        await File.WriteAllTextAsync(existing, "mine");

        var result = await handler.ExecuteAsync(
            new SubtitleDownloadCommandRequest("Film.mkv", language, id, ".", false, true, Json),
            Context(), CancellationToken.None);

        result.ExitCode.Should().Be(expected ? MediaMatchExitCodes.Success : MediaMatchExitCodes.OperationalFailure);
        (await File.ReadAllTextAsync(existing)).Should().Be("mine");
        provider.Verify(p => p.DownloadAsync(selected, It.IsAny<CancellationToken>()),
            expected ? Times.Once() : Times.Never());
        if (expected)
        {
            var output = result.Items!.Value.GetProperty("path").GetString()!;
            output.Should().Be(Path.Combine(_root, "Film.en (2).srt"));
            (await File.ReadAllTextAsync(output)).Should().Be("new subtitle");
        }
    }

    [Fact]
    public async Task SubtitleDownload_FindsAnIdThatOnlyTheExactFileSearchReturns()
    {
        var content = new byte[200_003];
        new Random(1).NextBytes(content);
        await File.WriteAllBytesAsync(Path.Combine(_root, "Film.mkv"), content);
        var exact = new SubtitleDescriptor("Film", "en", SubtitleFormat.SubRip,
            "OpenSubtitles", "123", FileName: "Film.srt", IsExactMatch: true);
        var provider = new Mock<ISubtitleProvider>(MockBehavior.Strict);
        provider.SetupGet(p => p.Name).Returns("OpenSubtitles");
        provider.SetupGet(p => p.IsAvailable).Returns(true);
        provider.Setup(p => p.SearchByHashAsync(
                It.IsAny<string>(), content.Length, "en", It.IsAny<CancellationToken>()))
            .ReturnsAsync([exact]);
        provider.Setup(p => p.SearchAsync("Film", "en", It.IsAny<CancellationToken>())).ReturnsAsync([]);
        provider.Setup(p => p.DownloadAsync(exact, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream("exact subtitle"u8.ToArray()));
        var downloads = new SubtitleDownloadService([provider.Object], NullLogger<SubtitleDownloadService>.Instance);
        var handler = new SubtitleDownloadCommandHandler([provider.Object], downloads);

        var result = await handler.ExecuteAsync(
            new SubtitleDownloadCommandRequest("Film.mkv", "en", 123, ".", false, true, Json),
            Context(), CancellationToken.None);

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        provider.Verify(p => p.DownloadAsync(exact, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SubtitleDownload_ReportsRemainingQuotaAndExplainsDailyLimit()
    {
        var selected = new SubtitleDescriptor("Film", "en", SubtitleFormat.SubRip,
            "OpenSubtitles", "123", FileName: "Film.srt");
        var provider = new Mock<ISubtitleProvider>(MockBehavior.Strict);
        provider.SetupGet(p => p.Name).Returns("OpenSubtitles");
        provider.SetupGet(p => p.IsAvailable).Returns(true);
        provider.As<ISubtitleDownloadQuotaSource>().SetupGet(p => p.LastDownloadQuota)
            .Returns(new SubtitleDownloadQuota(42, null));
        provider.Setup(p => p.SearchAsync("Film", "en", It.IsAny<CancellationToken>()))
            .ReturnsAsync([selected]);
        provider.SetupSequence(p => p.DownloadAsync(selected, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream("new subtitle"u8.ToArray()))
            .ThrowsAsync(new HttpRequestException(
                "Response status code does not indicate success: 406 (Not Acceptable).",
                null,
                System.Net.HttpStatusCode.NotAcceptable))
            .ThrowsAsync(new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded));
        var downloads = new SubtitleDownloadService([provider.Object], NullLogger<SubtitleDownloadService>.Instance);
        var handler = new SubtitleDownloadCommandHandler([provider.Object], downloads);
        var request = new SubtitleDownloadCommandRequest("Film.mkv", "en", 123, ".", false, true, Json);

        var saved = await handler.ExecuteAsync(request, Context(), CancellationToken.None);
        var limited = await handler.ExecuteAsync(request, Context(), CancellationToken.None);
        var oversized = await handler.ExecuteAsync(request, Context(), CancellationToken.None);

        saved.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        saved.Message.Should().EndWith("OpenSubtitles downloads remaining: 42.");
        saved.Items!.Value.GetProperty("remainingDownloads").GetInt32().Should().Be(42);
        limited.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        limited.EffectiveErrors.Should().Equal(
            "OpenSubtitles daily download limit reached. Try again after it resets.");
        oversized.EffectiveErrors.Should().Equal(
            "OpenSubtitles sent more data than expected, so the reply was not used.");
    }

    [Fact]
    public async Task ContextSet_ValidProvider_NormalizesAndPersistsThroughRepository()
    {
        var repository = new InMemorySettingsRepository();
        var handler = ContextHandler(repository, new AppSettings());

        var result = await handler.ExecuteAsync(
            new ContextSetRequest("provider.episode", " TVMaze ", Json),
            Context());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        repository.Settings.CommandDefaults.EpisodeApi.Should().Be("tvmaze");
        repository.Updates.Should().Be(1);
    }

    [Theory]
    [InlineData("provider.movie", "nosuch")]
    [InlineData("action", "teleport")]
    [InlineData("media_dir", "does-not-exist")]
    [InlineData("unknown.key", "x")]
    public async Task ContextSet_InvalidValue_IsUsageErrorWithoutWrite(string key, string value)
    {
        var repository = new InMemorySettingsRepository();

        var result = await ContextHandler(repository, new AppSettings()).ExecuteAsync(
            new ContextSetRequest(key, value, Json),
            Context());

        result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        repository.Updates.Should().Be(0);
    }

    [Fact]
    public async Task ContextSet_RelativeMediaDirectory_IsStoredAsAbsolutePath()
    {
        Directory.CreateDirectory(Path.Combine(_root, "incoming"));
        var repository = new InMemorySettingsRepository();

        var result = await ContextHandler(repository, new AppSettings()).ExecuteAsync(
            new ContextSetRequest("media_dir", "incoming", Json),
            Context());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        repository.Settings.CommandDefaults.MediaDirectory.Should().Be(Path.Combine(_root, "incoming"));
    }

    [Fact]
    public async Task ContextGet_ReportsSourcePerKeyAndNeverSecrets()
    {
        var effective = new AppSettings();
        effective.CommandDefaults.Language = "de";
        effective.ApiKeys.TmdbApiKey = Secret;
        effective.CommandDefaults.RenameAction = RenameAction.Copy;
        var handler = ContextHandler(
            new InMemorySettingsRepository(),
            effective,
            name => name == "MEDIAMATCH_ACTION" ? "copy" : null);

        var result = await handler.ExecuteAsync(new ContextGetRequest(null, Json), Context());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        var items = result.Items!.Value.EnumerateArray()
            .ToDictionary(item => item.GetProperty("key").GetString()!);
        items.Keys.Should().BeEquivalentTo(CommandContextKeys.Names);
        items["language"].GetProperty("source").GetString().Should().Be("context");
        items["language"].GetProperty("value").GetString().Should().Be("de");
        items["action"].GetProperty("source").GetString().Should().Be("environment");
        items["action"].GetProperty("environmentVariable").GetString().Should().Be("MEDIAMATCH_ACTION");
        items["provider.movie"].GetProperty("source").GetString().Should().Be("default");
        result.Items.Value.GetRawText().Should().NotContain(Secret);
    }

    [Fact]
    public async Task ContextUnset_ResetsOnlyNamedKeysToDefaults()
    {
        var repository = new InMemorySettingsRepository();
        repository.Settings.CommandDefaults.Language = "de";
        repository.Settings.CommandDefaults.EpisodeApi = "tvmaze";

        var result = await ContextHandler(repository, repository.Settings).ExecuteAsync(
            new ContextUnsetRequest(["language"], All: false, Json),
            Context());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        repository.Settings.CommandDefaults.Language.Should().Be(new AppSettings().CommandDefaults.Language);
        repository.Settings.CommandDefaults.EpisodeApi.Should().Be("tvmaze");
    }

    [Fact]
    public void ContextKeys_DoNotExposeCredentials() =>
        CommandContextKeys.All.Should().OnlyContain(key =>
            !key.ConfigurationKey.Contains("key", StringComparison.OrdinalIgnoreCase) &&
            !key.ConfigurationKey.Contains("token", StringComparison.OrdinalIgnoreCase) &&
            !key.ConfigurationKey.Contains("secret", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void ApplyEnvironment_InvalidValue_NamesTheVariable()
    {
        var settings = new AppSettings();

        var act = () => CommandContextKeys.ApplyEnvironment(
            settings,
            name => name == "MEDIAMATCH_ACTION" ? "teleport" : null);

        act.Should().Throw<ArgumentException>().WithMessage("*MEDIAMATCH_ACTION*");
    }

    [Fact]
    public void ApplyEnvironment_ValidValues_OverrideInMemoryOnly()
    {
        var settings = new AppSettings();

        var applied = CommandContextKeys.ApplyEnvironment(
            settings,
            name => name switch
            {
                "MEDIAMATCH_ACTION" => "copy",
                "MEDIAMATCH_LANGUAGE" => " fr ",
                _ => null
            });

        applied.Select(key => key.Name).Should().BeEquivalentTo("action", "language");
        settings.CommandDefaults.RenameAction.Should().Be(RenameAction.Copy);
        settings.CommandDefaults.Language.Should().Be("fr");
    }

    [Fact]
    public void ApplyMediaDirectory_FillsOnlyPathlessScanMatchAndPreviewRename()
    {
        var output = Json;
        var scan = new ScanRequest([], Recursive: false, NoCache: false, Preset: null, Mask: null, IgnorePatterns: [], MediaType: null, ProviderSelection: null, output);
        var explicitScan = scan with { Paths = ["explicit"] };
        var plan = RenameRequestWith(planPath: "plan.json");

        CommandContextKeys.ApplyMediaDirectory(scan, _root, out var scanApplied)
            .Should().BeOfType<ScanRequest>().Which.Paths.Should().Equal(_root);
        CommandContextKeys.ApplyMediaDirectory(explicitScan, _root, out var explicitApplied)
            .Should().BeSameAs(explicitScan);
        CommandContextKeys.ApplyMediaDirectory(plan, _root, out var planApplied)
            .Should().BeSameAs(plan, "reviewed-plan applies are never redirected");
        CommandContextKeys.ApplyMediaDirectory(RenameRequestWith(planPath: null), _root, out var renameApplied)
            .Should().BeOfType<RenameRequest>().Which.Paths.Should().Equal(_root);

        scanApplied.Should().BeTrue();
        explicitApplied.Should().BeFalse();
        planApplied.Should().BeFalse();
        renameApplied.Should().BeTrue();
    }

    [Fact]
    public async Task HistoryExport_ExistingDestination_IsRefusedWithoutClobbering()
    {
        var destination = Path.Combine(_root, "history.json");
        await File.WriteAllTextAsync(destination, "keep");
        var handler = new HistoryCommandHandler(History(Entry()));

        var refused = await handler.ExecuteAsync(new HistoryExportRequest(destination, "json", Json), Context());
        var written = await handler.ExecuteAsync(
            new HistoryExportRequest("new.csv", "csv", Json),
            Context());

        refused.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        (await File.ReadAllTextAsync(destination)).Should().Be("keep");
        written.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        (await File.ReadAllTextAsync(Path.Combine(_root, "new.csv")))
            .Should().StartWith("sessionId,entryId,timestamp,");
    }

    [Theory]
    [InlineData(false, false, CommandOutputFormat.Table, MediaMatchExitCodes.UsageOrConfiguration, "error")]
    [InlineData(false, true, CommandOutputFormat.Table, MediaMatchExitCodes.Cancelled, "cancelled")]
    [InlineData(false, true, CommandOutputFormat.Json, MediaMatchExitCodes.UsageOrConfiguration, "error")]
    [InlineData(true, false, CommandOutputFormat.Json, MediaMatchExitCodes.Success, "success")]
    public async Task HistoryClear_RequiresConfirmation(
        bool confirmed,
        bool canPrompt,
        CommandOutputFormat format,
        int expectedExitCode,
        string expectedStatus)
    {
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.GetJournalAsync(includeUndone: true)).ReturnsAsync([Entry()]);
        var handler = new HistoryCommandHandler(new RenameHistoryService(undo.Object));

        var options = new CommandOutputOptions(format);
        var result = await handler.ExecuteAsync(
            new HistoryClearRequest(confirmed, options),
            Context(new DecliningInteraction(canPrompt)) with { OutputOptions = options });

        result.ExitCode.Should().Be(expectedExitCode);
        result.Status.Should().Be(expectedStatus);
        undo.Verify(
            service => service.ClearAsync(It.IsAny<CancellationToken>()),
            confirmed ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task HistoryShowAndList_UseStableBatchIdentities()
    {
        var entry = Entry();
        var handler = new HistoryCommandHandler(History(entry, Entry() with { SessionId = Guid.Empty }));

        var list = await handler.ExecuteAsync(new HistoryListRequest(null, Json), Context());
        var show = await handler.ExecuteAsync(new HistoryShowRequest(entry.SessionId, Json), Context());
        var unknown = await handler.ExecuteAsync(new HistoryShowRequest(Guid.NewGuid(), Json), Context());

        list.Items!.Value.EnumerateArray()
            .Select(item => item.GetProperty("batchId").ValueKind == JsonValueKind.Null
                ? null
                : item.GetProperty("batchId").GetString())
            .Should().BeEquivalentTo([entry.SessionId.ToString("D"), null]);
        show.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        show.Items!.Value.EnumerateArray().Single()
            .GetProperty("newPath").GetString().Should().Be(entry.NewPath);
        unknown.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
    }

    [Theory]
    [InlineData("{n} ({y})", "movie", "Blade Runner 2049 (2017)")]
    [InlineData("{n} - {s00e00} - {t}", "episode", "Breaking Bad - S01E01 - Pilot")]
    public async Task TemplateTest_RendersSampleMetadata(string expression, string sample, string expected)
    {
        var result = await new TemplateCommandHandler().ExecuteAsync(
            new TemplateTestRequest(expression, sample, Json),
            Context());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        result.Items!.Value.GetProperty("result").GetString().Should().Be(expected);
    }

    [Theory]
    [InlineData("{n", "movie")]
    [InlineData("{n}", "podcast")]
    public async Task TemplateTest_InvalidInput_IsUsageError(string expression, string sample)
    {
        var result = await new TemplateCommandHandler().ExecuteAsync(
            new TemplateTestRequest(expression, sample, Json),
            Context());

        result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
    }

    [Fact]
    public async Task PresetShow_UnknownPreset_ListsAvailableNames()
    {
        var settings = new AppSettings
        {
            Presets = [new PresetDefinitionSettings { Name = "Movies", RenamePattern = "{n} ({y})" }]
        };

        var shown = await new PresetCommandHandler(settings).ExecuteAsync(new PresetShowRequest("movies", Json), Context());
        var missing = await new PresetCommandHandler(settings).ExecuteAsync(new PresetShowRequest("tv", Json), Context());

        shown.Items!.Value.GetProperty("renamePattern").GetString().Should().Be("{n} ({y})");
        missing.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        missing.Message.Should().Contain("Movies");
    }

    [Fact]
    public async Task Info_ReportsVersionCommitAndPathsOnly()
    {
        var host = Host("C:/Users/me/AppData/Local/Microsoft/WinGet/Packages/swigerb.MediaMatch/mediamatch.exe");

        var result = await new InfoCommandHandler(host).ExecuteAsync(new InfoRequest(Json), Context());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        var item = result.Items!.Value;
        item.GetProperty("version").GetString().Should().Be("1.0.0");
        item.GetProperty("commit").GetString().Should().Be("f0851023");
        item.GetProperty("installMethod").GetString().Should().Be("winget");
        item.GetProperty("paths").GetProperty("auditLog").GetString().Should().Be(host.AuditLogPath);
        item.GetRawText().Should().NotContainAny("apiKey", "ApiKey", Secret);
    }

    [Theory]
    [InlineData("C:\\Program Files\\WindowsApps\\swigerb.MediaMatch_1.0.0.0_x64\\MediaMatch.CLI.exe", InstallMethod.MicrosoftStore)]
    [InlineData("C:\\Users\\me\\AppData\\Local\\Microsoft\\WinGet\\Links\\mediamatch.exe", InstallMethod.WinGet)]
    [InlineData("/opt/homebrew/Cellar/mediamatch/1.0.0/bin/mediamatch", InstallMethod.Homebrew)]
    [InlineData("/home/me/.local/bin/mediamatch", InstallMethod.Script)]
    [InlineData("C:\\src\\MediaMatch\\src\\MediaMatch.CLI\\bin\\Debug\\net11.0\\MediaMatch.CLI.exe", InstallMethod.Development)]
    [InlineData("/usr/local/bin/mediamatch", InstallMethod.Unknown)]
    [InlineData(null, InstallMethod.Unknown)]
    public void InstallMethodDetector_RecognizesInstallLocations(string? path, InstallMethod expected) =>
        InstallMethodDetector.Detect(path).Should().Be(expected);

    [Theory]
    [InlineData("1.1.0", true)]
    [InlineData("1.0.0", false)]
    [InlineData("0.9.0", false)]
    public async Task UpgradeCheck_ComparesWithPublishedReleaseAndNeverInstalls(string latest, bool available)
    {
        var feed = new Mock<IReleaseFeed>();
        feed.Setup(candidate => candidate.GetLatestAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublishedRelease(latest, "v" + latest, "https://example.test/r", null));
        var host = Host("C:/Users/me/AppData/Local/Microsoft/WinGet/Links/mediamatch.exe");

        var result = await new UpgradeCommandHandler(host, feed.Object).ExecuteAsync(
            new UpgradeRequest(CheckOnly: true, Json),
            Context());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        var item = result.Items!.Value;
        item.GetProperty("updateAvailable").GetBoolean().Should().Be(available);
        item.GetProperty("currentVersion").GetString().Should().Be("1.0.0");
        if (available)
            item.GetProperty("command").GetString().Should().Be("winget upgrade --id swigerb.MediaMatch --exact");
        else
            item.GetProperty("command").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Upgrade_ScriptInstall_PrintsTheReviewedVersionWithoutRunningIt()
    {
        var feed = new Mock<IReleaseFeed>();
        feed.Setup(candidate => candidate.GetLatestAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublishedRelease("1.1.0", "v1.1.0", "https://example.test/r", null));
        var result = await new UpgradeCommandHandler(Host("/home/me/.local/bin/mediamatch"), feed.Object)
            .ExecuteAsync(new UpgradeRequest(CheckOnly: false, Json), Context());
        result.Items!.Value.GetProperty("command").GetString().Should().Be("sh install.sh v1.1.0");
        result.Message.Should().Contain("review install.sh").And.Contain("https://example.test/r");
    }

    [Fact]
    public async Task UpgradeCheck_FeedUnreachable_IsOperationalFailure()
    {
        var feed = new Mock<IReleaseFeed>();
        feed.Setup(candidate => candidate.GetLatestAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("blocked"));

        var result = await new UpgradeCommandHandler(Host(null), feed.Object).ExecuteAsync(
            new UpgradeRequest(CheckOnly: true, Json),
            Context());

        result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CommandOutputOptions Json { get; } = new(CommandOutputFormat.Json);

    private CommandExecutionContext Context(ICommandInteraction? interaction = null) =>
        new(Guid.NewGuid(), _root, Json, new NullOutput(), interaction ?? new DecliningInteraction(false));

    private static ContextCommandHandler ContextHandler(
        ISettingsRepository repository,
        AppSettings effective,
        Func<string, string?>? environment = null) =>
        new(
            repository,
            effective,
            new RegisteredDataSourceCatalog([], [new TvMazeEpisodes()]),
            environment);

    private static CommandHostInfo Host(string? executablePath) =>
        new(
            "cli",
            "1.0.0+f0851023",
            executablePath,
            "C:/settings",
            "C:/logs",
            "C:/settings/undo.json",
            "C:/settings/rename-audit.jsonl");

    private static IRenameHistoryService History(params UndoEntry[] entries)
    {
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.GetJournalAsync(includeUndone: true)).ReturnsAsync(entries);
        return new RenameHistoryService(undo.Object);
    }

    private static UndoEntry Entry() =>
        new(
            "C:\\in\\a.mkv",
            "C:\\out\\A (2020).mkv",
            DateTimeOffset.UtcNow,
            MediaType.Movie,
            EntryId: Guid.NewGuid(),
            SessionId: Guid.NewGuid());

    private static RenameRequest RenameRequestWith(string? planPath) =>
        new(
            [],
            Pattern: null,
            MovieFormat: null,
            EpisodeFormat: null,
            OutputRoot: null,
            MovieOutputRoot: null,
            EpisodeOutputRoot: null,
            DryRun: planPath is null,
            Recursive: false,
            NoCache: false,
            Preset: null,
            Mask: null,
            IgnorePatterns: [],
            MediaType: null,
            Action: RenameAction.Move,
            PostActions: null,
            SavePlanPath: null,
            PlanPath: planPath,
            Confirmed: planPath is not null,
            NoGuess: false,
            NoOverwrite: false,
            Lowercase: false,
            Scene: false,
            Language: null,
            ReplacementsBefore: [],
            ReplacementsAfter: [],
            ProviderSelection: null,
            Hits: 1,
            HitsSpecified: false,
            Json);

    private sealed class InMemorySettingsRepository : ISettingsRepository
    {
        public AppSettings Settings { get; } = new();

        public int Updates { get; private set; }

        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Settings);

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default) =>
            throw new InvalidOperationException("Context writes must use UpdateAsync.");

        public Task UpdateAsync(Action<AppSettings> update, CancellationToken ct = default)
        {
            update(Settings);
            Updates++;
            return Task.CompletedTask;
        }

        public bool SettingsFileExists() => true;
    }

    private sealed class TvMazeEpisodes : IEpisodeProvider, IProviderIdentity
    {
        public string Name => "tvmaze";

        public string ProviderId => "tvmaze";

        public Task<IReadOnlyList<SearchResult>> SearchAsync(string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SearchResult>>([]);

        public Task<SeriesInfo> GetSeriesInfoAsync(SearchResult episode, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
            SearchResult series,
            SortOrder sortOrder = SortOrder.Airdate,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Episode>>([]);
    }

    private sealed class DecliningInteraction(bool canPrompt) : ICommandInteraction
    {
        public bool CanPrompt => canPrompt;

        public Task<bool> ConfirmAsync(string prompt, bool defaultValue = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<string?> SelectAsync(
            string prompt,
            IReadOnlyList<CommandSelectionOption> options,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class NullOutput : IConsoleOutput
    {
        public ValueTask WriteAsync(CommandOutputEvent outputEvent, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }
}
