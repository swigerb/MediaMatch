using FluentAssertions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Providers;

namespace MediaMatch.Infrastructure.Tests.Providers;

/// <summary>
/// Tests for NfoMetadataProvider and XmlMetadataProvider non-file-I/O methods.
/// File-based methods require actual sidecar files on disk.
/// </summary>
public sealed class LocalMetadataProviderTests
{
    // ── NfoMetadataProvider ──────────────────────────────────────

    [Fact]
    public void NfoMetadataProvider_Name_IsNFO()
    {
        var provider = new NfoMetadataProvider();
        provider.Name.Should().Be("NFO");
    }

    [Fact]
    public async Task NfoMetadataProvider_MovieSearchAsync_ReturnsEmpty()
    {
        IMovieProvider provider = new NfoMetadataProvider();
        var results = await provider.SearchAsync("any query");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task NfoMetadataProvider_MovieSearchAsync_WithYear_ReturnsEmpty()
    {
        IMovieProvider provider = new NfoMetadataProvider();
        var results = await provider.SearchAsync("movie", 2024);
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task NfoMetadataProvider_GetMovieInfoAsync_ReturnsMinimalInfo()
    {
        var provider = new NfoMetadataProvider();
        var movie = new Movie("Test Movie", 2024);
        var info = await provider.GetMovieInfoAsync(movie);

        info.Name.Should().Be("Test Movie");
        info.Year.Should().Be(2024);
        info.Genres.Should().BeEmpty();
        info.Cast.Should().BeEmpty();
        info.Crew.Should().BeEmpty();
    }

    [Fact]
    public async Task NfoMetadataProvider_EpisodeSearchAsync_ReturnsEmpty()
    {
        IEpisodeProvider provider = new NfoMetadataProvider();
        var results = await provider.SearchAsync("any show");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task NfoMetadataProvider_GetEpisodesAsync_ReturnsEmpty()
    {
        var provider = new NfoMetadataProvider();
        var series = new SearchResult("Test Show", 1);
        var episodes = await provider.GetEpisodesAsync(series);
        episodes.Should().BeEmpty();
    }

    [Fact]
    public async Task NfoMetadataProvider_GetSeriesInfoAsync_ReturnsMinimalInfo()
    {
        var provider = new NfoMetadataProvider();
        var series = new SearchResult("Test Show", 1);
        var info = await provider.GetSeriesInfoAsync(series);

        info.Name.Should().Be("Test Show");
    }

    [Fact]
    public async Task NfoMetadataProvider_SearchByFile_NonexistentPath_ReturnsEmpty()
    {
        var provider = new NfoMetadataProvider();
        var results = await provider.SearchByFileAsync(@"C:\nonexistent\path\movie.mkv");
        results.Should().BeEmpty();
    }

    // ── XmlMetadataProvider ─────────────────────────────────────

    [Fact]
    public void XmlMetadataProvider_Name_IsXML()
    {
        var provider = new XmlMetadataProvider();
        provider.Name.Should().Be("XML");
    }

    [Fact]
    public async Task XmlMetadataProvider_MovieSearchAsync_ReturnsEmpty()
    {
        IMovieProvider provider = new XmlMetadataProvider();
        var results = await provider.SearchAsync("any query");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task XmlMetadataProvider_MovieSearchAsync_WithYear_ReturnsEmpty()
    {
        IMovieProvider provider = new XmlMetadataProvider();
        var results = await provider.SearchAsync("movie", 2024);
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task XmlMetadataProvider_GetMovieInfoAsync_ReturnsMinimalInfo()
    {
        var provider = new XmlMetadataProvider();
        var movie = new Movie("Another Movie", 2023);
        var info = await provider.GetMovieInfoAsync(movie);

        info.Name.Should().Be("Another Movie");
        info.Year.Should().Be(2023);
    }

    [Fact]
    public async Task XmlMetadataProvider_GetEpisodesAsync_ReturnsEmpty()
    {
        var provider = new XmlMetadataProvider();
        var series = new SearchResult("Test Series", 1);
        var episodes = await provider.GetEpisodesAsync(series);
        episodes.Should().BeEmpty();
    }

    [Fact]
    public async Task XmlMetadataProvider_GetSeriesInfoAsync_ReturnsMinimalInfo()
    {
        var provider = new XmlMetadataProvider();
        var series = new SearchResult("Test Series", 1);
        var info = await provider.GetSeriesInfoAsync(series);

        info.Name.Should().Be("Test Series");
    }

    [Fact]
    public async Task XmlMetadataProvider_SearchByFile_NonexistentPath_ReturnsEmpty()
    {
        var provider = new XmlMetadataProvider();
        var results = await provider.SearchByFileAsync(@"C:\nonexistent\path\movie.mkv");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task NfoMetadataProvider_ValidMovieSidecar_ReturnsIdentity()
    {
        var dir = Directory.CreateTempSubdirectory("mediamatch_nfo_");
        try
        {
            var media = Path.Combine(dir.FullName, "movie.mkv");
            await File.WriteAllTextAsync(
                Path.Combine(dir.FullName, "movie.nfo"),
                "<movie><title>Local Movie</title><year>2024</year><runtime>135</runtime></movie>");

            var provider = new NfoMetadataProvider();
            var movies = await provider.SearchByFileAsync(media);
            var info = await provider.GetMovieInfoByFileAsync(media);

            movies.Should().ContainSingle().Which.Name.Should().Be("Local Movie");
            info.Should().NotBeNull();
            info!.Year.Should().Be(2024);
            info.Runtime.Should().Be(135);
        }
        finally
        {
            Directory.Delete(dir.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task NfoMetadataProvider_UniqueIds_PropagatesNormalizedExternalIds()
    {
        var dir = Directory.CreateTempSubdirectory("mediamatch_nfo_ids_");
        try
        {
            var media = Path.Combine(dir.FullName, "movie.mkv");
            await File.WriteAllTextAsync(
                Path.Combine(dir.FullName, "movie.nfo"),
                """
                <movie>
                  <title>Local Movie</title>
                  <year>2024</year>
                  <uniqueid type="imdb">1234567</uniqueid>
                  <uniqueid type="tmdb">42</uniqueid>
                  <uniqueid type="tvdb">84</uniqueid>
                  <uniqueid type="tvmaze">168</uniqueid>
                </movie>
                """);
            var provider = new NfoMetadataProvider();

            var movie = (await provider.SearchByFileAsync(media)).Single();
            var info = await provider.GetMovieInfoByFileAsync(media);

            movie.ExternalIds.Should().Be(new ExternalIds(
                "tt1234567",
                "42",
                "84",
                "168"));
            info!.ExternalIds.Should().Be(movie.ExternalIds);
        }
        finally
        {
            Directory.Delete(dir.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task NfoMetadataProvider_MovieSidecarWithoutYear_ReturnsIncompleteIdentity()
    {
        var dir = Directory.CreateTempSubdirectory("mediamatch_nfo_year_");
        try
        {
            var media = Path.Combine(dir.FullName, "movie.mkv");
            await File.WriteAllTextAsync(
                Path.Combine(dir.FullName, "movie.nfo"),
                "<movie><title>Unknown Year Movie</title><plot>Keep the metadata incomplete.</plot></movie>");
            var provider = new NfoMetadataProvider();

            var movies = await provider.SearchByFileAsync(media);
            var info = await provider.GetMovieInfoByFileAsync(media);

            movies.Should().BeEmpty();
            info.Should().BeNull();
        }
        finally
        {
            Directory.Delete(dir.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task NfoMetadataProvider_EpisodeSidecar_RequiresNumberingAndCarriesRange()
    {
        var dir = Directory.CreateTempSubdirectory("mediamatch_nfo_episode_");
        try
        {
            var media = Path.Combine(dir.FullName, "Show.S02E03E04.mkv");
            await File.WriteAllTextAsync(
                Path.Combine(dir.FullName, "Show.S02E03E04.nfo"),
                """
                <episodedetails>
                  <showtitle>Show</showtitle>
                  <season>2</season>
                  <episode>3</episode>
                  <episode>4</episode>
                  <title>Parts One and Two</title>
                </episodedetails>
                """);
            var missingNumbering = Path.Combine(dir.FullName, "Missing.S01E01.mkv");
            await File.WriteAllTextAsync(
                Path.Combine(dir.FullName, "Missing.S01E01.nfo"),
                "<episodedetails><showtitle>Missing</showtitle><title>Pilot</title></episodedetails>");
            var provider = new NfoMetadataProvider();

            var episode = await provider.SearchEpisodeByFileAsync(media);
            var missing = await provider.SearchEpisodeByFileAsync(missingNumbering);

            episode.Should().NotBeNull();
            episode!.Season.Should().Be(2);
            episode.EpisodeNumber.Should().Be(3);
            episode.EndEpisode.Should().Be(4);
            missing.Should().BeNull();
        }
        finally
        {
            Directory.Delete(dir.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task XmlMetadataProvider_PlexMovie_ConvertsDurationFromMilliseconds()
    {
        var dir = Directory.CreateTempSubdirectory("mediamatch_xml_");
        try
        {
            var media = Path.Combine(dir.FullName, "movie.mkv");
            await File.WriteAllTextAsync(
                Path.Combine(dir.FullName, "movie.xml"),
                """
                <MediaContainer>
                  <Video type="movie" title="Local Movie" year="2024" duration="8100000">
                    <Genre tag="Drama"/>
                  </Video>
                </MediaContainer>
                """);
            var provider = new XmlMetadataProvider();

            var movies = await provider.SearchByFileAsync(media);
            var info = await provider.GetMovieInfoByFileAsync(media);

            movies.Should().ContainSingle().Which.Year.Should().Be(2024);
            info.Should().NotBeNull();
            info!.Runtime.Should().Be(135);
            info.Genres.Should().ContainSingle().Which.Should().Be("Drama");
        }
        finally
        {
            Directory.Delete(dir.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task XmlMetadataProvider_EpisodeRange_RequiresIdentityFields()
    {
        var dir = Directory.CreateTempSubdirectory("mediamatch_xml_episode_");
        try
        {
            var valid = Path.Combine(dir.FullName, "valid.mkv");
            await File.WriteAllTextAsync(
                Path.Combine(dir.FullName, "valid.xml"),
                """
                <Episode>
                  <showtitle>Show</showtitle>
                  <season>1</season>
                  <episode>5-7</episode>
                  <title>Three Part Story</title>
                </Episode>
                """);
            var invalid = Path.Combine(dir.FullName, "invalid.mkv");
            await File.WriteAllTextAsync(
                Path.Combine(dir.FullName, "invalid.xml"),
                "<Episode><showtitle>Show</showtitle><title>Missing number</title></Episode>");
            var provider = new XmlMetadataProvider();

            var episode = await provider.SearchEpisodeByFileAsync(valid);
            var missing = await provider.SearchEpisodeByFileAsync(invalid);

            episode.Should().NotBeNull();
            episode!.EpisodeNumber.Should().Be(5);
            episode.EndEpisode.Should().Be(7);
            missing.Should().BeNull();
        }
        finally
        {
            Directory.Delete(dir.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task LocalMetadataProviders_UnrelatedXmlRoot_ReturnNoMatch()
    {
        var dir = Directory.CreateTempSubdirectory("mediamatch_unrelated_xml_");
        try
        {
            var media = Path.Combine(dir.FullName, "movie.mkv");
            await File.WriteAllTextAsync(
                Path.Combine(dir.FullName, "movie.xml"),
                "<Library><Video title=\"Unrelated\" year=\"2024\"/></Library>");
            var provider = new XmlMetadataProvider();

            var movie = await provider.SearchByFileAsync(media);
            var episode = await provider.SearchEpisodeByFileAsync(media);

            movie.Should().BeEmpty();
            episode.Should().BeNull();
        }
        finally
        {
            Directory.Delete(dir.FullName, recursive: true);
        }
    }

    [Theory]
    [InlineData("nfo")]
    [InlineData("xml")]
    public async Task LocalMetadataProviders_ExternalEntityDeclaration_ReturnsNoMatch(string extension)
    {
        var dir = Directory.CreateTempSubdirectory("mediamatch_dtd_");
        try
        {
            var secretPath = Path.Combine(dir.FullName, "secret.txt");
            await File.WriteAllTextAsync(secretPath, "Malicious Entity Expansion");
            var media = Path.Combine(dir.FullName, "movie.mkv");
            var rootName = extension == "nfo" ? "movie" : "Movie";
            await File.WriteAllTextAsync(
                Path.Combine(dir.FullName, $"movie.{extension}"),
                $"""
                <!DOCTYPE {rootName} [
                  <!ENTITY exposed SYSTEM "{new Uri(secretPath).AbsoluteUri}">
                ]>
                <{rootName} title="&exposed;" year="2024"/>
                """);
            ILocalMetadataProvider provider = extension == "nfo"
                ? new NfoMetadataProvider()
                : new XmlMetadataProvider();

            var movies = await provider.SearchByFileAsync(media);
            var info = await provider.GetMovieInfoByFileAsync(media);

            movies.Should().BeEmpty();
            info.Should().BeNull();
        }
        finally
        {
            Directory.Delete(dir.FullName, recursive: true);
        }
    }
}
