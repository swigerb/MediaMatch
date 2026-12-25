namespace MediaMatch.Core.Providers;

/// <summary>Downloads a subtitle provider reported as still available after a download.</summary>
/// <param name="Remaining">Downloads left in the provider's current quota window.</param>
/// <param name="ResetsAtUtc">When the provider said the quota renews, if it said.</param>
public sealed record SubtitleDownloadQuota(int Remaining, DateTimeOffset? ResetsAtUtc);

/// <summary>Exposes the download quota a subtitle provider reported on its last successful download.</summary>
public interface ISubtitleDownloadQuotaSource
{
    /// <summary>Gets the most recently reported quota, or null before the first download.</summary>
    SubtitleDownloadQuota? LastDownloadQuota { get; }
}
