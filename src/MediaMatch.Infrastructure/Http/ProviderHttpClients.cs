using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;
using Polly.Timeout;

namespace MediaMatch.Infrastructure.Http;

/// <summary>Configures named provider HTTP clients and resilience pipelines.</summary>
public static class ProviderHttpClients
{
    internal const string QueueOverflowHeader = "X-MediaMatch-RateLimit-Queue-Overflow";

    /// <summary>Registers named provider clients with isolated rate limits and retries.</summary>
    public static IServiceCollection AddProviderHttpClients(
        this IServiceCollection services,
        ApiConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        // Covers every factory client that lets HttpClient buffer the reply. Streamed downloads set their own limit.
        services.ConfigureHttpClientDefaults(builder => builder.ConfigureHttpClient(
            client => client.MaxResponseContentBufferSize = HttpResponseLimits.Metadata));
        services.AddSingleton<ProviderRateLimiterRegistry>();
        services.TryAddSingleton(sp => new ProviderOutageTracker(
            sp.GetService<TimeProvider>(),
            sp.GetService<ILogger<ProviderOutageTracker>>()));
        services.AddSingleton<IProviderHttpClientFactory, DefaultProviderHttpClientFactory>();

        foreach (var provider in new[]
        {
            ProviderHttpClientNames.TvMaze,
            ProviderHttpClientNames.Wikidata,
            ProviderHttpClientNames.AniList,
            ProviderHttpClientNames.Jikan,
            ProviderHttpClientNames.Tmdb,
            ProviderHttpClientNames.Omdb,
            ProviderHttpClientNames.Tvdb,
            ProviderHttpClientNames.OpenSubtitles,
            ProviderHttpClientNames.AniDb,
            ProviderHttpClientNames.ImdbDatasets,
            ProviderHttpClientNames.AcoustId,
            ProviderHttpClientNames.MusicBrainz
        })
        {
            var clientBuilder = services.AddHttpClient(
                provider,
                client =>
                {
                    client.Timeout = Timeout.InfiniteTimeSpan;
                    client.DefaultRequestHeaders.UserAgent.ParseAdd(GetUserAgent());
                    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
                });
            clientBuilder.AddResilienceHandler(
                "provider-retry",
                (builder, context) =>
                {
                    var logger = context.ServiceProvider
                        .GetRequiredService<ILogger<ProviderRateLimiterRegistry>>();
                    var timeProvider = context.ServiceProvider.GetService<TimeProvider>() ??
                        TimeProvider.System;
                    var outages = context.ServiceProvider
                        .GetRequiredService<ProviderOutageTracker>();
                    builder.TimeProvider = timeProvider;
                    builder.AddTimeout(new HttpTimeoutStrategyOptions
                    {
                        Timeout = GetTotalTimeout(
                            provider,
                            TimeSpan.FromSeconds(configuration.TimeoutSeconds))
                    });
                    if (configuration.MaxRetries <= 0)
                        return;

                    builder.AddRetry(new HttpRetryStrategyOptions
                    {
                        MaxRetryAttempts = configuration.MaxRetries,
                        UseJitter = true,
                        ShouldRetryAfterHeader = true,
                        // A provider that stays silent twice won't answer the next attempts either.
                        ShouldHandle = args => ValueTask.FromResult(
                            !(args.Outcome.Exception is TimeoutRejectedException && args.AttemptNumber > 0) &&
                            !IsSkipped(
                                outages,
                                provider,
                                args.Context.GetRequestMessage(),
                                args.Outcome.Exception) &&
                            IsRetryable(
                                provider,
                                args.Context.GetRequestMessage()?.Method,
                                args.Outcome.Result,
                                args.Outcome.Exception)),
                        DelayGenerator = args =>
                            ValueTask.FromResult<TimeSpan?>(
                                GetRetryDelay(
                                    args.Outcome.Result,
                                    args.AttemptNumber,
                                    timeProvider,
                                    TimeSpan.FromSeconds(configuration.TimeoutSeconds))),
                        OnRetry = args =>
                        {
                            logger.LogWarning(
                                "Provider {Provider} retry {Attempt}/{Max} after {Delay}.",
                                provider,
                                args.AttemptNumber + 1,
                                configuration.MaxRetries,
                                args.RetryDelay);
                            return ValueTask.CompletedTask;
                        }
                    });
                });
            clientBuilder.AddHttpMessageHandler(sp =>
                new ProviderRateLimitingHandler(
                    provider,
                    sp.GetRequiredService<ProviderRateLimiterRegistry>(),
                    sp.GetService<TimeProvider>()));
            clientBuilder.AddHttpMessageHandler(sp =>
                new ProviderOutageHandler(
                    provider,
                    sp.GetRequiredService<ProviderOutageTracker>(),
                    sp.GetService<TimeProvider>() ?? TimeProvider.System));
            clientBuilder.AddResilienceHandler(
                "provider-attempt-timeout",
                (builder, context) =>
                {
                    builder.TimeProvider = context.ServiceProvider.GetService<TimeProvider>() ??
                        TimeProvider.System;
                    builder.AddTimeout(new HttpTimeoutStrategyOptions
                    {
                        Timeout = TimeSpan.FromSeconds(configuration.TimeoutSeconds)
                    });
                });
        }

        return services;
    }

