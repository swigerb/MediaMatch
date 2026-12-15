using System.Globalization;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Caching;

/// <summary>Resolved-identity cache adapter backed by the shared metadata cache.</summary>
public sealed class ResolvedIdentityCache(MetadataCache cache) : IResolvedIdentityCache
{
    private readonly MetadataCache _cache = cache;

    public async Task<IReadOnlyList<MediaCandidate>?> GetAsync(
        ResolvedIdentityCacheKey key,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ct.ThrowIfCancellationRequested();
        return await _cache.GetOrCreateAsync<IReadOnlyList<MediaCandidate>?>(
                CreateKey(key),
                static () => Task.FromResult<IReadOnlyList<MediaCandidate>?>(null))
            .ConfigureAwait(false);
    }

    public async Task SetAsync(
        ResolvedIdentityCacheKey key,
        IReadOnlyList<MediaCandidate> candidates,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(candidates);
        ct.ThrowIfCancellationRequested();
        if (candidates.Count == 0)
            return;

        await _cache.GetOrCreateAsync(
                CreateKey(key),
                () => Task.FromResult<IReadOnlyList<MediaCandidate>?>(candidates))
            .ConfigureAwait(false);
    }

    private static string CreateKey(ResolvedIdentityCacheKey key) =>
        string.Join(
            '|',
            "resolved-identity",
            key.Kind.ToString(),
            key.NormalizedTitle,
            key.Year?.ToString(CultureInfo.InvariantCulture) ?? "-",
            key.Season?.ToString(CultureInfo.InvariantCulture) ?? "-",
            key.Episode?.ToString(CultureInfo.InvariantCulture) ?? "-",
            key.AbsoluteEpisode?.ToString(CultureInfo.InvariantCulture) ?? "-",
            key.ProviderPin ?? "auto");
}
