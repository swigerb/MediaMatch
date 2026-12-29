using MediaMatch.Application.Expressions;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.MissingEpisodes;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure;
using MediaMatch.Infrastructure.Persistence;
using MediaMatch.Infrastructure.Sqlite;
using MediaMatch.Infrastructure.Unix.FileSystem;
using MediaMatch.Infrastructure.Unix.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Serilog;

namespace MediaMatch.CLI.Infrastructure;

/// <summary>Builds the service graph used by the production CLI entry point.</summary>
internal static class CliComposition
{
    /// <summary>Creates and loads the production service collection.</summary>
    public static async Task<IServiceCollection> BuildServicesAsync(
        CliPaths paths,
        bool ignoreConfiguration = false,
        CancellationToken cancellationToken = default,
        string? configurationPath = null,
        string? workingDirectory = null,
        string? homeDirectory = null,
        Func<string, string?>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(paths);

        ISettingsEncryption encryption;
        if (OperatingSystem.IsWindows())
        {
#pragma warning disable CA1416
            encryption = new SettingsEncryption();
#pragma warning restore CA1416
        }
        else
        {
            encryption = new AesFileEncryption(paths.EncryptionKeyPath);
        }

        var credentialStore = new FileSecureCredentialStore(
            encryption,
            paths.SettingsDirectory,
            warning => Serilog.Log.Warning("{CredentialStoreRecovery}", warning));
        var repository = new SettingsRepository(
            encryption,
            paths.SettingsDirectory,
            credentialStore: credentialStore);
        var invocationDirectory = Path.GetFullPath(
            workingDirectory ?? Directory.GetCurrentDirectory());
        var configuration = await CommandConfigurationResolver
            .ResolveAsync(
                configurationPath,
                ignoreConfiguration,
                invocationDirectory,
                async ct =>
                {
                    await LegacyCliConfigurationMigrator
                        .MigrateAsync(
                            repository,
                            encryption,
                            paths.LegacyConfigurationPath,
                            ct)
                        .ConfigureAwait(false);
                    return await repository.LoadAsync(ct).ConfigureAwait(false);
                },
                cancellationToken,
                homeDirectory)
            .ConfigureAwait(false);
        var settings = configuration.Settings;
        if (environment is not null)
        {
            try
            {
                // Invocation-only MEDIAMATCH_<KEY> overrides; precedence is flag > environment > context.
                CommandContextKeys.ApplyEnvironment(settings, environment);
            }
            catch (ArgumentException ex)
            {
                throw new SettingsPersistenceException(ex.Message, ex);
            }
        }

        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddSerilog(dispose: true));
        services.AddSingleton<ISettingsEncryption>(encryption);
        services.AddSingleton<ISecureCredentialStore>(credentialStore);
        services.AddSingleton<ISettingsRepository>(repository);
        services.AddSingleton(configuration);
        services.AddOpenTelemetry()
            .WithTracing(tracing => tracing.AddHttpClientInstrumentation())
            .WithMetrics(metrics => metrics
                .AddRuntimeInstrumentation()
                .AddHttpClientInstrumentation());

        services.AddMediaMatchInfrastructure(
            appSettings: settings,
            persistentCacheDirectory: paths.CacheDirectory);
        if (!OperatingSystem.IsWindows())
        {
            services.AddSingleton<UnixFileIdentityProvider>();
            services.AddSingleton<IFileIdentityProvider>(
                sp => sp.GetRequiredService<UnixFileIdentityProvider>());
        }
        services.AddSingleton<IMediaProviderRegistry, MediaProviderRegistry>();
        services.AddSingleton<IProviderCatalog>(sp => sp.GetRequiredService<IMediaProviderRegistry>());
        services.AddSingleton<TieredMetadataResolver>();
        services.TryAddSingleton<MediaPathFilter>();
        services.TryAddSingleton<MediaFileDiscovery>();
        services.AddSingleton<IMissingEpisodesService, MissingEpisodesService>();
        services.AddMediaMatchSqliteCache(
            paths.CacheDirectory);
        services.AddMediaMatchLocalImdbIndex(paths.SettingsDirectory);
        services.AddSingleton<LocalImdbIndexCommandService>();

        services.AddSingleton<IExpressionEngine, ScribanExpressionEngine>();
        services.AddSingleton<MediaMatch.Application.Detection.MediaDetector>();
        services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
        services.AddSingleton<IMediaInfoService, MediaInfoService>();
        services.AddSingleton<ISubtitleDownloadService, SubtitleDownloadService>();
        services.AddSingleton<IRenamePreviewService, RenamePreviewService>();
        services.AddSingleton<IMediaAnalysisService, MediaAnalysisService>();
        services.AddSingleton<IFileSystem, PhysicalFileSystem>();
        services.AddSingleton<IChecksumService, ChecksumService>();
        services.AddSingleton<ReviewedPlanExecutionGuard>();
        services.AddSingleton(sp => new ReviewedPlanService(
            sp.GetRequiredService<IChecksumService>(),
            sp.GetRequiredService<ReviewedPlanExecutionGuard>()));
        services.AddSingleton<UndoService>(sp =>
            new UndoService(
                sp.GetRequiredService<IFileSystem>(),
                sp.GetService<Microsoft.Extensions.Logging.ILogger<UndoService>>(),
                paths.UndoJournalPath,
                fileIdentityProvider:
                sp.GetService<IFileIdentityProvider>()));
        services.AddSingleton<IUndoService>(sp => sp.GetRequiredService<UndoService>());
        services.AddSingleton<IUndoJournalService>(sp => sp.GetRequiredService<UndoService>());
        services.AddSingleton<IRenameHistoryService>(sp =>
            new RenameHistoryService(sp.GetRequiredService<IUndoService>()));
        services.AddSingleton<IRenameAuditLog>(new RenameAuditLog(paths.SettingsDirectory));
        services.AddSingleton<IReleaseFeed>(_ => new MediaMatch.Infrastructure.Http.GitHubReleaseFeed(
            new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(15),
                MaxResponseContentBufferSize = MediaMatch.Infrastructure.Http.HttpResponseLimits.Metadata
            }));
        services.AddSingleton<IFileOrganizationService>(sp => new FileOrganizationService(
            sp.GetRequiredService<IRenamePreviewService>(),
            sp.GetRequiredService<IFileSystem>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<FileOrganizationService>>(),
            sp.GetRequiredService<IUndoJournalService>(),
            sp.GetRequiredService<ReviewedPlanExecutionGuard>(),
            fileIdentityProvider: sp.GetService<IFileIdentityProvider>()));
        services.AddSingleton<MetadataProviderChain>();
        services.AddSingleton<PostProcessPipeline>();
        services.AddSingleton<MediaMatch.Application.Detection.MusicDetector>();

        return services;
    }
}
