using System.ComponentModel;

namespace MediaMatch.App.Services;

internal sealed class LiveRegionAnnouncementObserver : IDisposable
{
    private readonly INotifyPropertyChanged _source;
    private readonly string _propertyName;
    private readonly Func<string?> _getText;
    private readonly Action<string> _announce;
    private string _lastText = string.Empty;
    private bool _isAttached;

    public LiveRegionAnnouncementObserver(
        INotifyPropertyChanged source,
        string propertyName,
        Func<string?> getText,
        Action<string> announce)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        ArgumentNullException.ThrowIfNull(getText);
        ArgumentNullException.ThrowIfNull(announce);

        _source = source;
        _propertyName = propertyName;
        _getText = getText;
        _announce = announce;
    }

    public void Attach()
    {
        if (_isAttached)
            return;

        // The text already on screen is the baseline: re-raising it would announce no change.
        _lastText = _getText() ?? string.Empty;
        _source.PropertyChanged += Source_PropertyChanged;
        _isAttached = true;
    }

    public void Detach()
    {
        if (!_isAttached)
            return;

        _source.PropertyChanged -= Source_PropertyChanged;
        _isAttached = false;
    }

    public void Dispose() => Detach();

    private void Source_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != _propertyName)
            return;

        var text = _getText() ?? string.Empty;
        if (string.Equals(text, _lastText, StringComparison.Ordinal))
            return;

        _lastText = text;
        _announce(text);
    }
}

