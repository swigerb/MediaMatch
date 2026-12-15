using MediaMatch.Infrastructure.Caching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaMatch.Infrastructure.Sqlite;

/// <summary>Registers SQLite-backed metadata cache persistence.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Uses SQLite for persistent metadata entries.</summary>
    public static IServiceCollection AddMediaMatchSqliteCache(
        this IServiceCollection services,
        string? persistentCacheDirectory = null)
    {
        services.RemoveAll<IMetadataCacheStore>();
        services.AddSingleton<IMetadataCacheStore>(sp =>
            new SqliteMetadataCacheStore(
                persistentCacheDirectory,
                sp.GetService<TimeProvider>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SqliteMetadataCacheStore>>()));
        return services;
    }
}
