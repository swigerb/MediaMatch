using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Configuration;

/// <summary>Settings were applied, but persistent metadata invalidation was incomplete.</summary>
public sealed class PersistentCachePurgeException()
    : InvalidOperationException("Settings were saved, but persistent metadata cache purge was incomplete.");

/// <summary>Applies a successfully persisted settings snapshot to running providers.</summary>
public sealed class LiveSettingsService : ILiveSettingsService
{
    private readonly ISettingsRepository _settingsRepository;
    private readonly ILiveProviderConfiguration _providerConfiguration;
    private readonly IMemoryCache _memoryCache;
    private readonly MetadataCache? _metadataCache;
    private readonly IHelperToolLocator? _helperTools;
    private readonly ILogger<LiveSettingsService> _logger;

    /// <summary>Initializes the live settings service.</summary>
    public LiveSettingsService(
        ISettingsRepository settingsRepository,
        ILiveProviderConfiguration providerConfiguration,
        IMemoryCache memoryCache,
        MetadataCache? metadataCache = null,
        ILogger<LiveSettingsService>? logger = null,
        IHelperToolLocator? helperTools = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(providerConfiguration);
        ArgumentNullException.ThrowIfNull(memoryCache);

        _settingsRepository = settingsRepository;
        _providerConfiguration = providerConfiguration;
        _memoryCache = memoryCache;
        _metadataCache = metadataCache;
        _helperTools = helperTools;
        _logger = logger ?? NullLogger<LiveSettingsService>.Instance;
    }

    /// <inheritdoc />
    public async Task ApplySavedAsync(CancellationToken ct = default)
    {
        var settings = await _settingsRepository.LoadAsync(ct).ConfigureAwait(false);
        _providerConfiguration.Apply(settings);
        _helperTools?.Apply(settings.HelperTools);

        if (_metadataCache is not null &&
            !await _metadataCache.ClearAsync(ct).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Saved settings were applied, but persistent metadata cache purge was incomplete.");
            throw new PersistentCachePurgeException();
        }

        if (_memoryCache is MemoryCache cache)
            cache.Compact(1.0);
    }
}
