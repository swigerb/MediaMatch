namespace MediaMatch.App.Services;

/// <summary>Holds a History result until its initially collapsed header has a usable live region.</summary>
internal sealed class HistoryResultAnnouncement
{
    private string? _pending;
    private int _revision;

    public void Update(string text)
    {
        _revision++;
        _pending = text;
    }

    public bool TryQueue<TPeer>(
        bool isLaidOut,
        string? displayedText,
        Func<TPeer?> getPeer,
        Action<string, Func<TPeer?>> queue) where TPeer : class
    {
        if (_pending is not { } text)
            return false;

        // An empty transition resets deduplication even while the header is hidden.
        TPeer? peer = null;
        if (text.Length > 0)
        {
            if (!isLaidOut || displayedText != text)
                return false;

            peer = getPeer();
            if (peer is null)
                return false;
        }

        // An identical summary for a later session is still a different presentation.
        var revision = _revision;
        _pending = null;
        queue(text, () => revision == _revision ? peer : null);
        return true;
    }
}
