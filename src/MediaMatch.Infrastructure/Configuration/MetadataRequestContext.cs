using MediaMatch.Core.Configuration;

namespace MediaMatch.Infrastructure.Configuration;

public sealed class MetadataRequestContext : IMetadataRequestContext
{
    private readonly AsyncLocal<string?> _language = new();

    public string? Language => _language.Value;

    public IDisposable BeginLanguage(string language)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        var previous = _language.Value;
        _language.Value = language;
        return new Scope(this, previous);
    }

    private sealed class Scope(
        MetadataRequestContext owner,
        string? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            owner._language.Value = previous;
            _disposed = true;
        }
    }
}
