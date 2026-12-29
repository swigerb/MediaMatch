using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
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
    /// <param name="persistentCacheDirectory">
    /// Explicit profile-specific metadata cache root; omitted values register a memory-only store.
    /// </param>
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

        // Register isolated named clients and singleton provider limiter chains.
        services.AddProviderHttpClients(apiConfig);

        // Register memory cache
        services.AddMemoryCache();

        // Logging (Microsoft.Extensions.Logging abstractions)
        services.AddLogging();

        // HTTP infrastructure
        services.AddSingleton<IProviderFailureDiagnostics, ProviderFailureDiagnostics>();
        services.AddSingleton<IProviderHealthMonitor, ProviderHealthMonitor>();
        services.AddSingleton<IProviderKeyValidator, ProviderKeyValidator>();
        services.AddSingleton(ProviderHttpClients.CreateDefaultFactoryClient);

        // Metadata cache
        services.AddSingleton<IMetadataCacheStore>(sp =>
            string.IsNullOrWhiteSpace(persistentCacheDirectory)
                ? new MemoryMetadataCacheStore()
                : new FileMetadataCacheStore(
                    persistentCacheDirectory,
                    sp.GetRequiredService<ILogger<FileMetadataCacheStore>>(),
                    sp.GetService<TimeProvider>()));
        services.AddSingleton<MetadataCache>(sp =>
            new MetadataCache(
                sp.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
                settings.CacheDurationMinutes,
                logger: sp.GetRequiredService<ILogger<MetadataCache>>(),
                timeProvider: sp.GetService<TimeProvider>(),
                store: sp.GetRequiredService<IMetadataCacheStore>()));
        services.AddSingleton<IProviderCacheStatistics, ProviderCacheStatisticsAdapter>();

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
        services.AddSingleton<IMovieProvider, TmdbMovieProvider>(sp =>
            new TmdbMovieProvider(
                ProviderHttpClients.CreateClient(sp, ProviderHttpClientNames.Tmdb),
                sp.GetRequiredService<MetadataCache>(),
                apiConfig,
                sp.GetRequiredService<ILogger<TmdbMovieProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>(),
                sp.GetRequiredService<IMetadataRequestContext>(),
                sp.GetService<IProviderFailureDiagnostics>()));
        services.AddSingleton(sp =>
            new OmdbMetadataProvider(
                ProviderHttpClients.CreateClient(sp, ProviderHttpClientNames.Omdb),
                sp.GetRequiredService<MetadataCache>(),
                apiConfig,
                sp.GetRequiredService<ILogger<OmdbMovieProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>(),
                sp.GetService<IProviderFailureDiagnostics>()));
        services.AddSingleton<IMovieProvider>(sp =>
            sp.GetRequiredService<OmdbMetadataProvider>());
        services.AddSingleton<IEpisodeProvider>(sp =>
            sp.GetRequiredService<OmdbMetadataProvider>());
        services.AddSingleton<IMovieProvider, WikidataMovieProvider>(sp =>
        {
            return new WikidataMovieProvider(
                ProviderHttpClients.CreateClient(
                    sp,
                    ProviderHttpClientNames.Wikidata),
                sp.GetRequiredService<MetadataCache>(),
                apiConfig,
                sp.GetRequiredService<ILogger<WikidataMovieProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>(),
                sp.GetRequiredService<IMetadataRequestContext>());
        });

        // Episode providers — local first, then online
        services.AddSingleton<IEpisodeProvider, TmdbEpisodeProvider>(sp =>
            new TmdbEpisodeProvider(
                ProviderHttpClients.CreateClient(sp, ProviderHttpClientNames.Tmdb),
                sp.GetRequiredService<MetadataCache>(),
                apiConfig,
                sp.GetRequiredService<ILogger<TmdbEpisodeProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>(),
                sp.GetRequiredService<IMetadataRequestContext>(),
                sp.GetService<IProviderFailureDiagnostics>()));
        services.AddSingleton<IEpisodeProvider, TvdbEpisodeProvider>(sp =>
            new TvdbEpisodeProvider(
                ProviderHttpClients.CreateClient(sp, ProviderHttpClientNames.Tvdb),
                sp.GetRequiredService<MetadataCache>(),
                apiConfig,
                sp.GetRequiredService<ILogger<TvdbEpisodeProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>(),
                sp.GetRequiredService<IMetadataRequestContext>(),
                sp.GetService<IProviderFailureDiagnostics>()));
        // AniDB provider retains XML-specific pacing in addition to transport retries.
        services.AddSingleton<IEpisodeProvider, AniDbProvider>(sp =>
        {
            var timeProvider = sp.GetService<TimeProvider>();
            var httpClient = new MediaMatchHttpClient(
                sp.GetRequiredService<IHttpClientFactory>()
                    .CreateClient(ProviderHttpClientNames.AniDb),
                sp.GetRequiredService<ILogger<MediaMatchHttpClient>>(),
                0,
                timeProvider,
                ProviderHttpClients.GetTotalTimeout(
                    ProviderHttpClientNames.AniDb,
                    TimeSpan.FromSeconds(aniDbConf.TimeoutSeconds)),
                TimeSpan.FromSeconds(Math.Min(30, aniDbConf.TimeoutSeconds)),
                useInternalTransportPolicies: false,
                failureDiagnostics: sp.GetService<IProviderFailureDiagnostics>(),
                providerName: ProviderHttpClientNames.AniDb,
                outages: sp.GetRequiredService<ProviderOutageTracker>());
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
            return new TvMazeEpisodeProvider(
                ProviderHttpClients.CreateClient(
                    sp,
                    ProviderHttpClientNames.TvMaze),
                sp.GetRequiredService<MetadataCache>(),
                apiConfig,
                sp.GetRequiredService<ILogger<TvMazeEpisodeProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>());
        });
        services.AddSingleton<JikanMetadataProvider>(sp =>
            new JikanMetadataProvider(
                ProviderHttpClients.CreateClient(
                    sp,
                    ProviderHttpClientNames.Jikan),
                sp.GetRequiredService<MetadataCache>(),
                apiConfig,
                settings,
                sp.GetRequiredService<ILogger<JikanMetadataProvider>>()));
        services.AddSingleton<IEpisodeProvider>(sp =>
            sp.GetRequiredService<JikanMetadataProvider>());
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            sp.GetRequiredService<JikanMetadataProvider>());
        services.AddSingleton<AniListMetadataProvider>(sp =>
            new AniListMetadataProvider(
                ProviderHttpClients.CreateClient(
                    sp,
                    ProviderHttpClientNames.AniList),
                sp.GetRequiredService<MetadataCache>(),
                apiConfig,
                settings,
                sp.GetRequiredService<JikanMetadataProvider>(),
                sp.GetRequiredService<ILogger<AniListMetadataProvider>>()));
        services.AddSingleton<IEpisodeProvider>(sp =>
            sp.GetRequiredService<AniListMetadataProvider>());
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            sp.GetRequiredService<AniListMetadataProvider>());
        services.AddSingleton<IAniDbProvider>(sp =>
            sp.GetServices<IEpisodeProvider>().OfType<AniDbProvider>().First());

        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "nfo",
                "NFO",
                sp.GetRequiredService<NfoMetadataProvider>(),
                sp.GetRequiredService<NfoMetadataProvider>(),
                ProviderAuthMode.LocalIndex,
                "Local metadata read from NFO sidecar files.",
                "https://github.com/swigerb/MediaMatch"));
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "xml",
                "XML",
                sp.GetRequiredService<XmlMetadataProvider>(),
                sp.GetRequiredService<XmlMetadataProvider>(),
                ProviderAuthMode.LocalIndex,
                "Local metadata read from XML sidecar files.",
                "https://github.com/swigerb/MediaMatch"));
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "tmdb",
                "TMDB",
                sp.GetServices<IMovieProvider>().OfType<TmdbMovieProvider>().First(),
                sp.GetServices<IEpisodeProvider>().OfType<TmdbEpisodeProvider>().First(),
                ProviderAuthMode.ApiKey,
                "This product uses the TMDB API but is not endorsed or certified by TMDB.",
                "https://www.themoviedb.org/",
                ExternalIdType.Tmdb,
                ExternalIdType.Tmdb));
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            new LegacyMediaMetadataProviderAdapter(
                "tvdb",
                "TheTVDB",
                null,
                sp.GetServices<IEpisodeProvider>().OfType<TvdbEpisodeProvider>().First(),
                ProviderAuthMode.SubscriberPin,
                "Optional BYOK provider: TheTVDB. Metadata provided by TheTVDB.",
                "https://thetvdb.com/",
                episodeNativeIdType: ExternalIdType.Tvdb));
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            sp.GetRequiredService<OmdbMetadataProvider>());
        services.AddSingleton<IMediaMetadataProvider>(sp =>
            sp.GetServices<IMovieProvider>()
                .OfType<WikidataMovieProvider>()
                .First());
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
                "TVmaze",
                null,
                sp.GetServices<IEpisodeProvider>().OfType<TvMazeEpisodeProvider>().First(),
                ProviderAuthMode.Keyless,
                "TV data provided by TVmaze, licensed under CC BY-SA 4.0.",
                "https://www.tvmaze.com/api",
                episodeNativeIdType: ExternalIdType.TvMaze));

        // AniDB-TVDb mapping provider for fallback lookups
        services.AddSingleton<AniDbTvdbMappingProvider>(sp =>
        {
            var timeProvider = sp.GetService<TimeProvider>();
            var httpClient = new MediaMatchHttpClient(
                sp.GetRequiredService<IHttpClientFactory>()
                    .CreateClient(ProviderHttpClientNames.AniDb),
                sp.GetRequiredService<ILogger<MediaMatchHttpClient>>(),
                0,
                timeProvider,
                ProviderHttpClients.GetTotalTimeout(
                    ProviderHttpClientNames.AniDb,
                    TimeSpan.FromSeconds(aniDbConf.TimeoutSeconds)),
                TimeSpan.FromSeconds(Math.Min(30, aniDbConf.TimeoutSeconds)),
                useInternalTransportPolicies: false,
                failureDiagnostics: sp.GetService<IProviderFailureDiagnostics>(),
                providerName: ProviderHttpClientNames.AniDb,
                outages: sp.GetRequiredService<ProviderOutageTracker>());
            return new AniDbTvdbMappingProvider(
                httpClient,
                sp.GetRequiredService<MetadataCache>(),
                aniDbConf,
                sp.GetServices<IEpisodeProvider>(),
                sp.GetRequiredService<ILogger<AniDbTvdbMappingProvider>>());
        });

        // Artwork providers
        services.AddSingleton<IArtworkProvider, TmdbArtworkProvider>(sp =>
            new TmdbArtworkProvider(
                ProviderHttpClients.CreateClient(sp, ProviderHttpClientNames.Tmdb),
                sp.GetRequiredService<MetadataCache>(),
                apiConfig,
                sp.GetRequiredService<ILogger<TmdbArtworkProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>()));

        // Subtitle providers
        services.AddSingleton<ISubtitleProvider, OpenSubtitlesProvider>(sp =>
            new OpenSubtitlesProvider(
                ProviderHttpClients.CreateClient(sp, ProviderHttpClientNames.OpenSubtitles),
                apiConfig,
                settings.ApiKeys,
                sp.GetRequiredService<ILogger<OpenSubtitlesProvider>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>(),
                sp.GetService<IProviderFailureDiagnostics>()));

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
        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<FileIdentityProvider>();
            services.AddSingleton<IFileIdentityProvider>(
                sp => sp.GetRequiredService<FileIdentityProvider>());
        }
        services.AddSingleton<IHardLinkHandler>(sp => sp.GetRequiredService<HardLinkHandler>());
        services.AddSingleton<IFileCloneService>(sp => sp.GetRequiredService<FileCloneService>());
