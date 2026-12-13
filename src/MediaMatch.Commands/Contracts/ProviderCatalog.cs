using MediaMatch.Core.Providers;

namespace MediaMatch.Commands;

public interface IDataSourceCatalog
{
    IReadOnlyList<string> MovieProviders { get; }

    IReadOnlyList<string> EpisodeProviders { get; }

    bool TryResolveMovie(string value, out string provider);

    bool TryResolveEpisode(string value, out string provider);

    bool TryResolve(string value, out string provider);
}

public sealed class RegisteredDataSourceCatalog : IDataSourceCatalog
{
    private readonly IReadOnlyDictionary<string, string> _movies;
    private readonly IReadOnlyDictionary<string, string> _episodes;
    private readonly IReadOnlyDictionary<string, string> _all;

    public RegisteredDataSourceCatalog(
        IEnumerable<IMovieProvider> movieProviders,
        IEnumerable<IEpisodeProvider> episodeProviders)
    {
        var movieNames = movieProviders
            .Select(provider => provider.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var episodeNames = episodeProviders
            .Select(provider => provider.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        MovieProviders = movieNames;
        EpisodeProviders = episodeNames;
        _movies = ToLookup(movieNames);
        _episodes = ToLookup(episodeNames);
        _all = movieNames
            .Concat(episodeNames)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(CreateKey, value => value, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> MovieProviders { get; }

    public IReadOnlyList<string> EpisodeProviders { get; }

    public bool TryResolveMovie(string value, out string provider) =>
        _movies.TryGetValue(CreateKey(value), out provider!);

    public bool TryResolveEpisode(string value, out string provider) =>
        _episodes.TryGetValue(CreateKey(value), out provider!);

    public bool TryResolve(string value, out string provider) =>
        _all.TryGetValue(CreateKey(value), out provider!);

    private static IReadOnlyDictionary<string, string> ToLookup(
        IEnumerable<string> names) =>
        names.ToDictionary(CreateKey, value => value, StringComparer.OrdinalIgnoreCase);

    private static string CreateKey(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
