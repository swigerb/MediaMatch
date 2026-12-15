using MediaMatch.Application.Metadata;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.Commands;

public interface IDataSourceCatalog
{
    IReadOnlyList<MediaProviderCatalogEntry> Providers { get; }

    IReadOnlyList<string> MovieProviders { get; }

    IReadOnlyList<string> EpisodeProviders { get; }

    IReadOnlyList<string> AnimeProviders { get; }

    bool TryResolveMovie(string value, out string provider);

    bool TryResolveEpisode(string value, out string provider);

    bool TryResolveAnime(string value, out string provider);

    bool TryResolve(string value, out string provider);
}

public sealed class RegisteredDataSourceCatalog : IDataSourceCatalog
{
    private readonly IReadOnlyDictionary<string, string> _movies;
    private readonly IReadOnlyDictionary<string, string> _episodes;
    private readonly IReadOnlyDictionary<string, string> _anime;
    private readonly IReadOnlyDictionary<string, string> _all;

    public RegisteredDataSourceCatalog(
        IEnumerable<IMovieProvider> movieProviders,
        IEnumerable<IEpisodeProvider> episodeProviders,
        IMediaProviderRegistry? registry = null)
    {
        Providers = registry is null
            ? CreateLegacyEntries(movieProviders, episodeProviders)
            : MergeLegacyEntries(
                new MediaProviderCatalog(registry).Entries,
                CreateLegacyEntries(movieProviders, episodeProviders),
                registry);
        MovieProviders = ProviderIds(MediaKinds.Movie);
        EpisodeProviders = ProviderIds(MediaKinds.TvEpisode);
        AnimeProviders = ProviderIds(MediaKinds.Anime);
        _movies = registry is null
            ? ToLookup(MediaKinds.Movie)
            : ToExactLookup(registry, Providers, MediaKinds.Movie);
        _episodes = registry is null
            ? ToLookup(MediaKinds.TvEpisode)
            : ToExactLookup(registry, Providers, MediaKinds.TvEpisode);
        _anime = registry is null
            ? ToLookup(MediaKinds.Anime)
            : ToExactLookup(registry, Providers, MediaKinds.Anime);
        _all = registry is null
            ? ToLookup(MediaKinds.Movie | MediaKinds.TvEpisode | MediaKinds.Anime)
            : ToExactLookup(registry, Providers);
    }

    public IReadOnlyList<MediaProviderCatalogEntry> Providers { get; }

    public IReadOnlyList<string> MovieProviders { get; }

    public IReadOnlyList<string> EpisodeProviders { get; }

    public IReadOnlyList<string> AnimeProviders { get; }

    public bool TryResolveMovie(string value, out string provider) =>
        TryResolve(_movies, value, out provider);

    public bool TryResolveEpisode(string value, out string provider) =>
        TryResolve(_episodes, value, out provider);

    public bool TryResolveAnime(string value, out string provider) =>
        TryResolve(_anime, value, out provider);

    public bool TryResolve(string value, out string provider) =>
        TryResolve(_all, value, out provider);

    private IReadOnlyList<string> ProviderIds(MediaKinds kind) =>
        Providers
            .Where(provider => (provider.SupportedKinds & kind) != 0)
            .Select(provider => provider.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private IReadOnlyDictionary<string, string> ToLookup(MediaKinds kind)
    {
        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in Providers.Where(entry =>
                     (entry.SupportedKinds & kind) != 0))
        {
            lookup[CreateKey(provider.Id)] = provider.Id;
        }
        return lookup;
    }

    private static bool TryResolve(
        IReadOnlyDictionary<string, string> lookup,
        string value,
        out string provider)
    {
        if (lookup.TryGetValue(CreateKey(value), out provider!))
            return true;

        var canonical = MediaProviderCatalog.Canonicalize(value);
        return lookup.TryGetValue(CreateKey(canonical), out provider!);
    }

    private static IReadOnlyDictionary<string, string> ToExactLookup(
        IMediaProviderRegistry registry,
        IEnumerable<MediaProviderCatalogEntry> selectableProviders,
        MediaKinds? kind = null)
    {
        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in registry.Providers.Where(candidate =>
                     kind is null ||
                     (candidate.SupportedKinds & kind.Value) != 0))
        {
            lookup[CreateKey(provider.Id)] = provider.Id;
        }
        foreach (var provider in selectableProviders.Where(candidate =>
                     kind is null ||
                     (candidate.SupportedKinds & kind.Value) != 0))
        {
            lookup[CreateKey(provider.Id)] = provider.Id;
        }
        return lookup;
    }

    private static IReadOnlyList<MediaProviderCatalogEntry> MergeLegacyEntries(
        IReadOnlyList<MediaProviderCatalogEntry> registered,
        IReadOnlyList<MediaProviderCatalogEntry> legacy,
        IMediaProviderRegistry registry)
    {
        var merged = registered.ToDictionary(
            entry => entry.Id,
            StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in legacy)
        {
            if (registry.Find(candidate.Id) is null)
                merged[candidate.Id] = candidate;
        }

        return merged.Values
            .OrderBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<MediaProviderCatalogEntry> CreateLegacyEntries(
        IEnumerable<IMovieProvider> movieProviders,
        IEnumerable<IEpisodeProvider> episodeProviders)
    {
        var entries = new Dictionary<string, MediaProviderCatalogEntry>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var provider in movieProviders)
        {
            if (provider is not IMetadataProviderIdentity identity)
                continue;
            var id = identity.ProviderId;
            entries[id] = new MediaProviderCatalogEntry(
                id,
                id,
                MediaKinds.Movie,
                ProviderAuthMode.Keyless,
                IsConfigured(provider));
        }
        foreach (var provider in episodeProviders)
        {
            if (provider is not IMetadataProviderIdentity identity)
                continue;
            var id = identity.ProviderId;
            if (entries.TryGetValue(id, out var existing))
            {
                entries[id] = new MediaProviderCatalogEntry(
                    id,
                    existing.DisplayName,
                    existing.SupportedKinds | MediaKinds.TvEpisode | MediaKinds.Anime,
                    existing.AuthMode,
                    existing.IsConfigured || IsConfigured(provider));
            }
            else
            {
                entries[id] = new MediaProviderCatalogEntry(
                    id,
                    id,
                    MediaKinds.TvEpisode | MediaKinds.Anime,
                    ProviderAuthMode.Keyless,
                    IsConfigured(provider));
            }
        }
        return entries.Values
            .OrderBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsConfigured(object provider) =>
        provider is not IConfiguredMetadataProvider configured ||
        configured.IsConfigured;

    private static string CreateKey(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
