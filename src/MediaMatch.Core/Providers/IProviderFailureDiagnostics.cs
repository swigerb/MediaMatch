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
    QuotaExceeded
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
}

public interface IProviderFailureScope : IDisposable
{
    IReadOnlyList<ProviderFailure> Failures { get; }
}
