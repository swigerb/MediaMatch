using MediaMatch.Application.Expressions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure;
using MediaMatch.Infrastructure.Persistence;
using MediaMatch.Infrastructure.Unix.Persistence;
using Microsoft.Extensions.DependencyInjection;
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
        CancellationToken cancellationToken = default)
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
            encryption = new AesFileEncryption(Path.Combine(paths.SettingsDirectory, ".encryption-key"));
        }

        var repository = new SettingsRepository(encryption, paths.SettingsDirectory);
        AppSettings settings;
        if (ignoreConfiguration)
        {
            settings = new AppSettings();
        }
        else
        {
            await LegacyCliConfigurationMigrator
                .MigrateAsync(repository, encryption, paths.LegacyConfigurationPath, cancellationToken)
                .ConfigureAwait(false);
            settings = await repository.LoadAsync(cancellationToken).ConfigureAwait(false);
        }

        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddSerilog(dispose: true));
        services.AddSingleton<ISettingsEncryption>(encryption);
        services.AddSingleton<ISettingsRepository>(repository);
        services.AddOpenTelemetry()
            .WithTracing(tracing => tracing.AddHttpClientInstrumentation())
            .WithMetrics(metrics => metrics
                .AddRuntimeInstrumentation()
                .AddHttpClientInstrumentation());

        services.AddMediaMatchInfrastructure(
            llmConfig: settings.LlmSettings,
            appSettings: settings,
            persistentCacheDirectory: Path.Combine(paths.SettingsDirectory, "cache"));

        services.AddSingleton<IExpressionEngine, ScribanExpressionEngine>();
        services.AddSingleton<MediaMatch.Application.Detection.MediaDetector>();
        services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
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
                Path.Combine(paths.SettingsDirectory, "undo.json")));
        services.AddSingleton<IUndoService>(sp => sp.GetRequiredService<UndoService>());
        services.AddSingleton<IUndoJournalService>(sp => sp.GetRequiredService<UndoService>());
        services.AddSingleton<IFileOrganizationService>(sp => new FileOrganizationService(
            sp.GetRequiredService<IRenamePreviewService>(),
            sp.GetRequiredService<IFileSystem>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<FileOrganizationService>>(),
            sp.GetRequiredService<IUndoJournalService>(),
            sp.GetRequiredService<ReviewedPlanExecutionGuard>()));
        services.AddSingleton<MetadataProviderChain>();
        services.AddSingleton<PostProcessPipeline>();
        services.AddSingleton<MediaMatch.Application.Detection.MusicDetector>();

        return services;
    }
}
