using System.Net;
using System.Text;
using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Actions;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.FileSystem;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.EndToEnd.Tests.PostProcess;

/// <summary>E2E: NFO files, posters and backgrounds saved beside renamed videos.</summary>
public sealed class SavedFilesE2ETests : IDisposable
{
    private const string Jpeg = "\u00FF\u00D8\u00FF\u00E0picture";

    private readonly string _root = Directory.CreateTempSubdirectory("mediamatch_saved_").FullName;
    private readonly UndoService _undo;
    private readonly FakeTmdb _tmdb = new();

    public SavedFilesE2ETests() =>
        _undo = new UndoService(new PhysicalFileSystem(), journalPath: Path.Combine(_root, "data", "undo.json"));

    private static MatchIdentity Movie(ExternalIds? ids = null) => new(
        MediaType.Movie, "Heat & Dust", 1983, null, null, null, "TMDB", "42",
        ExternalIds: ids ?? new ExternalIds(TmdbId: "42"));

    private static MatchIdentity Episode(int number = 1, int? end = null, string title = "Pilot") => new(
        MediaType.TvSeries, "The Show: Reborn", 2011, 1, number, title, "TVmaze", "9", end,
        ExternalIds: new ExternalIds(TvdbId: "777"), AirDate: new SimpleDate(2011, 4, 17));

    [Fact]
    public async Task Movie_AllFiles_UsesServerNamesAndReadsBackAsTheSameMovie()
    {
        var video = await RenameAsync("Heat & Dust (1983)/Heat & Dust (1983).mkv", Movie());

        await SaveAsync(video);

        Files().Should().BeEquivalentTo(
            "Heat & Dust (1983)/Heat & Dust (1983).mkv",
            "Heat & Dust (1983)/Heat & Dust (1983).nfo",
            "Heat & Dust (1983)/Heat & Dust (1983)-poster.jpg",
            "Heat & Dust (1983)/Heat & Dust (1983)-fanart.jpg");
        _tmdb.Requests.Should().Contain(url => url.EndsWith("/english.jpg"))
            .And.Contain(url => url.EndsWith("/textless.jpg"));

        var reader = new NfoMetadataProvider();
        var movie = (await reader.SearchByFileAsync(video.NewPath!)).Should().ContainSingle().Subject;
        movie.Name.Should().Be("Heat & Dust");
        movie.Year.Should().Be(1983);
        movie.TmdbId.Should().Be(42);
        movie.ImdbId.Should().Be("tt0084058");
        var info = await reader.GetMovieInfoByFileAsync(video.NewPath!);
        info!.Overview.Should().Be("A <plot>.");
        info.Rating.Should().Be(6.5);
        info.Runtime.Should().Be(133);
        info.Genres.Should().Equal("Drama");
        info.Cast.Should().ContainSingle(person => person.Name == "Julie Christie" && person.Character == "Anne");
    }

    [Fact]
    public async Task Series_AllFiles_PutsShowFilesInTheShowFolderOnce()
    {
        var first = await RenameAsync("The Show Reborn (2011)/Season 01/S01E01.mkv", Episode());
        var second = await RenameAsync("The Show Reborn (2011)/Season 01/S01E02-E03.mkv", Episode(2, 3, "Two & Three"));

        await SaveAsync(first);
        await SaveAsync(second);

        Files().Should().BeEquivalentTo(
            "The Show Reborn (2011)/tvshow.nfo",
            "The Show Reborn (2011)/poster.jpg",
            "The Show Reborn (2011)/fanart.jpg",
            "The Show Reborn (2011)/Season 01/S01E01.mkv",
            "The Show Reborn (2011)/Season 01/S01E01.nfo",
            "The Show Reborn (2011)/Season 01/S01E02-E03.mkv",
            "The Show Reborn (2011)/Season 01/S01E02-E03.nfo");
        _tmdb.Requests.Count(url => url.EndsWith("/english.jpg")).Should().Be(1);

        var reader = new NfoMetadataProvider();
        var show = await reader.GetSeriesInfoByFileAsync(first.NewPath!);
        show!.Name.Should().Be("The Show: Reborn");
        show.ExternalIds.Should().Be(new ExternalIds(ImdbId: "tt0944947", TmdbId: "7", TvdbId: "777"));
        var pilot = await reader.SearchEpisodeByFileAsync(first.NewPath!);
        pilot.Should().BeEquivalentTo(new
        {
            SeriesName = "The Show: Reborn",
            Season = 1,
            EpisodeNumber = 1,
            Title = "Pilot",
            AirDate = new SimpleDate(2011, 4, 17),
            EndEpisode = (int?)null
        });
        XDocument.Load(Path.ChangeExtension(first.NewPath!, ".nfo")).Root!.Element("plot")!.Value
            .Should().Be("It begins.");
        var pair = await reader.SearchEpisodeByFileAsync(second.NewPath!);
        pair!.EpisodeNumber.Should().Be(2);
        pair.EndEpisode.Should().Be(3);
        // TMDb calls episode 2 something else, so its plot may belong to a different episode.
        XDocument.Load(Path.ChangeExtension(second.NewPath!, ".nfo")).Root!.Element("plot").Should().BeNull();
    }

