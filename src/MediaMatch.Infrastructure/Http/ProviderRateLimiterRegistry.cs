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
                RollingWindow(
                    permitLimit: 5,
                    window: TimeSpan.FromSeconds(1))
            ],
            ProviderHttpClientNames.Jikan =>
            [
                RollingWindow(
                    permitLimit: 2,
                    window: TimeSpan.FromSeconds(1)),
                RollingWindow(
                    permitLimit: 60,
                    window: TimeSpan.FromMinutes(1))
            ],
            ProviderHttpClientNames.AniList =>
            [
                RollingWindow(
                    permitLimit: 2,
                    window: TimeSpan.FromSeconds(4)),
                RollingWindow(
                    permitLimit: 30,
                    window: TimeSpan.FromMinutes(1))
            ],
            ProviderHttpClientNames.AniDb =>
            [
                RollingWindow(
                    permitLimit: 2,
                    window: TimeSpan.FromSeconds(1))
            ],
            ProviderHttpClientNames.AcoustId =>
            [
                RollingWindow(
                    permitLimit: 3,
                    window: TimeSpan.FromSeconds(1))
            ],
            // MusicBrainz blocks clients that average more than one request a second.
            ProviderHttpClientNames.MusicBrainz =>
            [
                RollingWindow(
                    permitLimit: 1,
                    window: TimeSpan.FromSeconds(1.1))
            ],
            // TMDb stops answering somewhere around 40 requests per second.
            ProviderHttpClientNames.Tmdb =>
            [
                RollingWindow(
                    permitLimit: 35,
                    window: TimeSpan.FromSeconds(1))
            ],
            _ => []
        };

    private RateLimiter RollingWindow(
        int permitLimit,
        TimeSpan window) =>
        new TimeProviderRollingWindowRateLimiter(
            permitLimit,
            window,
            _timeProvider);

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
