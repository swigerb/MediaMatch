using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaMatch.Infrastructure.Sqlite;

/// <summary>Registers SQLite-backed metadata cache persistence.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Uses SQLite for persistent metadata entries.</summary>
    public static IServiceCollection AddMediaMatchSqliteCache(
        this IServiceCollection services,
        string persistentCacheDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(persistentCacheDirectory);
        services.RemoveAll<IMetadataCacheStore>();
        services.AddSingleton<IMetadataCacheStore>(sp =>
            new SqliteMetadataCacheStore(
                persistentCacheDirectory,
                sp.GetService<TimeProvider>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SqliteMetadataCacheStore>>()));
        return services;
    }

    /// <summary>Registers the opt-in local IMDb index service and metadata provider.</summary>
    public static IServiceCollection AddMediaMatchLocalImdbIndex(
        this IServiceCollection services,
        string? profileDirectory = null)
    {
        services.TryAddSingleton<ILocalImdbIndexService>(sp =>
            new LocalImdbIndexService(
                sp.GetRequiredService<IHttpClientFactory>()
                    .CreateClient(ProviderHttpClientNames.ImdbDatasets),
                profileDirectory,
                sp.GetService<TimeProvider>(),
                sp.GetRequiredService<
                    Microsoft.Extensions.Logging.ILogger<LocalImdbIndexService>>()));
        services.AddSingleton<IMediaMetadataProvider, LocalImdbMetadataProvider>();
        return services;
    }
}