    [Theory]
    [InlineData("poster.png")]
    [InlineData("folder.jpg")]
    [InlineData("Heat & Dust (1983)-poster.webp")]
    public async Task Poster_AlreadyThereUnderAnyKnownName_SavesNothing(string existing)
    {
        var video = await RenameAsync("Heat & Dust (1983)/Heat & Dust (1983).mkv", Movie());
        var path = Path.Combine(Path.GetDirectoryName(video.NewPath!)!, existing);
        await File.WriteAllTextAsync(path, "mine");

        await SaveAsync(video, "poster");

        Files().Should().HaveCount(2);
        (await File.ReadAllTextAsync(path)).Should().Be("mine");
        _tmdb.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("movie.nfo")]
    [InlineData("Heat & Dust (1983).nfo")]
    public async Task Nfo_AlreadyThere_StaysAsItIs(string existing)
    {
        var video = await RenameAsync("Heat & Dust (1983)/Heat & Dust (1983).mkv", Movie());
        var path = Path.Combine(Path.GetDirectoryName(video.NewPath!)!, existing);
        await File.WriteAllTextAsync(path, "mine");

        await SaveAsync(video, "nfo");

        Files().Should().HaveCount(2);
        (await File.ReadAllTextAsync(path)).Should().Be("mine");
    }

    [Fact]
    public async Task SharedFolder_KeepsShowFilesOutAndIgnoresPicturesOfOthers()
    {
        await RenameAsync("Mixed/poster.jpg", Movie());
        var episode = await RenameAsync("Mixed/The Show S01E01.mkv", Episode());
        var movie = await RenameAsync("Mixed/Heat & Dust.mkv", Movie());

        await SaveAsync(episode);
        await SaveAsync(movie);

        Files().Should().BeEquivalentTo(
            "Mixed/poster.jpg",
            "Mixed/The Show S01E01.mkv",
            "Mixed/The Show S01E01.nfo",
            "Mixed/Heat & Dust.mkv",
            "Mixed/Heat & Dust.nfo",
            "Mixed/Heat & Dust-poster.jpg",
            "Mixed/Heat & Dust-fanart.jpg");
    }

    [Fact]
    public async Task Undo_Session_RemovesOnlyUnchangedAddedFiles()
    {
        var video = await RenameAsync("Heat & Dust (1983)/Heat & Dust (1983).mkv", Movie());
        await SaveAsync(video);
        var nfo = Path.ChangeExtension(video.NewPath!, ".nfo");
        await File.AppendAllTextAsync(nfo, "<!-- edited by the user -->");

        var journal = await _undo.GetJournalAsync();
        journal.Should().HaveCount(4);
        journal.Select(entry => entry.SessionId).Distinct().Should().ContainSingle();
        await _undo.UndoSessionAsync(journal[0].SessionId);

        File.Exists(video.OriginalPath).Should().BeTrue();
        Files().Should().Equal("Heat & Dust (1983)/Heat & Dust (1983).nfo");
    }

