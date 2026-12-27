using System.Collections.Concurrent;
using MediaMatch.Core.Providers;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Keeps provider health in memory for the lifetime of the app.</summary>
public sealed class ProviderHealthMonitor : IProviderHealthMonitor
{
    private readonly ConcurrentDictionary<string, ProviderHealth> _health = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public event Action<string>? Changed;

    /// <inheritdoc />
    public ProviderHealth Get(string providerId) => _health.GetValueOrDefault(providerId, ProviderHealth.Healthy);

    /// <inheritdoc />
    public void Record(string providerId, ProviderHealth health)
    {
        var previous = Get(providerId);
        _health[providerId] = health;
        if (previous != health)
            Changed?.Invoke(providerId);
    }
}