#pragma warning restore CA1416

        // Music providers
        services.AddSingleton(sp => new MusicBrainzProvider(
            ProviderHttpClients.CreateClient(sp, ProviderHttpClientNames.MusicBrainz),
            sp.GetRequiredService<MetadataCache>(),
            sp.GetRequiredService<ILogger<MusicBrainzProvider>>()));
        services.AddSingleton<IMusicProvider>(sp => sp.GetRequiredService<MusicBrainzProvider>());
        services.AddSingleton(sp => new AcoustIdProvider(
            ProviderHttpClients.CreateClient(sp, ProviderHttpClientNames.AcoustId),
            sp.GetRequiredService<MetadataCache>(),
            settings.ApiKeys,
            sp.GetRequiredService<ILogger<AcoustIdProvider>>(),
            sp.GetRequiredService<ILiveProviderConfiguration>()));
        services.AddSingleton<IMusicProvider>(sp => sp.GetRequiredService<AcoustIdProvider>());
        services.AddSingleton<IMusicIdentifier, MusicIdentifier>();

        // Post-process actions
        services.AddSingleton<IPostProcessAction>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            return new PlexRefreshAction(
                factory.CreateClient("Plex"),
                sp.GetRequiredService<PlexSettings>(),
                sp.GetRequiredService<ILogger<PlexRefreshAction>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>());
        });
        services.AddSingleton<IPostProcessAction>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            return new JellyfinRefreshAction(
                factory.CreateClient("Jellyfin"),
                sp.GetRequiredService<JellyfinSettings>(),
                sp.GetRequiredService<ILogger<JellyfinRefreshAction>>(),
                sp.GetRequiredService<ILiveProviderConfiguration>());
        });
        services.AddSingleton<IAddedFileWriter, AddedFileWriter>();
        services.AddSingleton<IPostProcessAction, ThumbnailGenerateAction>();
        services.AddSingleton<IPostProcessAction>(sp =>
            new NfoSaveAction(
                sp.GetRequiredService<IArtworkProvider>(),
                sp.GetServices<IMovieProvider>().OfType<TmdbMovieProvider>().First(),
                sp.GetServices<IEpisodeProvider>().OfType<TmdbEpisodeProvider>().First(),
                sp.GetRequiredService<IAddedFileWriter>(),
                sp.GetRequiredService<ILogger<NfoSaveAction>>()));
        foreach (var type in new[] { ArtworkType.Poster, ArtworkType.Fanart })
        {
            services.AddSingleton<IPostProcessAction>(sp =>
                new ArtworkSaveAction(
                    type,
                    sp.GetRequiredService<IArtworkProvider>(),
                    ProviderHttpClients.CreateClient(sp, ProviderHttpClientNames.Tmdb),
                    sp.GetRequiredService<IAddedFileWriter>(),
                    sp.GetRequiredService<ILogger<ArtworkSaveAction>>()));
        }
        services.AddSingleton<IMediaServerConnectionTester, MediaServerConnectionTester>();

        // Network path detection (Windows P/Invoke)
#pragma warning disable CA1416
        services.AddSingleton<INetworkPathDetector, NetworkPathDetector>();
#pragma warning restore CA1416

        // Platform detection
        services.AddSingleton<IPlatformService, PlatformService>();

        // Helper tools (ffprobe, ffmpeg and scripts)
        services.AddSingleton<IHelperToolLocator>(_ => new HelperToolLocator(settings.HelperTools));
        services.AddSingleton<IHelperToolRunner, HelperToolRunner>();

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