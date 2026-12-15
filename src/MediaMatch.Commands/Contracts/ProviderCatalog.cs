using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.Commands;

public interface IDataSourceCatalog
{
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
        var legacyMovieNames = movieProviders.Select(provider => provider.Name).ToArray();
        var legacyEpisodeNames = episodeProviders.Select(provider => provider.Name).ToArray();
        var movieNames = legacyMovieNames
            .Where(name => SupportsLegacyProvider(registry, name, MediaKinds.Movie))
            .Select(name => GetDisplayName(registry, name))
            .Concat(registry?.GetProviders(MediaKinds.Movie)
                .Select(provider => provider.DisplayName) ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var episodeNames = legacyEpisodeNames
            .Where(name => SupportsLegacyProvider(registry, name, MediaKinds.TvEpisode))
            .Select(name => GetDisplayName(registry, name))
            .Concat(registry?.GetProviders(MediaKinds.TvEpisode)
                .Select(provider => provider.DisplayName) ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var animeNames = legacyEpisodeNames
            .Where(name => SupportsLegacyProvider(registry, name, MediaKinds.Anime))
            .Select(name => GetDisplayName(registry, name))
            .Concat(registry?.GetProviders(MediaKinds.Anime)
                .Select(provider => provider.DisplayName) ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        MovieProviders = movieNames;
        EpisodeProviders = episodeNames;
        AnimeProviders = animeNames;
        _movies = ToLookup(movieNames);
        _episodes = ToLookup(episodeNames);
        _anime = ToLookup(animeNames);
        if (registry is not null)
        {
            _movies = movieNames
                .Concat(registry.GetProviders(MediaKinds.Movie)
                    .Select(provider => provider.Id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    CreateKey,
                    value => registry.Find(value)?.DisplayName ?? value,
                    StringComparer.OrdinalIgnoreCase);
            _episodes = episodeNames
                .Concat(registry.GetProviders(MediaKinds.TvEpisode)
                    .Select(provider => provider.Id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    CreateKey,
                    value => registry.Find(value)?.DisplayName ?? value,
                    StringComparer.OrdinalIgnoreCase);
            _anime = animeNames
                .Concat(registry.GetProviders(MediaKinds.Anime)
                    .Select(provider => provider.Id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    CreateKey,
                    value => registry.Find(value)?.DisplayName ?? value,
                    StringComparer.OrdinalIgnoreCase);
        }
        _all = movieNames
            .Concat(episodeNames)
            .Concat(animeNames)
            .Concat(registry?.GetProviders(
                    MediaKinds.Movie | MediaKinds.TvEpisode | MediaKinds.Anime)
                .Select(provider => provider.Id) ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                CreateKey,
                value => registry?.Find(value)?.DisplayName ?? value,
                StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> MovieProviders { get; }

    public IReadOnlyList<string> EpisodeProviders { get; }

    public IReadOnlyList<string> AnimeProviders { get; }

    public bool TryResolveMovie(string value, out string provider) =>
        _movies.TryGetValue(CreateKey(value), out provider!);

    public bool TryResolveEpisode(string value, out string provider) =>
        _episodes.TryGetValue(CreateKey(value), out provider!);

    public bool TryResolveAnime(string value, out string provider) =>
        _anime.TryGetValue(CreateKey(value), out provider!);

    public bool TryResolve(string value, out string provider) =>
        _all.TryGetValue(CreateKey(value), out provider!);

    private static IReadOnlyDictionary<string, string> ToLookup(
        IEnumerable<string> names) =>
        names.ToDictionary(CreateKey, value => value, StringComparer.OrdinalIgnoreCase);

    private static string CreateKey(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string GetDisplayName(
        IMediaProviderRegistry? registry,
        string name) =>
        registry?.Find(name)?.DisplayName ?? name;

    private static bool SupportsLegacyProvider(
        IMediaProviderRegistry? registry,
        string name,
        MediaKinds kind)
    {
        if (registry is null)
            return true;

        var registered = registry.Find(name);
        return registered is null ||
            (registered.SupportedKinds & kind) != 0;
    }
}
