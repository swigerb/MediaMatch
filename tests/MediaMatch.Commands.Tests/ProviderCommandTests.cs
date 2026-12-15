using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Metadata;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Commands.Tests;

public sealed class ProviderCommandTests
{
    [Fact]
    public async Task ProvidersListJson_RegisteredProviders_EmitsOrderedConfiguredShape()
    {
        var providers = new MediaProviderRegistry(
        [
            CreateProvider("z-keyless", "Keyless", MediaKinds.Movie, ProviderAuthMode.Keyless, true),
            CreateProvider(
                "imdb-local",
                "Local IMDb",
                MediaKinds.Movie,
                ProviderAuthMode.LocalIndex,
                false),
            CreateProvider("tmdb", "TMDb", MediaKinds.Movie | MediaKinds.TvEpisode,
                ProviderAuthMode.ApiKey, false)
        ]);
        var cache = new ProviderCacheStatistics(
            new Dictionary<string, ProviderCacheEntryStatistics>(
                StringComparer.OrdinalIgnoreCase)
            {
                ["tmdb"] = new(3, 512)
            });
        var diagnostics = Mock.Of<IProviderCacheStatistics>();
        Mock.Get(diagnostics)
            .Setup(service => service.GetProviderStatisticsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(cache);
        var executor = new ProviderExecutor(
            new ProviderCommandHandler(providers, diagnostics));
        var output = new RecordingOutput();
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog([], []));

        var exitCode = await commandLine.InvokeAsync(
            ["providers", "list", "--json"],
            output,
            Mock.Of<ICommandInteraction>());

        exitCode.Should().Be(MediaMatchExitCodes.Success);
        output.Result!.Items.Should().NotBeNull();
        var items = output.Result.Items.Value;
        var rows = items.EnumerateArray().ToArray();
        rows.Select(row => row.GetProperty("id").GetString())
            .Should().Equal("imdb-local", "tmdb", "z-keyless");
        rows[0].GetProperty("configurationHint").GetString()
            .Should().Be("(Download index in Settings)");
        rows[1].GetProperty("configured").GetBoolean().Should().BeFalse();
        rows[1].GetProperty("configurationStatus").GetString()
            .Should().Be("not-configured");
        rows[1].GetProperty("configurationHint").GetString()
            .Should().Be("(Configure key in Settings)");
        rows[1].GetProperty("tier3Position").GetInt32().Should().Be(1);
        rows[1].GetProperty("cacheEntries").GetInt64().Should().Be(3);
        rows[1].GetProperty("cacheBytes").GetInt64().Should().Be(512);
        rows[2].GetProperty("authMode").GetString().Should().Be("keyless");
        output.Result.Items.Value.GetRawText().Should().NotContain("secret");
    }

