using System.Net;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class MusicIdentifierTests : IDisposable
{
    private const string FirstId = "b1a9c0e9-d987-4042-ae91-78d6a3267d69";
    private const string SecondId = "0d2a0b0c-5a3e-4b3c-9d0a-111111111111";
    private const string Fingerprint = """{"duration": 263.4, "fingerprint": "AQAA"}""";
    private const string Song = """
        { "id": "b1a9c0e9-d987-4042-ae91-78d6a3267d69", "title": "Karma Police",
          "artist-credit": [ { "name": "Radiohead" } ],
          "releases": [ { "id": "1", "title": "OK Computer", "media": [ { "position": 1, "tracks": [ { "position": 6 } ] } ] } ] }
        """;

    private readonly string _file = Path.GetTempFileName();
    private readonly Mock<IHelperToolLocator> _tools = new();
    private readonly Mock<IHelperToolRunner> _runner = new();
    private readonly StubHandler _handler = new();
    private readonly ApiKeySettings _keys = new() { AcoustIdApiKey = "app", AcoustIdUserKey = "user" };

    public MusicIdentifierTests()
    {
        _tools.Setup(tools => tools.Find(HelperTool.Fpcalc)).Returns("/tools/fpcalc");
        SetFpcalc(new HelperToolResult(HelperToolOutcome.Exited, 0, Fingerprint));
        _handler.MusicBrainz = Song;
    }

    public void Dispose() => File.Delete(_file);

    [Fact]
    public async Task IdentifyAsync_KnownSong_ReturnsItsMusicBrainzDetails()
    {
        _handler.AcoustId = Match(0.97, Recording(FirstId, "Karma Police", "Radiohead", 40));

        var result = await Create().IdentifyAsync(_file);

        result.Status.Should().Be(MusicIdentificationStatus.Identified);
        var song = result.Candidates.Should().ContainSingle().Which;
        song.Score.Should().BeApproximately(0.97f, 0.001f);
        song.Track.Album.Should().Be("OK Computer");
        song.Track.TrackNumber.Should().Be(6);
        _handler.Requests.Should().Contain(uri => uri.Contains("duration=263", StringComparison.Ordinal));
    }

    [Fact]
    public async Task IdentifyAsync_WithoutFpcalc_MakesNoRequest()
    {
        _tools.Setup(tools => tools.Find(HelperTool.Fpcalc)).Returns((string?)null);

        (await Create().IdentifyAsync(_file)).Status.Should().Be(MusicIdentificationStatus.ToolMissing);
        _handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task IdentifyAsync_WithoutKey_DoesNotReadTheSong()
    {
        _keys.AcoustIdUserKey = "";

        (await Create().IdentifyAsync(_file)).Status.Should().Be(MusicIdentificationStatus.UserKeyMissing);
        _runner.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData(HelperToolOutcome.Exited, "")]
    [InlineData(HelperToolOutcome.Exited, "{}")]
    [InlineData(HelperToolOutcome.TimedOut, "")]
    public async Task IdentifyAsync_FpcalcGivesNoFingerprint_IsUnreadable(HelperToolOutcome outcome, string output)
    {
        SetFpcalc(new HelperToolResult(outcome, 2, output));

        (await Create().IdentifyAsync(_file)).Status.Should().Be(MusicIdentificationStatus.Unreadable);
        _handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task IdentifyAsync_WeakMatch_IsNotRecognized()
    {
        _handler.AcoustId = Match(0.3, Recording(FirstId, "Karma Police", "Radiohead", 40));

        (await Create().IdentifyAsync(_file)).Status.Should().Be(MusicIdentificationStatus.NotRecognized);
    }

    [Fact]
    public async Task IdentifyAsync_RareWrongName_IsLeftOut()
    {
        _handler.AcoustId = Match(
            0.97,
            Recording(SecondId, "Wrong", "Someone", 1),
            Recording(FirstId, "Karma Police", "Radiohead", 40));

        (await Create().IdentifyAsync(_file)).Candidates.Should().ContainSingle()
            .Which.Track.Title.Should().Be("Karma Police");
    }

    [Fact]
    public async Task IdentifyAsync_TwoLikelyNames_OffersBothUnlessTheFileNameDecides()
    {
        _handler.AcoustId = Match(
            0.97,
            Recording(FirstId, "Karma Police", "Radiohead", 5),
            Recording(SecondId, "Other Song", "Someone", 4));

        (await Create().IdentifyAsync(_file)).Candidates.Select(song => song.Track.Title)
            .Should().Equal("Karma Police", "Other Song");
        (await Create().IdentifyAsync(_file, new MusicTrack("karma police", ""))).Candidates
            .Should().ContainSingle().Which.Track.Album.Should().Be("OK Computer");
    }

    [Fact]
    public async Task IdentifyAsync_MusicBrainzDown_IsUnavailable()
    {
        _handler.AcoustId = Match(0.97, Recording(FirstId, "Karma Police", "Radiohead", 40));
        _handler.MusicBrainz = null;

        (await Create().IdentifyAsync(_file)).Status.Should().Be(MusicIdentificationStatus.Unavailable);
    }

    [Fact]
    public async Task IdentifyAsync_SameFileTwice_ReadsAndAsksOnce()
    {
        _handler.AcoustId = Match(0.97, Recording(FirstId, "Karma Police", "Radiohead", 40));
        var identifier = Create();

        await identifier.IdentifyAsync(_file);
        await identifier.IdentifyAsync(_file);

        _runner.Invocations.Should().ContainSingle();
        _handler.Requests.Should().HaveCount(2);
    }

    private void SetFpcalc(HelperToolResult result) =>
        _runner
            .Setup(runner => runner.RunAsync(It.IsAny<HelperToolRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private MusicIdentifier Create()
    {
        var http = new MediaMatchHttpClient(new HttpClient(_handler, disposeHandler: false), NullLogger<MediaMatchHttpClient>.Instance, maxRetries: 0);
        var cache = new MetadataCache(new MemoryCache(new MemoryCacheOptions()));
        return new MusicIdentifier(
            _tools.Object,
            _runner.Object,
            new AcoustIdProvider(http, cache, _keys),
            new MusicBrainzProvider(http, cache),
            cache);
    }

    private static string Match(double score, params string[] recordings) =>
        FormattableString.Invariant(
            $$"""{ "status": "ok", "results": [ { "score": {{score}}, "recordings": [ {{string.Join(',', recordings)}} ] } ] }""");

    private static string Recording(string id, string title, string artist, int sources) =>
        $$"""{ "id": "{{id}}", "title": "{{title}}", "sources": {{sources}}, "artists": [ { "name": "{{artist}}" } ] }""";

    private sealed class StubHandler : HttpMessageHandler
    {
        public string AcoustId { get; set; } = """{ "status": "ok", "results": [] }""";
        public string? MusicBrainz { get; set; }
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            var body = request.RequestUri.Host == "api.acoustid.org" ? AcoustId : MusicBrainz;
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