    /// <summary>Creates a wrapper for a named client without internal retry or throttling.</summary>
    public static MediaMatchHttpClient CreateClient(
        IServiceProvider services,
        string provider,
        int maxRetries = 0) =>
        services.GetRequiredService<IProviderHttpClientFactory>()
            .Create(provider, maxRetries);

    /// <summary>Creates the default TMDB wrapper without resolving registered overrides.</summary>
    public static MediaMatchHttpClient CreateDefaultFactoryClient(
        IServiceProvider services) =>
        CreateFactoryClient(services, ProviderHttpClientNames.Tmdb);

    private static MediaMatchHttpClient CreateFactoryClient(
        IServiceProvider services,
        string provider,
        int maxRetries = 0)
    {
        var configuration = services.GetRequiredService<ApiConfiguration>();
        return new MediaMatchHttpClient(
            services.GetRequiredService<IHttpClientFactory>().CreateClient(provider),
            services.GetRequiredService<ILogger<MediaMatchHttpClient>>(),
            maxRetries,
            services.GetService<TimeProvider>(),
            GetTotalTimeout(
                provider,
                TimeSpan.FromSeconds(configuration.TimeoutSeconds)),
            TimeSpan.FromSeconds(Math.Min(30, configuration.TimeoutSeconds)),
            useInternalTransportPolicies: false,
            failureDiagnostics: services.GetService<IProviderFailureDiagnostics>(),
            providerName: provider,
            healthMonitor: services.GetService<IProviderHealthMonitor>(),
            outages: services.GetService<ProviderOutageTracker>());
    }

    /// <summary>Returns the versioned User-Agent used for provider requests.</summary>
    public static string GetUserAgent()
    {
        var version = typeof(MediaMatchHttpClient).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "0.0.0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
            version = version[..plus];
        return $"MediaMatch/{version} (https://github.com/swigerb/MediaMatch; .NET 11)";
    }

    // Waiting to retry is pointless once the provider is paused, unless the request ignores pauses.
    private static bool IsSkipped(
        ProviderOutageTracker outages,
        string provider,
        HttpRequestMessage? request,
        Exception? exception) =>
        exception is ProviderPausedException ||
        request is not null &&
        request.Options.TryGetValue(ProviderOutageHandler.CallerToken, out _) &&
        outages.IsPaused(provider, request.RequestUri);

