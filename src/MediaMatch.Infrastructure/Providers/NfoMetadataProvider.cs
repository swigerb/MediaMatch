using System.Xml.Linq;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Reads Kodi-style .nfo sidecar files for local metadata before querying online APIs.
/// Supports &lt;movie&gt;, &lt;episodedetails&gt;, and &lt;tvshow&gt; root elements.
/// </summary>
public sealed class NfoMetadataProvider :
    IMovieProvider, IEpisodeProvider, ILocalMetadataProvider, IProviderIdentity
{
    private readonly ILogger<NfoMetadataProvider> _logger;

    /// <inheritdoc />
    public string Name => "NFO";

    public string ProviderId => "nfo";

    /// <summary>
    /// Initializes a new instance of the <see cref="NfoMetadataProvider"/> class.
    /// </summary>
    /// <param name="logger">Optional logger instance.</param>
    public NfoMetadataProvider(ILogger<NfoMetadataProvider>? logger = null)
    {
        _logger = logger ?? NullLogger<NfoMetadataProvider>.Instance;
    }

    // ── IMovieProvider ──────────────────────────────────────────

    /// <inheritdoc />
    public Task<IReadOnlyList<Movie>> SearchAsync(string query, int? year = null, CancellationToken ct = default)
    {
        // NFO provider doesn't search by query — it needs a file path context.
        // The MetadataProviderChain calls SearchByFileAsync instead.
        return Task.FromResult<IReadOnlyList<Movie>>(Array.Empty<Movie>());
    }

    /// <inheritdoc />
    public Task<MovieInfo> GetMovieInfoAsync(Movie movie, CancellationToken ct = default)
    {
        // Return minimal info from what we already parsed
        return Task.FromResult(new MovieInfo(
            Name: movie.Name,
            Year: movie.Year,
            TmdbId: movie.TmdbId,
            ImdbId: null,
            Overview: null,
            Tagline: null,
            PosterUrl: null,
            Rating: null,
            Runtime: null,
            Certification: null,
            Genres: [],
            Cast: [],
            Crew: []));
    }

    /// <summary>
    /// Search for movie metadata by looking for a .nfo file adjacent to the given file path.
    /// </summary>
    public Task<IReadOnlyList<Movie>> SearchByFileAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var nfoPath = FindNfoFile(filePath);
        if (nfoPath is null)
            return Task.FromResult<IReadOnlyList<Movie>>(Array.Empty<Movie>());

        try
        {
            var doc = SafeXmlParser.Load(nfoPath);
            var root = doc.Root;

            if (root?.Name.LocalName is "movie")
            {
                var title = root.Element("title")?.Value.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(title))
                    return Task.FromResult<IReadOnlyList<Movie>>(Array.Empty<Movie>());

                var year = ParseInt(root.Element("year")?.Value);
                if (year is null or <= 0)
                    return Task.FromResult<IReadOnlyList<Movie>>(Array.Empty<Movie>());

                var ids = ExtractExternalIds(root);
                var movie = new Movie(
                    Name: title,
                    Year: year.Value,
                    TmdbId: ParseInt(ids.TmdbId),
                    ImdbId: ids.ImdbId,
                    ExternalIds: ids);

                _logger.LogDebug("NFO movie match: {Title} ({Year}) from {Path}", title, year, nfoPath);
                return Task.FromResult<IReadOnlyList<Movie>>([movie]);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse NFO file: {Path}", nfoPath);
        }

        return Task.FromResult<IReadOnlyList<Movie>>(Array.Empty<Movie>());
    }

    /// <summary>
    /// Return enriched MovieInfo from the NFO file adjacent to the given path.
    /// </summary>
    public Task<MovieInfo?> GetMovieInfoByFileAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var nfoPath = FindNfoFile(filePath);
        if (nfoPath is null)
            return Task.FromResult<MovieInfo?>(null);

        try
        {
            var doc = SafeXmlParser.Load(nfoPath);
            var root = doc.Root;

            if (root?.Name.LocalName is "movie")
            {
                var title = root.Element("title")?.Value.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(title))
                    return Task.FromResult<MovieInfo?>(null);

                var year = ParseInt(root.Element("year")?.Value);
                if (year is null or <= 0)
                    return Task.FromResult<MovieInfo?>(null);

                var info = new MovieInfo(
                    Name: title,
                    Year: year.Value,
                    TmdbId: ParseInt(root.Element("tmdbid")?.Value),
                    ImdbId: ParseImdbId(root.Element("id")?.Value),
                    Overview: root.Element("plot")?.Value,
                    Tagline: root.Element("tagline")?.Value,
                    PosterUrl: null,
                    Rating: ParseDouble(root.Element("rating")?.Value),
                    Runtime: ParseInt(root.Element("runtime")?.Value),
                    Certification: root.Element("mpaa")?.Value,
                    Genres: root.Elements("genre").Select(g => g.Value).ToList(),
                    Cast: root.Elements("actor")
                        .Select(a => new Person(
                            a.Element("name")?.Value ?? string.Empty,
                            a.Element("role")?.Value,
                            null))
                        .ToList(),
                    Crew: [],
                    ExternalIds: ExtractExternalIds(root));

                return Task.FromResult<MovieInfo?>(info);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse NFO movie info: {Path}", nfoPath);
        }

        return Task.FromResult<MovieInfo?>(null);
    }

    // ── IEpisodeProvider ────────────────────────────────────────

    /// <inheritdoc />
    public Task<IReadOnlyList<SearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<SearchResult>>(Array.Empty<SearchResult>());
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Episode>> GetEpisodesAsync(SearchResult series, SortOrder sortOrder = SortOrder.Airdate, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<Episode>>(Array.Empty<Episode>());
    }

    /// <inheritdoc />
    public Task<SeriesInfo> GetSeriesInfoAsync(SearchResult series, CancellationToken ct = default)
    {
        return Task.FromResult(new SeriesInfo(
            Name: series.Name,
            Id: series.Id.ToString(),
            Overview: null,
            Network: null,
            Status: null,
            Rating: null,
            Runtime: null,
            Genres: []));
    }

    /// <summary>
    /// Search for episode metadata by looking for a .nfo file adjacent to the given file path.
    /// </summary>
    public Task<Episode?> SearchEpisodeByFileAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var nfoPath = FindNfoFile(filePath);
        if (nfoPath is null)
            return Task.FromResult<Episode?>(null);

        try
        {
            var doc = SafeXmlParser.Load(nfoPath);
            var root = doc.Root;

            if (root?.Name.LocalName is "episodedetails")
            {
                var seriesName = root.Element("showtitle")?.Value.Trim() ?? string.Empty;
                var season = ParseInt(root.Element("season")?.Value);
                var episodeNumbers = root.Elements("episode")
                    .Concat(root.Elements("episodenumberend"))
                    .Select(element => ParseInt(element.Value))
                    .Where(value => value.HasValue && value.Value > 0)
                    .Select(value => value!.Value)
                    .Order()
                    .ToList();
                var startEpisode = episodeNumbers.FirstOrDefault();
                if (string.IsNullOrWhiteSpace(seriesName) ||
                    season is null ||
                    season.Value < 0 ||
                    startEpisode <= 0)
                {
                    return Task.FromResult<Episode?>(null);
                }

                var endEpisode = episodeNumbers.Count > 1
                    ? episodeNumbers[^1]
                    : (int?)null;
                var episode = new Episode(
                    SeriesName: seriesName,
                    Season: season.Value,
                    EpisodeNumber: startEpisode,
                    Title: root.Element("title")?.Value.Trim() ?? string.Empty,
                    AirDate: ParseSimpleDate(root.Element("aired")?.Value),
                    EndEpisode: endEpisode,
                    ExternalIds: ExtractExternalIds(root));

                _logger.LogDebug("NFO episode match: {Series} S{Season}E{Episode} from {Path}",
                    episode.SeriesName, episode.Season, episode.EpisodeNumber, nfoPath);
                return Task.FromResult<Episode?>(episode);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse NFO episode: {Path}", nfoPath);
        }

        return Task.FromResult<Episode?>(null);
    }

    /// <summary>
    /// Read tvshow.nfo from the series root folder.
    /// </summary>
    public Task<SeriesInfo?> GetSeriesInfoByFileAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var dir = Path.GetDirectoryName(filePath);
        if (dir is null) return Task.FromResult<SeriesInfo?>(null);

        // Look for tvshow.nfo in current dir or parent dirs
        var tvShowNfo = FindTvShowNfo(dir);
        if (tvShowNfo is null) return Task.FromResult<SeriesInfo?>(null);

        try
        {
            var doc = SafeXmlParser.Load(tvShowNfo);
            var root = doc.Root;

            if (root?.Name.LocalName is "tvshow")
            {
                var name = root.Element("title")?.Value.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name))
                    return Task.FromResult<SeriesInfo?>(null);

                var info = new SeriesInfo(
                    Name: name,
                    Id: root.Element("id")?.Value,
                    Overview: root.Element("plot")?.Value,
                    Network: root.Element("studio")?.Value,
                    Status: root.Element("status")?.Value,
                    Rating: ParseDouble(root.Element("rating")?.Value),
                    Runtime: null,
                    Genres: root.Elements("genre").Select(g => g.Value).ToList(),
                    StartDate: ParseSimpleDate(root.Element("premiered")?.Value),
                    ExternalIds: ExtractExternalIds(root));

                return Task.FromResult<SeriesInfo?>(info);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse tvshow.nfo: {Path}", tvShowNfo);
        }

        return Task.FromResult<SeriesInfo?>(null);
    }

    // ── Helpers ──────────────────────────────────────────────────

    private static string? FindNfoFile(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (dir is null) return null;

        var baseName = Path.GetFileNameWithoutExtension(filePath);
        var nfoPath = Path.Combine(dir, baseName + ".nfo");

        return File.Exists(nfoPath) ? nfoPath : null;
    }

    private static string? FindTvShowNfo(string directory)
    {
        // Search current directory and up to 2 parent directories
        var dir = directory;
        for (int i = 0; i < 3; i++)
        {
            var path = Path.Combine(dir, "tvshow.nfo");
            if (File.Exists(path)) return path;

            var parent = Path.GetDirectoryName(dir);
            if (parent is null || parent == dir) break;
            dir = parent;
        }

        return null;
    }

    private static int? ParseInt(string? value)
    {
        if (int.TryParse(value, out var result)) return result;
        return null;
    }

    private static string? ParseImdbId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return ExternalIds.TryNormalize(ExternalIdType.Imdb, value, out var normalized)
            ? normalized
            : null;
    }

    private static ExternalIds ExtractExternalIds(XElement root)
    {
        var ids = ExternalIds.Empty;
        foreach (var uniqueId in root.DescendantsAndSelf("uniqueid"))
        {
            if (TryParseExternalIdType(
                    uniqueId.Attribute("type")?.Value,
                    out var type))
            {
                ids = ids.Merge(ExternalIds.Create(type, uniqueId.Value)).Ids;
            }
        }

        Add(root.Element("imdbid")?.Value, ExternalIdType.Imdb, ref ids);
        Add(root.Element("tmdbid")?.Value, ExternalIdType.Tmdb, ref ids);
        Add(root.Element("tvdbid")?.Value, ExternalIdType.Tvdb, ref ids);
        Add(root.Element("tvmazeid")?.Value, ExternalIdType.TvMaze, ref ids);
        var legacyId = root.Element("id")?.Value;
        if (legacyId?.StartsWith("tt", StringComparison.OrdinalIgnoreCase) == true)
            Add(legacyId, ExternalIdType.Imdb, ref ids);
        return ids;
    }

    private static void Add(string? value, ExternalIdType type, ref ExternalIds ids)
    {
        if (!string.IsNullOrWhiteSpace(value))
            ids = ids.Merge(ExternalIds.Create(type, value)).Ids;
    }

    private static bool TryParseExternalIdType(string? value, out ExternalIdType type)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        type = normalized switch
        {
            "imdb" => ExternalIdType.Imdb,
            "tmdb" => ExternalIdType.Tmdb,
            "tvdb" or "thetvdb" => ExternalIdType.Tvdb,
            "tvmaze" => ExternalIdType.TvMaze,
            "anilist" => ExternalIdType.AniList,
            "mal" or "myanimelist" => ExternalIdType.Mal,
            "wikidata" => ExternalIdType.Wikidata,
            _ => ExternalIdType.Imdb
        };
        return normalized is
            "imdb" or "tmdb" or "tvdb" or "thetvdb" or "tvmaze" or
            "anilist" or "mal" or "myanimelist" or "wikidata";
    }

    private static double? ParseDouble(string? value)
    {
        if (double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var result))
            return result;
        return null;
    }

    private static SimpleDate? ParseSimpleDate(string? value)
    {
        if (value is null) return null;
        if (DateOnly.TryParse(value, out var date))
            return new SimpleDate(date.Year, date.Month, date.Day);
        return null;
    }
}
