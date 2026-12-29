using System.Net;
using MediaMatch.Core.Models;

namespace MediaMatch.Core.Providers;

public sealed record ProviderFailure(
    string ProviderName,
    ProviderFailureKind Kind,
    HttpStatusCode? HttpStatusCode = null,
    string? ConfigurationKey = null)
{
    public bool IsConfigurationOrAvailabilityFailure =>
        Kind is ProviderFailureKind.Authentication or
            ProviderFailureKind.NotConfigured or
            ProviderFailureKind.Unavailable;

    public string Message => Kind switch
    {
        ProviderFailureKind.Authentication when HttpStatusCode is { } code && ConfigurationKey is not null =>
            $"{ProviderName} rejected the configured API key (HTTP {(int)code}). Update {ConfigurationKey}.",
        ProviderFailureKind.Throttled =>
            $"{ProviderName} rate-limited the request (HTTP 429). Wait and try again.",
        ProviderFailureKind.QuotaExceeded =>
            $"{ProviderName} daily download limit reached. Try again after it resets.",
        ProviderFailureKind.ReplyTooLarge =>
            $"{ProviderName} sent more data than expected, so the reply was not used.",
        ProviderFailureKind.ServerError when HttpStatusCode is { } code =>
            $"{ProviderName} server request failed (HTTP {(int)code}). Try again later.",
        ProviderFailureKind.RequestError =>
            HttpStatusCode is { } code
                ? $"{ProviderName} request failed (HTTP {(int)code}). Check the request and try again."
                : $"{ProviderName} request could not be completed. Check the connection and try again.",
        ProviderFailureKind.NotConfigured => $"Provider '{ProviderName}' is not configured.",
        ProviderFailureKind.Unavailable => $"Provider '{ProviderName}' is unavailable.",
        _ => throw new InvalidOperationException("Incomplete provider failure.")
    };

    public static ProviderFailure? FromResolution(string providerId, MetadataResolutionStatus? status) =>
        status switch
        {
            MetadataResolutionStatus.NotConfigured => new(providerId, ProviderFailureKind.NotConfigured),
            MetadataResolutionStatus.ProviderUnavailable => new(providerId, ProviderFailureKind.Unavailable),
            _ => null
        };
}

public enum ProviderFailureKind
{
    Authentication,
    Throttled,
    ServerError,
    RequestError,
    NotConfigured,
    Unavailable,
    QuotaExceeded,
    ReplyTooLarge
}

public interface IProviderFailureDiagnostics
{
    IProviderFailureScope BeginScope();

    IProviderFailureScope BeginScope(bool captureUnavailable);

    IReadOnlyList<ProviderFailure> CurrentFailures { get; }

    void Record(ProviderFailure failure);

    void RecordAuthenticationFailure(
        string providerName,
        HttpStatusCode statusCode,
        string configurationKey);

    void RecordRequestFailure(
        string providerName,
        HttpStatusCode? statusCode = null);

    void RecordUnavailable(
        string providerName,
        HttpStatusCode? statusCode = null);

    /// <summary>Records a reply over the size limit when the current scope captures unavailable providers.</summary>
    void RecordReplyTooLarge(string providerName);

    /// <summary>Records that a provider was left out because it is not responding.</summary>
    void RecordSkipped(string providerName);
}

public interface IProviderFailureScope : IDisposable
{
    IReadOnlyList<ProviderFailure> Failures { get; }

    /// <summary>Gets the display names of the providers that were left out because they are not responding.</summary>
    IReadOnlyList<string> SkippedProviders { get; }
}

/// <summary>Explains skipped providers in command output.</summary>
public static class ProviderSkipNotice
{
    /// <summary>Gets one warning for each skipped provider.</summary>
    public static IReadOnlyList<string> GetWarnings(IProviderFailureScope? scope) =>
        scope?.SkippedProviders is { Count: > 0 } skipped
            ? skipped
                .Select(name => $"Skipped {name} because it is not responding. Try again in a few minutes to include it.")
                .ToArray()
            : [];
}
