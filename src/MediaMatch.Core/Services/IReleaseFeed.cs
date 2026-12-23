namespace MediaMatch.Core.Services;

/// <summary>A published release returned by an <see cref="IReleaseFeed"/>.</summary>
/// <param name="Version">The normalized release version without a leading <c>v</c>.</param>
/// <param name="TagName">The release tag as published.</param>
/// <param name="Url">The human-readable release page.</param>
/// <param name="PublishedAt">When the release was published, if known.</param>
public sealed record PublishedRelease(
    string Version,
    string TagName,
    string? Url,
    DateTimeOffset? PublishedAt);

/// <summary>
/// Reads the latest published release. Hosts compare <see cref="PublishedRelease.Version"/> with
/// their own version through <see cref="ReleaseVersion.Compare"/>; feeds never install anything.
/// </summary>
public interface IReleaseFeed
{
    /// <summary>Returns the latest stable release, or null when none is published.</summary>
    /// <exception cref="HttpRequestException">The feed could not be reached.</exception>
    Task<PublishedRelease?> GetLatestAsync(CancellationToken ct = default);
}