    [Fact]
    public async Task WithoutKey_SavesShortNfoAndReportsArtworkAsUnavailable()
    {
        _tmdb.Config.TmdbApiKey = string.Empty;
        var video = await RenameAsync("Heat & Dust (1983)/Heat & Dust (1983).mkv", Movie());

        var outcomes = await SaveAsync(video);

        outcomes.Should().BeEquivalentTo(
        [
            new PostProcessActionOutcome("nfo", true),
            new PostProcessActionOutcome("poster", false),
            new PostProcessActionOutcome("background", false)
        ]);
        (await new NfoMetadataProvider().SearchByFileAsync(video.NewPath!))[0].TmdbId.Should().Be(42);
        _tmdb.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ServiceDown_SavesShortNfoAndNoPictures()
    {
        _tmdb.IsDown = true;
        var video = await RenameAsync("Heat & Dust (1983)/Heat & Dust (1983).mkv", Movie());

        var outcomes = await SaveAsync(video);

        outcomes.Where(outcome => outcome.Success).Should().ContainSingle(outcome => outcome.ActionName == "nfo");
        Files().Should().HaveCount(2);
    }

    [Fact]
    public async Task DownloadIsNotAPicture_SavesNothing()
    {
        _tmdb.Picture = "<html>Sorry</html>";
        var video = await RenameAsync("Heat & Dust (1983)/Heat & Dust (1983).mkv", Movie());

        var outcomes = await SaveAsync(video, "poster");

        outcomes.Should().ContainSingle(outcome => !outcome.Success && outcome.Reason!.Contains("isn't a picture"));
        Files().Should().ContainSingle();
    }

    [Fact]
    public async Task DownloadOverTheLimit_SavesNothing()
    {
        _tmdb.Picture = Jpeg + new string('x', (int)HttpResponseLimits.Picture);
        var video = await RenameAsync("Heat & Dust (1983)/Heat & Dust (1983).mkv", Movie());

        var outcomes = await SaveAsync(video, "poster");

        outcomes.Should().ContainSingle(outcome => outcome.ActionName == "poster" && !outcome.Success);
        Files().Should().ContainSingle();
    }

    [Fact]
    public async Task CompanionFile_IsIgnored()
    {
        var subtitle = await RenameAsync("Heat & Dust (1983)/Heat & Dust (1983).en.srt", Movie());

        await SaveAsync(subtitle);

        Files().Should().ContainSingle();
    }

    private Task<IReadOnlyList<PostProcessActionOutcome>> SaveAsync(
        FileOrganizationResult video,
        params string[] names)
    {
        var writer = new AddedFileWriter(_undo, _undo);
        var http = new MediaMatchHttpClient(
            new HttpClient(_tmdb, disposeHandler: false), NullLogger<MediaMatchHttpClient>.Instance, maxRetries: 0);
        var cache = new MetadataCache(new MemoryCache(new MemoryCacheOptions()), 60);
        var artwork = new TmdbArtworkProvider(
            http, cache, _tmdb.Config, NullLogger<TmdbArtworkProvider>.Instance);
        IPostProcessAction[] actions =
        [
            new NfoSaveAction(
                artwork,
                new TmdbMovieProvider(http, cache, _tmdb.Config, NullLogger<TmdbMovieProvider>.Instance),
                new TmdbEpisodeProvider(http, cache, _tmdb.Config, NullLogger<TmdbEpisodeProvider>.Instance),
                writer),
            new ArtworkSaveAction(ArtworkType.Poster, artwork, http, writer),
            new ArtworkSaveAction(ArtworkType.Fanart, artwork, http, writer)
        ];
        return new PostProcessPipeline(actions)
            .ExecuteAsync(video, names.Length == 0 ? null : names.ToHashSet());
    }

    private async Task<FileOrganizationResult> RenameAsync(string name, MatchIdentity identity)
    {
        var source = Path.Combine(_root, Path.GetFileName(name));
        var target = Path.Combine(_root, "library", name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllTextAsync(source, "video");
        File.Move(source, target);
        await _undo.RecordAsync([new UndoEntry(source, target, DateTimeOffset.UtcNow, identity.MediaType)]);
        return new(source, target, 0.9f, identity.MediaType, [], true, identity);
    }

    private IEnumerable<string> Files()
    {
        var library = Path.Combine(_root, "library");
        return Directory.GetFiles(library, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(library, path).Replace('\\', '/'));
    }

    public void Dispose()
    {
        _undo.Dispose();
        _tmdb.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private sealed class FakeTmdb : HttpMessageHandler
    {
        private static readonly Dictionary<string, string> _answers = new()
        {
            ["/3/movie/42"] = """
                {"id":42,"title":"Heat and Dust","imdb_id":"tt0084058","overview":"A <plot>.","vote_average":6.5,
                 "release_date":"1983-01-01","runtime":133,"genres":[{"name":"Drama"}],
                 "credits":{"cast":[{"id":1,"name":"Julie Christie","character":"Anne","order":0}],"crew":[]}}
                """,
            ["/3/find/777"] = """{"movie_results":[],"tv_results":[{"id":7}]}""",
            ["/3/tv/7"] = """
                {"id":7,"name":"The Show","overview":"About.","first_air_date":"2011-04-17",
                 "external_ids":{"imdb_id":"tt0944947","tvdb_id":777}}
                """,
            ["/3/tv/7/season/1/episode/1"] = """{"name":"pilot","overview":"It begins.","air_date":"2011-04-17"}""",
            ["/3/tv/7/season/1/episode/2"] = """{"name":"Another","overview":"Wrong."}"""
        };

        private const string Images = """
            {"posters":[{"file_path":"/german.jpg","iso_639_1":"de"},{"file_path":null,"iso_639_1":"en"},
                        {"file_path":"/english.jpg","iso_639_1":"en"}],
             "backdrops":[{"file_path":"/titled.jpg","iso_639_1":"en"},{"file_path":"/textless.jpg","iso_639_1":null}]}
            """;

        public ApiConfiguration Config { get; } = new()
        {
            TmdbApiKey = "key",
            TmdbBaseUrl = "https://tmdb.test/3",
            TmdbImageBaseUrl = "https://images.test/original",
            Language = "en-US"
        };

        public bool IsDown { get; set; }

        public string Picture { get; set; } = Jpeg;

        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            if (IsDown)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            if (request.RequestUri.Host == "images.test")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.Latin1.GetBytes(Picture))
                });
            }

            var answer = path.EndsWith("/images") ? Images : _answers.GetValueOrDefault(path);
            return Task.FromResult(answer is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(answer, Encoding.UTF8, "application/json")
                });
        }
    }
}
