using System.Collections.Concurrent;
using System.Threading.RateLimiting;

namespace MediaMatch.Infrastructure.Http;

/// <summary>Owns singleton provider rate limiters across HTTP handler rotations.</summary>
public sealed class ProviderRateLimiterRegistry : IDisposable
{
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, IReadOnlyList<RateLimiter>> _limiters =
        new(StringComparer.Ordinal);

    /// <summary>Initializes the registry.</summary>
    public ProviderRateLimiterRegistry(TimeProvider? timeProvider = null) =>
        _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>Gets the ordered limiter chain for a provider.</summary>
    public IReadOnlyList<RateLimiter> Get(string providerId) =>
        _limiters.GetOrAdd(providerId, _ => CreateLimiters(providerId));

    private IReadOnlyList<RateLimiter> CreateLimiters(string providerId) =>
        providerId.ToLowerInvariant() switch
        {
            ProviderHttpClientNames.TvMaze =>
            [
                new TimeProviderRollingWindowRateLimiter(
                    permitLimit: 18,
                    window: TimeSpan.FromSeconds(10),
                    timeProvider: _timeProvider)
            ],
            ProviderHttpClientNames.Wikidata =>
            [
                new ConcurrencyLimiter(new ConcurrencyLimiterOptions
                {
                    PermitLimit = 2,
                    QueueLimit = 100,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                }),
                SlidingWindow(
                    permitLimit: 5,
                    window: TimeSpan.FromSeconds(1),
                    segmentsPerWindow: 10)
            ],
            ProviderHttpClientNames.Jikan =>
            [
                SlidingWindow(
                    permitLimit: 2,
                    window: TimeSpan.FromSeconds(1),
                    segmentsPerWindow: 10),
                SlidingWindow(
                    permitLimit: 60,
                    window: TimeSpan.FromMinutes(1),
                    segmentsPerWindow: 10)
            ],
            ProviderHttpClientNames.AniList =>
            [
                new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
                {
                    TokenLimit = 2,
                    TokensPerPeriod = 2,
                    ReplenishmentPeriod = TimeSpan.FromSeconds(4),
                    AutoReplenishment = true,
                    QueueLimit = 100,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                }),
                SlidingWindow(
                    permitLimit: 30,
                    window: TimeSpan.FromMinutes(1),
                    segmentsPerWindow: 10)
            ],
            ProviderHttpClientNames.AniDb =>
            [
                SlidingWindow(
                    permitLimit: 2,
                    window: TimeSpan.FromSeconds(1),
                    segmentsPerWindow: 4)
            ],
            _ => []
        };

    private static RateLimiter SlidingWindow(
        int permitLimit,
        TimeSpan window,
        int segmentsPerWindow) =>
        new SlidingWindowRateLimiter(new SlidingWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = window,
            SegmentsPerWindow = segmentsPerWindow,
            AutoReplenishment = true,
            QueueLimit = 100,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var limiters in _limiters.Values)
        {
            foreach (var limiter in limiters)
                limiter.Dispose();
        }
    }
}
