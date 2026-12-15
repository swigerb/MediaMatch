using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using MediaMatch.Core.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;

namespace MediaMatch.Infrastructure.Http;

/// <summary>Configures named provider HTTP clients and resilience pipelines.</summary>
public static class ProviderHttpClients
{
    /// <summary>Registers named provider clients with isolated rate limits and retries.</summary>
    public static IServiceCollection AddProviderHttpClients(
        this IServiceCollection services,
        ApiConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton<ProviderRateLimiterRegistry>();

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
            ProviderHttpClientNames.ImdbDatasets
        })
        {
            var clientBuilder = services.AddHttpClient(
                provider,
                client =>
                {
                    client.Timeout = TimeSpan.FromSeconds(configuration.TimeoutSeconds);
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
                    builder.TimeProvider = timeProvider;
                    if (configuration.MaxRetries <= 0)
                        return;

                    builder.AddRetry(new HttpRetryStrategyOptions
                    {
                        MaxRetryAttempts = configuration.MaxRetries,
                        UseJitter = true,
                        ShouldRetryAfterHeader = true,
                        ShouldHandle = args => ValueTask.FromResult(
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
        }

        return services;
    }

    /// <summary>Creates a wrapper for a named client without internal retry or throttling.</summary>
    public static MediaMatchHttpClient CreateClient(
        IServiceProvider services,
        string provider,
        int maxRetries = 0)
    {
        var registered = services.GetServices<MediaMatchHttpClient>().ToArray();
        if (registered.Length > 1)
            return registered[^1];

        return CreateFactoryClient(services, provider, maxRetries);
    }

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
            TimeSpan.FromSeconds(configuration.TimeoutSeconds),
            TimeSpan.FromSeconds(Math.Min(30, configuration.TimeoutSeconds)),
            useInternalTransportPolicies: false);
    }

    internal static string GetUserAgent()
    {
        var version = typeof(MediaMatchHttpClient).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "0.0.0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
            version = version[..plus];
        return $"MediaMatch/{version} (https://github.com/swigerb/MediaMatch)";
    }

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

        var statusCode = response is null ? 0 : (int)response.StatusCode;
        return statusCode is >= 500 and <= 599 ||
               response?.StatusCode is
                   HttpStatusCode.RequestTimeout or
                   HttpStatusCode.TooManyRequests ||
               exception is HttpRequestException or TimeoutException or TaskCanceledException;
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
}
