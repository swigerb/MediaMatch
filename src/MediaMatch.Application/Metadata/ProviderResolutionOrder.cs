using MediaMatch.Core.Providers;

namespace MediaMatch.Application.Metadata;

/// <summary>Shared Tier 3 resolution order for provider diagnostics and matching.</summary>
public static class ProviderResolutionOrder
{
    private static readonly IReadOnlyDictionary<MediaKinds, IReadOnlyList<string>> Tier3 =
        new Dictionary<MediaKinds, IReadOnlyList<string>>
        {
            [MediaKinds.Movie] = ["tmdb", "omdb"],
            [MediaKinds.TvEpisode] = ["tmdb", "tvdb"],
            [MediaKinds.Anime] = ["anidb", "tmdb", "tvdb"]
        };

    public static IReadOnlyList<string> Tier3Providers(MediaKinds kind) =>
        Tier3.TryGetValue(kind, out var providers) ? providers : [];

    public static IReadOnlyDictionary<string, int> GetTier3Positions(
        string providerId,
        MediaKinds kinds)
    {
        var positions = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var kind in EnumerateKinds(kinds))
        {
            var position = GetTier3Position(providerId, kind);
            if (position.HasValue)
            {
                positions[GetKindName(kind)] = position.Value;
            }
        }

        return positions;
    }

    public static int? GetTier3Position(string providerId, MediaKinds kind)
    {
        var providers = Tier3Providers(kind);
        for (var index = 0; index < providers.Count; index++)
        {
            if (providers[index].Equals(providerId, StringComparison.OrdinalIgnoreCase))
                return index + 1;
        }

        return null;
    }

    private static IEnumerable<MediaKinds> EnumerateKinds(MediaKinds kinds)
    {
        if ((kinds & MediaKinds.Movie) != 0)
            yield return MediaKinds.Movie;
        if ((kinds & MediaKinds.TvEpisode) != 0)
            yield return MediaKinds.TvEpisode;
        if ((kinds & MediaKinds.Anime) != 0)
            yield return MediaKinds.Anime;
    }

    private static string GetKindName(MediaKinds kind) =>
        kind switch
        {
            MediaKinds.Movie => "movie",
            MediaKinds.TvEpisode => "tv",
            MediaKinds.Anime => "anime",
            _ => "unknown"
        };
}