    internal static bool IsRetryable(
        string provider,
        HttpMethod? method,
        HttpResponseMessage? response,
        Exception? exception)
    {
        if (method is null ||
            (method != HttpMethod.Get &&
             method != HttpMethod.Head &&
             method != HttpMethod.Options &&
             method != HttpMethod.Delete &&
             method != HttpMethod.Put &&
             method != HttpMethod.Trace &&
             !(provider == ProviderHttpClientNames.AniList && method == HttpMethod.Post)))
        {
            return false;
        }

        if (response?.Headers.Contains(QueueOverflowHeader) == true ||
            HttpResponseLimits.IsExceeded(exception))
        {
            return false;
        }

        var statusCode = response is null ? 0 : (int)response.StatusCode;
        return statusCode is >= 500 and <= 599 ||
               response?.StatusCode is
                   HttpStatusCode.RequestTimeout or
                   HttpStatusCode.TooManyRequests ||
               exception is HttpRequestException or TimeoutException or
                   TaskCanceledException or TimeoutRejectedException;
    }

    internal static TimeSpan GetRetryDelay(
        HttpResponseMessage? response,
        int attempt,
        TimeProvider timeProvider,
        TimeSpan maximum)
    {
        if (response is not null)
        {
            var retryAfter = response.Headers.RetryAfter;
            var advertised = retryAfter?.Delta ??
                (retryAfter?.Date - timeProvider.GetUtcNow());
            if (advertised.HasValue)
                return Clamp(advertised.Value, maximum);

            var resetValues = response.Headers.TryGetValues("X-RateLimit-Reset", out var values)
                ? values
                : [];
            if (resetValues.FirstOrDefault() is { } reset &&
                double.TryParse(
                    reset,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var resetValue))
            {
                var nowSeconds = timeProvider.GetUtcNow().ToUnixTimeSeconds();
                var resetDelta = resetValue > nowSeconds
                    ? TimeSpan.FromSeconds(resetValue - nowSeconds)
                    : TimeSpan.FromSeconds(resetValue);
                return Clamp(resetDelta, maximum);
            }
        }

        var exponential = Math.Pow(2, Math.Min(attempt + 1, 20));
        var jitter = 0.5 + (Random.Shared.NextDouble() * 0.5);
        return Clamp(TimeSpan.FromSeconds(exponential * jitter), maximum);
    }

    private static TimeSpan Clamp(TimeSpan value, TimeSpan maximum)
    {
        if (value < TimeSpan.Zero)
            return TimeSpan.Zero;
        return value > maximum ? maximum : value;
    }

    internal static TimeSpan GetTotalTimeout(string provider, TimeSpan operationTimeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            operationTimeout,
            TimeSpan.Zero);
        var queueBudget = provider.ToLowerInvariant() switch
        {
            ProviderHttpClientNames.TvMaze => TimeSpan.FromSeconds(60),
            // Two requests run at once, so another file can first wait for a slow answer.
            ProviderHttpClientNames.Wikidata => TimeSpan.FromSeconds(60),
            ProviderHttpClientNames.AcoustId => TimeSpan.FromSeconds(30),
            ProviderHttpClientNames.Jikan or ProviderHttpClientNames.AniDb or ProviderHttpClientNames.MusicBrainz =>
                TimeSpan.FromMinutes(2),
            ProviderHttpClientNames.AniList => TimeSpan.FromMinutes(4),
            _ => TimeSpan.Zero
        };
        return operationTimeout + queueBudget;
    }

    private sealed class DefaultProviderHttpClientFactory(
        IServiceProvider services) : IProviderHttpClientFactory
    {
        public MediaMatchHttpClient Create(string provider, int maxRetries = 0) =>
            CreateFactoryClient(services, provider, maxRetries);
    }
}

/// <summary>Creates provider-specific wrappers with an explicit replacement seam for tests.</summary>
public interface IProviderHttpClientFactory
{
    /// <summary>Creates a wrapper for the specified named provider client.</summary>
    MediaMatchHttpClient Create(string provider, int maxRetries = 0);
}