    [Fact]
    public async Task ProvidersTest_KeylessProvider_ReportsNonNetworkReadiness()
    {
        var validator = new Mock<IProviderKeyValidator>(MockBehavior.Strict);
        var result = await CreateHandler(
            CreateProvider("tvmaze", "TVMaze", MediaKinds.TvEpisode,
                ProviderAuthMode.Keyless, true),
            validator.Object).TestAsync(
                "tvmaze",
                JsonOutput(),
                Writer(),
                CancellationToken.None);

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        result.Items!.Value.GetRawText().Should().Contain("\"ready\":true");
        validator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProvidersTest_MissingKey_FailsWithoutValidationOrSecret()
    {
        const string secret = "marker-secret-do-not-print";
        var provider = CreateProvider(
            "tmdb",
            "TMDb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            false);
        var validator = new Mock<IProviderKeyValidator>(MockBehavior.Strict);
        var credentials = new Mock<ISecureCredentialStore>();
        credentials
            .Setup(store => store.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, string>
            {
                [SecureCredentialKeys.TmdbApiKey] = secret
            });

        var result = await CreateHandler(provider, validator.Object, credentials.Object)
            .TestAsync("tmdb", JsonOutput(), Writer(), CancellationToken.None);

        result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        JsonSerializer.Serialize(result).Should().NotContain(secret);
        validator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProvidersTest_UnknownId_ListsValidIds()
    {
        var result = await CreateHandler(
            CreateProvider("zeta", "Zeta", MediaKinds.Movie, ProviderAuthMode.Keyless, true),
            CreateProvider("alpha", "Alpha", MediaKinds.Movie, ProviderAuthMode.Keyless, true))
            .TestAsync("unknown", JsonOutput(), Writer(), CancellationToken.None);

        result.ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        result.Message.Should().Contain("Valid IDs: alpha, zeta");
    }

    [Fact]
    public async Task ProvidersTest_ValidatorFailure_EmitsFixedErrorWithoutSecret()
    {
        const string secret = "marker-secret-do-not-print";
        var provider = CreateProvider(
            "tmdb",
            "TMDb",
            MediaKinds.Movie,
            ProviderAuthMode.ApiKey,
            true);
        var validator = new Mock<IProviderKeyValidator>();
        validator
            .Setup(candidate => candidate.ValidateAsync(
                "tmdb",
                secret,
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderKeyValidationResult(
                ProviderKeyValidationStatus.Unavailable,
                $"upstream echoed {secret}"));
        var credentials = new Mock<ISecureCredentialStore>();
        credentials
            .Setup(store => store.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, string>
            {
                [SecureCredentialKeys.TmdbApiKey] = secret
            });

        var result = await CreateHandler(provider, validator.Object, credentials.Object)
            .TestAsync("tmdb", JsonOutput(), Writer(), CancellationToken.None);

        result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        JsonSerializer.Serialize(result).Should().NotContain(secret);
        result.Items!.Value.GetRawText().Should().Contain("\"status\":\"unavailable\"");
    }

    private static ProviderCommandHandler CreateHandler(
        IMediaMetadataProvider provider,
        IProviderKeyValidator? validator = null,
        ISecureCredentialStore? credentials = null) =>
        new(
            new MediaProviderRegistry([provider]),
            keyValidator: validator,
            credentialStore: credentials);

    private static ProviderCommandHandler CreateHandler(
        params IMediaMetadataProvider[] providers) =>
        new(new MediaProviderRegistry(providers));

    private static IMediaMetadataProvider CreateProvider(
        string id,
        string displayName,
        MediaKinds kinds,
        ProviderAuthMode authMode,
        bool configured) =>
        new TestProvider(id, displayName, kinds, authMode, configured);

    private static CommandOutputOptions JsonOutput() =>
        new(CommandOutputFormat.Json);

    private static CommandEventWriter Writer()
    {
        var output = Mock.Of<IConsoleOutput>();
        return new CommandEventWriter(new CommandExecutionContext(
            Guid.NewGuid(),
            Directory.GetCurrentDirectory(),
            JsonOutput(),
            output,
            Mock.Of<ICommandInteraction>()));
    }

    private sealed class ProviderExecutor(ProviderCommandHandler handler) : ICommandExecutor
    {
        public Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            var writer = new CommandEventWriter(context);
            return request switch
            {
                ProvidersListRequest list => handler.ListAsync(
                    list.Output,
                    writer,
                    cancellationToken),
                ProvidersTestRequest test => handler.TestAsync(
                    test.ProviderId,
                    test.Output,
                    writer,
                    cancellationToken),
                _ => throw new InvalidOperationException()
            };
        }
    }

    private sealed class TestProvider(
        string id,
        string displayName,
        MediaKinds kinds,
        ProviderAuthMode authMode,
        bool configured) : IMediaMetadataProvider
    {
        public string Id => id;
        public string DisplayName => displayName;
        public MediaKinds SupportedKinds => kinds;
        public ProviderAuthMode AuthMode => authMode;
        public bool IsConfigured => configured;
        public string? AttributionText => null;
        public string? AttributionUrl => null;

        public Task<IReadOnlyList<MediaCandidate>> SearchAsync(
            MediaSearchQuery query,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MediaCandidate>>([]);

        public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
            string providerSeriesId,
            SortOrder order = SortOrder.Airdate,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Episode>>([]);

        public Task<MediaCandidate?> LookupByExternalIdAsync(
            ExternalIdType idType,
            string externalId,
            CancellationToken ct = default) =>
            Task.FromResult<MediaCandidate?>(null);
    }

    private sealed class RecordingOutput : IConsoleOutput
    {
        public CommandExecutionResult? Result { get; private set; }

        public ValueTask WriteAsync(
            CommandOutputEvent outputEvent,
            CancellationToken cancellationToken = default)
        {
            if (outputEvent is CommandResultEvent result)
                Result = result.Result;
            return ValueTask.CompletedTask;
        }
    }
}
