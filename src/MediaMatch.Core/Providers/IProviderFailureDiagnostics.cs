using System.Net;
using MediaMatch.Core.Models;

namespace MediaMatch.Core.Providers;

public sealed record ProviderFailure(
    string ProviderName,
    ProviderFailureKind Kind,
    HttpStatusCode? HttpStatusCode = null,
    string? ConfigurationKey = null)
{
    public string Message => Kind switch
    {
        ProviderFailureKind.Authentication when HttpStatusCode is { } code && ConfigurationKey is not null =>
            $"{ProviderName} rejected the configured API key (HTTP {(int)code}). Update {ConfigurationKey}.",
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
    NotConfigured,
    Unavailable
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

    void RecordUnavailable(
        string providerName,
        HttpStatusCode? statusCode = null);
}

public interface IProviderFailureScope : IDisposable
{
    IReadOnlyList<ProviderFailure> Failures { get; }
}
