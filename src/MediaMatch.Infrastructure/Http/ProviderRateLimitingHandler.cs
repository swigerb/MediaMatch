using System.Diagnostics;
using System.Threading.RateLimiting;
using MediaMatch.Core.Observability;

namespace MediaMatch.Infrastructure.Http;

/// <summary>Applies a provider's singleton rate-limiter chain before transport.</summary>
public sealed class ProviderRateLimitingHandler : DelegatingHandler
{
    private readonly string _providerId;
    private readonly IReadOnlyList<RateLimiter> _limiters;
    private readonly TimeProvider _timeProvider;

    /// <summary>Initializes a provider rate-limiting handler.</summary>
    public ProviderRateLimitingHandler(
        string providerId,
        ProviderRateLimiterRegistry registry,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(registry);
        _providerId = providerId;
        _limiters = registry.Get(providerId);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var leases = new List<RateLimitLease>(_limiters.Count);
        var started = _timeProvider.GetTimestamp();
        try
        {
            foreach (var limiter in _limiters)
            {
                var lease = await limiter
                    .AcquireAsync(1, cancellationToken)
                    .ConfigureAwait(false);
                if (!lease.IsAcquired)
                {
                    lease.Dispose();
                    var rejected = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests)
                    {
                        RequestMessage = request
                    };
                    rejected.Headers.TryAddWithoutValidation(
                        ProviderHttpClients.QueueOverflowHeader,
                        "true");
                    return rejected;
                }

                leases.Add(lease);
            }

            var wait = _timeProvider.GetElapsedTime(started);
            if (wait > TimeSpan.Zero)
            {
                using var activity = MediaMatchTelemetry.Source.StartActivity(
                    MediaMatchTelemetry.RateLimitWait);
                MediaMatchTelemetry.SetTag(activity, "provider.id", _providerId);
                MediaMatchTelemetry.SetTag(
                    activity,
                    "ratelimit.wait_ms",
                    wait.TotalMilliseconds);
            }

            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            MediaMatchTelemetry.SetTag(
                Activity.Current,
                "http.status_code",
                (int)response.StatusCode);
            return response;
        }
        finally
        {
            for (var index = leases.Count - 1; index >= 0; index--)
                leases[index].Dispose();
        }
    }
}
