namespace MediaMatch.App.Services;

internal sealed class HomeStatusAnnouncementPolicy
{
    private object? _provider;
    private bool _wasBusy;
    private bool _awaitingStartMessage;
    private string _lastText = string.Empty;

    public bool TryGetAnnouncement(
        object provider,
        bool isBusy,
        string? text,
        out string announcement)
        => TryGetAnnouncement(
            provider,
            isBusy,
            isLoading: false,
            text,
            out announcement);

    public bool TryGetAnnouncement(
        object provider,
        bool isBusy,
        bool isLoading,
        string? text,
        out string announcement)
    {
        ArgumentNullException.ThrowIfNull(provider);
        announcement = string.Empty;
        var currentText = text ?? string.Empty;

        if (!ReferenceEquals(_provider, provider))
        {
            _provider = provider;
            _wasBusy = isBusy;
            _awaitingStartMessage = false;
            _lastText = currentText;
            return false;
        }

        if (isBusy)
        {
            if (isLoading)
            {
                _wasBusy = true;
                _awaitingStartMessage = false;
                _lastText = currentText;
                return false;
            }

            if (!_wasBusy)
            {
                _wasBusy = true;
                _awaitingStartMessage = true;
                if (TextChanged(currentText) &&
                    TrySetAnnouncement(currentText, out announcement))
                {
                    _awaitingStartMessage = false;
                    _lastText = currentText;
                    return true;
                }
            }
            else if (_awaitingStartMessage && TextChanged(currentText))
            {
                _awaitingStartMessage = false;
                if (TrySetAnnouncement(currentText, out announcement))
                {
                    _lastText = currentText;
                    return true;
                }
            }

            _lastText = currentText;
            return false;
        }

        var completed = _wasBusy;
        var changed = TextChanged(currentText);
        _wasBusy = false;
        _awaitingStartMessage = false;
        _lastText = currentText;
        if (!completed &&
            (!changed || !IsInventoryStatus(currentText)))
            return false;

        return TrySetAnnouncement(currentText, out announcement);
    }

    private bool TextChanged(string text) =>
        !string.Equals(_lastText, text, StringComparison.Ordinal);

    private static bool IsInventoryStatus(string text)
    {
        if (string.Equals(
                text,
                "No files loaded. Add files to begin.",
                StringComparison.Ordinal))
        {
            return true;
        }

        const string suffix = " file(s) loaded";
        return text.EndsWith(suffix, StringComparison.Ordinal) &&
            int.TryParse(
                text.AsSpan(0, text.Length - suffix.Length),
                out _);
    }

    private static bool TrySetAnnouncement(string text, out string announcement)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            announcement = string.Empty;
            return false;
        }

        announcement = text;
        return true;
    }
}
