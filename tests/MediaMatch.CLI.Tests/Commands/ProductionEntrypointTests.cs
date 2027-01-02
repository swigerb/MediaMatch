using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediaMatch.Commands;
using MediaMatch.Application.Services;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.CLI.Commands;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.CLI.Tests.E2E;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Persistence;
using MediaMatch.Infrastructure.Providers;
using MediaMatch.Infrastructure.Unix.Persistence;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.CLI.Tests.Commands;

[Collection("MediaMatch console output")]
public sealed class ProductionEntrypointTests
{
    [Fact]
    public async Task HelpAliases_ProductionEntrypoint_MatchFlagHelpWithoutJournalWrite()
    {
        using var fixture = new CliProcessFixture();

        var rootAlias = await fixture.RunAsync("help");
        var rootFlag = await fixture.RunAsync("--help");
        var renameAlias = await fixture.RunAsync("help", "rename");
        var renameFlag = await fixture.RunAsync("rename", "--help");

        rootAlias.ExitCode.Should().Be(CliExitCodes.Success,
            rootAlias.StandardOutput + rootAlias.StandardError);
        rootAlias.StandardOutput.Should().Be(rootFlag.StandardOutput);
        renameAlias.ExitCode.Should().Be(CliExitCodes.Success,
            renameAlias.StandardOutput + renameAlias.StandardError);
        renameAlias.StandardOutput.Should().Be(renameFlag.StandardOutput);
        File.Exists(Path.Combine(fixture.SettingsDirectory, "undo.json")).Should().BeFalse();
    }

    [Fact]
    public async Task HelpUnknown_ProductionEntrypoint_ReturnsUsefulUsageErrorWithoutJournalWrite()
    {
        using var fixture = new CliProcessFixture();

        var result = await fixture.RunAsync("help", "nosuch");

        result.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        result.StandardError.Should().Contain("Unknown help target 'nosuch'.")
            .And.Contain("Valid commands:")
            .And.Contain("rename")
            .And.Contain("help <command>");
        File.Exists(Path.Combine(fixture.SettingsDirectory, "undo.json")).Should().BeFalse();
    }

    [Fact]
    public async Task ScanPathNamedHelp_ProductionEntrypoint_DispatchesNormally()
    {
        using var fixture = new CliProcessFixture();
        Directory.CreateDirectory(Path.Combine(fixture.Root, "help"));

        var result = await fixture.RunFromRootAsync("scan", "help", "--format", "json");

        result.ExitCode.Should().Be(CliExitCodes.Success,
            result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("command").GetString().Should().Be("scan");
        document.RootElement.GetProperty("status").GetString().Should().Be("success");
        File.Exists(Path.Combine(fixture.SettingsDirectory, "undo.json")).Should().BeFalse();
    }

    [Fact]
    public async Task IndexUpdate_WithoutTermsAcceptance_ExitsTwoWithoutDownloading()
    {
        using var fixture = new CliProcessFixture();
        var services = await CliComposition.BuildServicesAsync(
            new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory));
        var index = new Mock<ILocalImdbIndexService>();
        services.Replace(ServiceDescriptor.Singleton(index.Object));
        using var provider = services.BuildServiceProvider();
        var app = CreateCommandLine(provider);

        var exitCode = await app.InvokeAsync(
            ["index", "update", "--include-tv", "--format", "json"],
            new CliConsoleOutput(json: true),
            new CliCommandInteraction(),
            fixture.Root);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        index.Verify(
            service => service.UpdateAsync(
                It.IsAny<LocalImdbIndexOptions>(),
                It.IsAny<bool>(),
                It.IsAny<IProgress<LocalImdbIndexProgress>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    [Trait("Category", "OfflineCliService")]
    public async Task IndexCommands_StatusUpdateAndRemoveUseSharedEngineAndSettings()
    {
        using var fixture = new CliProcessFixture();
        var services = await CliComposition.BuildServicesAsync(
            new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory));
        var index = new Mock<ILocalImdbIndexService>();
        var installed = new LocalImdbIndexStatus(
            true,
            12,
            new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            2048,
            true,
            false,
            1);
        index.Setup(service => service.GetStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(installed);
        index.Setup(service => service.UpdateAsync(
                It.IsAny<LocalImdbIndexOptions>(),
                true,
                It.IsAny<IProgress<LocalImdbIndexProgress>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(installed);
        index.Setup(service => service.RemoveAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        services.Replace(ServiceDescriptor.Singleton(index.Object));
        using var provider = services.BuildServiceProvider();
        var app = CreateCommandLine(provider);

        (await app.InvokeAsync(
            ["index", "status", "--format", "json"],
            new CliConsoleOutput(json: true),
            new CliCommandInteraction(),
            fixture.Root)).Should().Be(0);
        var update = await InvokeJsonAsync(app, fixture.Root, "index", "update", "--include-tv", "--accept-terms");
        update.GetProperty("command").GetString().Should().Be("index update");
        update.GetProperty("items").GetProperty("titleCount").GetInt32().Should().Be(12);
        (await app.InvokeAsync(
            ["index", "remove", "--yes", "--format", "json"],
            new CliConsoleOutput(json: true),
            new CliCommandInteraction(),
            fixture.Root)).Should().Be(0);

        index.Verify(service => service.UpdateAsync(
            new LocalImdbIndexOptions(true, false),
            true,
            It.IsAny<IProgress<LocalImdbIndexProgress>?>(),
            It.IsAny<CancellationToken>()), Times.Once);
        index.Verify(
            service => service.RemoveAsync(It.IsAny<CancellationToken>()),
            Times.Once);
        var settings = await provider.GetRequiredService<ISettingsRepository>().LoadAsync();
        settings.Metadata.LocalImdbIndex.Enabled.Should().BeFalse();
        settings.Metadata.LocalImdbIndex.IncludeTv.Should().BeTrue();
    }

    private static MediaMatchCommandLine CreateCommandLine(IServiceProvider provider) =>
        new(
            new CliCommandExecutor(provider),
            new RegisteredDataSourceCatalog(
                provider.GetServices<IMovieProvider>(),
                provider.GetServices<IEpisodeProvider>(),
                provider.GetRequiredService<IMediaProviderRegistry>()),
            NullLogger<MediaMatchCommandLine>.Instance);

    [Theory]
    [Trait("Category", "OfflineCliService")]
    [InlineData("v1.1.0", true)]
    [InlineData("v1.0.0", false)]
    public async Task UpgradeCheck_OfflineReleaseResponse_ReportsAvailability(string tag, bool available)
    {
        using var fixture = new CliProcessFixture();
        var paths = new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory);
        var services = await CliComposition.BuildServicesAsync(
            paths, workingDirectory: fixture.Root, homeDirectory: fixture.Root);
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.Is<HttpRequestMessage>(request =>
                    request.Method == HttpMethod.Get && request.RequestUri!.AbsoluteUri == GitHubReleaseFeed.LatestReleaseUri),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { tag_name = tag }), Encoding.UTF8, "application/json")
            });
        using var http = new HttpClient(handler.Object, disposeHandler: false);
        services.Replace(ServiceDescriptor.Singleton<IReleaseFeed>(new GitHubReleaseFeed(http)));
        services.AddSingleton(CliCommandExecutor.CreateHostInfo(paths) with
        {
            InformationalVersion = "1.0.0+local",
            ExecutablePath = "/home/test/.local/bin/mediamatch"
        });
        await using var provider = services.BuildServiceProvider();

        var result = await InvokeJsonAsync(CreateCommandLine(provider), fixture.Root, "upgrade", "--check");

        result.GetProperty("command").GetString().Should().Be("upgrade");
        var item = result.GetProperty("items");
        item.GetProperty("currentVersion").GetString().Should().Be("1.0.0");
        item.GetProperty("latestVersion").GetString().Should().Be(tag[1..]);
        item.GetProperty("updateAvailable").GetBoolean().Should().Be(available);
        item.GetProperty("command").GetString().Should().Be(available ? $"sh install.sh {tag}" : null);
    }

    [Fact]
    public async Task ProductionCatalog_RegistryCliAndPipelineDatasources_MatchPerKind()
    {
        using var fixture = new CliProcessFixture();
        var services = await CliComposition.BuildServicesAsync(
            new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory));
        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<IMediaProviderRegistry>();
        var pipeline = provider.GetRequiredService<IMatchingPipeline>()
            .Should().BeOfType<MatchingPipeline>().Subject;
        var catalog = new RegisteredDataSourceCatalog(
            provider.GetServices<IMovieProvider>(),
            provider.GetServices<IEpisodeProvider>(),
            registry);

        AssertCatalogMatches(registry, pipeline, catalog, MediaKinds.Movie);
        AssertCatalogMatches(registry, pipeline, catalog, MediaKinds.TvEpisode);
        AssertCatalogMatches(registry, pipeline, catalog, MediaKinds.Anime);
    }

