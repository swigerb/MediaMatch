using MediaMatch.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MediaMatch.Application;

/// <summary>
/// Extension methods for registering MediaMatch application services.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers application-layer services: parallel file scanner, lazy metadata resolver.
    /// Call after <c>AddMediaMatchInfrastructure</c> to ensure dependencies are available.
    /// </summary>
    public static IServiceCollection AddMediaMatchApplication(this IServiceCollection services)
    {
        services.AddSingleton<IChecksumService, Services.ChecksumService>();
        services.AddSingleton<Services.ReviewedPlanExecutionGuard>();
        services.AddSingleton<Services.ReviewedPlanService>();
        services.AddSingleton<IMutationBoundary, Services.MutationBoundary>();
        services.AddSingleton<IParallelFileScanner, Services.ParallelFileScanner>();
        services.AddSingleton<ILazyMetadataResolver, Services.LazyMetadataResolver>();
        services.AddSingleton<Detection.MediaDetector>();
        services.AddSingleton<Services.MediaPathFilter>();
        services.AddSingleton<Services.MediaFileDiscovery>();
        services.AddSingleton<Services.ProductionWorkflowSettings>();
        services.AddSingleton<Services.IRenameRequestPlanner>(sp => sp.GetRequiredService<Services.ProductionWorkflowSettings>());
        services.AddSingleton<Services.PostProcessPipeline>();
        services.AddSingleton<IMediaProviderRegistry, Metadata.MediaProviderRegistry>();
        services.AddSingleton<IProviderCatalog>(sp => sp.GetRequiredService<IMediaProviderRegistry>());
        services.AddSingleton<Metadata.TieredMetadataResolver>();
        services.AddSingleton<MissingEpisodes.IMissingEpisodesService, MissingEpisodes.MissingEpisodesService>();
        services.AddTransient<Metadata.AboutAttributionModel>();

        return services;
    }
}
