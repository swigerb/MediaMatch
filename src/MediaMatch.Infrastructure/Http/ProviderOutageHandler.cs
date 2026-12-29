using System.Net;
using Polly.Timeout;

namespace MediaMatch.Infrastructure.Http;

/// <summary>Reports every attempt to the <see cref="ProviderOutageTracker"/> and refuses paused providers.</summary>
internal sealed class ProviderOutageHandler(
    string providerId,
    ProviderOutageTracker tracker,
    TimeProvider timeProvider) : DelegatingHandler
{
    /// <summary>
    /// Marks a request that may be skipped during a pause and carries its caller's cancellation token.
    /// Requests without it, such as key tests, are always sent.
    /// </summary>
    internal static readonly HttpRequestOptionsKey<CancellationToken> CallerToken =
        new("MediaMatch.CallerToken");

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var canSkip = request.Options.TryGetValue(CallerToken, out var callerToken);
        using var attempt = tracker.Begin(providerId, request, ignorePause: !canSkip);
        var started = timeProvider.GetTimestamp();
        try
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            // Rate limits, rejected keys and unknown titles prove that the provider works.
            if ((int)response.StatusCode >= 500)
                attempt.Failed(hostAnswered: true);
            else if (response.StatusCode == HttpStatusCode.RequestTimeout)
                attempt.Failed(timedOut: true, hostAnswered: true);
            else
                attempt.Answered();
            return response;
        }
        catch (TimeoutRejectedException)
        {
            attempt.Failed(timedOut: true);
            throw;
        }
        catch (HttpRequestException ex) when (HttpResponseLimits.IsExceeded(ex))
        {
            // An answer that is too large still proves that the provider works.
            attempt.Answered();
            throw;
        }
        catch (HttpRequestException)
        {
            attempt.Failed();
            throw;
        }
        catch (OperationCanceledException) when (
            canSkip &&
            !callerToken.IsCancellationRequested &&
            timeProvider.GetElapsedTime(started) >= ProviderOutageTracker.MinimumOutage)
        {
            // The deadline of the whole operation can end before that of the attempt.
            attempt.Failed(timedOut: true);
            throw;
        }
    }
}
