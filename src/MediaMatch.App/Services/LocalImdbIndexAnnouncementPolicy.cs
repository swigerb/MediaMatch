using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Services;

internal enum LocalImdbIndexLiveRegion
{
    None,
    Status,
    Download,
    Index,
    Error
}

/// <summary>
/// Keeps the download and index live regions independent so a streamed update announces at most
/// one download milestone per 10% and one message per indexing stage, never alternating between them.
/// </summary>
internal sealed class LocalImdbIndexAnnouncementPolicy
{
    private const int AnnouncementIntervalPercent = 10;
    private string? _lastDownloadKey;
    private string? _lastIndexStage;
    private string? _lastErrorText;

    public LocalImdbIndexLiveRegion Decide(
        string? propertyName,
        double? downloadPercent,
        string downloadText,
        string indexStage,
        string errorText)
    {
        switch (propertyName)
        {
            case nameof(LocalImdbIndexViewModel.StatusText):
                return LocalImdbIndexLiveRegion.Status;
            case nameof(LocalImdbIndexViewModel.ErrorText):
                return DecideError(errorText);
            case nameof(LocalImdbIndexViewModel.DownloadText):
                return DecideDownload(downloadPercent, downloadText);
            case nameof(LocalImdbIndexViewModel.IndexText):
                return DecideIndex(indexStage);
            default:
                return LocalImdbIndexLiveRegion.None;
        }
    }

    private LocalImdbIndexLiveRegion DecideError(string errorText)
    {
        if (string.IsNullOrWhiteSpace(errorText))
        {
            _lastErrorText = null;
            return LocalImdbIndexLiveRegion.None;
        }

        if (string.Equals(errorText, _lastErrorText, StringComparison.Ordinal))
            return LocalImdbIndexLiveRegion.None;

        _lastErrorText = errorText;
        return LocalImdbIndexLiveRegion.Error;
    }

    private LocalImdbIndexLiveRegion DecideDownload(double? percent, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            _lastDownloadKey = null;
            return LocalImdbIndexLiveRegion.None;
        }

        // Without a known size only the first unsized update is announced.
        var key = percent.HasValue
            ? ((int)(Math.Clamp(percent.Value, 0, 100) / AnnouncementIntervalPercent)
                * AnnouncementIntervalPercent).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "unsized";
        if (string.Equals(key, _lastDownloadKey, StringComparison.Ordinal))
            return LocalImdbIndexLiveRegion.None;

        _lastDownloadKey = key;
        return LocalImdbIndexLiveRegion.Download;
    }

    private LocalImdbIndexLiveRegion DecideIndex(string stage)
    {
        // "Waiting" is visual only: the download region already speaks while bytes arrive.
        if (string.IsNullOrWhiteSpace(stage) || stage == "Waiting")
        {
            _lastIndexStage = string.IsNullOrWhiteSpace(stage) ? null : stage;
            return LocalImdbIndexLiveRegion.None;
        }

        if (string.Equals(stage, _lastIndexStage, StringComparison.Ordinal))
            return LocalImdbIndexLiveRegion.None;

        _lastIndexStage = stage;
        return LocalImdbIndexLiveRegion.Index;
    }
}
