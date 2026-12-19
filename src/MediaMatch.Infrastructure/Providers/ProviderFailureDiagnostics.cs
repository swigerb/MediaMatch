using System.Net;
using MediaMatch.Core.Providers;

namespace MediaMatch.Infrastructure.Providers;

public sealed class ProviderFailureDiagnostics : IProviderFailureDiagnostics
{
    private readonly AsyncLocal<FailureContext?> _current = new();

    public IReadOnlyList<ProviderFailure> CurrentFailures =>
        _current.Value?.Snapshot() ?? [];

    public IProviderFailureScope BeginScope()
    {
        var previous = _current.Value;
        var current = new FailureContext();
        _current.Value = current;
        return new Scope(this, previous, current);
    }

    public void Record(ProviderFailure failure) => _current.Value?.Add(failure);

    public void RecordAuthenticationFailure(
        string providerName,
        HttpStatusCode statusCode,
        string configurationKey)
    {
        Record(new ProviderFailure(
            providerName,
            ProviderFailureKind.Authentication,
            statusCode,
            configurationKey));
    }

    public void RecordRequestFailure(
        string providerName,
        HttpStatusCode? statusCode = null)
    {
        var kind = statusCode switch
        {
            HttpStatusCode.TooManyRequests => ProviderFailureKind.Throttled,
            >= HttpStatusCode.InternalServerError => ProviderFailureKind.ServerError,
            _ => ProviderFailureKind.RequestError
        };
        Record(new ProviderFailure(providerName, kind, statusCode));
    }

    private sealed class FailureContext
    {
        private readonly List<ProviderFailure> _failures = [];
        private readonly Lock _gate = new();

        public void Add(ProviderFailure failure)
        {
            lock (_gate)
            {
                if (!_failures.Contains(failure))
                    _failures.Add(failure);
            }
        }

        public IReadOnlyList<ProviderFailure> Snapshot()
        {
            lock (_gate)
                return _failures.ToArray();
        }
    }

    private sealed class Scope(
        ProviderFailureDiagnostics owner,
        FailureContext? previous,
        FailureContext current) : IProviderFailureScope
    {
        public IReadOnlyList<ProviderFailure> Failures => current.Snapshot();

        public void Dispose()
        {
            if (ReferenceEquals(owner._current.Value, current))
                owner._current.Value = previous;
        }
    }
}
