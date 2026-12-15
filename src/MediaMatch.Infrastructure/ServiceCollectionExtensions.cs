using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Actions;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Configuration;
using MediaMatch.Infrastructure.FileSystem;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Observability;
using MediaMatch.Infrastructure.Platform;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure;

/// <summary>
/// Extension methods for registering MediaMatch infrastructure services.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers all MediaMatch infrastructure services including
    /// HTTP clients, caching, metadata providers, and telemetry.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="config">Optional API configuration; uses defaults when <see langword="null"/>.</param>
    /// <param name="aniDbConfig">Optional AniDB configuration; uses defaults when <see langword="null"/>.</param>
    /// <param name="llmConfig">Optional LLM provider configuration; uses defaults when <see langword="null"/>.</param>
    /// <param name="appSettings">Optional application settings; uses defaults when <see langword="null"/>.</param>
    /// <param name="persistentCacheDirectory">Optional profile-specific metadata cache root.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddMediaMatchInfrastructure(
        this IServiceCollection services,
        ApiConfiguration? config = null,
        AniDbConfiguration? aniDbConfig = null,
        LlmConfiguration? llmConfig = null,
        AppSettings? appSettings = null,
        string? persistentCacheDirectory = null)
    {
        var apiConfig = config ?? new ApiConfiguration();
        services.AddSingleton(apiConfig);

        var aniDbConf = aniDbConfig ?? new AniDbConfiguration();
        services.AddSingleton(aniDbConf);

        var llmConf = llmConfig ?? new LlmConfiguration();
        services.AddSingleton(llmConf);

        var settings = appSettings ?? new AppSettings();
        services.AddSingleton(settings);
        services.AddSingleton(settings.ApiKeys);
        services.AddSingleton(settings.Plex);
        services.AddSingleton(settings.Jellyfin);
        services.AddSingleton(settings.Performance);
        services.AddSingleton<IMetadataRequestContext, Configuration.MetadataRequestContext>();
        services.AddSingleton<ILiveProviderConfiguration>(sp =>
            new LiveProviderConfiguration(
                apiConfig,
                settings,
                sp.GetRequiredService<IMetadataRequestContext>()));
        services.AddSingleton<ILiveSettingsService, LiveSettingsService>();

        // Register HttpClientFactory with named clients
        services.AddHttpClient();
        services.AddHttpClient("Wikidata", client =>
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "MediaMatch/1.0 (https://github.com/swigerb/MediaMatch)"));

        // Register memory cache
        services.AddMemoryCache();

        // Logging (Microsoft.Extensions.Logging abstractions)
        services.AddLogging();

        // HTTP infrastructure
        services.AddSingleton<IProviderFailureDiagnostics, ProviderFailureDiagnostics>();
        services.AddSingleton<MediaMatchHttpClient>(sp => new MediaMatchHttpClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(),
            sp.GetRequiredService<ILogger<MediaMatchHttpClient>>(),
            apiConfig.MaxRetries,
            timeProvider: sp.GetService<TimeProvider>(),
            operationTimeout: TimeSpan.FromSeconds(apiConfig.TimeoutSeconds),
            maxRetryDelay: TimeSpan.FromSeconds(Math.Min(30, apiConfig.TimeoutSeconds))));

        // Metadata cache
        services.AddSingleton<MetadataCache>(sp =>
        {
            var cache = sp.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>();
            return new MetadataCache(
                cache,
                settings.CacheDurationMinutes,
                persistentCacheDirectory: persistentCacheDirectory,
                logger: sp.GetRequiredService<ILogger<MetadataCache>>(),
                timeProvider: sp.GetService<TimeProvider>());
        });
        services.AddSingleton<IResolvedIdentityCache, ResolvedIdentityCache>();

        // Movie providers — local providers first for chain ordering
        services.AddSingleton<NfoMetadataProvider>();
        services.AddSingleton<IMovieProvider>(sp =>
            sp.GetRequiredService<NfoMetadataProvider>());
        services.AddSingleton<IEpisodeProvider>(sp =>
            sp.GetRequiredService<NfoMetadataProvider>());
        services.AddSingleton<ILocalMetadataProvider>(sp =>
            sp.GetRequiredService<NfoMetadataProvider>());
        services.AddSingleton<XmlMetadataProvider>();
        services.AddSingleton<IMovieProvider>(sp =>
            sp.GetRequiredService<XmlMetadataProvider>());
        services.AddSingleton<IEpisodeProvider>(sp =>
            sp.GetRequiredService<XmlMetadataProvider>());
        services.AddSingleton<ILocalMetadataProvider>(sp =>
            sp.GetRequiredService<XmlMetadataProvider>());
        services.AddSingleton<IMovieProvider, TmdbMovieProvider>();
        services.AddSingleton<IMovieProvider, OmdbMovieProvider>();
        services.AddSingleton<IMovieProvider, WikidataMovieProvider>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var timeout = TimeSpan.FromSeconds(apiConfig.TimeoutSeconds);
            var httpClient = new MediaMatchHttpClient(
                factory.CreateClient("Wikidata"),
                sp.GetRequiredService<ILogger<MediaMatchHttpClient>>(),
                Math.Min(2, apiConfig.MaxRetries),
                timeProvider: sp.GetService<TimeProvider>(),
                operationTimeout: timeout,
                maxRetryDelay: TimeSpan.FromSeconds(
                    Math.Min(10, apiConfig.TimeoutSeconds)));
            return new WikidataMovieProvider(
                httpClient,
                sp.GetRequiredService<MetadataCache>(),
                apiConfig,
                sp.GetRequiredService<ILogger<WikidataMovieProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>());
        });

        // Episode providers — local first, then online
        services.AddSingleton<IEpisodeProvider, TmdbEpisodeProvider>();
        services.AddSingleton<IEpisodeProvider, TvdbEpisodeProvider>();
        // AniDB provider — uses its own HttpClient for XML + dedicated rate limiting
        services.AddSingleton<IEpisodeProvider, AniDbProvider>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var timeProvider = sp.GetService<TimeProvider>();
            var httpClient = new MediaMatchHttpClient(
                factory.CreateClient("AniDB"),
                sp.GetRequiredService<ILogger<MediaMatchHttpClient>>(),
                aniDbConf.MaxRetries,
                timeProvider,
                TimeSpan.FromSeconds(aniDbConf.TimeoutSeconds),
                TimeSpan.FromSeconds(Math.Min(30, aniDbConf.TimeoutSeconds)));
            return new AniDbProvider(
                httpClient,
                sp.GetRequiredService<MetadataCache>(),
                aniDbConf,
                sp.GetRequiredService<ILogger<AniDbProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>(),
                timeProvider);
        });
        services.AddSingleton<IEpisodeProvider, TvMazeEpisodeProvider>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = new MediaMatchHttpClient(
                factory.CreateClient("TVMaze"),
                sp.GetRequiredService<ILogger<MediaMatchHttpClient>>(),
                apiConfig.MaxRetries,
                timeProvider: sp.GetService<TimeProvider>(),
                operationTimeout: TimeSpan.FromSeconds(apiConfig.TimeoutSeconds),
                maxRetryDelay: TimeSpan.FromSeconds(Math.Min(30, apiConfig.TimeoutSeconds)),
                rateLimitMax: 18);
            return new TvMazeEpisodeProvider(
                httpClient,
                sp.GetRequiredService<MetadataCache>(),
                apiConfig,
                sp.GetRequiredService<ILogger<TvMazeEpisodeProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>());
        });
        services.AddSingleton<IAniDbProvider>(sp =>
            sp.GetServices<IEpisodeProvider>().OfType<AniDbProvider>().First());

        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "nfo",
                "NFO",
                sp.GetRequiredService<NfoMetadataProvider>(),
                sp.GetRequiredService<NfoMetadataProvider>(),
                ProviderAuthMode.LocalIndex));
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "xml",
                "XML",
                sp.GetRequiredService<XmlMetadataProvider>(),
                sp.GetRequiredService<XmlMetadataProvider>(),
                ProviderAuthMode.LocalIndex));
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "tmdb",
                "TMDb",
                sp.GetServices<IMovieProvider>().OfType<TmdbMovieProvider>().First(),
                sp.GetServices<IEpisodeProvider>().OfType<TmdbEpisodeProvider>().First(),
                ProviderAuthMode.ApiKey,
                "Metadata supplied by The Movie Database.",
                "https://www.themoviedb.org/",
                ExternalIdType.Tmdb,
                ExternalIdType.Tmdb));
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "tvdb",
                "TVDb",
                null,
                sp.GetServices<IEpisodeProvider>().OfType<TvdbEpisodeProvider>().First(),
                ProviderAuthMode.SubscriberPin,
                "Metadata supplied by TheTVDB.",
                "https://thetvdb.com/",
                episodeNativeIdType: ExternalIdType.Tvdb));
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "omdb",
                "OMDb",
                sp.GetServices<IMovieProvider>().OfType<OmdbMovieProvider>().First(),
                null,
                ProviderAuthMode.ApiKey,
                "Metadata supplied by OMDb.",
                "https://www.omdbapi.com/",
                ExternalIdType.Imdb));
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "wikidata",
                "Wikidata",
                sp.GetServices<IMovieProvider>().OfType<WikidataMovieProvider>().First(),
                null,
                ProviderAuthMode.Keyless,
                "Wikidata data is available under CC0.",
                "https://www.wikidata.org/",
                ExternalIdType.Wikidata));
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "anidb",
                "AniDB",
                null,
                sp.GetServices<IEpisodeProvider>().OfType<AniDbProvider>().First(),
                ProviderAuthMode.SubscriberPin,
                "Metadata supplied by AniDB.",
                "https://anidb.net/"));
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "tvmaze",
                "TVMaze",
                null,
                sp.GetServices<IEpisodeProvider>().OfType<TvMazeEpisodeProvider>().First(),
                ProviderAuthMode.Keyless,
                "Metadata supplied by TVmaze.",
                "https://www.tvmaze.com/",
                episodeNativeIdType: ExternalIdType.TvMaze));

        // AniDB-TVDb mapping provider for fallback lookups
        services.AddSingleton<AniDbTvdbMappingProvider>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var timeProvider = sp.GetService<TimeProvider>();
            var httpClient = new MediaMatchHttpClient(
                factory.CreateClient("AniDBMapping"),
                sp.GetRequiredService<ILogger<MediaMatchHttpClient>>(),
                aniDbConf.MaxRetries,
                timeProvider,
                TimeSpan.FromSeconds(aniDbConf.TimeoutSeconds),
                TimeSpan.FromSeconds(Math.Min(30, aniDbConf.TimeoutSeconds)));
            return new AniDbTvdbMappingProvider(
                httpClient,
                sp.GetRequiredService<MetadataCache>(),
                aniDbConf,
                sp.GetServices<IEpisodeProvider>(),
                sp.GetRequiredService<ILogger<AniDbTvdbMappingProvider>>());
        });

        // Artwork providers
        services.AddSingleton<IArtworkProvider, TmdbArtworkProvider>();

        // Subtitle providers
        services.AddSingleton<ISubtitleProvider, OpenSubtitlesProvider>();

        // LLM providers for AI-assisted renaming
        services.AddSingleton<ILlmProvider>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = factory.CreateClient("OpenAI");
            httpClient.Timeout = TimeSpan.FromSeconds(llmConf.TimeoutSeconds);
            return new OpenAiProvider(httpClient, llmConf, sp.GetRequiredService<ILogger<OpenAiProvider>>());
        });
        services.AddSingleton<ILlmProvider>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = factory.CreateClient("AzureOpenAI");
            httpClient.Timeout = TimeSpan.FromSeconds(llmConf.TimeoutSeconds);
            return new AzureOpenAiProvider(httpClient, llmConf, sp.GetRequiredService<ILogger<AzureOpenAiProvider>>());
        });
        services.AddSingleton<ILlmProvider>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = factory.CreateClient("Ollama");
            httpClient.Timeout = TimeSpan.FromSeconds(llmConf.TimeoutSeconds);
            return new OllamaProvider(httpClient, llmConf, sp.GetRequiredService<ILogger<OllamaProvider>>());
        });

        // File clone services (Windows-only, suppressed for cross-platform TFM)
