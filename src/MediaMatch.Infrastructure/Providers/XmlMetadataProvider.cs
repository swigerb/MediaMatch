using System.Xml.Linq;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Reads Plex/Jellyfin-style .xml sidecar files for local metadata.
/// Searches for {filename}.xml adjacent to the video file.
/// </summary>
public sealed class XmlMetadataProvider :
    IMovieProvider, IEpisodeProvider, ILocalMetadataProvider, IMetadataProviderIdentity
{
    private readonly ILogger<XmlMetadataProvider> _logger;

    /// <inheritdoc />
    public string Name => "XML";

    public string ProviderId => "xml";

    /// <summary>
    /// Initializes a new instance of the <see cref="XmlMetadataProvider"/> class.
    /// </summary>
    /// <param name="logger">Optional logger instance.</param>
    public XmlMetadataProvider(ILogger<XmlMetadataProvider>? logger = null)
    {
        _logger = logger ?? NullLogger<XmlMetadataProvider>.Instance;
    }

    // ── IMovieProvider ──────────────────────────────────────────

    /// <inheritdoc />
    public Task<IReadOnlyList<Movie>> SearchAsync(string query, int? year = null, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<Movie>>(Array.Empty<Movie>());
    }

    /// <inheritdoc />
    public Task<MovieInfo> GetMovieInfoAsync(Movie movie, CancellationToken ct = default)
    {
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
    /// Search for movie metadata from an XML sidecar file adjacent to the given file path.
    /// </summary>
    public Task<IReadOnlyList<Movie>> SearchByFileAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var xmlPath = FindXmlFile(filePath);
        if (xmlPath is null)
            return Task.FromResult<IReadOnlyList<Movie>>(Array.Empty<Movie>());

        try
        {
            var doc = SafeXmlParser.Load(xmlPath);
            var root = doc.Root;

            var mediaElement = FindMovieElement(root);
            if (mediaElement is null)
                return Task.FromResult<IReadOnlyList<Movie>>(Array.Empty<Movie>());

            var title = mediaElement.Attribute("title")?.Value
                ?? mediaElement.Element("Title")?.Value
                ?? mediaElement.Element("title")?.Value
                ?? string.Empty;
            title = title.Trim();
            if (string.IsNullOrWhiteSpace(title))
                return Task.FromResult<IReadOnlyList<Movie>>(Array.Empty<Movie>());

            var yearStr = mediaElement.Attribute("year")?.Value
                ?? mediaElement.Element("Year")?.Value
                ?? mediaElement.Element("year")?.Value;

            int.TryParse(yearStr, out var year);

            var ids = ExtractExternalIds(mediaElement);
            var movie = new Movie(
                Name: title,
                Year: year,
                TmdbId: ParseInt(ids.TmdbId),
                ImdbId: ids.ImdbId,
                ExternalIds: ids);
            _logger.LogDebug("XML movie match: {Title} ({Year}) from {Path}", title, year, xmlPath);
            return Task.FromResult<IReadOnlyList<Movie>>(new[] { movie });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse XML sidecar: {Path}", xmlPath);
        }

        return Task.FromResult<IReadOnlyList<Movie>>(Array.Empty<Movie>());
    }

    /// <summary>
    /// Return enriched MovieInfo from the XML sidecar file adjacent to the given path.
    /// </summary>
    public Task<MovieInfo?> GetMovieInfoByFileAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var xmlPath = FindXmlFile(filePath);
        if (xmlPath is null)
            return Task.FromResult<MovieInfo?>(null);

        try
        {
            var doc = SafeXmlParser.Load(xmlPath);
            var root = doc.Root;
            var el = FindMovieElement(root);
            if (el is null) return Task.FromResult<MovieInfo?>(null);
            var title = GetAttrOrElement(el, "title")?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(title))
                return Task.FromResult<MovieInfo?>(null);

            var info = new MovieInfo(
                Name: title,
                Year: ParseInt(GetAttrOrElement(el, "year")) ?? 0,
                TmdbId: null,
                ImdbId: null,
                Overview: GetAttrOrElement(el, "summary") ?? GetAttrOrElement(el, "plot"),
                Tagline: GetAttrOrElement(el, "tagline"),
                PosterUrl: null,
                Rating: ParseDouble(GetAttrOrElement(el, "rating")),
                Runtime: ParseRuntimeMinutes(GetAttrOrElement(el, "duration")),
                Certification: GetAttrOrElement(el, "contentRating"),
                Genres: el.Elements("Genre")
                    .Concat(el.Elements("genre"))
                    .Select(g => g.Attribute("tag")?.Value ?? g.Value)
                    .Where(g => !string.IsNullOrWhiteSpace(g))
                    .ToList(),
                Cast: [],
                Crew: [],
                ExternalIds: ExtractExternalIds(el));

            return Task.FromResult<MovieInfo?>(info);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse XML movie info: {Path}", xmlPath);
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
    /// Search for episode metadata from an XML sidecar file adjacent to the given file path.
    /// </summary>
    public Task<Episode?> SearchEpisodeByFileAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var xmlPath = FindXmlFile(filePath);
        if (xmlPath is null)
            return Task.FromResult<Episode?>(null);

        try
        {
            var doc = SafeXmlParser.Load(xmlPath);
            var root = doc.Root;

            var el = FindEpisodeElement(root);
            if (el is null) return Task.FromResult<Episode?>(null);

            var seriesName = GetAttrOrElement(el, "grandparentTitle")
                ?? GetAttrOrElement(el, "showtitle")
                ?? string.Empty;
            var season = ParseInt(GetAttrOrElement(el, "parentIndex") ?? GetAttrOrElement(el, "season"));
            var episodeRange = ParseEpisodeRange(
                GetAttrOrElement(el, "index") ?? GetAttrOrElement(el, "episode"));
            var title = GetAttrOrElement(el, "title")?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(seriesName) ||
                string.IsNullOrWhiteSpace(title) ||
                season is null ||
                season.Value < 0 ||
                episodeRange.Start is null ||
                episodeRange.Start.Value <= 0)
            {
                return Task.FromResult<Episode?>(null);
            }

            var episode = new Episode(
                SeriesName: seriesName.Trim(),
                Season: season.Value,
                EpisodeNumber: episodeRange.Start.Value,
                Title: title,
                AirDate: ParseSimpleDate(GetAttrOrElement(el, "originallyAvailableAt")
                    ?? GetAttrOrElement(el, "aired")),
                EndEpisode: episodeRange.End,
                ExternalIds: ExtractExternalIds(el));

            _logger.LogDebug("XML episode match: {Series} S{Season}E{Episode} from {Path}",
                seriesName, season.Value, episodeRange.Start.Value, xmlPath);
            return Task.FromResult<Episode?>(episode);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse XML episode: {Path}", xmlPath);
        }

        return Task.FromResult<Episode?>(null);
    }

    // ── Helpers ──────────────────────────────────────────────────

    /// <summary>
    /// Get series info from an XML sidecar file. Returns null — XML sidecars
    /// typically don't have a separate series-level file like tvshow.nfo.
    /// </summary>
    public Task<SeriesInfo?> GetSeriesInfoByFileAsync(string filePath, CancellationToken ct = default)
    {
        return Task.FromResult<SeriesInfo?>(null);
    }

    // ── File lookup ─────────────────────────────────────────────

    private static string? FindXmlFile(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (dir is null) return null;

        var baseName = Path.GetFileNameWithoutExtension(filePath);
        var xmlPath = Path.Combine(dir, baseName + ".xml");

        return File.Exists(xmlPath) ? xmlPath : null;
    }

    private static string? GetAttrOrElement(XElement el, string name)
    {
        return el.Attribute(name)?.Value
            ?? el.Element(name)?.Value
            ?? el.Element(char.ToUpperInvariant(name[0]) + name[1..])?.Value;
    }

    private static int? ParseInt(string? value)
    {
        if (int.TryParse(value, out var result)) return result;
        return null;
    }

    private static (int? Start, int? End) ParseEpisodeRange(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return (null, null);

        var parts = value.Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !int.TryParse(parts[0], out var start))
            return (null, null);

        var end = parts.Length > 1 && int.TryParse(parts[1], out var parsedEnd)
            ? parsedEnd
            : (int?)null;
        return (start, end >= start ? end : null);
    }

    private static int? ParseRuntimeMinutes(string? value)
    {
        if (!long.TryParse(value, out var duration))
            return null;

        if (duration >= 60_000)
            return (int)Math.Round(duration / 60_000d);

        return duration is > 0 and <= int.MaxValue ? (int)duration : null;
    }

    private static XElement? FindMovieElement(XElement? root)
    {
        if (root is null)
            return null;

        return root.Name.LocalName switch
        {
            "Movie" or "movie" => root,
            "MediaContainer" => root.Elements("Video")
                .Concat(root.Elements("Movie"))
                .FirstOrDefault(element => IsMediaType(element, "movie") ||
                    element.Name.LocalName == "Movie"),
            "Item" when IsMediaType(root, "movie") ||
                (GetAttrOrElement(root, "year") is not null &&
                 GetAttrOrElement(root, "parentIndex") is null &&
                 GetAttrOrElement(root, "season") is null) => root,
            _ => null
        };
    }

    private static XElement? FindEpisodeElement(XElement? root)
    {
        if (root is null)
            return null;

        return root.Name.LocalName switch
        {
            "Episode" or "episodedetails" => root,
            "MediaContainer" => root.Elements("Video")
                .Concat(root.Elements("Episode"))
                .FirstOrDefault(element => IsMediaType(element, "episode") ||
                    element.Name.LocalName == "Episode"),
            "Item" when IsMediaType(root, "episode") ||
                ((GetAttrOrElement(root, "parentIndex") is not null ||
                  GetAttrOrElement(root, "season") is not null) &&
                 (GetAttrOrElement(root, "index") is not null ||
                  GetAttrOrElement(root, "episode") is not null)) => root,
            _ => null
        };
    }

    private static bool IsMediaType(XElement element, string expected)
    {
        var type = element.Attribute("type")?.Value
            ?? element.Element("type")?.Value;
        return string.Equals(type, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static double? ParseDouble(string? value)
    {
        if (double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var result))
            return result;
        return null;
    }

    private static ExternalIds ExtractExternalIds(XElement root)
    {
        var ids = ExternalIds.Empty;
        foreach (var element in root.DescendantsAndSelf())
        {
            var name = element.Name.LocalName;
            var value = element.Attribute("id")?.Value ?? element.Value;
            if (name.Equals("uniqueid", StringComparison.OrdinalIgnoreCase))
            {
                AddParsed(element.Attribute("type")?.Value, value, ref ids);
            }
            else if (name.Equals("Guid", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("guid", StringComparison.OrdinalIgnoreCase))
            {
                AddUri(value, ref ids);
            }
            else
            {
                AddParsed(name, value, ref ids);
            }
        }

        AddUri(GetAttrOrElement(root, "guid"), ref ids);
        return ids;
    }

    private static void AddParsed(string? source, string? value, ref ExternalIds ids)
    {
        var type = source?.Trim().ToLowerInvariant() switch
        {
            "imdb" or "imdbid" => ExternalIdType.Imdb,
            "tmdb" or "tmdbid" => ExternalIdType.Tmdb,
            "tvdb" or "thetvdb" or "tvdbid" => ExternalIdType.Tvdb,
            "tvmaze" or "tvmazeid" => ExternalIdType.TvMaze,
            "anilist" => ExternalIdType.AniList,
            "mal" or "myanimelist" => ExternalIdType.Mal,
            "wikidata" => ExternalIdType.Wikidata,
            _ => (ExternalIdType?)null
        };
        if (type.HasValue)
            ids = ids.Merge(ExternalIds.Create(type.Value, value)).Ids;
    }

    private static void AddUri(string? value, ref ExternalIds ids)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var separator = value.IndexOf("://", StringComparison.Ordinal);
        if (separator > 0)
            AddParsed(value[..separator], value[(separator + 3)..].TrimEnd('/'), ref ids);
    }

    private static SimpleDate? ParseSimpleDate(string? value)
    {
        if (value is null) return null;
        if (DateOnly.TryParse(value, out var date))
            return new SimpleDate(date.Year, date.Month, date.Day);
        return null;
    }
}
