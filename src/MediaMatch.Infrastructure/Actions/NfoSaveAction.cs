using System.Text;
using System.Xml;
using System.Xml.Linq;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Actions;

/// <summary>
/// Post-process action that saves NFO files beside movies and episodes, and a <c>tvshow.nfo</c> in the
/// folder of the show. An existing NFO file stays as it is. With a TMDb key the files hold more details.
/// </summary>
public sealed class NfoSaveAction : IPostProcessAction
{
    /// <summary>The name of this action.</summary>
    public const string ActionName = "nfo";

    private readonly IArtworkProvider _tmdb;
    private readonly TmdbMovieProvider _movies;
    private readonly TmdbEpisodeProvider _episodes;
    private readonly IAddedFileWriter _files;
    private readonly ILogger<NfoSaveAction> _logger;

    /// <inheritdoc />
    public string Name => ActionName;

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <summary>
    /// Initializes a new instance of the <see cref="NfoSaveAction"/> class.
    /// </summary>
    /// <param name="tmdb">Finds the TMDb identifier of a title that another service matched.</param>
    /// <param name="movies">Gets movie details.</param>
    /// <param name="episodes">Gets show and episode details.</param>
    /// <param name="files">Adds the NFO files without replacing others.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    public NfoSaveAction(
        IArtworkProvider tmdb,
        TmdbMovieProvider movies,
        TmdbEpisodeProvider episodes,
        IAddedFileWriter files,
        ILogger<NfoSaveAction>? logger = null)
    {
        _tmdb = tmdb;
        _movies = movies;
        _episodes = episodes;
        _files = files;
        _logger = logger ?? NullLogger<NfoSaveAction>.Instance;
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(FileOrganizationResult result, CancellationToken ct = default)
    {
        var videoPath = Path.GetFullPath(result.NewPath ?? result.OriginalPath);
        if (result.Identity is not { } identity ||
            string.IsNullOrWhiteSpace(identity.Title) ||
            VideoFolder.IsCompanion(videoPath))
        {
            return;
        }

        var ownFolder = VideoFolder.FindOwnFolder(videoPath, identity);
        var nfoPath = Path.ChangeExtension(videoPath, ".nfo");
        if (VideoFolder.IsSeries(identity))
        {
            await AddAsync(result, nfoPath, () => CreateEpisodeAsync(identity, ct), ct).ConfigureAwait(false);
            if (ownFolder is null)
            {
                _logger.LogWarning(
                    "No tvshow.nfo saved because no folder above {Path} is named after the show", videoPath);
                return;
            }

            await AddAsync(
                result, Path.Combine(ownFolder, "tvshow.nfo"), () => CreateShowAsync(identity, ct), ct)
                .ConfigureAwait(false);
        }
        else if (identity.MediaType is MediaType.Movie)
        {
            // Media servers read movie.nfo too, and two files could disagree.
            if (ownFolder is not null && Path.Exists(Path.Combine(ownFolder, "movie.nfo")))
                return;

            await AddAsync(result, nfoPath, () => CreateMovieAsync(identity, ct), ct).ConfigureAwait(false);
        }
    }

    private async Task AddAsync(
        FileOrganizationResult result,
        string destination,
        Func<Task<XElement>> create,
        CancellationToken ct)
    {
        var outcome = await _files.AddAsync(
            result,
            destination,
            async (temporaryPath, token) =>
            {
                await WriteAsync(await create().ConfigureAwait(false), temporaryPath, token).ConfigureAwait(false);
                return true;
            },
            ct).ConfigureAwait(false);
        if (outcome is AddedFileOutcome.Added)
            _logger.LogInformation("Saved NFO file: {Path}", destination);
    }

    private async Task<XElement> CreateMovieAsync(MatchIdentity identity, CancellationToken ct)
    {
        var info = await GetDetailsAsync(
            identity,
            id => _movies.GetMovieInfoAsync(new Movie(identity.Title, identity.Year ?? 0, id), ct)!,
            ct).ConfigureAwait(false);
        var ids = Merge(VideoFolder.GetIds(identity), info?.ExternalIds);
        return new XElement("movie",
            Text("title", identity.Title),
            Text("originaltitle", info?.OriginalTitle),
            Text("year", identity.Year ?? info?.Year),
            Text("plot", info?.Overview ?? identity.Synopsis),
            Text("tagline", info?.Tagline),
            Text("runtime", Positive(info?.Runtime)),
            Text("mpaa", info?.Certification),
            Text("rating", Positive(info?.Rating)),
            Text("id", ids.ImdbId),
            CreateIds(ids, "tmdb"),
            (info?.Genres ?? []).Select(genre => Text("genre", genre)),
            string.IsNullOrWhiteSpace(info?.Collection)
                ? null
                : new XElement("set", Text("name", info.Collection)),
            (info?.Crew ?? []).Where(person => person.Job is "Director")
                .Select(person => Text("director", person.Name)),
            (info?.Crew ?? []).Where(person => person.Department is "Writing")
                .Select(person => person.Name).Distinct()
                .Select(name => Text("credits", name)),
            (info?.Cast ?? []).Take(30).Select(person => new XElement("actor",
                Text("name", person.Name),
                Text("role", person.Character),
                Text("order", person.Order))));
    }

    private async Task<XElement> CreateShowAsync(MatchIdentity identity, CancellationToken ct)
    {
        var info = await GetDetailsAsync(
            identity,
            id => _episodes.GetSeriesInfoAsync(new SearchResult(identity.Title, id), ct)!,
            ct).ConfigureAwait(false);
        var ids = Merge(VideoFolder.GetIds(identity), info?.ExternalIds);
        return new XElement("tvshow",
            Text("title", identity.Title),
            Text("year", identity.Year ?? info?.StartDate?.Year),
            Text("premiered", info?.StartDate),
            Text("plot", info?.Overview ?? identity.Synopsis),
            Text("status", info?.Status ?? identity.Status),
            Text("studio", info?.Network ?? identity.Network),
            Text("rating", Positive(info?.Rating)),
            CreateIds(ids, "tvdb"),
            (info?.Genres ?? []).Select(genre => Text("genre", genre)));
    }

    private async Task<XElement> CreateEpisodeAsync(MatchIdentity identity, CancellationToken ct)
    {
        var info = await GetDetailsAsync(
            identity,
            id => _episodes.GetEpisodeDetailAsync(id, identity.Season!.Value, identity.EpisodeNumber!.Value, ct),
            ct).ConfigureAwait(false);

        // Services can number episodes differently, so a different title means a different episode.
        if (!string.Equals(info?.Name?.Trim(), identity.EpisodeTitle?.Trim(), StringComparison.OrdinalIgnoreCase))
            info = null;

        return new XElement("episodedetails",
            Text("title", identity.EpisodeTitle),
            Text("showtitle", identity.Title),
            Text("season", identity.Season),
            Text("episode", identity.EpisodeNumber),
            Text("episodenumberend", identity.EndEpisode > identity.EpisodeNumber ? identity.EndEpisode : null),
            Text("aired", identity.AirDate ?? SimpleDate.TryParse(info?.AirDate)),
            Text("plot", info?.Overview),
            Text("runtime", Positive(info?.Runtime)),
            Text("rating", Positive(info?.VoteAverage)));
    }

    // The title is known already, so a service that is down only means a shorter file.
    private async Task<T?> GetDetailsAsync<T>(
        MatchIdentity identity,
        Func<int, Task<T?>> get,
        CancellationToken ct)
        where T : class
    {
        if (!_tmdb.IsConfigured)
            return null;

        try
        {
            var id = await _tmdb
                .FindTmdbIdAsync(VideoFolder.GetIds(identity), VideoFolder.IsSeries(identity), ct)
                .ConfigureAwait(false);
            return id is null ? null : await get(id.Value).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "The NFO file for {Title} has no TMDb details", identity.Title);
            return null;
        }
    }

    private static ExternalIds Merge(ExternalIds known, ExternalIds? found) => known.Merge(found).Ids;

    private static IEnumerable<XElement> CreateIds(ExternalIds ids, string preferred)
    {
        var known = new (string Type, string? Value)[]
        {
            ("tmdb", ids.TmdbId),
            ("imdb", ids.ImdbId),
            ("tvdb", ids.TvdbId),
            ("tvmaze", ids.TvMazeId),
            ("anilist", ids.AniListId),
            ("mal", ids.MalId),
            ("wikidata", ids.WikidataId)
        }.Where(id => id.Value is not null).ToList();

        // Kodi needs exactly one default.
        var main = known.Exists(id => id.Type == preferred) ? preferred : known.FirstOrDefault().Type;
        foreach (var (type, value) in known)
        {
            yield return new XElement("uniqueid",
                new XAttribute("type", type),
                type == main ? new XAttribute("default", "true") : null,
                value);
            if (type is "tmdb" or "imdb" or "tvdb")
                yield return new XElement(type + "id", value);
        }
    }

    private static int? Positive(int? value) => value > 0 ? value : null;

    private static double? Positive(double? value) => value > 0 ? value : null;

    private static XElement? Text(string name, object? value)
    {
        var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(text)
            ? null
            : new XElement(name, string.Concat(text.Where(c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c))));
    }

    private static async Task WriteAsync(XElement root, string path, CancellationToken ct)
    {
        var settings = new XmlWriterSettings
        {
            Async = true,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true
        };
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await using var writer = XmlWriter.Create(file, settings);
        await new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root)
            .SaveAsync(writer, ct)
            .ConfigureAwait(false);
    }
}
