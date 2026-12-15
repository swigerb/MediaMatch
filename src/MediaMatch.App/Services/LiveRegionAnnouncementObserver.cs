using System.ComponentModel;

namespace MediaMatch.App.Services;

internal sealed class LiveRegionAnnouncementObserver : IDisposable
{
    private readonly INotifyPropertyChanged _source;
    private readonly string _propertyName;
    private readonly Func<string?> _getText;
    private readonly Action<string> _announce;
    private readonly LiveRegionAnnouncementPolicy _policy = new();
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
        if (e.PropertyName != _propertyName ||
            !_policy.TryGetAnnouncement(_getText(), out var announcement))
        {
            return;
        }

        _announce(announcement);
    }
}

