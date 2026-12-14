using System.Net;

namespace MediaMatch.Core.Providers;

public sealed record ProviderFailure(
    string ProviderName,
    ProviderFailureKind Kind,
    HttpStatusCode HttpStatusCode,
    string ConfigurationKey)
{
    public string Message =>
        $"{ProviderName} rejected the configured API key (HTTP {(int)HttpStatusCode}). " +
        $"Update {ConfigurationKey}.";
}

public enum ProviderFailureKind
{
    Authentication
}

public interface IProviderFailureDiagnostics
{
    IProviderFailureScope BeginScope();

    IReadOnlyList<ProviderFailure> CurrentFailures { get; }

    void RecordAuthenticationFailure(
        string providerName,
        HttpStatusCode statusCode,
        string configurationKey);
}

public interface IProviderFailureScope : IDisposable
{
    IReadOnlyList<ProviderFailure> Failures { get; }
}
