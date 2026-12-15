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

    /// <summary>Calculates the episode-list lifetime for a series status.</summary>
    public static TimeSpan GetSeriesTtl(string? status, TimeSpan requestedTtl)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(requestedTtl, TimeSpan.Zero);

        var ttl = IsTerminalSeries(status)
            ? TimeSpan.FromDays(30)
            : TimeSpan.FromHours(24);
        return Cap(ttl, MaximumTtl);
    }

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
            SeriesInfo info => GetSeriesTtl(info.Status, requestedTtl),
            MovieInfo info => info.Year > now.Year
                ? TimeSpan.FromHours(24)
                : TimeSpan.FromDays(30),
            _ => ttl
        };

        return Cap(ttl, MaximumTtl);
    }

    private static bool IsTerminalSeries(string? status) =>
        status is not null &&
        (status.Equals("Ended", StringComparison.OrdinalIgnoreCase) ||
         status.Equals("Canceled", StringComparison.OrdinalIgnoreCase) ||
         status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase) ||
         status.Equals("Finished", StringComparison.OrdinalIgnoreCase) ||
         status.Equals("Finished Airing", StringComparison.OrdinalIgnoreCase) ||
         status.Equals("Completed", StringComparison.OrdinalIgnoreCase));

    private static TimeSpan Cap(TimeSpan requested, TimeSpan ceiling) =>
        requested < ceiling ? requested : ceiling;
}