    [Theory]
    [InlineData("match", false)]
    [InlineData("match", true)]
    [InlineData("rename", false)]
    [InlineData("rename", true)]
    public async Task NoCache_ParsedCommand_ReachesProviderCacheWithoutReplacingIt(string command, bool bypass)
    {
        using var fixture = new CliProcessFixture();
        var media = Path.Combine(fixture.Root, "Sample.Movie.2020.mkv");
        await File.WriteAllTextAsync(media, "synthetic media");
        var outputRoot = Directory.CreateDirectory(Path.Combine(fixture.Root, "library")).FullName;
        var services = await CliComposition.BuildServicesAsync(new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory));
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new MetadataCache(memory, persistentCacheDirectory: Path.Combine(fixture.SettingsDirectory, "cache"));
        var key = new MetadataCacheKey("fixture", "movie", "2020", "en", "test");
        await cache.GetOrCreateAsync(key, _ => Task.FromResult("cached"));
        string? observed = null;
        var movieProvider = new Mock<IMovieProvider>();
        movieProvider.SetupGet(value => value.Name).Returns("fixture");
        movieProvider.As<IProviderIdentity>()
            .SetupGet(value => value.ProviderId)
            .Returns("fixture");
        movieProvider.Setup(value => value.GetMovieInfoAsync(It.IsAny<Movie>(), It.IsAny<CancellationToken>()))
            .Returns(async (Movie movie, CancellationToken ct) =>
            {
                observed = await cache.GetOrCreateAsync(key, _ => Task.FromResult("fresh"), ct: ct);
                return new MovieInfo("Sample Movie", 2020, 42, null, null, null, null,
                    null, null, null, [], [], []);
            });
        var preview = new Mock<IRenamePreviewService>();
        preview.Setup(value => value.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<RenameAction>(), It.IsAny<CancellationToken>()))
            .Returns(async (IReadOnlyList<string> files, string pattern, string root, RenameAction action, CancellationToken ct) =>
            {
                observed = await cache.GetOrCreateAsync(key, _ => Task.FromResult("fresh"), ct: ct);
                return new FileOrganizationPlan(Guid.NewGuid(), root, action,
                    [new FileOrganizationResult(files[0], Path.Combine(root, "Sample Movie.mkv"), 1, MediaType.Movie, [], true)]);
            });
        services.AddSingleton(cache);
        services.AddSingleton(movieProvider.Object);
        services.AddSingleton(preview.Object);
        using var provider = services.BuildServiceProvider();
        var app = new MediaMatchCommandLine(
            new CliCommandExecutor(provider),
            new RegisteredDataSourceCatalog(
                provider.GetServices<IMovieProvider>(),
                provider.GetServices<IEpisodeProvider>()));
        var arguments = new List<string> { command, "--path", media, "--format", "json" };
        if (command == "rename")
            arguments.AddRange(["--dry-run", "--output", outputRoot]);
        else
            arguments.AddRange(["--provider", "fixture", "--provider-id", "42"]);
        if (bypass)
            arguments.Add("--no-cache");

        (await app.InvokeAsync(
            arguments,
            new CliConsoleOutput(json: true),
            new CliCommandInteraction(),
            fixture.Root)).Should().Be(0);
        observed.Should().Be(bypass ? "fresh" : "cached");
        movieProvider.Verify(value => value.SearchAsync(
            It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Never);
        (await cache.GetOrCreateAsync<string>(key, _ => throw new InvalidOperationException("Cache entry was lost.")))
            .Should().Be("cached");
        File.ReadAllText(media).Should().Be("synthetic media");
        Directory.EnumerateFiles(outputRoot).Should().BeEmpty();
    }

    private static void AssertCatalogMatches(
        IMediaProviderRegistry registry,
        MatchingPipeline pipeline,
        RegisteredDataSourceCatalog catalog,
        MediaKinds kind)
    {
        var expected = new MediaProviderCatalog(registry)
            .GetProviders(kind)
            .Select(candidate => candidate.Id)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var pipelineIds = pipeline.GetDatasourceProviderIds(kind)
            .Order(StringComparer.OrdinalIgnoreCase);
        var catalogIds = kind switch
        {
            MediaKinds.Movie => catalog.MovieProviders,
            MediaKinds.TvEpisode => catalog.EpisodeProviders,
            MediaKinds.Anime => catalog.AnimeProviders,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        pipelineIds.Should().Equal(expected);
        catalogIds.Should().Equal(expected);
    }

    [Theory]
    [InlineData("movie", "Breaking.Bad.S01E01.mkv", "<movie><title>Movie 2020</title><year>2020</year></movie>", "Movie 2020")]
    [InlineData("episode", "The.Movie.2020.mkv", "<episodedetails><showtitle>Series Override</showtitle><season>1</season><episode>1</episode><title>Pilot</title></episodedetails>", "Series Override")]
    public async Task MediaOverride_ProductionProcessWithLocalNfo_PreservesSourceAndNoDryRunMutation(
        string media,
        string sourceName,
        string nfoContents,
        string expectedTitle)
    {
        using var fixture = new CliProcessFixture();
        var source = Path.Combine(fixture.Root, sourceName);
        var nfo = Path.ChangeExtension(source, ".nfo");
        var output = Path.Combine(fixture.Root, "dry-run-output");
        await File.WriteAllBytesAsync(source, [0x4d, 0x45, 0x44, 0x49, 0x41]);
        await File.WriteAllTextAsync(nfo, nfoContents);
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var nfoBytes = await File.ReadAllBytesAsync(nfo);

        var result = await fixture.RunAsync(
            "rename",
            "--path",
            source,
            "--media",
            media,
            "--movie-directory",
            output,
            "--episode-directory",
            output,
            "--dry-run",
            "--format",
            "json");

        result.ExitCode.Should().Be(CliExitCodes.Success, result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        items.Should().HaveCount(2);
        var primary = items.Single(item =>
            item.GetProperty("original").GetString() == source);
        var companion = items.Single(item =>
            item.GetProperty("original").GetString() == nfo);
        primary.GetProperty("success").GetBoolean().Should().BeTrue();
        primary.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        var primaryDestination = primary.GetProperty("newPath").GetString();
        primaryDestination.Should().Contain(expectedTitle);
        companion.GetProperty("success").GetBoolean().Should().BeTrue();
        companion.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        companion.GetProperty("newPath").GetString().Should()
            .Be(Path.ChangeExtension(primaryDestination!, ".nfo"));
        (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
        (await File.ReadAllBytesAsync(nfo)).Should().Equal(nfoBytes);
        Directory.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task MediaOverride_MissingEpisodeIdentity_ProductionProcessRemainsNoMatch()
    {
        using var fixture = new CliProcessFixture();
        var source = Path.Combine(fixture.Root, "Movie.Shaped.Name.mkv");
        await File.WriteAllBytesAsync(source, [0x4d, 0x45, 0x44, 0x49, 0x41]);
        await File.WriteAllTextAsync(
            Path.ChangeExtension(source, ".nfo"),
            "<episodedetails><showtitle>Unknown Series</showtitle><title>Incomplete</title></episodedetails>");

        var result = await fixture.RunAsync(
            "match",
            "--path",
            source,
            "--media",
            "episode",
            "--format",
            "json");

        result.ExitCode.Should().Be(CliExitCodes.Success, result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var item = document.RootElement.GetProperty("items").EnumerateArray()
            .Should().ContainSingle().Which;
        item.GetProperty("matched").GetBoolean().Should().BeFalse();
        item.GetProperty("applyReady").GetBoolean().Should().BeFalse();
        item.GetProperty("provider").GetString().Should().Be("none");
        item.GetProperty("title").GetString().Should().Be("Movie Shaped Name");
    }

    [Theory]
    [InlineData("match")]
    [InlineData("rename")]
    public async Task MixedFolder_RealNfoAndMusic_ProcessesVideosPerItemAndPreservesFiles(string command)
    {
        using var fixture = new CliProcessFixture();
        var input = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "mixed-folder")).FullName;
        var movie = Path.Combine(input, "Mixed.Movie.2020.mkv");
        var episode = Path.Combine(input, "Mixed.Show.S01E01.mkv");
        var music = Path.Combine(input, "Mixed.Artist-Song.mp3");
        await File.WriteAllBytesAsync(movie, [0x4d, 0x4f, 0x56, 0x49, 0x45]);
        await File.WriteAllBytesAsync(episode, [0x45, 0x50, 0x49, 0x53, 0x4f, 0x44, 0x45]);
        await File.WriteAllBytesAsync(music, [0x4d, 0x50, 0x33]);
        await File.WriteAllTextAsync(
            Path.ChangeExtension(movie, ".nfo"),
            "<movie><title>Mixed Movie</title><year>2020</year></movie>");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(episode, ".nfo"),
            "<episodedetails><showtitle>Mixed Show</showtitle><season>1</season>" +
            "<episode>1</episode><title>Pilot</title></episodedetails>");

        var sourceBytes = new Dictionary<string, byte[]>
        {
            [movie] = await File.ReadAllBytesAsync(movie),
            [episode] = await File.ReadAllBytesAsync(episode),
            [music] = await File.ReadAllBytesAsync(music),
            [Path.ChangeExtension(movie, ".nfo")] =
                await File.ReadAllBytesAsync(Path.ChangeExtension(movie, ".nfo")),
            [Path.ChangeExtension(episode, ".nfo")] =
                await File.ReadAllBytesAsync(Path.ChangeExtension(episode, ".nfo"))
        };
        var output = Path.Combine(fixture.Root, "dry-run-output");
        var arguments = new List<string>
        {
            command,
            "--path",
            input,
            "--format",
            "json"
        };
        if (command == "rename")
            arguments.AddRange(["--dry-run", "--output", output]);

        var result = await fixture.RunAsync([.. arguments]);

        result.ExitCode.Should().NotBe(CliExitCodes.UsageOrConfiguration,
            result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();

        if (command == "match")
        {
            items.Single(item => item.GetProperty("file").GetString() == movie)
                .GetProperty("matched").GetBoolean().Should().BeTrue();
            items.Single(item => item.GetProperty("file").GetString() == episode)
                .GetProperty("matched").GetBoolean().Should().BeTrue();
            items.Single(item => item.GetProperty("file").GetString() == music)
                .GetProperty("matched").GetBoolean().Should().BeFalse();
        }
        else
        {
            items.Single(item => item.GetProperty("original").GetString() == movie)
                .GetProperty("success").GetBoolean().Should().BeTrue();
            items.Single(item => item.GetProperty("original").GetString() == episode)
                .GetProperty("success").GetBoolean().Should().BeTrue();
            items.Single(item => item.GetProperty("original").GetString() == music)
                .GetProperty("success").GetBoolean().Should().BeFalse();
        }

        foreach (var (path, bytes) in sourceBytes)
            (await File.ReadAllBytesAsync(path)).Should().Equal(bytes);
        Directory.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task ExplicitMusicOverride_TaggedSong_IsPreviewedOfflineInTheMusicFolder()
    {
        using var fixture = new CliProcessFixture();
        var source = Path.Combine(fixture.Root, "track.mp3");
        await File.WriteAllBytesAsync(source, Id3Tag(
            ("TIT2", "Karma Police"), ("TPE1", "Radiohead"), ("TALB", "OK Computer"), ("TRCK", "6/12")));
        var musicRoot = Path.Combine(fixture.Root, "Music");
        (await fixture.RunAsync("config", "set", "music_root", musicRoot)).ExitCode.Should().Be(0);
        (await fixture.RunAsync("config", "set", "music_pattern", "{artist} - {album} - {t}")).ExitCode.Should().Be(0);

        var result = await fixture.RunAsync(
            "rename", "--path", source, "--media", "music", "--format", "json", "--dry-run");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("items")[0].GetProperty("newPath").GetString()
            .Should().Be(Path.Combine(musicRoot, "Radiohead - OK Computer - Karma Police.mp3"));
        Directory.Exists(musicRoot).Should().BeFalse();
    }

    private static byte[] Id3Tag(params (string Id, string Text)[] frames)
    {
        var body = frames.SelectMany(frame =>
        {
            var text = System.Text.Encoding.UTF8.GetBytes(frame.Text);
            return new byte[]
                {
                    (byte)frame.Id[0], (byte)frame.Id[1], (byte)frame.Id[2], (byte)frame.Id[3],
                    0, 0, 0, (byte)(text.Length + 1), 0, 0, 3
                }
                .Concat(text);
        }).ToArray();
        return [0x49, 0x44, 0x33, 4, 0, 0, 0, 0, (byte)(body.Length >> 7), (byte)(body.Length & 0x7F), .. body];
    }

    [Fact]
    public async Task CacheClear_ProductionEntryPoint_RemovesPersistentMetadataButPreservesMedia()
    {
        using var fixture = new CliProcessFixture();
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cacheDirectory = Path.Combine(fixture.SettingsDirectory, "cache");
        var cache = new MetadataCache(memory, persistentCacheDirectory: cacheDirectory);
        var key = new MetadataCacheKey("fixture", "movie", "42", "en", "test");
        await cache.GetOrCreateAsync(key, _ => Task.FromResult("old"));
        var media = Path.Combine(fixture.Root, "preserved.mkv");
        await File.WriteAllTextAsync(media, "media must remain");

        var result = await fixture.RunAsync("cache", "clear", "--format", "json");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("items").GetProperty("cleared").GetBoolean().Should().BeTrue();
        using var nextMemory = new MemoryCache(new MemoryCacheOptions());
        var next = new MetadataCache(nextMemory, persistentCacheDirectory: cacheDirectory);
        (await next.GetOrCreateAsync(key, _ => Task.FromResult("new"))).Should().Be("new");
        File.ReadAllText(media).Should().Be("media must remain");
    }

    [Fact]
    public async Task CacheClear_InaccessibleCache_ReturnsOperationalFailureWithoutDeletingBlocker()
    {
        using var fixture = new CliProcessFixture();
        var cacheDirectory = Directory.CreateDirectory(Path.Combine(fixture.SettingsDirectory, "cache")).FullName;
        var blocker = Path.Combine(cacheDirectory, "metadata-v1");
        await File.WriteAllTextAsync(blocker, "unrelated data");

        var result = await fixture.RunAsync("cache", "clear", "--format", "json");

        result.ExitCode.Should().Be(CliExitCodes.Failure, result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("status").GetString().Should().Be("error");
        document.RootElement.GetProperty("items").GetProperty("cleared").GetBoolean().Should().BeFalse();
        document.RootElement.GetProperty("errors")[0].GetString().Should().Contain("could not be completely cleared");
        File.ReadAllText(blocker).Should().Be("unrelated data");
    }

    [Fact]
    public async Task CacheStatus_ProductionEntryPoint_ReportsSqliteStatistics()
    {
        using var fixture = new CliProcessFixture();
        var result = await fixture.RunAsync("cache", "status", "--json");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("command").GetString().Should().Be("cache status");
        document.RootElement.GetProperty("items").GetProperty("store").GetString()
            .Should().Be("sqlite");
    }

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

    [Theory]
    [InlineData("dotnet run --project src\\MediaMatch.CLI -- scan --path \"C:\\MediaMatch-Offline\" --recursive --format json")]
    [InlineData("dotnet run --project src\\MediaMatch.CLI -- match --path \"C:\\MediaMatch-Offline\" --recursive --json")]
    [InlineData("dotnet run --project src\\MediaMatch.CLI -- match --path \"C:\\MediaMatch-Offline\" --recursive --detect-only --format json")]
    [InlineData("dotnet run --project src\\MediaMatch.CLI -- rename --path \"C:\\MediaMatch-Offline\" --pattern \"{n} ({y})\" --dry-run --format json")]
    [InlineData("dotnet run --project src\\MediaMatch.CLI -- config list --format json")]
    [InlineData("dotnet run --project src\\MediaMatch.CLI -- rename --path \"D:\\Incoming\" --output \"D:\\Library\" --pattern \"{n} ({y})\" --save-plan \".\\plan.json\" --format json")]
    [InlineData("dotnet run --project src\\MediaMatch.CLI -- rename --plan \".\\plan.json\" --dry-run --format json")]
    [InlineData("dotnet run --project src\\MediaMatch.CLI -- rename --plan \".\\plan.json\" --yes --format json")]
    public async Task ReadmeCliExample_ProductionEntrypoint_ParsesAndBehavesOffline(
        string readmeExample)
    {
        var readme = File.ReadAllText(FindRepositoryRoot("README.md"));
        readme.Should().Contain(readmeExample,
            "the production-entrypoint test must cover the README text verbatim");

        using var fixture = new CliProcessFixture();
        var input = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "offline-input")).FullName;
        var output = Directory.CreateDirectory(
            Path.Combine(fixture.Root, "offline-library")).FullName;
        var movie = Path.Combine(input, "The.Matrix.1999.mkv");
        await File.WriteAllBytesAsync(movie, [0x4d, 0x45, 0x44, 0x49, 0x41]);
        await File.WriteAllTextAsync(
            Path.ChangeExtension(movie, ".nfo"),
            "<movie><title>The Matrix</title><year>1999</year></movie>");
        var planPath = Path.Combine(fixture.Root, "plan.json");
        var sourceBytes = await File.ReadAllBytesAsync(movie);
        var nfoBytes = await File.ReadAllBytesAsync(Path.ChangeExtension(movie, ".nfo"));

        ProcessResult result;
        if (readmeExample.Contains(" config list ", StringComparison.Ordinal))
        {
            result = await fixture.RunAsync("config", "list", "--format", "json");
        }
        else if (readmeExample.Contains(" --save-plan ", StringComparison.Ordinal))
        {
            result = await fixture.RunAsync(
                "rename", "--path", input, "--output", output,
                "--pattern", "{n} ({y})", "--save-plan", planPath, "--format", "json");
        }
        else if (readmeExample.Contains(" --detect-only ", StringComparison.Ordinal))
        {
            result = await fixture.RunAsync(
                "match", "--path", input, "--recursive", "--detect-only", "--format", "json");
        }
        else if (readmeExample.Contains(" --plan ", StringComparison.Ordinal) &&
                 readmeExample.Contains(" --dry-run ", StringComparison.Ordinal))
        {
            await SaveSmallMoviePlanAsync(fixture, input, output, planPath);
            result = await fixture.RunAsync(
                "rename", "--plan", planPath, "--dry-run", "--format", "json");
        }
        else if (readmeExample.Contains(" --plan ", StringComparison.Ordinal) &&
                 readmeExample.Contains(" --yes ", StringComparison.Ordinal))
        {
            await SaveSmallMoviePlanAsync(fixture, input, output, planPath);
            result = await fixture.RunAsync(
                "rename", "--plan", planPath, "--yes", "--format", "json");
        }
        else if (readmeExample.Contains(" rename ", StringComparison.Ordinal))
        {
            result = await fixture.RunAsync(
                "rename", "--path", input, "--pattern", "{n} ({y})",
                "--dry-run", "--format", "json");
        }
        else
        {
            var arguments = readmeExample.Contains(" scan ", StringComparison.Ordinal)
                ? new[] { "scan", "--path", input, "--recursive", "--format", "json" }
                : new[] { "match", "--path", input, "--recursive", "--json" };
            result = await fixture.RunAsync(arguments);
        }

        result.ExitCode.Should().Be(CliExitCodes.Success,
            readmeExample + Environment.NewLine + result.StandardError);
        result.StandardOutput.Should().NotBeNullOrWhiteSpace();
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("status").GetString().Should().Be("success");
        var destination = Path.Combine(output, "The Matrix (1999).mkv");

        if (readmeExample.Contains(" --save-plan ", StringComparison.Ordinal))
        {
            File.Exists(planPath).Should().BeTrue();
            (await File.ReadAllBytesAsync(movie)).Should().Equal(sourceBytes);
            (await File.ReadAllBytesAsync(Path.ChangeExtension(movie, ".nfo"))).Should().Equal(nfoBytes);
        }
        else if (readmeExample.Contains(" --detect-only ", StringComparison.Ordinal))
        {
            var item = document.RootElement.GetProperty("items").EnumerateArray().Should()
                .ContainSingle().Which;
            item.TryGetProperty("provider", out var provider).Should().BeTrue();
            provider.ValueKind.Should().Be(JsonValueKind.Null);
            item.TryGetProperty("providerId", out var providerId).Should().BeTrue();
            providerId.ValueKind.Should().Be(JsonValueKind.Null);
            item.TryGetProperty("identity", out _).Should().BeFalse();
        }
        else if (readmeExample.Contains(" --plan ", StringComparison.Ordinal) &&
                 readmeExample.Contains(" --dry-run ", StringComparison.Ordinal))
        {
            File.Exists(movie).Should().BeTrue();
            File.Exists(destination).Should().BeFalse();
        }
        else if (readmeExample.Contains(" --plan ", StringComparison.Ordinal) &&
                 readmeExample.Contains(" --yes ", StringComparison.Ordinal))
        {
            File.Exists(movie).Should().BeFalse();
            File.Exists(destination).Should().BeTrue();
            (await File.ReadAllBytesAsync(destination)).Should().Equal(sourceBytes);
            File.Exists(Path.Combine(fixture.SettingsDirectory, "undo.json")).Should().BeTrue();
        }
        else if (readmeExample.Contains(" rename ", StringComparison.Ordinal))
        {
            var item = document.RootElement.GetProperty("items").EnumerateArray()
                .Single(value => value.GetProperty("original").GetString() == movie);
            item.GetProperty("newPath").GetString().Should()
                .Be(Path.Combine(input, "The Matrix (1999).mkv"));
            (await File.ReadAllBytesAsync(movie)).Should().Equal(sourceBytes);
        }
        else if (readmeExample.Contains(" match ", StringComparison.Ordinal))
        {
            var item = document.RootElement.GetProperty("items").EnumerateArray().Should()
                .ContainSingle().Which;
            item.GetProperty("matched").GetBoolean().Should().BeTrue();
            item.GetProperty("provider").GetString().Should().Be("NFO");
            item.GetProperty("title").GetString().Should().Be("The Matrix");
            item.GetProperty("year").GetInt32().Should().Be(1999);
        }
    }

    [Fact]
    public void ReadmeLiveProviderExample_IsExplicitlyMarkedAndNotRunOffline()
    {
        var readme = File.ReadAllText(FindRepositoryRoot("README.md"));
        var example =
            "dotnet run --project src\\MediaMatch.CLI -- match --path \".\\The.Matrix.1999.mkv\" --provider Wikidata --provider-id Q83495";

        readme.Should().Contain("Live-provider example:");
        readme.Should().Contain(example);
    }

    [Fact]
    public async Task MatchPerformsLookup_WhileScanAndDetectOnlyPreserveDetection()
    {
        using var fixture = new CliProcessFixture();
        var movie = Path.Combine(fixture.Root, "The.Matrix.1999.mkv");
        await File.WriteAllTextAsync(movie, "synthetic");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(movie, ".nfo"),
            "<movie><title>The Matrix</title><year>1999</year></movie>");

        var scan = await fixture.RunAsync(
            "scan", "--path", movie, "--json");
        var detectOnly = await fixture.RunAsync(
            "match", "--path", movie, "--detect-only", "--json");
        var localOnly = await fixture.RunAsync(
            "match", "--path", movie, "--local-only", "--json");
        var legacy = await fixture.RunAsync(
            "match", "--path", movie, "--legacy", "--json");
        var match = await fixture.RunAsync(
            "match", "--path", movie, "--json");

        scan.ExitCode.Should().Be(CliExitCodes.Success);
        detectOnly.ExitCode.Should().Be(CliExitCodes.Success);
        localOnly.ExitCode.Should().Be(CliExitCodes.Success);
        legacy.ExitCode.Should().Be(CliExitCodes.Success);
        match.ExitCode.Should().Be(CliExitCodes.Success);
        using var scanDocument = JsonDocument.Parse(scan.StandardOutput);
        using var detectOnlyDocument = JsonDocument.Parse(detectOnly.StandardOutput);
        using var localOnlyDocument = JsonDocument.Parse(localOnly.StandardOutput);
        using var legacyDocument = JsonDocument.Parse(legacy.StandardOutput);
        using var matchDocument = JsonDocument.Parse(match.StandardOutput);
        scanDocument.RootElement.GetProperty("items")[0]
            .GetProperty("matched").GetBoolean().Should().BeFalse();
        detectOnlyDocument.RootElement.GetProperty("items")[0]
            .GetProperty("matched").GetBoolean().Should().BeFalse();
        localOnlyDocument.RootElement.GetProperty("items")[0]
            .GetProperty("matched").GetBoolean().Should().BeFalse();
        legacyDocument.RootElement.GetProperty("items")[0]
            .GetProperty("matched").GetBoolean().Should().BeFalse();
        var matched = matchDocument.RootElement.GetProperty("items")[0];
        matched.GetProperty("matched").GetBoolean().Should().BeTrue();
        matched.GetProperty("applyReady").GetBoolean().Should().BeTrue();
        matched.GetProperty("provider").GetString().Should().Be("NFO");
        matched.GetProperty("year").GetInt32().Should().Be(1999);
    }

    [Fact]
    public async Task UndoJson_ProductionEntrypoint_ListsPreviewsAndAppliesFromTemporaryJournal()
    {
        using var fixture = new CliProcessFixture();
        var olderSession = Guid.NewGuid();
        var newerSession = Guid.NewGuid();
        var older = await CreateMovedJournalEntryAsync(
            fixture,
            olderSession,
            "Older.2024.mkv");
        var newer = await CreateMovedJournalEntryAsync(
            fixture,
            newerSession,
            "Newer.2025.mkv");
        var journalPath = Path.Combine(fixture.SettingsDirectory, "undo.json");
        using (var undo = new UndoService(
                   new PhysicalFileSystem(),
                   journalPath: journalPath))
        {
            await undo.RecordAsync([older], olderSession);
            await undo.RecordAsync([newer], newerSession);
        }

        var list = await fixture.RunAsync("undo", "--list", "--json");
        var lastPreview = await fixture.RunAsync("undo", "--last", "--json");

        list.ExitCode.Should().Be(CliExitCodes.Success);
        using (var listDocument = JsonDocument.Parse(list.StandardOutput))
        {
            var items = listDocument.RootElement.GetProperty("items")
                .EnumerateArray()
                .ToArray();
            items.Should().HaveCount(2);
            items.Should().OnlyContain(item =>
                item.GetProperty("preview").GetBoolean() &&
                !item.GetProperty("applied").GetBoolean());
        }
        lastPreview.ExitCode.Should().Be(CliExitCodes.Success);
        using (var previewDocument = JsonDocument.Parse(lastPreview.StandardOutput))
        {
            var item = previewDocument.RootElement.GetProperty("items")
                .EnumerateArray()
                .Single();
            item.GetProperty("sessionId").GetGuid().Should().Be(newerSession);
            item.GetProperty("newPath").GetString().Should().Be(newer.NewPath);
            item.GetProperty("preview").GetBoolean().Should().BeTrue();
        }
        File.Exists(newer.OriginalPath).Should().BeFalse();
        File.Exists(newer.NewPath).Should().BeTrue();

        var lastApplied = await fixture.RunAsync("undo", "--last", "--yes", "--json");
        lastApplied.ExitCode.Should().Be(CliExitCodes.Success);
        using (var appliedDocument = JsonDocument.Parse(lastApplied.StandardOutput))
        {
            var envelope = appliedDocument.RootElement;
            envelope.GetProperty("exitCode").GetInt32().Should().Be(CliExitCodes.Success);
            var item = envelope.GetProperty("items").EnumerateArray().Single();
            item.GetProperty("applied").GetBoolean().Should().BeTrue();
            item.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        }
        File.Exists(newer.OriginalPath).Should().BeTrue();
        File.Exists(newer.NewPath).Should().BeFalse();

        var sessionApplied = await fixture.RunAsync(
            "undo", olderSession.ToString(), "--yes", "--json");
        sessionApplied.ExitCode.Should().Be(CliExitCodes.Success);
        using (var sessionDocument = JsonDocument.Parse(sessionApplied.StandardOutput))
        {
            sessionDocument.RootElement.GetProperty("items")
                .EnumerateArray().Single()
                .GetProperty("sessionId").GetGuid().Should().Be(olderSession);
        }
        File.Exists(older.OriginalPath).Should().BeTrue();
        File.Exists(older.NewPath).Should().BeFalse();

        var conflict = await fixture.RunAsync("undo", "--list", "--yes", "--json");
        conflict.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        using var conflictDocument = JsonDocument.Parse(conflict.StandardOutput);
        conflictDocument.RootElement.GetProperty("errors")
            .EnumerateArray().Select(error => error.GetString())
            .Should().Contain("--yes cannot be combined with --list.");

        static async Task<UndoEntry> CreateMovedJournalEntryAsync(
            CliProcessFixture fixture,
            Guid sessionId,
            string fileName)
        {
            var input = Directory.CreateDirectory(
                Path.Combine(fixture.Root, "undo-input")).FullName;
            var output = Directory.CreateDirectory(
                Path.Combine(fixture.Root, "undo-output")).FullName;
            var original = Path.Combine(input, fileName);
            var destination = Path.Combine(output, fileName);
            await File.WriteAllTextAsync(original, fileName);
            File.Move(original, destination);
            return new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                SessionId: sessionId);
        }
    }

    [Fact]
    public async Task VerboseJson_KeepsStdoutValidAndWritesDiagnosticsToStderr()
    {
        using var fixture = new CliProcessFixture();
        var movie = Path.Combine(fixture.Root, "Verbose.Movie.2020.mkv");
        await File.WriteAllTextAsync(movie, "synthetic");

        var result = await fixture.RunAsync(
            "match",
            "--path",
            movie,
            "--detect-only",
            "--verbose",
            "--json");

        result.ExitCode.Should().Be(CliExitCodes.Success, result.StandardError);
        var parse = () => JsonDocument.Parse(result.StandardOutput);
        parse.Should().NotThrow();
        result.StandardError.Should().Contain("command=match");
        result.StandardError.Should().Contain("configuration=persisted");
        result.StandardOutput.Should().NotContain("command=match");
    }

    [Fact]
    public async Task RenameMNamersOptions_ProduceDryRunOnlyContainedScenePaths()
    {
        using var fixture = new CliProcessFixture();
        var input = Path.Combine(fixture.Root, "input");
        var output = Path.Combine(fixture.Root, "output");
        Directory.CreateDirectory(input);
        var movie = Path.Combine(input, "The.Movie.2020.mkv");
        await File.WriteAllTextAsync(movie, "synthetic");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(movie, ".nfo"),
            "<movie><title>The Movie</title><year>2020</year></movie>");

        var result = await fixture.RunAsync(
            "rename",
            movie,
            "--movie-format",
            "{n} ({y})",
            "--movie-directory",
            output,
            "--lower",
            "--scene",
            "--replace-after",
            "The=Release",
            "--dry-run",
            "--quiet",
            "--json");

        result.ExitCode.Should().Be(CliExitCodes.Success, result.StandardError);
        result.StandardOutput.Should().NotContain("\u001b[");
        using var document = JsonDocument.Parse(result.StandardOutput);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        items.Single(item =>
                item.GetProperty("original").GetString() == movie &&
                item.GetProperty("success").GetBoolean())
            .GetProperty("newPath").GetString()
            .Should().Be(Path.Combine(output, "release.movie.2020.mkv"));
        File.ReadAllText(movie).Should().Be("synthetic");
        Directory.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task RenameReplaceBefore_ProductionProcessUsesTransformedFnAndPreservesNfoSource()
    {
        using var fixture = new CliProcessFixture();
        var output = Path.Combine(fixture.Root, "output");
        var movie = Path.Combine(fixture.Root, "The.Matrixx.1999.mkv");
        var nfo = Path.ChangeExtension(movie, ".nfo");
        await File.WriteAllBytesAsync(movie, [0x31, 0x32, 0x33]);
        await File.WriteAllTextAsync(
            nfo,
            "<movie><title>The Matrix</title><year>1999</year></movie>");
        var sourceBytes = await File.ReadAllBytesAsync(movie);
        var nfoBytes = await File.ReadAllBytesAsync(nfo);

        var result = await fixture.RunAsync(
            "rename",
            movie,
            "--pattern",
            "{fn}",
            "--movie-directory",
            output,
            "--replace-before",
            "Matrixx=Matrix",
            "--dry-run",
            "--quiet",
            "--json");

        result.ExitCode.Should().Be(CliExitCodes.Success, result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var item = document.RootElement.GetProperty("items").EnumerateArray()
            .Single(value => value.GetProperty("original").GetString() == movie);
        item.GetProperty("success").GetBoolean().Should().BeTrue();
        item.GetProperty("newPath").GetString()
            .Should().Be(Path.Combine(output, "The.Matrix.1999.mkv"));
        (await File.ReadAllBytesAsync(movie)).Should().Equal(sourceBytes);
        (await File.ReadAllBytesAsync(nfo)).Should().Equal(nfoBytes);
        Directory.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task RenameMNamesIgnore_InvalidRegexFailsBeforeMutation()
    {
        using var fixture = new CliProcessFixture();
        var result = await fixture.RunAsync(
            "rename",
            "--path",
            fixture.Root,
            "--ignore",
            "[",
            "--dry-run",
            "--json");

        result.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("errors")[0].GetString()
            .Should().Contain("Invalid --ignore regular expression");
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
        checkDocument.RootElement.GetProperty("items")
            .EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "tvmaze")
            .GetProperty("configured")
            .GetBoolean()
            .Should().BeTrue();
        checkDocument.RootElement.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "wikidata")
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
    public async Task ConfigIgnoreAndDump_UseDefaultsAndRedactPersistedSecrets()
    {
        const string marker = "SYNTHETIC-OMDB-MARKER";
        using var fixture = new CliProcessFixture();
        await fixture.WriteSettingsAsync(new AppSettings
        {
            ApiKeys = new ApiKeySettings
            {
                OmdbApiKey = marker
            }
        });

        var persisted = await fixture.RunAsync("config", "dump", "--json");
        var ignored = await fixture.RunAsync(
            "config", "list", "--config-ignore", "--json");
        var rootDump = await fixture.RunAsync("--config-dump", "--json");

        persisted.ExitCode.Should().Be(CliExitCodes.Success);
        ignored.ExitCode.Should().Be(CliExitCodes.Success);
        rootDump.ExitCode.Should().Be(CliExitCodes.Success);
        string.Join(
                Environment.NewLine,
                persisted.StandardOutput,
                ignored.StandardOutput,
                rootDump.StandardOutput)
            .Should().NotContain(marker);
        using var ignoredDocument = JsonDocument.Parse(ignored.StandardOutput);
        ignoredDocument.RootElement.GetProperty("items")
            .EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "omdb_api_key")
            .GetProperty("value").GetString().Should().Be("<not set>");
    }

    [Fact]
    public async Task ConfigGetAndDump_WithMarkerSecret_NeverExposeMarker()
    {
        const string marker = "MARKER-SECRET-1234";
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
        var dump = await fixture.RunAsync("config", "dump", "--format", "json");
        var revealedDump = await fixture.RunAsync(
            "config",
            "dump",
            "--reveal",
            "--format",
            "json");

        set.ExitCode.Should().Be(CliExitCodes.Success);
        get.ExitCode.Should().Be(CliExitCodes.Success);
        dump.ExitCode.Should().Be(CliExitCodes.Success);
        revealedDump.ExitCode.Should().Be(CliExitCodes.Success);

        var settingsJson = await File.ReadAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "settings.json"));
        var credentialStore = await File.ReadAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "credentials.dat"));
        var captured = string.Join(
            Environment.NewLine,
            set.StandardOutput,
            set.StandardError,
            get.StandardOutput,
            get.StandardError,
            dump.StandardOutput,
            dump.StandardError,
            revealedDump.StandardOutput,
            revealedDump.StandardError,
            settingsJson,
            credentialStore,
            fixture.ReadAllLogs());

        captured.Should().NotContain(marker);
        using var getDocument = JsonDocument.Parse(get.StandardOutput);
        getDocument.RootElement.GetProperty("items").GetProperty("value")
            .GetString().Should().Be("****");
    }

    [Theory]
    [InlineData("match")]
    [InlineData("rename")]
    public async Task PinnedEpisodeProvider_WithoutKey_ReturnsConfigurationError(string command)
    {
        using var fixture = new CliProcessFixture();
        var media = Path.Combine(fixture.Root, "Example.Show.S01E02.mkv");
        await File.WriteAllTextAsync(media, "fixture");
        var arguments = new List<string> { command, media, "--episode-api", "omdb", "--json" };
        if (command == "rename")
            arguments.Add("--dry-run");

        var result = await fixture.RunAsync([.. arguments]);

        result.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("errors").EnumerateArray().Should().ContainSingle()
            .Which.GetString().Should().Be("Provider 'omdb' is not configured.");
        (await File.ReadAllTextAsync(media)).Should().Be("fixture");
    }

    [Theory]
    [InlineData("series")]
    [InlineData("movie")]
    [Trait("Category", "OfflineCliService")]
    public async Task Lookup_RejectedTmdbKey_ReturnsConfigurationErrorWithKeyGuidance(string kind)
    {
        using var fixture = new CliProcessFixture();
        var services = await CliComposition.BuildServicesAsync(
            new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory),
            workingDirectory: fixture.Root,
            homeDirectory: fixture.Root);
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handler.Protected().Setup<Task<HttpResponseMessage>>(
                "SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var client = new HttpClient(handler.Object, disposeHandler: false);
        services.AddSingleton<IMediaProviderRegistry>(sp =>
        {
            var diagnostics = sp.GetRequiredService<IProviderFailureDiagnostics>();
            var transport = new MediaMatchHttpClient(client,
                NullLogger<MediaMatchHttpClient>.Instance, maxRetries: 0,
                failureDiagnostics: diagnostics, providerName: "tmdb");
            var cache = sp.GetRequiredService<MetadataCache>();
            var config = new ApiConfiguration { TmdbApiKey = "synthetic-rejected-key" };
            var movies = new TmdbMovieProvider(transport, cache, config,
                NullLogger<TmdbMovieProvider>.Instance, failureDiagnostics: diagnostics);
            var episodes = new TmdbEpisodeProvider(transport, cache, config,
                NullLogger<TmdbEpisodeProvider>.Instance, failureDiagnostics: diagnostics);
            return new MediaProviderRegistry([
                new LegacyMediaMetadataProviderAdapter("tmdb", "TMDb", movies, episodes, ProviderAuthMode.ApiKey)
            ]);
        });
        await using var servicesScope = services.BuildServiceProvider();
        var output = new RecordingCommandOutput();

        var exitCode = await CreateCommandLine(servicesScope).InvokeAsync(
            ["lookup", kind, "Dexter", "--provider", "tmdb", "--format", "json"],
            output, new CliCommandInteraction(), fixture.Root);

        exitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        var result = output.Events.OfType<CommandResultEvent>().Single().Result;
        const string guidance = "TMDB rejected the configured API key (HTTP 401). Update tmdb_api_key.";
        result.Message.Should().Be(guidance);
        result.EffectiveErrors.Should().Equal(guidance, "Provider 'tmdb' is unavailable.");
    }

    [Fact]
    public async Task SubtitleJson_UnconfiguredProductionProvider_ReturnsActionableUsageError()
    {
        using var fixture = new CliProcessFixture();
        var media = Path.Combine(fixture.Root, "Unconfigured.Movie.2020.mkv");
        await File.WriteAllTextAsync(media, string.Empty);

        var result = await fixture.RunAsync(
            "subtitle",
            "--path",
            media,
            "--format",
            "json");

        result.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        result.StandardError.Should().BeEmpty();
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("command").GetString().Should().Be("subtitle");
        document.RootElement.GetProperty("status").GetString().Should().Be("error");
        document.RootElement.GetProperty("exitCode").GetInt32()
            .Should().Be(CliExitCodes.UsageOrConfiguration);
        document.RootElement.GetProperty("errors")[0].GetString()
            .Should().Be(
                "No subtitle provider is configured. Set opensubtitles_api_key with the 'config set' command.");
    }

    [Fact]
    [Trait("Category", "OfflineCliService")]
    public async Task SubtitleJson_AvailableProductionProvider_MockedHandlerResolvesOpenSubtitles()
    {
        using var fixture = new CliProcessFixture();
        var media = Path.Combine(fixture.Root, "Available.Movie.2020.mkv");
        await File.WriteAllTextAsync(media, "synthetic media");

        string? outboundUrl = null;
        string? apiKeyHeader = null;
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) =>
            {
                outboundUrl = request.RequestUri?.AbsoluteUri;
                request.Headers.TryGetValues("Api-Key", out var values);
                apiKeyHeader = values?.SingleOrDefault();
            })
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "data": [{
                        "attributes": {
                          "release": "Available.Movie.2020.en",
                          "language": "en",
                          "download_count": 42,
                          "format": "srt",
                          "files": [{"file_id": 123, "file_name": "Available.Movie.2020.en.srt"}]
                        }
                      }]
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            });

        var services = await CliComposition.BuildServicesAsync(
            new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory),
            workingDirectory: fixture.Root,
            homeDirectory: fixture.Root);
        var http = new MediaMatchHttpClient(
            new HttpClient(handler.Object),
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0);
        var provider = new OpenSubtitlesProvider(
            http,
            new ApiConfiguration(),
            new ApiKeySettings
            {
                OpenSubtitlesApiKey = "SYNTHETIC-OPENSUBTITLES-MARKER"
            },
            NullLogger<OpenSubtitlesProvider>.Instance);
        services.AddSingleton<ISubtitleProvider>(provider);

        await using var providerScope = services.BuildServiceProvider();
        var app = new MediaMatchCommandLine(
            new CliCommandExecutor(providerScope),
            new RegisteredDataSourceCatalog(
                providerScope.GetServices<IMovieProvider>(),
                providerScope.GetServices<IEpisodeProvider>()));
        var result = await InvokeJsonAsync(app, fixture.Root, "subtitle", "--path", media, "--lang", "en");
        outboundUrl.Should().Contain("/api/v1/subtitles")
            .And.Contain("query=Available.Movie.2020")
            .And.Contain("languages=en");
        apiKeyHeader.Should().Be("SYNTHETIC-OPENSUBTITLES-MARKER");
        result.GetProperty("command").GetString().Should().Be("subtitle");
        var items = result.GetProperty("items").EnumerateArray().ToArray();
        items.Should().ContainSingle();
        items[0].GetProperty("name").GetString()
            .Should().Be("Available.Movie.2020.en");
        items[0].GetProperty("provider").GetString()
            .Should().Be("OpenSubtitles");
        items[0].GetProperty("fileId").GetInt32().Should().Be(123);
        items[0].GetProperty("exactMatch").GetBoolean().Should().BeFalse();
    }

    [Fact]
    [Trait("Category", "OfflineCliService")]
    public async Task SubtitleJson_ExactMatch_IsListedBeforeMorePopularNameResultsWithoutADownload()
    {
        using var fixture = new CliProcessFixture();
        var media = Path.Combine(fixture.Root, "Available.Movie.2020.mkv");
        var content = new byte[200_003];
        new Random(1).NextBytes(content);
        await File.WriteAllBytesAsync(media, content);
        var requests = new List<string>();
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
                var exact = request.RequestUri.Query.Contains("moviehash=", StringComparison.Ordinal);
                var item = exact
                    ? """{"release":"Exact","language":"en","download_count":1,"moviehash_match":true,"files":[{"file_id":7}]}"""
                    : """{"release":"Popular","language":"en","download_count":900,"files":[{"file_id":8}]}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $$$"""{"data":[{"attributes":{{{item}}}}]}""", Encoding.UTF8, "application/json")
                };
            });
        var services = await CliComposition.BuildServicesAsync(
            new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory),
            workingDirectory: fixture.Root,
            homeDirectory: fixture.Root);
        services.AddSingleton<ISubtitleProvider>(new OpenSubtitlesProvider(
            new MediaMatchHttpClient(
                new HttpClient(handler.Object),
                NullLogger<MediaMatchHttpClient>.Instance,
                maxRetries: 0),
            new ApiConfiguration(),
            new ApiKeySettings { OpenSubtitlesApiKey = "SYNTHETIC-OPENSUBTITLES-MARKER" },
            NullLogger<OpenSubtitlesProvider>.Instance));
        await using var provider = services.BuildServiceProvider();
        var app = new MediaMatchCommandLine(
            new CliCommandExecutor(provider),
            new RegisteredDataSourceCatalog(
                provider.GetServices<IMovieProvider>(),
                provider.GetServices<IEpisodeProvider>()));

        var result = await InvokeJsonAsync(app, fixture.Root, "subtitle", "--path", media, "--lang", "en");

        result.GetProperty("items").EnumerateArray()
            .Select(item => (item.GetProperty("fileId").GetInt32(), item.GetProperty("exactMatch").GetBoolean()))
            .Should().Equal((7, true), (8, false));
        requests.Should().Equal("GET /api/v1/subtitles", "GET /api/v1/subtitles");
    }

    private static async Task<JsonElement> InvokeJsonAsync(
        MediaMatchCommandLine app, string directory, params string[] arguments)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var originalOut = Console.Out;
        var originalError = Console.Error;
        int exitCode;
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            exitCode = await app.InvokeAsync(
                [.. arguments, "-o", "json"],
                new CliConsoleOutput(json: true),
                new CliCommandInteraction(),
                directory);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        var run = new CliRun(exitCode, stdout.ToString(), stderr.ToString());
        run.ExitCode.Should().Be(CliExitCodes.Success, run.ToString());
        run.StandardError.Should().BeEmpty();
        return E2EContract.Envelope(run, arguments[0]);
    }

    [Fact]
    public async Task SubtitleDownload_RequiresConsentAndAllowsOfflinePreviewWithoutAKey()
    {
        using var fixture = new CliProcessFixture();
        var media = Path.Combine(fixture.Root, "Film.mkv");
        await File.WriteAllTextAsync(media, "synthetic");
        string[] args = ["subtitle", "download", "--path", media, "--file-id", "123", "--to", fixture.Root, "-o", "json"];

        var refused = await fixture.RunAsync(args);
        refused.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        var preview = await fixture.RunAsync([.. args, "--dry-run"]);
        preview.ExitCode.Should().Be(CliExitCodes.Success);
        using var response = JsonDocument.Parse(preview.StandardOutput);
        response.RootElement.GetProperty("command").GetString().Should().Be("subtitle download");
        var item = response.RootElement.GetProperty("items");
        item.GetProperty("fileId").GetInt32().Should().Be(123);
        item.GetProperty("destination").GetString().Should().Be(fixture.Root);
        item.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        var unavailable = await fixture.RunAsync([.. args, "--confirm"]);
        unavailable.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        unavailable.StandardOutput.Should().Contain("Configure OpenSubtitles");
        Directory.EnumerateFiles(fixture.Root, "*.srt").Should().BeEmpty();
    }

    [Fact]
    public async Task SubtitleConfiguration_ProductionProviderReceivesEncryptedSyntheticKey()
    {
        const string marker = "SYNTHETIC-OPENSUBTITLES-MARKER";
        using var fixture = new CliProcessFixture();

        var set = await fixture.RunAsync(
            "config",
            "set",
            "opensubtitles_api_key",
            marker,
            "--format",
            "json");
        var check = await fixture.RunAsync("config", "check", "--format", "json");

        set.ExitCode.Should().Be(CliExitCodes.Success);
        check.ExitCode.Should().Be(CliExitCodes.Success);
        using var document = JsonDocument.Parse(check.StandardOutput);
        document.RootElement.GetProperty("items")
            .EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "opensubtitles")
            .GetProperty("configured").GetBoolean().Should().BeTrue();

        var settingsJson = await File.ReadAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "settings.json"));
        string.Join(
                Environment.NewLine,
                set.StandardOutput,
                set.StandardError,
                check.StandardOutput,
                check.StandardError,
                settingsJson,
                fixture.ReadAllLogs())
            .Should()
            .NotContain(marker);
    }

    [Fact]
    public void SubtitleProviderAvailability_UsesInterfaceContract()
    {
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(item => item.IsAvailable).Returns(false);

        SubtitleCommand.IsAvailable(provider.Object).Should().BeFalse();
        provider.VerifyGet(item => item.IsAvailable, Times.Once);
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
    public async Task ProductionContainer_Issue17TmdbConfiguredKeyIsSentByRealProvider()
    {
        const string marker = "SYNTHETIC-ISSUE17-TMDB-MARKER";
        using var fixture = new CliProcessFixture();

        var set = await fixture.RunAsync(
            "config",
            "set",
            "tmdb_api_key",
            marker,
            "--format",
            "json");
        var check = await fixture.RunAsync("config", "check", "--format", "json");

        set.ExitCode.Should().Be(CliExitCodes.Success);
        check.ExitCode.Should().Be(CliExitCodes.Success);
        using var checkDocument = JsonDocument.Parse(check.StandardOutput);
        checkDocument.RootElement.GetProperty("items")
            .EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "tmdb")
            .GetProperty("configured").GetBoolean().Should().BeTrue();

        var settingsJson = await File.ReadAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "settings.json"));
        settingsJson.Should().NotContain(marker);
        using var profileDocument = JsonDocument.Parse(settingsJson);
        profileDocument.RootElement.GetProperty("apiKeys").GetProperty("tmdbApiKey").GetString()
            .Should().BeEmpty();
        var credentialStore = await File.ReadAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "credentials.dat"));
        string.Join(
                Environment.NewLine,
                set.StandardOutput,
                set.StandardError,
                check.StandardOutput,
                check.StandardError,
                settingsJson,
                credentialStore,
                fixture.ReadAllLogs())
            .Should()
            .NotContain(marker);

        string? outboundUrl = null;
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) =>
                outboundUrl = request.RequestUri?.AbsoluteUri)
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"results":[{"id":17017,"title":"Issue17 Synthetic Movie","original_title":"Issue17 Synthetic Movie","release_date":"2026-01-01","original_language":"en"}]}""",
                    Encoding.UTF8,
                    "application/json")
            });

        var services = await CliComposition.BuildServicesAsync(
            new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory),
            workingDirectory: fixture.Root,
            homeDirectory: fixture.Root);
        var http = new MediaMatchHttpClient(
            new HttpClient(handler.Object),
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0);
        var providerClientFactory = new Mock<IProviderHttpClientFactory>();
        providerClientFactory
            .Setup(factory => factory.Create(
                It.IsAny<string>(),
                It.IsAny<int>()))
            .Returns(http);
        services.AddSingleton(providerClientFactory.Object);

        using var provider = services.BuildServiceProvider();
        var tmdb = provider.GetServices<IMovieProvider>()
            .OfType<TmdbMovieProvider>()
            .Single();

        tmdb.IsConfigured.Should().BeTrue();
        var movies = await tmdb.SearchAsync("Issue17 Synthetic Movie");
        movies.Should().ContainSingle(movie =>
            movie.Name == "Issue17 Synthetic Movie" &&
            movie.TmdbId == 17017);

        outboundUrl.Should().NotBeNullOrWhiteSpace();
        var queryStart = outboundUrl!.IndexOf('?');
        queryStart.Should().BeGreaterThanOrEqualTo(0);
        var parameters = outboundUrl[(queryStart + 1)..]
            .Split('&', StringSplitOptions.RemoveEmptyEntries);
        parameters.Count(parameter => parameter.StartsWith("api_key=", StringComparison.Ordinal))
            .Should().Be(1);
        var apiKeyParameter = parameters.Single(parameter =>
            parameter.StartsWith("api_key=", StringComparison.Ordinal));
        Uri.UnescapeDataString(apiKeyParameter["api_key=".Length..])
            .Should().Be(marker);

        handler.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task ConfigCommands_TvdbPinIsEncryptedAndRedactedByDefault()
    {
        const string marker = "TVDB-PIN-MARKER";
        using var fixture = new CliProcessFixture();

        var set = await fixture.RunAsync(
            "config",
            "set",
            "tvdb_pin",
            marker,
            "--format",
            "json");
        var masked = await fixture.RunAsync(
            "config",
            "get",
            "tvdb_pin",
            "--format",
            "json");
        var revealed = await fixture.RunAsync(
            "config",
            "get",
            "tvdb_pin",
            "--reveal",
            "--format",
            "json");

        set.ExitCode.Should().Be(0);
        masked.ExitCode.Should().Be(0);
        revealed.ExitCode.Should().Be(0);
        using var maskedDocument = JsonDocument.Parse(masked.StandardOutput);
        maskedDocument.RootElement.GetProperty("items").GetProperty("value").GetString()
            .Should().Be("****");
        using var revealedDocument = JsonDocument.Parse(revealed.StandardOutput);
        revealedDocument.RootElement.GetProperty("items").GetProperty("value").GetString()
            .Should().Be(marker);
        var settingsJson = await File.ReadAllTextAsync(
            Path.Combine(fixture.SettingsDirectory, "settings.json"));
        settingsJson.Should().NotContain(marker);
        string.Join(
                Environment.NewLine,
                set.StandardOutput,
                set.StandardError,
                masked.StandardOutput,
                masked.StandardError,
                settingsJson,
                fixture.ReadAllLogs())
            .Should()
            .NotContain(marker);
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
        result.StandardOutput.Should().Contain("Usage:").And.Contain("mediamatch");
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
        var companion = Path.Combine(fixture.Root, "Matched.Movie.2020.nfo");
        await File.WriteAllTextAsync(matched, string.Empty);
        await File.WriteAllTextAsync(missed, string.Empty);
        if (includeMatch)
        {
            await File.WriteAllTextAsync(
                companion,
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
        items.EnumerateArray().Should().HaveCount(includeMatch ? 3 : 2);
        items.EnumerateArray().Single(item => item.GetProperty("original").GetString() == matched)
            .GetProperty("success").GetBoolean().Should().Be(includeMatch);
        items.EnumerateArray().Single(item => item.GetProperty("original").GetString() == missed)
            .GetProperty("success").GetBoolean().Should().BeFalse();
        if (includeMatch)
        {
            items.EnumerateArray().Single(item => item.GetProperty("original").GetString() == companion)
                .GetProperty("success").GetBoolean().Should().BeTrue();
        }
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

    [Theory]
    [InlineData(
        "movie",
        "Breaking.Bad.S01E01.1080p.mkv",
        "<movie><title>Movie Override</title><year>2020</year></movie>",
        "MOVIE-Movie Override-2020.mkv")]
    [InlineData(
        "episode",
        "The.Movie.2020.mkv",
        "<episodedetails><showtitle>Series Override</showtitle><season>1</season><episode>1</episode><title>Pilot</title></episodedetails>",
        "SERIES\\Series Override\\Season 01\\Series Override - S01E01 - Pilot.mkv")]
    public async Task RenameMediaOverride_UsesDistinctConfiguredPatternAndRootThroughProductionEntryPoint(
        string mediaOverride,
        string sourceName,
        string nfoContents,
        string expectedRelativePath)
    {
        using var fixture = new CliProcessFixture();
        var source = Path.Combine(fixture.Root, sourceName);
        await File.WriteAllBytesAsync(source, [0x43, 0x4c, 0x49, 0x2d, 0x4d, 0x45, 0x44, 0x49, 0x41]);
        await File.WriteAllTextAsync(Path.ChangeExtension(source, ".nfo"), nfoContents);
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var nfoBytes = await File.ReadAllBytesAsync(Path.ChangeExtension(source, ".nfo"));
        var movieRoot = Path.Combine(fixture.Root, "DISTINCT-MOVIE-ROOT");
        var seriesRoot = Path.Combine(fixture.Root, "DISTINCT-SERIES-ROOT");
        await fixture.WriteSettingsAsync(new AppSettings
        {
            RenamePatterns = new Core.Configuration.RenameSettings
            {
                MoviePattern = "MOVIE-{n}-{y}{extension}",
                SeriesPattern = "SERIES/{n}/Season {s00}/{n} - {s00e00} - {t}{extension}"
            },
            OutputFolders = new OutputFolderSettings
            {
                MoviesRoot = movieRoot,
                SeriesRoot = seriesRoot
            }
        });

        var pipeline = new Mock<IMatchingPipeline>();
        pipeline.Setup(value => value.ProcessAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(mediaOverride == "movie"
                ? new MatchResult(
                    MediaType.Movie,
                    1,
                    "synthetic",
                    Movie: new Movie("Movie Override", 2020))
                : new MatchResult(
                    MediaType.TvSeries,
                    1,
                    "synthetic",
                    Episode: new Episode("Series Override", 1, 1, "Pilot"),
                    SeriesInfo: new SeriesInfo(
                        "Series Override", "1", null, null, null, null, null, [])));
        var services = await CliComposition.BuildServicesAsync(
            new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory));
        var preview = new RenamePreviewService(
            pipeline.Object,
            new ScribanExpressionEngine());
        var observedPreview = new ObservingRenamePreview(preview);
        services.AddSingleton<IRenamePreviewService>(observedPreview);
        services.AddSingleton(pipeline.Object);
        using var provider = services.BuildServiceProvider();
        var output = new RecordingCommandOutput();
        var commandLine = new MediaMatchCommandLine(
            new CliCommandExecutor(provider),
            new RegisteredDataSourceCatalog(
                provider.GetServices<IMovieProvider>(),
                provider.GetServices<IEpisodeProvider>()));
        var exitCode = await commandLine.InvokeAsync(
            [
                "rename",
                "--path",
                source,
                "--media",
                mediaOverride,
                "--dry-run",
                "--format",
                "json"
            ],
            output,
            new CliCommandInteraction(),
            fixture.Root);

        exitCode.Should().Be(CliExitCodes.Success);
        var expectedRoot = mediaOverride == "movie" ? movieRoot : seriesRoot;
        var expectedDestination = Path.Combine(
            expectedRoot,
            expectedRelativePath.Replace('\\', Path.DirectorySeparatorChar));
        observedPreview.Pattern.Should().Be(
            mediaOverride == "movie"
                ? "MOVIE-{n}-{y}{extension}"
                : "SERIES/{n}/Season {s00}/{n} - {s00e00} - {t}{extension}");
        observedPreview.OutputRoot.Should().Be(expectedRoot);
        var sourceItem = observedPreview.Plan!.Items
            .Single(item => item.OriginalPath == source);
        sourceItem.NewPath.Should().Be(expectedDestination);
        sourceItem.Success.Should().BeTrue();
        (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
        (await File.ReadAllBytesAsync(Path.ChangeExtension(source, ".nfo"))).Should().Equal(nfoBytes);
        Directory.Exists(movieRoot).Should().BeFalse();
        Directory.Exists(seriesRoot).Should().BeFalse();
    }

    [Fact]
    public async Task RenameJson_UsesPerMediaConfiguredPatternsAndOutputRoot()
    {
        using var fixture = new CliProcessFixture();
        var input = Path.Combine(fixture.Root, "input");
        var output = Path.Combine(fixture.Root, "configured library");
        Directory.CreateDirectory(input);
        var movie = Path.Combine(input, "Movie.Input.2020.mkv");
        var episode = Path.Combine(input, "Show.S01E01.mkv");
        await File.WriteAllTextAsync(movie, string.Empty);
        await File.WriteAllTextAsync(
            Path.ChangeExtension(movie, ".nfo"),
            "<movie><title>Movie Result</title><year>2020</year></movie>");
        await File.WriteAllTextAsync(episode, string.Empty);
        await File.WriteAllTextAsync(
            Path.ChangeExtension(episode, ".nfo"),
            "<episodedetails><showtitle>Show Result</showtitle><season>1</season>" +
            "<episode>1</episode><title>Pilot</title></episodedetails>");
        await fixture.WriteSettingsAsync(new AppSettings
        {
            RenamePatterns = new Core.Configuration.RenameSettings
            {
                MoviePattern = "MOVIE-{n} ({y}){extension}",
                SeriesPattern = "SERIES-{n}-{s00e00}-{t}{extension}"
            },
            OutputFolders = new OutputFolderSettings
            {
                MoviesRoot = output,
                SeriesRoot = output
            }
        });

        var result = await fixture.RunAsync(
            "rename",
            "--path",
            input,
            "--dry-run",
            "--format",
            "json");

        result.ExitCode.Should().Be(CliExitCodes.Success, result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
        items.Single(item => item.GetProperty("original").GetString() == movie)
            .GetProperty("newPath").GetString().Should()
            .Be(Path.Combine(output, "MOVIE-Movie Result (2020).mkv"));
        items.Single(item => item.GetProperty("original").GetString() == episode)
            .GetProperty("newPath").GetString().Should()
            .Be(Path.Combine(output, "SERIES-Show Result-S01E01-Pilot.mkv"));

        var explicitOutput = Path.Combine(fixture.Root, "explicit output");
        var overridden = await fixture.RunAsync(
            "rename",
            "--path",
            input,
            "--pattern",
            "OVERRIDE-{n}{extension}",
            "--output",
            explicitOutput,
            "--dry-run",
            "--format",
            "json");

        overridden.ExitCode.Should().Be(CliExitCodes.Success, overridden.StandardError);
        using var overriddenDocument = JsonDocument.Parse(overridden.StandardOutput);
        var overriddenItems = overriddenDocument.RootElement.GetProperty("items")
            .EnumerateArray()
            .ToArray();
        overriddenItems.Single(item => item.GetProperty("original").GetString() == movie)
            .GetProperty("newPath").GetString().Should()
            .Be(Path.Combine(explicitOutput, "OVERRIDE-Movie Result.mkv"));
        overriddenItems.Single(item => item.GetProperty("original").GetString() == episode)
            .GetProperty("newPath").GetString().Should()
            .Be(Path.Combine(explicitOutput, "OVERRIDE-Show Result.mkv"));

        var movies = Path.Combine(fixture.Root, "movies");
        var series = Path.Combine(fixture.Root, "series");
        await fixture.WriteSettingsAsync(new AppSettings
        {
            RenamePatterns = new Core.Configuration.RenameSettings
            {
                MoviePattern = "{n} ({y})",
                SeriesPattern = "{n}/{s00e00} - {t}"
            },
            OutputFolders = new OutputFolderSettings { MoviesRoot = movies, SeriesRoot = series }
        });
        var planPath = Path.Combine(fixture.Root, "mixed.json");
        var saved = await fixture.RunAsync(
            "rename", "--path", input, "--action", "move", "--save-plan", planPath, "--format", "json");
        saved.ExitCode.Should().Be(CliExitCodes.Success, saved.StandardOutput + saved.StandardError);

        var applied = await fixture.RunAsync(
            "rename", "--plan", planPath, "--yes", "--format", "json");

        applied.ExitCode.Should().Be(CliExitCodes.Success, applied.StandardOutput + applied.StandardError);
        File.Exists(movie).Should().BeFalse();
        File.Exists(episode).Should().BeFalse();
        File.Exists(Path.Combine(movies, "Movie Result (2020).mkv")).Should().BeTrue();
        File.Exists(Path.Combine(movies, "Movie Result (2020).nfo")).Should().BeTrue();
        File.Exists(Path.Combine(series, "Show Result", "S01E01 - Pilot.mkv")).Should().BeTrue();
        File.Exists(Path.Combine(series, "Show Result", "S01E01 - Pilot.nfo")).Should().BeTrue();
    }

    [Fact]
    public async Task RenameExactSelection_SavesAndAppliesReviewedPlan()
    {
        using var fixture = new CliProcessFixture();
        var input = Path.Combine(fixture.Root, "input");
        var output = Path.Combine(fixture.Root, "output");
        var planPath = Path.Combine(fixture.Root, "reviewed.json");
        Directory.CreateDirectory(input);
        var movie = Path.Combine(input, "Exact.Movie.2020.mkv");
        await File.WriteAllTextAsync(movie, "reviewed source");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(movie, ".nfo"),
            "<movie><title>Exact Movie</title><year>2020</year></movie>");

        var saved = await fixture.RunAsync(
            "rename",
            "--path",
            movie,
            "--provider",
            "NFO",
            "--provider-id",
            "1",
            "--action",
            "copy",
            "--output",
            output,
            "--save-plan",
            planPath,
            "--format",
            "json");

        saved.ExitCode.Should().Be(
            CliExitCodes.Success,
            saved.StandardOutput + saved.StandardError);
        File.Exists(planPath).Should().BeTrue();
        File.Exists(movie).Should().BeTrue();
        Directory.Exists(output).Should().BeFalse();
        using var savedDocument = JsonDocument.Parse(saved.StandardOutput);
        var savedItem = savedDocument.RootElement.GetProperty("items")
            .GetProperty("items")
            .EnumerateArray()
            .Single(item =>
                item.GetProperty("original").GetString() == movie &&
                item.GetProperty("success").GetBoolean());
        var destination = savedItem.GetProperty("newPath").GetString();
        destination.Should().NotBeNullOrWhiteSpace();

        var applied = await fixture.RunAsync(
            "rename",
            "--plan",
            planPath,
            "--yes",
            "--format",
            "json");

        applied.ExitCode.Should().Be(CliExitCodes.Success, applied.StandardError);
        (await File.ReadAllTextAsync(destination!)).Should().Be("reviewed source");
        File.Exists(movie).Should().BeTrue();
    }

    [Fact]
    public async Task Rename_FileHandlingOptions_OverrideTheSharedSettings()
    {
        using var fixture = new CliProcessFixture();
        await fixture.WriteSettingsAsync(new AppSettings());
        var incoming = Path.Combine(fixture.Root, "incoming");
        var output = Path.Combine(fixture.Root, "library");
        foreach (var name in new[] { "First.Movie.2020", "Second.Movie.2021" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(incoming, name)).FullName;
            await File.WriteAllTextAsync(Path.Combine(folder, name + ".mkv"), name);
            await File.WriteAllTextAsync(
                Path.Combine(folder, name + ".nfo"),
                $"<movie><title>{name[..^5].Replace('.', ' ')}</title><year>{name[^4..]}</year></movie>");
        }

        var first = await fixture.RunAsync(
            "rename", "--path", Path.Combine(incoming, "First.Movie.2020"), "--output-root", output,
            "--pattern", "{n} ({y})", "--companions", "false", "--format", "json");
        first.ExitCode.Should().Be(CliExitCodes.Success, first.StandardOutput + first.StandardError);
        File.Exists(Path.Combine(output, "First Movie (2020).mkv")).Should().BeTrue();
        File.Exists(Path.Combine(output, "First Movie (2020).nfo")).Should().BeFalse();

        var second = await fixture.RunAsync(
            "rename", "--path", incoming, "--recursive", "--mask", "Second*", "--output-root", output,
            "--pattern", "{n} ({y})", "--remove-empty-folders", "--format", "json");
        second.ExitCode.Should().Be(CliExitCodes.Success, second.StandardOutput + second.StandardError);
        File.Exists(Path.Combine(output, "Second Movie (2021).nfo")).Should().BeTrue();
        Directory.EnumerateDirectories(incoming).Select(Path.GetFileName).Should().Equal("First.Movie.2020");
    }

    [Fact]
    public async Task RenameInPlaceSavePlan_UsesNonNestedSourceFoldersLikeGui()
    {
        using var fixture = new CliProcessFixture();
        await fixture.WriteSettingsAsync(new AppSettings());
        var incoming = Path.Combine(fixture.Root, "incoming");
        var firstDirectory = Directory.CreateDirectory(
            Path.Combine(incoming, "A")).FullName;
        var secondDirectory = Directory.CreateDirectory(
            Path.Combine(incoming, "B")).FullName;
        var first = Path.Combine(firstDirectory, "Sample.Movie.2020.mkv");
        var second = Path.Combine(secondDirectory, "Another.Film.2021.mkv");
        await File.WriteAllTextAsync(first, "first");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(first, ".nfo"),
            "<movie><title>Sample Movie</title><year>2020</year></movie>");
        await File.WriteAllTextAsync(second, "second");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(second, ".nfo"),
            "<movie><title>Another Film</title><year>2021</year></movie>");
        var planPath = Path.Combine(fixture.Root, "plans", "in-place.json");

        var saved = await fixture.RunAsync(
            "rename",
            "--path",
            incoming,
            "--recursive",
            "--pattern",
            "{n}/{n} ({y})",
            "--save-plan",
            planPath,
            "--format",
            "json");

        saved.ExitCode.Should().Be(CliExitCodes.Success,
            saved.StandardOutput + saved.StandardError);
        using var document = JsonDocument.Parse(saved.StandardOutput);
        var payload = document.RootElement.GetProperty("items");
        payload.GetProperty("outputRoot").GetString().Should().Be(incoming);
        payload.GetProperty("items")
            .EnumerateArray()
            .Select(item => item.GetProperty("newPath").GetString())
            .Should()
            .BeEquivalentTo(
                Path.Combine(firstDirectory, "Sample Movie (2020).mkv"),
                Path.Combine(firstDirectory, "Sample Movie (2020).nfo"),
                Path.Combine(secondDirectory, "Another Film (2021).mkv"),
                Path.Combine(secondDirectory, "Another Film (2021).nfo"));
        File.Exists(first).Should().BeTrue();
        File.Exists(second).Should().BeTrue();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Rename_ExplicitSubtitle_ReportsOnlyOwnCollisionAndMovesAtomically(
        bool videoExists, bool subtitleExists)
    {
        using var fixture = new CliProcessFixture();
        var input = Directory.CreateDirectory(Path.Combine(fixture.Root, "input")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(fixture.Root, "output")).FullName;
        var video = Path.Combine(input, "Sample.Movie.2020.mkv");
        var subtitle = Path.Combine(input, "Sample.Movie.2020.en.srt");
        var videoTarget = Path.Combine(output, "Sample Movie (2020).mkv");
        var subtitleTarget = Path.Combine(output, "Sample Movie (2020).en.srt");
        await File.WriteAllTextAsync(video, "video");
        await File.WriteAllTextAsync(subtitle, "subtitle");
        await File.WriteAllTextAsync(Path.ChangeExtension(video, ".nfo"),
            "<movie><title>Sample Movie</title><year>2020</year></movie>");
        if (videoExists)
            await File.WriteAllTextAsync(videoTarget, "existing video");
        if (subtitleExists)
            await File.WriteAllTextAsync(subtitleTarget, "existing subtitle");

        var result = await fixture.RunAsync(
            "rename", "--path", video, "--path", subtitle, "--output", output,
            "--pattern", "{n} ({y})", "--action", "move", "--format", "json");

        var blocked = videoExists || subtitleExists;
        result.ExitCode.Should().Be(blocked ? CliExitCodes.Failure : CliExitCodes.Success,
            result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var items = document.RootElement.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("original").GetString()!);
        foreach (var (source, target, exists, content) in new[]
                 {
                     (video, videoTarget, videoExists, "video"),
                     (subtitle, subtitleTarget, subtitleExists, "subtitle")
                 })
        {
            var item = items[source];
            item.GetProperty("newPath").GetString().Should().Be(target);
            item.GetProperty("success").GetBoolean().Should().Be(!blocked);
            var warnings = item.GetProperty("warnings").EnumerateArray().Select(w => w.GetString());
            if (blocked)
                warnings.Should().Equal(exists ? $"Destination already exists: {target}" : "Skipped because plan preflight failed.");
            File.Exists(source).Should().Be(blocked);
            if (blocked)
                (await File.ReadAllTextAsync(source)).Should().Be(content);
            File.Exists(target).Should().Be(exists || !blocked);
            if (exists || !blocked)
                (await File.ReadAllTextAsync(target)).Should().Be(exists ? $"existing {content}" : content);
        }
    }

    [Fact]
    public async Task ReviewedPlan_AbsentOutputRoot_AppliesCompanionsAndUndoRestoresSources()
    {
        using var fixture = new CliProcessFixture();
        var input = Path.Combine(fixture.Root, "input");
        var output = Path.Combine(fixture.Root, "movie-output");
        var planPath = Path.Combine(fixture.Root, "movie-nfo-plan.json");
        var movie = Path.Combine(input, "The.Matrix.1999.1080p.mkv");
        var nfo = Path.ChangeExtension(movie, ".nfo");
        Directory.CreateDirectory(input);
        var movieBytes = Enumerable.Range(0, 4096)
            .Select(index => (byte)(index % 251))
            .ToArray();
        var nfoBytes =
            "<movie><title>The Matrix</title><year>1999</year><id>tt0133093</id></movie>"u8
                .ToArray();
        await File.WriteAllBytesAsync(movie, movieBytes);
        await File.WriteAllBytesAsync(nfo, nfoBytes);
        var movieHash = Convert.ToHexString(SHA256.HashData(movieBytes));
        var nfoHash = Convert.ToHexString(SHA256.HashData(nfoBytes));

        var saved = await fixture.RunAsync(
            "rename",
            "--path",
            movie,
            "--pattern",
            "{n} ({y})",
            "--output",
            output,
            "--action",
            "move",
            "--no-cache",
            "--save-plan",
            planPath,
            "--format",
            "json");

        saved.ExitCode.Should().Be(CliExitCodes.Success,
            saved.StandardOutput + saved.StandardError);
        Directory.Exists(output).Should().BeFalse();
        using var savedDocument = JsonDocument.Parse(saved.StandardOutput);
        var savedItems = savedDocument.RootElement.GetProperty("items");
        var planId = savedItems.GetProperty("planId").GetGuid();
        var destinations = savedItems.GetProperty("items")
            .EnumerateArray()
            .Select(item => (
                Source: item.GetProperty("original").GetString()!,
                Destination: item.GetProperty("newPath").GetString()!))
            .ToDictionary(item => item.Source, item => item.Destination);
        destinations.Should().HaveCount(2);
        destinations.Keys.Should().BeEquivalentTo([movie, nfo]);

        var applied = await fixture.RunAsync(
            "rename",
            "--plan",
            planPath,
            "--yes",
            "--format",
            "json");

        applied.ExitCode.Should().Be(CliExitCodes.Success,
            applied.StandardOutput + applied.StandardError);
        File.Exists(movie).Should().BeFalse();
        File.Exists(nfo).Should().BeFalse();
        Convert.ToHexString(SHA256.HashData(
            await File.ReadAllBytesAsync(destinations[movie]))).Should().Be(movieHash);
        Convert.ToHexString(SHA256.HashData(
            await File.ReadAllBytesAsync(destinations[nfo]))).Should().Be(nfoHash);
        using (var journalDocument = JsonDocument.Parse(await File.ReadAllTextAsync(
                   Path.Combine(fixture.SettingsDirectory, "undo.json"))))
        {
            var entries = journalDocument.RootElement.EnumerateArray().ToArray();
            entries.Should().HaveCount(2).And.OnlyContain(entry =>
                entry.GetProperty("state").GetInt32() ==
                (int)UndoEntryState.Committed);
            entries.Should().Contain(entry =>
                entry.GetProperty("createdDirectories").EnumerateArray()
                    .Any(directory => directory.GetString() == output));
        }

        using var undo = new UndoService(
            new PhysicalFileSystem(),
            journalPath: Path.Combine(fixture.SettingsDirectory, "undo.json"));
        var restored = await undo.UndoSessionAsync(planId);

        restored.SucceededCount.Should().Be(2);
        File.Exists(destinations[movie]).Should().BeFalse();
        File.Exists(destinations[nfo]).Should().BeFalse();
        Convert.ToHexString(SHA256.HashData(
            await File.ReadAllBytesAsync(movie))).Should().Be(movieHash);
        Convert.ToHexString(SHA256.HashData(
            await File.ReadAllBytesAsync(nfo))).Should().Be(nfoHash);
        Directory.Exists(output).Should().BeFalse();
        using (var journalDocument = JsonDocument.Parse(await File.ReadAllTextAsync(
                   Path.Combine(fixture.SettingsDirectory, "undo.json"))))
        {
            var entries = journalDocument.RootElement.EnumerateArray().ToArray();
            entries.Should().HaveCount(2).And.OnlyContain(entry =>
                entry.GetProperty("state").GetInt32() ==
                (int)UndoEntryState.Undone);
        }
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

    [Fact]
    public async Task RenameJson_NoGuessActionTest_IsNonMutatingPreviewWithoutExactSelection()
    {
        using var fixture = new CliProcessFixture();
        var source = Path.Combine(fixture.Root, "Synthetic.2026.mkv");
        var nfo = Path.ChangeExtension(source, ".nfo");
        await File.WriteAllBytesAsync(source, [0x53, 0x59, 0x4e, 0x54, 0x48]);
        await File.WriteAllTextAsync(
            nfo,
            "<movie><title>Synthetic</title><year>2026</year></movie>");
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var nfoBytes = await File.ReadAllBytesAsync(nfo);

        var result = await fixture.RunAsync(
            "rename",
            "--path",
            source,
            "--media",
            "movie",
            "--provider",
            "NFO",
            "--no-guess",
            "--action",
            "test",
            "--format",
            "json");

        result.ExitCode.Should().Be(CliExitCodes.Success, result.StandardError);
        (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
        (await File.ReadAllBytesAsync(nfo)).Should().Equal(nfoBytes);
        Directory.Exists(Path.Combine(fixture.Root, "library")).Should().BeFalse();
    }

    [Theory]
    [InlineData("success")]
    [InlineData("failed")]
    [InlineData("skipped")]
    public async Task CliProcess_PostActionRunsOnlyAfterSuccessfulCommittedMove(
        string scenario)
    {
        using var fixture = new CliProcessFixture();
        using var plex = new RecordingPlexServer();
        await fixture.WriteSettingsAsync(new AppSettings
        {
            Plex = new PlexSettings
            {
                Url = plex.Url,
                Token = "synthetic-token",
                LibrarySectionIds = ["1"]
            }
        });
        var input = Directory.CreateDirectory(Path.Combine(fixture.Root, "input")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(fixture.Root, "output")).FullName;
        var sourceName = scenario == "failed" ? "Blocked.2026.mkv" : "Process.Success.2026.mkv";
        if (scenario == "skipped")
            sourceName = "notes.txt";
        var source = Path.Combine(input, sourceName);
        await File.WriteAllBytesAsync(source, [0x43, 0x4c, 0x49]);
        if (scenario != "skipped")
        {
            var nfo = Path.ChangeExtension(source, ".nfo");
            var title = scenario == "failed" ? "Blocked" : "Process Success";
            await File.WriteAllTextAsync(
                nfo,
                $"<movie><title>{title}</title><year>2026</year></movie>");
        }
        var sourceBytes = await File.ReadAllBytesAsync(source);

        string destinationName = scenario == "failed"
            ? "Blocked (2026).mkv"
            : "Process Success (2026).mkv";
        var destination = Path.Combine(output, destinationName);
        if (scenario == "failed")
            await File.WriteAllBytesAsync(destination, [0x45, 0x58, 0x49, 0x53, 0x54, 0x53]);

        var arguments = new List<string>
        {
            "rename",
            "--path",
            source,
            "--output",
            output,
            "--pattern",
            "{n} ({y})",
            "--apply",
            "plex-refresh",
            "--format",
            "json"
        };
        if (scenario != "skipped")
        {
            arguments.AddRange(["--provider", "NFO", "--provider-id", "1", "--action", "move"]);
        }

        var result = await fixture.RunAsync([.. arguments]);
        await plex.WaitForRequestsAsync(TimeSpan.FromMilliseconds(500));

        if (scenario == "success")
        {
            result.ExitCode.Should().Be(CliExitCodes.Success,
                result.StandardOutput + result.StandardError);
            File.Exists(source).Should().BeFalse();
            (await File.ReadAllBytesAsync(destination)).Should().Equal(sourceBytes);
            plex.RequestCount.Should().Be(1, "the video and its companion share one refresh");
        }
        else
        {
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
            plex.RequestCount.Should().Be(0);
        }
    }

    [Fact]
    public async Task CliEntryPoint_FailingPostAction_ExitOneKeepsCommittedDestination()
    {
        using var fixture = new CliProcessFixture();
        var source = Path.Combine(fixture.Root, "Failing.2026.mkv");
        await File.WriteAllBytesAsync(source, [0x43, 0x4f, 0x4d, 0x4d, 0x49, 0x54]);
        await File.WriteAllTextAsync(
            Path.ChangeExtension(source, ".nfo"),
            "<movie><title>Failing</title><year>2026</year></movie>");
        var sourceBytes = await File.ReadAllBytesAsync(source);
        var output = Directory.CreateDirectory(Path.Combine(fixture.Root, "output")).FullName;
        var destination = Path.Combine(output, "Failing (2026).mkv");

        var services = await CliComposition.BuildServicesAsync(
            new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory));
        var action = new Mock<IPostProcessAction>(MockBehavior.Strict);
        action.SetupGet(value => value.Name).Returns("recording");
        action.SetupGet(value => value.IsAvailable).Returns(true);
        action.Setup(value => value.ExecuteAsync(
                It.IsAny<FileOrganizationResult>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("synthetic action failure"));
        services.AddSingleton(action.Object);
        using var provider = services.BuildServiceProvider();
        var app = new MediaMatchCommandLine(
            new CliCommandExecutor(provider),
            new RegisteredDataSourceCatalog(
                provider.GetServices<IMovieProvider>(),
                provider.GetServices<IEpisodeProvider>()));

        var exitCode = await app.InvokeAsync(
            [
                "rename",
                "--path", source,
                "--provider", "NFO",
                "--provider-id", "1",
                "--action", "move",
                "--output", output,
                "--pattern", "{n} ({y})",
                "--apply", "recording",
                "--format", "json"
            ],
            new CliConsoleOutput(json: true),
            new CliCommandInteraction(),
            fixture.Root);

        exitCode.Should().Be(CliExitCodes.Failure);
        action.Verify(
            value => value.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
        File.Exists(source).Should().BeFalse();
        File.Exists(destination).Should().BeTrue();
        (await File.ReadAllBytesAsync(destination)).Should().Equal(sourceBytes);
    }

    [Theory]
    [InlineData("dry-run")]
    [InlineData("action-test")]
    [InlineData("apply-preview")]
    public async Task CliProcess_PreviewPathsNeverInvokePostAction(string scenario)
    {
        using var fixture = new CliProcessFixture();
        using var plex = new RecordingPlexServer();
        await fixture.WriteSettingsAsync(new AppSettings
        {
            Plex = new PlexSettings
            {
                Url = plex.Url,
                Token = "synthetic-token",
                LibrarySectionIds = ["1"]
            }
        });
        var source = Path.Combine(fixture.Root, "Preview.2026.mkv");
        await File.WriteAllBytesAsync(source, [0x50, 0x52, 0x45, 0x56, 0x49, 0x45, 0x57]);
        await File.WriteAllTextAsync(
            Path.ChangeExtension(source, ".nfo"),
            "<movie><title>Preview</title><year>2026</year></movie>");

        var arguments = new List<string>
        {
            "rename", "--path", source, "--format", "json"
        };
        if (scenario == "dry-run")
            arguments.AddRange(["--dry-run"]);
        else if (scenario == "action-test")
            arguments.AddRange(["--action", "test"]);
        else
            arguments.AddRange(["--dry-run", "--apply", "plex-refresh"]);

        var result = await fixture.RunAsync([.. arguments]);
        await plex.WaitForRequestsAsync(TimeSpan.FromMilliseconds(300));

        if (scenario == "apply-preview")
            result.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        else
            result.ExitCode.Should().Be(CliExitCodes.Success);
        plex.RequestCount.Should().Be(0);
        (await File.ReadAllBytesAsync(source)).Should().Equal([0x50, 0x52, 0x45, 0x56, 0x49, 0x45, 0x57]);
    }

    [Fact]
    public async Task RenameJson_ReviewedPlanRejectsApplyPostActions()
    {
        using var fixture = new CliProcessFixture();
        var plan = Path.Combine(fixture.Root, "reviewed.json");
        await File.WriteAllTextAsync(plan, "{}");
        var result = await fixture.RunAsync(
            "rename",
            "--plan",
            plan,
            "--apply",
            "thumbnail",
            "--yes",
            "--format",
            "json");

        result.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("errors")[0].GetString()
            .Should().Contain("--plan cannot be combined");
    }

    [Fact]
    public async Task ReviewedPlan_SaveDryRunAuthorizationAndApply_UsesExactReviewedItems()
    {
        using var fixture = new CliProcessFixture();
        var saved = await SaveReviewedPlanAsync(fixture);

        saved.Entries.Should().HaveCount(4);
        foreach (var entry in saved.Entries)
        {
            File.Exists(entry.SourcePath).Should().BeTrue();
            File.Exists(entry.DestinationPath).Should().BeFalse();
        }

        var dryRun = await fixture.RunAsync(
            "rename",
            "--plan",
            saved.PlanPath,
            "--dry-run",
            "--format",
            "json");
        dryRun.ExitCode.Should().Be(0, dryRun.StandardOutput + dryRun.StandardError);
        using var dryDocument = JsonDocument.Parse(dryRun.StandardOutput);
        var dryItems = dryDocument.RootElement.GetProperty("items");
        dryItems.GetProperty("planId").GetGuid().Should().Be(saved.PlanId);
        dryItems.GetProperty("outputRoot").GetString().Should().Be(saved.OutputRoot);
        dryItems.GetProperty("action").GetString().Should().Be("Move");
        dryItems.GetProperty("applied").GetBoolean().Should().BeFalse();
        var displayedItems = dryItems.GetProperty("items").EnumerateArray().ToArray();
        displayedItems.Should().HaveCount(saved.Entries.Count);
        foreach (var expected in saved.Entries)
        {
            displayedItems.Should().Contain(item =>
                item.GetProperty("original").GetString() == expected.SourcePath &&
                item.GetProperty("newPath").GetString() == expected.DestinationPath &&
                item.GetProperty("renameSucceeded").GetBoolean());
        }

        var unauthorized = await fixture.RunAsync(
            "rename",
            "--plan",
            saved.PlanPath,
            "--format",
            "json");
        unauthorized.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        using var errorDocument = JsonDocument.Parse(unauthorized.StandardOutput);
        errorDocument.RootElement.GetProperty("status").GetString().Should().Be("error");
        errorDocument.RootElement.GetProperty("errors")[0].GetString()
            .Should().Contain("--yes");
        saved.Entries.Should().OnlyContain(entry =>
            File.Exists(entry.SourcePath) && !File.Exists(entry.DestinationPath));

        var applied = await fixture.RunAsync(
            "rename",
            "--plan",
            saved.PlanPath,
            "--yes",
            "--format",
            "json");
        applied.ExitCode.Should().Be(0, applied.StandardOutput + applied.StandardError);
        using var applyDocument = JsonDocument.Parse(applied.StandardOutput);
        var appliedItems = applyDocument.RootElement.GetProperty("items");
        appliedItems.GetProperty("planId").GetGuid().Should().Be(saved.PlanId);
        appliedItems.GetProperty("applied").GetBoolean().Should().BeTrue();
        var appliedItem = appliedItems.GetProperty("items")[0];
        appliedItem.GetProperty("renameSucceeded").GetBoolean().Should().BeTrue();
        appliedItem.GetProperty("postActionsSucceeded").ValueKind.Should().Be(JsonValueKind.Null);
        saved.Entries.Should().OnlyContain(entry =>
            !File.Exists(entry.SourcePath) && File.Exists(entry.DestinationPath));

        using var journalDocument = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(fixture.SettingsDirectory, "undo.json")));
        var journal = journalDocument.RootElement.EnumerateArray().ToArray();
        journal.Should().HaveCount(saved.Entries.Count);
        journal.Select(entry => entry.GetProperty("entryId").GetGuid())
            .Should().OnlyHaveUniqueItems().And.NotContain(Guid.Empty);
        journal.Select(entry => entry.GetProperty("sessionId").GetGuid()).Distinct()
            .Should().ContainSingle().Which.Should().NotBe(Guid.Empty);
        foreach (var expected in saved.Entries)
        {
            var entry = journal.Single(item => item.GetProperty("originalPath").GetString() == expected.SourcePath);
            var destination = new FileInfo(expected.DestinationPath);
            entry.GetProperty("newPath").GetString().Should().Be(destination.FullName);
            entry.GetProperty("action").GetInt32().Should().Be((int)Core.Enums.RenameAction.Move);
            entry.GetProperty("state").GetInt32().Should().Be((int)Core.Enums.UndoEntryState.Committed);
            entry.GetProperty("destinationLength").GetInt64().Should().Be(destination.Length);
            entry.GetProperty("destinationCreationTimeUtc").GetDateTime().Should().Be(destination.CreationTimeUtc);
            entry.GetProperty("destinationLastWriteTimeUtc").GetDateTime().Should().Be(destination.LastWriteTimeUtc);
            entry.GetProperty("mutationLeaseId").ValueKind.Should().Be(JsonValueKind.Null);
        }
    }

    [Fact]
    public async Task ConfiguredDryRunAndReviewedPlan_ResponseExplicitFalseAuthorizesOnlyApply()
    {
        using var fixture = new CliProcessFixture();
        var input = Directory.CreateDirectory(Path.Combine(fixture.Root, "incoming")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(fixture.Root, "library")).FullName;
        var plan = Path.Combine(fixture.Root, "plans", "configured-review.json");
        var source = Path.Combine(input, "The.Matrixx.1999.mkv");
        var nfo = Path.ChangeExtension(source, ".nfo");
        await File.WriteAllBytesAsync(source, [0x31, 0x32, 0x33]);
        await File.WriteAllTextAsync(
            nfo,
            "<movie><title>The Matrix</title><year>1999</year></movie>");
        var sourceHash = await Sha256Async(source);
        var nfoHash = await Sha256Async(nfo);
        var config = Path.Combine(fixture.Root, "command defaults.json");
        await File.WriteAllTextAsync(config,
            $$"""
            {
              "dry_run": true,
              "replace_before": ["Matrixx=Matrix"],
              "replace_after": ["Matrix=Matrix"],
              "output": "{{output.Replace("\\", "\\\\")}}",
              "format": "json"
            }
            """);

        var saved = await fixture.RunAsync(
            "rename",
            "--path",
            input,
            "--pattern",
            "{fn}",
            "--save-plan",
            plan,
            "--config-path",
            config,
            "--format",
            "json");
        saved.ExitCode.Should().Be(0, saved.StandardOutput + saved.StandardError);
        var planHash = await Sha256Async(plan);
        var journalPath = Path.Combine(fixture.SettingsDirectory, "undo.json");
        var journalHash = File.Exists(journalPath) ? await Sha256Async(journalPath) : null;

        var reviewOptions = $"--yes\n--config-path\n\"{config}\"\n--format\njson";
        var previewResponse = Path.Combine(fixture.Root, "preview.rsp");
        await File.WriteAllTextAsync(previewResponse, reviewOptions);
        var preview = await fixture.RunAsync(
            "rename",
            "--plan",
            plan,
            "@"+previewResponse);

        preview.ExitCode.Should().Be(0, preview.StandardOutput + preview.StandardError);
        using var previewDocument = JsonDocument.Parse(preview.StandardOutput);
        previewDocument.RootElement.GetProperty("items").GetProperty("applied")
            .GetBoolean().Should().BeFalse();
        (await Sha256Async(source)).Should().Be(sourceHash);
        (await Sha256Async(nfo)).Should().Be(nfoHash);
        (await Sha256Async(plan)).Should().Be(planHash);
        (File.Exists(journalPath) ? await Sha256Async(journalPath) : null).Should().Be(journalHash);

        var destination = Path.Combine(output, "The.Matrix.1999.mkv");
        var destinationNfo = Path.ChangeExtension(destination, ".nfo");
        var applyResponse = Path.Combine(fixture.Root, "apply.rsp");
        await File.WriteAllTextAsync(applyResponse, $"--dry-run=false\n{reviewOptions}");
        var applied = await fixture.RunAsync(
            "rename",
            "--plan",
            plan,
            "@"+applyResponse);

        applied.ExitCode.Should().Be(0, applied.StandardOutput + applied.StandardError);
        using var appliedDocument = JsonDocument.Parse(applied.StandardOutput);
        var appliedItems = appliedDocument.RootElement.GetProperty("items");
        appliedItems.GetProperty("applied").GetBoolean().Should().BeTrue();
        var item = appliedItems.GetProperty("items").EnumerateArray()
            .Single(value => value.GetProperty("original").GetString() == source);
        item.GetProperty("newPath").GetString().Should().Be(destination);
        item.GetProperty("renameSucceeded").GetBoolean().Should().BeTrue();
        File.Exists(source).Should().BeFalse();
        File.Exists(nfo).Should().BeFalse();
        (await Sha256Async(destination)).Should().Be(sourceHash);
        (await Sha256Async(destinationNfo)).Should().Be(nfoHash);
        File.Exists(journalPath).Should().BeTrue();
        using var journalDocument = JsonDocument.Parse(await File.ReadAllTextAsync(journalPath));
        var journal = journalDocument.RootElement.EnumerateArray().ToArray();
        journal.Should().HaveCount(2);
        var movieJournal = journal.Single(entry =>
            entry.GetProperty("originalPath").GetString() == source);
        movieJournal.GetProperty("newPath").GetString().Should().Be(destination);
        movieJournal.GetProperty("action").GetInt32().Should().Be((int)RenameAction.Move);
        movieJournal.GetProperty("state").GetInt32().Should().Be((int)UndoEntryState.Committed);
        var nfoJournal = journal.Single(entry =>
            entry.GetProperty("originalPath").GetString() == nfo);
        nfoJournal.GetProperty("newPath").GetString().Should().Be(destinationNfo);
        nfoJournal.GetProperty("action").GetInt32().Should().Be((int)RenameAction.Move);
        nfoJournal.GetProperty("state").GetInt32().Should().Be((int)UndoEntryState.Committed);
    }

    [Fact]
    public async Task ReviewedPlan_ExistingDestination_DoesNotClobberSourceOrDestination()
    {
        using var fixture = new CliProcessFixture();
        var saved = await SaveReviewedPlanAsync(fixture);
        var sourceBytes = saved.Entries.ToDictionary(
            item => item.SourcePath,
            item => File.ReadAllBytes(item.SourcePath));
        var entry = saved.Entries[0];
        Directory.CreateDirectory(Path.GetDirectoryName(entry.DestinationPath)!);
        await File.WriteAllTextAsync(entry.DestinationPath, "existing");

        var applied = await fixture.RunAsync(
            "rename",
            "--plan",
            saved.PlanPath,
            "--yes",
            "--format",
            "json");

        applied.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        using var result = JsonDocument.Parse(applied.StandardOutput);
        result.RootElement.GetProperty("status").GetString().Should().Be("error");
        result.RootElement.GetProperty("errors")[0].GetString().Should()
            .Contain("Reviewed destination is now occupied");
        foreach (var item in saved.Entries)
        {
            (await File.ReadAllBytesAsync(item.SourcePath)).Should().Equal(sourceBytes[item.SourcePath]);
            if (item.DestinationPath != entry.DestinationPath)
                File.Exists(item.DestinationPath).Should().BeFalse();
        }
        (await File.ReadAllTextAsync(entry.DestinationPath)).Should().Be("existing");
    }

    [Fact]
    public async Task ReadmeExamples_NonemptyOfflineFixtures_DetectPreviewAndListConfiguration()
    {
        using var fixture = new CliProcessFixture();
        var saved = await SaveReviewedPlanAsync(fixture);
        var input = Path.GetDirectoryName(saved.Entries[0].SourcePath)!;
        var detected = await fixture.RunAsync("match", "--path", input, "--recursive", "--format", "json");
        detected.ExitCode.Should().Be(0, detected.StandardOutput + detected.StandardError);
        using var detections = JsonDocument.Parse(detected.StandardOutput);
        var movies = detections.RootElement.GetProperty("items").EnumerateArray().ToArray();
        movies.Should().HaveCount(2);
        movies.Should().OnlyContain(item => item.GetProperty("type").GetString() == "Movie");
        movies.Should().Contain(item => item.GetProperty("title").GetString() == "Sample Movie" &&
            item.GetProperty("year").GetInt32() == 2020);

        var preview = await fixture.RunAsync("rename", "--path", input,
            "--pattern", "{n} ({y})", "--dry-run", "--format", "json");
        preview.ExitCode.Should().Be(0, preview.StandardOutput + preview.StandardError);
        using var previewDocument = JsonDocument.Parse(preview.StandardOutput);
        var items = previewDocument.RootElement.GetProperty("items").EnumerateArray().ToArray();
        items.Should().HaveCount(4, "both media and their NFO companions are previewed");
        items.Should().OnlyContain(item => item.GetProperty("dryRun").GetBoolean() &&
            item.GetProperty("success").GetBoolean());
        items.Should().Contain(item => item.GetProperty("newPath").GetString() ==
            Path.Combine(input, "Sample Movie (2020).mkv"));
        saved.Entries.Should().OnlyContain(entry =>
            File.Exists(entry.SourcePath) && !File.Exists(entry.DestinationPath));

        var listed = await fixture.RunAsync("config", "list", "--format", "json");
        listed.ExitCode.Should().Be(0, listed.StandardOutput + listed.StandardError);
        using var configuration = JsonDocument.Parse(listed.StandardOutput);
        configuration.RootElement.GetProperty("items").EnumerateArray().Should().Contain(item =>
            item.GetProperty("key").GetString() == "tmdb_api_key" && item.GetProperty("secret").GetBoolean());
    }

    public static IEnumerable<object[]> PlanOverrideArguments()
    {
        yield return [new[] { "--no-cache" }];
        yield return [new[] { "--path", "input.mkv" }];
        yield return [new[] { "--pattern", "{n}" }];
        yield return [new[] { "--output", "output" }];
        yield return [new[] { "--action", "move" }];
        yield return [new[] { "--recursive" }];
        yield return [new[] { "--apply", "thumbnail" }];
        yield return [new[] { "--save-plan", "other.json" }];
        yield return [new[] { "--provider", "TMDb" }];
        yield return [new[] { "--provider-id", "123" }];
        yield return [new[] { "--candidate", "1" }];
    }

    [Theory]
    [MemberData(nameof(PlanOverrideArguments))]
    public async Task ReviewedPlan_RejectsEveryPreviewOrMutationOverride(string[] extraArguments)
    {
        using var fixture = new CliProcessFixture();
        var arguments = new List<string>
        {
            "rename",
            "--plan",
            Path.Combine(fixture.Root, "plan.json")
        };
        arguments.AddRange(extraArguments);
        arguments.Add("--format");
        arguments.Add("json");

        var result = await fixture.RunAsync(arguments.ToArray());

        result.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("status").GetString().Should().Be("error");
    }

    [Fact]
    public async Task ReviewedPlan_SaveRejectsPostActionsBeforeMutation()
    {
        using var fixture = new CliProcessFixture();
        var result = await fixture.RunAsync(
            "rename",
            "--path",
            fixture.Root,
            "--save-plan",
            Path.Combine(fixture.Root, "plan.json"),
            "--apply",
            "thumbnail",
            "--format",
            "json");

        result.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        using var document = JsonDocument.Parse(result.StandardOutput);
        document.RootElement.GetProperty("errors")[0].GetString()
            .Should().Contain("--apply");
        File.Exists(Path.Combine(fixture.Root, "plan.json")).Should().BeFalse();
    }

    [Fact]
    public async Task ReviewedPlan_UserAddedReviewTokenIsRejected()
    {
        using var fixture = new CliProcessFixture();
        var saved = await SaveReviewedPlanAsync(fixture);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(saved.PlanPath))!.AsObject();
        document["reviewed"] = true;
        await File.WriteAllTextAsync(saved.PlanPath, document.ToJsonString());

        var result = await fixture.RunAsync(
            "rename",
            "--plan",
            saved.PlanPath,
            "--yes",
            "--format",
            "json");

        result.ExitCode.Should().Be(CliExitCodes.UsageOrConfiguration);
        using var resultDocument = JsonDocument.Parse(result.StandardOutput);
        resultDocument.RootElement.GetProperty("status").GetString().Should().Be("error");
        saved.Entries.Should().OnlyContain(entry =>
            File.Exists(entry.SourcePath) && !File.Exists(entry.DestinationPath));
    }

    [Fact]
    public async Task ReviewedPlan_SwappedDuringApply_ExecutesLoadedCopyPlan()
    {
        using var fixture = new CliProcessFixture();
        var source = Path.Combine(fixture.Root, "input", "reviewed-copy.mkv");
        var destination = Path.Combine(fixture.Root, "library", "Reviewed Copy.mkv");
        var swappedDestination = Path.Combine(fixture.Root, "library", "SWAPPED-UNREVIEWED.mkv");
        var planPath = Path.Combine(fixture.Root, "plans", "reviewed-copy.json");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using (var stream = new FileStream(source, FileMode.Create, FileAccess.Write, FileShare.None))
            stream.SetLength(512L * 1024 * 1024);

        var checksum = new ChecksumService();
        var guard = new ReviewedPlanExecutionGuard(checksum);
        var planService = new ReviewedPlanService(checksum, guard);
        var plan = new FileOrganizationPlan(
            Guid.NewGuid(),
            Path.GetDirectoryName(destination)!,
            RenameAction.Copy,
            [new FileOrganizationResult(source, destination, 1, MediaType.Movie, [], true)]);
        await planService.SaveAsync(plan, planPath);
        var originalPlan = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();

        var result = await fixture.RunWhileSourceIsReadAsync(
            source,
            async () =>
            {
                originalPlan["action"] = "Move";
                originalPlan["items"]![0]!["result"]!["newPath"] = swappedDestination;
                await File.WriteAllTextAsync(planPath, originalPlan.ToJsonString());
            },
            "rename", "--plan", planPath, "--yes", "--format", "json");

        result.ExitCode.Should().Be(0, result.StandardOutput + result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var planItems = document.RootElement.GetProperty("items");
        planItems.GetProperty("planId").GetGuid().Should().Be(plan.Id);
        planItems.GetProperty("action").GetString().Should().Be("Copy");
        planItems.GetProperty("items")[0].GetProperty("newPath").GetString().Should().Be(destination);
        File.Exists(source).Should().BeTrue();
        File.Exists(destination).Should().BeTrue();
        File.Exists(swappedDestination).Should().BeFalse();
    }

    [Fact]
    public async Task ProductionContainer_ReviewedPlanExecutorUsesRegisteredGuard()
    {
        using var fixture = new CliProcessFixture();
        var paths = new CliPaths(fixture.SettingsDirectory, fixture.LogDirectory);
        var services = await CliComposition.BuildServicesAsync(paths);
        services.AddSingleton(paths);
        using var provider = services.BuildServiceProvider();
        var reviewedPlanService = provider.GetRequiredService<ReviewedPlanService>();
        var executor = provider.GetRequiredService<IFileOrganizationService>();
        provider.GetRequiredService<ReviewedPlanExecutionGuard>()
            .Should().BeSameAs(provider.GetRequiredService<ReviewedPlanExecutionGuard>());

        var inputDirectory = Path.Combine(fixture.Root, "input");
        var outputRoot = Path.Combine(fixture.Root, "output");
        var source = Path.Combine(inputDirectory, "guarded.mkv");
        var destination = Path.Combine(outputRoot, "Guarded (2026).mkv");
        var planPath = Path.Combine(fixture.Root, "plans", "guarded.json");
        Directory.CreateDirectory(inputDirectory);
        await File.WriteAllTextAsync(source, "approved");
        var plan = new FileOrganizationPlan(
            Guid.NewGuid(),
            outputRoot,
            RenameAction.Move,
            [
                new FileOrganizationResult(
                    source,
                    destination,
                    1,
                    MediaType.Movie,
                    [],
                    true,
                    new MatchIdentity(
                        MediaType.Movie,
                        "Guarded",
                        2026,
                        null,
                        null,
                        null,
                        "local",
                        "guarded",
                        Confidence: 1))
            ]);
        await reviewedPlanService.SaveAsync(plan, planPath);
        await reviewedPlanService.LoadAsync(planPath);

        var mutatingExecutor = new MutatingOrganizationService(executor, source);
        var results = await reviewedPlanService.ApplyAsync(planPath, mutatingExecutor);

        results.Should().ContainSingle()
            .Which.Success.Should().BeFalse();
        results[0].Warnings.Should().Contain(warning =>
            warning.Contains("source changed", StringComparison.OrdinalIgnoreCase));
        File.Exists(destination).Should().BeFalse();
        File.Exists(source).Should().BeTrue();
    }

    private sealed class RecordingCommandOutput : IConsoleOutput
    {
        public List<CommandOutputEvent> Events { get; } = [];

        public ValueTask WriteAsync(
            CommandOutputEvent outputEvent,
            CancellationToken cancellationToken = default)
        {
            Events.Add(outputEvent);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ObservingRenamePreview(
        IRenamePreviewService inner) : IRenamePreviewService
    {
        public string? Pattern { get; private set; }

        public string? OutputRoot { get; private set; }

        public FileOrganizationPlan? Plan { get; private set; }

        public async Task<FileOrganizationPlan> PreviewPlanAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            string outputRoot,
            RenameAction action,
            CancellationToken ct = default)
        {
            Pattern = renamePattern;
            OutputRoot = outputRoot;
            Plan = await inner.PreviewPlanAsync(
                filePaths,
                renamePattern,
                outputRoot,
                action,
                ct);
            return Plan;
        }

        public Task<IReadOnlyList<FileOrganizationResult>> PreviewAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            CancellationToken ct = default) =>
            inner.PreviewAsync(filePaths, renamePattern, ct);
    }

    private sealed class RecordingPlexServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly Task _serveTask;
        private int _requestCount;

        public RecordingPlexServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var endpoint = (IPEndPoint)_listener.LocalEndpoint;
            Url = $"http://127.0.0.1:{endpoint.Port}";
            _serveTask = ServeAsync(_cancellation.Token);
        }

        public string Url { get; }

        public int RequestCount => Volatile.Read(ref _requestCount);

        public async Task WaitForRequestsAsync(TimeSpan timeout)
        {
            using var timeoutSource = new CancellationTokenSource(timeout);
            try
            {
                while (RequestCount == 0 && !timeoutSource.IsCancellationRequested)
                    await Task.Delay(10, timeoutSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Timeout means no matching request arrived.
            }
        }

        private async Task ServeAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient? client = null;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(cancellationToken)
                        .ConfigureAwait(false);
                    await using var stream = client.GetStream();
                    var buffer = new byte[4096];
                    var read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken)
                        .ConfigureAwait(false);
                    if (read > 0)
                    {
                        var request = Encoding.ASCII.GetString(buffer, 0, read);
                        if (request.StartsWith("POST ", StringComparison.OrdinalIgnoreCase) &&
                            request.Contains("/library/sections/1/refresh", StringComparison.Ordinal))
                        {
                            Interlocked.Increment(ref _requestCount);
                            var response = Encoding.ASCII.GetBytes(
                                "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                            await stream.WriteAsync(response, cancellationToken)
                                .ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    // The process tests only use this loop as a local recorder.
                }
                finally
                {
                    client?.Dispose();
                }
            }
        }

        public void Dispose()
        {
            _cancellation.Cancel();
            _listener.Stop();
            _cancellation.Dispose();
        }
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

        public Task WriteSettingsAsync(AppSettings settings) =>
            File.WriteAllTextAsync(
                Path.Combine(SettingsDirectory, "settings.json"),
                JsonSerializer.Serialize(
                    settings,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        public async Task<ProcessResult> RunAsync(params string[] arguments)
        {
            return await RunAsync(
                workingDirectory: null,
                arguments).ConfigureAwait(false);
        }

        public async Task<ProcessResult> RunFromRootAsync(params string[] arguments)
        {
            return await RunAsync(
                Root,
                arguments).ConfigureAwait(false);
        }

        private async Task<ProcessResult> RunAsync(
            string? workingDirectory,
            params string[] arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            if (workingDirectory is not null)
                startInfo.WorkingDirectory = workingDirectory;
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

        public async Task<ProcessResult> RunWhileSourceIsReadAsync(
            string sourcePath,
            Func<Task> mutate,
            params string[] arguments)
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
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                var observedRead = false;
                while (!process.HasExited && !timeout.IsCancellationRequested)
                {
                    try
                    {
                        await using var stream = new FileStream(
                            sourcePath, FileMode.Open, FileAccess.Read, FileShare.None, 1, FileOptions.SequentialScan);
                    }
                    catch (IOException)
                    {
                        observedRead = true;
                        break;
                    }
                    await Task.Delay(1, timeout.Token);
                }

                observedRead.Should().BeTrue("the entry point must hash the reviewed source");
                await mutate();
                await process.WaitForExitAsync(timeout.Token);
                return new ProcessResult(process.ExitCode, await stdout, await stderr);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }

        public string ReadAllLogs() => Directory
            .EnumerateFiles(LogDirectory, "*.log")
            .Select(File.ReadAllText)
            .Aggregate(string.Empty, string.Concat);

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private static string FindRepositoryRoot(string relativePath)
    {
        for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
             directory is not null;
             directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
                return candidate;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate README.md from {Directory.GetCurrentDirectory()}");
    }

    private static async Task SaveSmallMoviePlanAsync(
        CliProcessFixture fixture,
        string input,
        string output,
        string planPath)
    {
        var saved = await fixture.RunAsync(
            "rename",
            "--path",
            input,
            "--output",
            output,
            "--pattern",
            "{n} ({y})",
            "--save-plan",
            planPath,
            "--format",
            "json");
        saved.ExitCode.Should().Be(CliExitCodes.Success,
            saved.StandardOutput + saved.StandardError);
    }

    private static async Task<SavedReviewedPlan> SaveReviewedPlanAsync(
        CliProcessFixture fixture)
    {
        var inputDirectory = Path.Combine(fixture.Root, "incoming");
        var outputRoot = Path.Combine(fixture.Root, "library");
        var planPath = Path.Combine(fixture.Root, "plans", "reviewed.json");
        Directory.CreateDirectory(inputDirectory);
        var sources = new[]
        {
            (Path: Path.Combine(inputDirectory, "Sample.Movie.2020.mkv"), Title: "Sample Movie", Year: 2020),
            (Path: Path.Combine(inputDirectory, "Another.Film.2021.mkv"), Title: "Another Film", Year: 2021)
        };
        foreach (var source in sources)
        {
            await File.WriteAllTextAsync(source.Path, $"reviewed source bytes: {source.Title}");
            await File.WriteAllTextAsync(
                Path.ChangeExtension(source.Path, ".nfo"),
                $"<movie><title>{source.Title}</title><year>{source.Year}</year></movie>");
        }
        Directory.CreateDirectory(outputRoot);

        var saved = await fixture.RunAsync(
            "rename",
            "--path",
            inputDirectory,
            "--output",
            outputRoot,
            "--pattern",
            "{n} ({y})",
            "--save-plan",
            planPath,
            "--format",
            "json");
        saved.ExitCode.Should().Be(0, saved.StandardOutput + saved.StandardError);
        using var envelope = JsonDocument.Parse(saved.StandardOutput);
        var planItems = envelope.RootElement.GetProperty("items");
        planItems.GetProperty("savedPlanPath").GetString().Should().Be(planPath);
        planItems.GetProperty("applied").GetBoolean().Should().BeFalse();
        var entries = planItems.GetProperty("items")
            .EnumerateArray()
            .Select(item => new SavedPlanEntry(
                item.GetProperty("original").GetString()!,
                item.GetProperty("newPath").GetString()!))
            .ToArray();
        return new SavedReviewedPlan(
            planPath,
            planItems.GetProperty("planId").GetGuid(),
            outputRoot,
            entries);
    }

    private static async Task<string> Sha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream));
    }

    private sealed record SavedReviewedPlan(
        string PlanPath,
        Guid PlanId,
        string OutputRoot,
        IReadOnlyList<SavedPlanEntry> Entries);

    private sealed record SavedPlanEntry(
        string SourcePath,
        string DestinationPath);

    private sealed class MutatingOrganizationService(
        IFileOrganizationService inner,
        string sourcePath) : IFileOrganizationService
    {
        public async Task<IReadOnlyList<FileOrganizationResult>> ApplyAsync(
            FileOrganizationPlan plan,
            CancellationToken ct = default)
        {
            await File.WriteAllTextAsync(sourcePath, "mutated after reviewed load", ct);
            return await inner.ApplyAsync(plan, ct);
        }

        public Task<IReadOnlyList<FileOrganizationResult>> OrganizeAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<FileOrganizationResult>> OrganizeAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            RenameAction action,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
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
