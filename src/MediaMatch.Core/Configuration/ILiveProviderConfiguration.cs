namespace MediaMatch.Core.Configuration;

/// <summary>Immutable provider settings used for a single metadata request.</summary>
public sealed record ProviderConfiguration(
    ApiConfiguration Api,
    ApiKeySettings ApiKeys,
    LocalImdbIndexSettings? LocalImdbIndex = null,
    PlexSettings? Plex = null,
    JellyfinSettings? Jellyfin = null);

/// <summary>Publishes committed provider settings atomically to live providers.</summary>
public interface ILiveProviderConfiguration
{
    /// <summary>Occurs after a committed configuration has replaced the live snapshot.</summary>
    event EventHandler? ConfigurationApplied;

    /// <summary>Gets the current provider configuration snapshot.</summary>
    ProviderConfiguration Current { get; }

    /// <summary>Atomically replaces the live configuration with committed settings.</summary>
    void Apply(AppSettings settings);
}

/// <summary>Reloads committed settings into the live provider configuration.</summary>
public interface ILiveSettingsService
{
    /// <summary>Publishes the latest persisted settings and invalidates metadata caches.</summary>
    /// <exception cref="InvalidOperationException">
    /// The settings were applied, but persistent metadata cache invalidation was incomplete.
    /// </exception>
    Task ApplySavedAsync(CancellationToken ct = default);
}
