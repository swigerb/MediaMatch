using MediaMatch.Core.Configuration;

namespace MediaMatch.Infrastructure.Configuration;

/// <summary>Thread-safe, request-scoped source of provider configuration.</summary>
public sealed class LiveProviderConfiguration : ILiveProviderConfiguration
{
    private readonly ApiConfiguration _baseConfiguration;
    private readonly IInvocationSettingsContext? _requestContext;
    private ProviderConfiguration _current;

    /// <inheritdoc />
    public event EventHandler? ConfigurationApplied;

    /// <summary>Initializes the live configuration from the startup configuration and settings.</summary>
    public LiveProviderConfiguration(
        ApiConfiguration baseConfiguration,
        AppSettings settings,
        IMetadataRequestContext? requestContext = null)
    {
        ArgumentNullException.ThrowIfNull(baseConfiguration);
        ArgumentNullException.ThrowIfNull(settings);

        _baseConfiguration = baseConfiguration;
        _requestContext = requestContext as IInvocationSettingsContext;
        _current = CreateSnapshot(settings);
    }

    /// <inheritdoc />
    public ProviderConfiguration Current =>
        _requestContext?.Settings is { } invocationSettings
            ? CreateSnapshot(invocationSettings)
            : Volatile.Read(ref _current);

    /// <inheritdoc />
    public void Apply(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Interlocked.Exchange(ref _current, CreateSnapshot(settings));
        ConfigurationApplied?.Invoke(this, EventArgs.Empty);
    }

    private ProviderConfiguration CreateSnapshot(AppSettings settings)
    {
        var api = new ApiConfiguration
        {
            TmdbApiKey = settings.ApiKeys.TmdbApiKey,
            OmdbApiKey = settings.ApiKeys.OmdbApiKey,
            TmdbBaseUrl = _baseConfiguration.TmdbBaseUrl,
            TmdbImageBaseUrl = _baseConfiguration.TmdbImageBaseUrl,
            OmdbBaseUrl = _baseConfiguration.OmdbBaseUrl,
            TvdbApiKey = settings.ApiKeys.TvdbApiKey,
            TvdbPin = settings.ApiKeys.TvdbPin,
            TvdbBaseUrl = _baseConfiguration.TvdbBaseUrl,
            TvMazeBaseUrl = _baseConfiguration.TvMazeBaseUrl,
            WikidataBaseUrl = _baseConfiguration.WikidataBaseUrl,
            TimeoutSeconds = _baseConfiguration.TimeoutSeconds,
            MaxRetries = _baseConfiguration.MaxRetries,
            CacheTtlMinutes = settings.CacheDurationMinutes,
            Language = _baseConfiguration.Language
        };
        var keys = new ApiKeySettings
        {
            TmdbApiKey = settings.ApiKeys.TmdbApiKey,
            OmdbApiKey = settings.ApiKeys.OmdbApiKey,
            TvdbApiKey = settings.ApiKeys.TvdbApiKey,
            TvdbPin = settings.ApiKeys.TvdbPin,
            OpenSubtitlesApiKey = settings.ApiKeys.OpenSubtitlesApiKey,
            AcoustIdApiKey = settings.ApiKeys.AcoustIdApiKey,
            AcoustIdUserKey = settings.ApiKeys.AcoustIdUserKey
        };
        var localImdbIndex = new LocalImdbIndexSettings
        {
            Enabled = settings.Metadata.LocalImdbIndex.Enabled,
            IncludeTv = settings.Metadata.LocalImdbIndex.IncludeTv,
            IncludeAdult = settings.Metadata.LocalImdbIndex.IncludeAdult
        };

        var plex = new PlexSettings
        {
            Url = settings.Plex.Url,
            Token = settings.Plex.Token,
            LibrarySectionIds = [.. settings.Plex.LibrarySectionIds]
        };
        var jellyfin = new JellyfinSettings
        {
            Url = settings.Jellyfin.Url,
            ApiKey = settings.Jellyfin.ApiKey
        };

        return new ProviderConfiguration(api, keys, localImdbIndex, plex, jellyfin);
    }
}
