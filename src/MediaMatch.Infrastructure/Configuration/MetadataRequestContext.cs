using MediaMatch.Core.Configuration;

namespace MediaMatch.Infrastructure.Configuration;

public sealed class MetadataRequestContext :
    IMetadataRequestContext,
    IInvocationSettingsContext
{
    private readonly AsyncLocal<string?> _language = new();
    private readonly AsyncLocal<AppSettings?> _settings = new();

    public string? Language => _language.Value;

    public AppSettings? Settings => _settings.Value;

    public IDisposable BeginLanguage(string language)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        var previous = _language.Value;
        _language.Value = language;
        return new LanguageScope(this, previous);
    }

    public IDisposable BeginSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var previous = _settings.Value;
        _settings.Value = settings;
        return new SettingsScope(this, previous);
    }

    private sealed class LanguageScope(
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

    private sealed class SettingsScope(
        MetadataRequestContext owner,
        AppSettings? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            owner._settings.Value = previous;
            _disposed = true;
        }
    }
}
