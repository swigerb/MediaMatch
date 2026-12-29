using System.Net;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class MusicBrainzProviderTests
{
    private const string RecordingId = "b1a9c0e9-d987-4042-ae91-78d6a3267d69";

    private static MusicBrainzProvider CreateProvider(Mock<HttpMessageHandler> handler) => new(
        new MediaMatchHttpClient(new HttpClient(handler.Object), NullLogger<MediaMatchHttpClient>.Instance, maxRetries: 0),
        new MetadataCache(new MemoryCache(new MemoryCacheOptions())));

    private static Mock<HttpMessageHandler> CreateHandler(string responseContent, HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(status)
            {
                Content = new StringContent(responseContent, System.Text.Encoding.UTF8, "application/json")
            });
        return handler;
    }

    [Fact]
    public void Name_ShouldBeMusicBrainz()
    {
        var handler = CreateHandler("{}");
        var provider = CreateProvider(handler);
        provider.Name.Should().Be("MusicBrainz");
    }

    [Fact]
    public async Task SearchAsync_WithResults_ReturnsMusicTracks()
    {
        var response = JsonSerializer.Serialize(new
        {
            recordings = new[]
            {
                new
                {
                    id = "abc-123",
                    title = "Bohemian Rhapsody",
                    length = 354000,
                    // Note: JSON property name is "artist-credit" but we serialize with plain key
                }
            }
        });

        // Use a more realistic response that matches the internal DTO
        var json = """
        {
            "recordings": [
                {
                    "id": "abc-123",
                    "title": "Bohemian Rhapsody",
                    "length": 354000,
                    "artist-credit": [
                        { "artist": { "name": "Queen" } }
                    ],
                    "releases": [
                        {
                            "title": "A Night at the Opera",
                            "date": "1975-11-21",
                            "media": [
                                {
                                    "position": 1,
                                    "track": [ { "position": 11 } ]
                                }
                            ]
                        }
                    ]
                }
            ]
        }
        """;

        var handler = CreateHandler(json);
        var provider = CreateProvider(handler);

        var results = await provider.SearchAsync("Queen", "Bohemian Rhapsody");
        results.Should().HaveCount(1);
        results[0].Title.Should().Be("Bohemian Rhapsody");
        results[0].Artist.Should().Be("Queen");
        results[0].Album.Should().Be("A Night at the Opera");
        results[0].Year.Should().Be(1975);
        results[0].TrackNumber.Should().Be(11);
        results[0].DiscNumber.Should().Be(1);
    }

    [Fact]
    public async Task SearchAsync_EmptyRecordings_ReturnsEmpty()
    {
        var json = """{ "recordings": [] }""";
        var handler = CreateHandler(json);
        var provider = CreateProvider(handler);

        var results = await provider.SearchAsync("Unknown", "Nothing");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_NullRecordings_ReturnsEmpty()
    {
        var json = """{ "recordings": null }""";
        var handler = CreateHandler(json);
        var provider = CreateProvider(handler);

        var results = await provider.SearchAsync("Unknown", "Nothing");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_HttpError_ReturnsEmpty()
    {
        var handler = CreateHandler("error", HttpStatusCode.InternalServerError);
        var provider = CreateProvider(handler);

        var results = await provider.SearchAsync("Foo", "Bar");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_RecordingWithoutArtist_IsFilteredOut()
    {
        var json = """
        {
            "recordings": [
                {
                    "id": "xyz",
                    "title": "Instrumental",
                    "artist-credit": [],
                    "releases": []
                }
            ]
        }
        """;

        var handler = CreateHandler(json);
        var provider = CreateProvider(handler);

        var results = await provider.SearchAsync("Unknown", "Instrumental");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task LookupAsync_AlwaysReturnsNull()
    {
        var handler = CreateHandler("{}");
        var provider = CreateProvider(handler);

        var result = await provider.LookupAsync("fingerprint", 300);
        result.Should().BeNull();
    }

    [Fact]
    public async Task SearchAsync_DurationConversion_MillisToSeconds()
    {
        var json = """
        {
            "recordings": [
                {
                    "id": "d1",
                    "title": "Song",
                    "length": 240000,
                    "artist-credit": [ { "artist": { "name": "Artist" } } ],
                    "releases": [ { "title": "Album", "date": "2020" } ]
                }
            ]
        }
        """;

        var handler = CreateHandler(json);
        var provider = CreateProvider(handler);

        var results = await provider.SearchAsync("Artist", "Song");
        results[0].Duration.Should().Be(240); // 240000ms / 1000
    }

    private const string SongOnSeveralReleases = """
        {
            "id": "b1a9c0e9-d987-4042-ae91-78d6a3267d69",
            "title": "Under Pressure",
            "length": 248000,
            "artist-credit": [
                { "name": "Queen", "joinphrase": " & " },
                { "name": "David Bowie", "joinphrase": " feat. " },
                { "name": "Guest", "joinphrase": "" }
            ],
            "releases": [
                {
                    "id": "1", "title": "Under Pressure", "status": "Official", "date": "1981-10-26",
                    "release-group": { "primary-type": "Single", "first-release-date": "1981-10-26" },
                    "media": [ { "position": 1, "tracks": [ { "position": 1 } ] } ]
                },
                {
                    "id": "2", "title": "Greatest Hits II", "status": "Official", "date": "1991-10-28",
                    "release-group": {
                        "primary-type": "Album", "secondary-types": [ "Compilation" ],
                        "first-release-date": "1991-10-28"
                    },
                    "media": [ { "position": 2, "tracks": [ { "position": 7 } ] } ]
                },
                {
                    "id": "3", "title": "Hot Space", "status": "Official", "date": "1982-05-21",
                    "artist-credit": [ { "name": "Queen", "joinphrase": "" } ],
                    "release-group": { "primary-type": "Album", "secondary-types": [], "first-release-date": "1982-05-21" },
                    "media": [ { "position": 1, "tracks": [ { "position": 11 } ] } ]
                }
            ]
        }
        """;

    [Fact]
    public async Task GetTrackAsync_WithoutAlbumHint_PrefersTheStudioAlbum()
    {
        var track = await CreateProvider(CreateHandler(SongOnSeveralReleases)).GetTrackAsync(RecordingId, null, default);

        track!.Artist.Should().Be("Queen & David Bowie");
        track.FeaturedArtists.Should().Equal("Guest");
        track.Album.Should().Be("Hot Space");
        track.AlbumArtist.Should().Be("Queen");
        track.TrackNumber.Should().Be(11);
        track.DiscNumber.Should().Be(1);
        track.Year.Should().Be(1982);
        track.Duration.Should().Be(248);
    }

    [Fact]
    public async Task GetTrackAsync_FolderNamesAnAlbum_PicksThatAlbum()
    {
        var track = await CreateProvider(CreateHandler(SongOnSeveralReleases))
            .GetTrackAsync(RecordingId, "1991 - Greatest Hits II [FLAC]", default);

        track!.Album.Should().Be("Greatest Hits II");
        track.DiscNumber.Should().Be(2);
        track.TrackNumber.Should().Be(7);
    }

    [Fact]
    public async Task GetTrackAsync_AskedTwice_CallsMusicBrainzOnce()
    {
        var handler = CreateHandler(SongOnSeveralReleases);
        var provider = CreateProvider(handler);

        await provider.GetTrackAsync(RecordingId, null, default);
        await provider.GetTrackAsync(RecordingId, "Greatest Hits II", default);

        handler.Protected().Verify("SendAsync", Times.Once(),
            ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());
    }

    [LiveMusicBrainzFact]
    public async Task GetTrackAsync_LiveMusicBrainz_ReturnsAlbumAndTrackNumber()
    {
        // MusicBrainz refuses requests without a user agent.
        using var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MediaMatch-tests/1.0 (https://github.com/swigerb/MediaMatch)");
        var provider = new MusicBrainzProvider(
            new MediaMatchHttpClient(client, NullLogger<MediaMatchHttpClient>.Instance),
            new MetadataCache(new MemoryCache(new MemoryCacheOptions())));

        var found = await provider.SearchAsync("Queen", "Bohemian Rhapsody");
        var track = await provider.GetTrackAsync(found[0].MusicBrainzId!, album: null, default);

        track!.Artist.Should().Be("Queen");
        track.Album.Should().NotBeNullOrEmpty();
        track.TrackNumber.Should().BePositive();
    }

    [Fact]
    public async Task GetTrackAsync_UnknownRecording_ReturnsNull()
    {
        var track = await CreateProvider(CreateHandler("{}", HttpStatusCode.NotFound))
            .GetTrackAsync(RecordingId, null, default);

        track.Should().BeNull();
    }

    private sealed class LiveMusicBrainzFactAttribute : FactAttribute
    {
        public LiveMusicBrainzFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("MEDIAMATCH_LIVE_TESTS") != "1")
                Skip = "Set MEDIAMATCH_LIVE_TESTS=1 to ask MusicBrainz itself.";
        }
    }
}
