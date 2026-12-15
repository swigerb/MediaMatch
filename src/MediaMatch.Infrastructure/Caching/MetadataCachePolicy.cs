using MediaMatch.Core.Models;

namespace MediaMatch.Infrastructure.Caching;

/// <summary>Applies provider compliance limits to persistent metadata cache lifetimes.</summary>
public static class MetadataCachePolicy
{
    /// <summary>Maximum permitted lifetime for any persistent metadata entry.</summary>
    public static readonly TimeSpan MaximumTtl = TimeSpan.FromDays(180);

    /// <summary>Maximum search-result lifetime.</summary>
    public static readonly TimeSpan SearchTtl = TimeSpan.FromHours(24);

    /// <summary>Maximum negative-result lifetime.</summary>
    public static readonly TimeSpan NegativeTtl = TimeSpan.FromHours(1);

    /// <summary>Calculates the compliant lifetime for an entry.</summary>
    public static TimeSpan GetTtl<T>(
        MetadataCacheKey key,
        T value,
        TimeSpan requestedTtl,
        DateTimeOffset now,
        bool isCacheable)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(requestedTtl, TimeSpan.Zero);

        if (!isCacheable)
            return Cap(requestedTtl, NegativeTtl);

        var ttl = key.Operation.Contains("search", StringComparison.OrdinalIgnoreCase)
            ? Cap(requestedTtl, SearchTtl)
            : requestedTtl;

        ttl = value switch
        {
            SeriesInfo info => IsActiveSeries(info.Status)
                ? TimeSpan.FromHours(24)
                : TimeSpan.FromDays(30),
            MovieInfo info => info.Year > now.Year
                ? TimeSpan.FromHours(24)
                : TimeSpan.FromDays(30),
            _ => ttl
        };

        return Cap(ttl, MaximumTtl);
    }

    private static bool IsActiveSeries(string? status) =>
        status is not null &&
        (status.Contains("running", StringComparison.OrdinalIgnoreCase) ||
         status.Contains("returning", StringComparison.OrdinalIgnoreCase) ||
         status.Contains("development", StringComparison.OrdinalIgnoreCase));

    private static TimeSpan Cap(TimeSpan requested, TimeSpan ceiling) =>
        requested < ceiling ? requested : ceiling;
}
