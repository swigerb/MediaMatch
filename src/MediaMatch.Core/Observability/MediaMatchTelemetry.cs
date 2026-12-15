using System.Diagnostics;
using System.Reflection;

namespace MediaMatch.Core.Observability;

/// <summary>Defines the single ActivitySource and safe tags used by MediaMatch.</summary>
public static class MediaMatchTelemetry
{
    public const string SourceName = "MediaMatch";
    public const string ProviderSearch = "mediamatch.provider.search";
    public const string ProviderEpisodes = "mediamatch.provider.episodes";
    public const string CacheLookup = "mediamatch.cache.lookup";
    public const string RateLimitWait = "mediamatch.ratelimit.wait";

    private static readonly HashSet<string> AllowedTags =
    [
        "provider.id",
        "media.kind",
        "cache.hit",
        "http.status_code",
        "ratelimit.wait_ms",
        "result.count"
    ];

    public static ActivitySource Source { get; } =
        new(SourceName, GetProductVersion());

    public static Activity? SetTag(Activity? activity, string name, object? value)
    {
        if (activity is null)
            return null;
        if (!AllowedTags.Contains(name))
            throw new ArgumentException($"Telemetry tag '{name}' is not allowlisted.", nameof(name));

        return activity.SetTag(name, value);
    }

    private static string GetProductVersion()
    {
        var assembly = typeof(MediaMatchTelemetry).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var metadataSeparator = informational.IndexOf('+', StringComparison.Ordinal);
            return metadataSeparator < 0 ? informational : informational[..metadataSeparator];
        }

        return assembly.GetName().Version?.ToString() ?? "unknown";
    }
}
