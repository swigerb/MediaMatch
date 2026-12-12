using MediaMatch.Core.Configuration;
using Microsoft.Extensions.Caching.Memory;

namespace MediaMatch.Infrastructure.Configuration;

/// <summary>Applies a successfully persisted settings snapshot to running providers.</summary>
public sealed class LiveSettingsService : ILiveSettingsService
{
    private readonly ISettingsRepository _settingsRepository;
    private readonly ILiveProviderConfiguration _providerConfiguration;
    private readonly IMemoryCache _memoryCache;

    /// <summary>Initializes the live settings service.</summary>
    public LiveSettingsService(
        ISettingsRepository settingsRepository,
        ILiveProviderConfiguration providerConfiguration,
        IMemoryCache memoryCache)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(providerConfiguration);
        ArgumentNullException.ThrowIfNull(memoryCache);

        _settingsRepository = settingsRepository;
        _providerConfiguration = providerConfiguration;
        _memoryCache = memoryCache;
    }

    /// <inheritdoc />
    public async Task ApplySavedAsync(CancellationToken ct = default)
    {
        var settings = await _settingsRepository.LoadAsync(ct).ConfigureAwait(false);
        _providerConfiguration.Apply(settings);
        if (_memoryCache is MemoryCache cache)
            cache.Compact(1.0);
    }
}
