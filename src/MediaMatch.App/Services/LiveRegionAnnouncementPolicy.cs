namespace MediaMatch.App.Services;

internal sealed class LiveRegionAnnouncementPolicy
{
    private string? _lastText;

    public bool TryGetAnnouncement(string? text, out string announcement)
    {
        announcement = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            _lastText = null;
            return false;
        }

        if (string.Equals(_lastText, text, StringComparison.Ordinal))
        {
            return false;
        }

        _lastText = text;
        announcement = text;
        return true;
    }
}

