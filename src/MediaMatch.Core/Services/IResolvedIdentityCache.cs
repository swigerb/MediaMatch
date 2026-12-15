using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;

namespace MediaMatch.Core.Services;

/// <summary>Stable identity key for resolved metadata candidates.</summary>
public sealed record ResolvedIdentityCacheKey(
    MediaKinds Kind,
    string NormalizedTitle,
    int? Year,
    int? Season,
    int? Episode,
    int? AbsoluteEpisode,
    string? ProviderPin);

/// <summary>Caches fully resolved provider identities, independent of cache storage.</summary>
public interface IResolvedIdentityCache
{
    Task<IReadOnlyList<MediaCandidate>?> GetAsync(
        ResolvedIdentityCacheKey key,
        CancellationToken ct = default);

    Task SetAsync(
        ResolvedIdentityCacheKey key,
        IReadOnlyList<MediaCandidate> candidates,
        CancellationToken ct = default);
}
