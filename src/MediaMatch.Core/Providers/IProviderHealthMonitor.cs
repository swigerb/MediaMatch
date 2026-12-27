using System.Net;

namespace MediaMatch.Core.Providers;

/// <summary>The outcome of a provider's most recent finished request.</summary>
/// <param name="IsFailed">Whether that request failed.</param>
/// <param name="TimedOut">Whether the provider did not answer in time.</param>
/// <param name="StatusCode">The HTTP status of the failure, when the provider answered.</param>
public sealed record ProviderHealth(bool IsFailed, bool TimedOut = false, HttpStatusCode? StatusCode = null)
{
    /// <summary>Gets the state of a provider that has not failed since the app started.</summary>
    public static ProviderHealth Healthy { get; } = new(false);
}

/// <summary>Remembers whether each provider's last request worked, so the app can show real failures.</summary>
public interface IProviderHealthMonitor
{
    /// <summary>Occurs when a provider starts failing, fails differently or recovers. May run on any thread.</summary>
    event Action<string>? Changed;

    /// <summary>Gets the last known state of one provider.</summary>
    ProviderHealth Get(string providerId);

    /// <summary>Records the outcome of one finished request.</summary>
    void Record(string providerId, ProviderHealth health);
}
