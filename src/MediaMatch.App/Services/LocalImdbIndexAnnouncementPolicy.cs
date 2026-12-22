using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Services;

internal enum LocalImdbIndexLiveRegion
{
    None,
    Status,
    Progress,
    Error
}

internal sealed class LocalImdbIndexAnnouncementPolicy
{
    private const int AnnouncementIntervalPercent = 10;
    private string? _lastProgressKey;
    private string? _lastErrorText;

    public LocalImdbIndexLiveRegion Decide(
        string? propertyName,
        string progressPhase,
        double? progressPercent,
        string progressText,
        string errorText)
    {
        if (propertyName == nameof(LocalImdbIndexViewModel.StatusText))
            return LocalImdbIndexLiveRegion.Status;

        if (propertyName == nameof(LocalImdbIndexViewModel.ErrorText))
        {
            if (string.IsNullOrWhiteSpace(errorText))
            {
                _lastErrorText = null;
                return LocalImdbIndexLiveRegion.None;
            }

            if (string.Equals(
                    errorText,
                    _lastErrorText,
                    StringComparison.Ordinal))
            {
                return LocalImdbIndexLiveRegion.None;
            }

            _lastErrorText = errorText;
            return LocalImdbIndexLiveRegion.Error;
        }

        if (propertyName != nameof(LocalImdbIndexViewModel.ProgressText))
            return LocalImdbIndexLiveRegion.None;

        if (string.IsNullOrWhiteSpace(progressText))
        {
            _lastProgressKey = null;
            return LocalImdbIndexLiveRegion.None;
        }

        var key = progressPercent.HasValue
            ? GetNumericProgressKey(progressPhase, progressPercent.Value)
            : progressPhase;
        if (string.IsNullOrWhiteSpace(key))
            key = progressText;

        if (string.Equals(
                key,
                _lastProgressKey,
                StringComparison.Ordinal))
        {
            return LocalImdbIndexLiveRegion.None;
        }

        _lastProgressKey = key;
        return LocalImdbIndexLiveRegion.Progress;
    }

    private static string GetNumericProgressKey(string phase, double percent)
    {
        var boundedPercent = Math.Clamp(percent, 0, 100);
        var milestone = (int)(boundedPercent / AnnouncementIntervalPercent)
            * AnnouncementIntervalPercent;
        return $"{phase}:{milestone}";
    }
}