#pragma warning disable CA1416
        services.AddSingleton<ReFsCloneHandler>();
        services.AddSingleton<HardLinkHandler>();
        services.AddSingleton<FileCloneService>();
        services.AddSingleton<IHardLinkHandler>(sp => sp.GetRequiredService<HardLinkHandler>());
        services.AddSingleton<IFileCloneService>(sp => sp.GetRequiredService<FileCloneService>());
#pragma warning restore CA1416

        // Music providers
        services.AddSingleton<IMusicProvider>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = factory.CreateClient("MusicBrainz");
            return new MusicBrainzProvider(httpClient, sp.GetRequiredService<ILogger<MusicBrainzProvider>>());
        });
        services.AddSingleton<IMusicProvider>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = factory.CreateClient("AcoustID");
            return new AcoustIdProvider(
                httpClient,
                settings.ApiKeys,
                sp.GetRequiredService<ILogger<AcoustIdProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>());
        });

        // Post-process actions
        services.AddSingleton<IPostProcessAction>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            return new PlexRefreshAction(
                factory.CreateClient("Plex"),
                sp.GetRequiredService<PlexSettings>(),
                sp.GetRequiredService<ILogger<PlexRefreshAction>>());
        });
        services.AddSingleton<IPostProcessAction>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            return new JellyfinRefreshAction(
                factory.CreateClient("Jellyfin"),
                sp.GetRequiredService<JellyfinSettings>(),
                sp.GetRequiredService<ILogger<JellyfinRefreshAction>>());
        });
        services.AddSingleton<IPostProcessAction, ThumbnailGenerateAction>();

        // Network path detection (Windows P/Invoke)
#pragma warning disable CA1416
        services.AddSingleton<INetworkPathDetector, NetworkPathDetector>();
#pragma warning restore CA1416

        // Platform detection
        services.AddSingleton<IPlatformService, PlatformService>();

        return services;
    }

    /// <summary>
    /// Registers OpenTelemetry and Serilog observability services.
    /// Call this in addition to <see cref="AddMediaMatchInfrastructure"/>
    /// for full telemetry support.
    /// </summary>
    /// <param name="services">The service collection to register services into.</param>
    /// <param name="enableConsole">Whether to enable the console logging sink.</param>
    /// <param name="debugMode">Whether to enable debug-level logging.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddMediaMatchTelemetry(
        this IServiceCollection services,
        bool enableConsole = true,
        bool debugMode = false)
    {
        // Initialize Serilog as the global logger
        SerilogConfig.Initialize(enableConsole, debugMode);

        return services;
    }
}