using System.Net;
using System.Security.Authentication;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Actions;
using MediaMatch.Infrastructure.Configuration;
using Moq;

namespace MediaMatch.Infrastructure.Tests.Actions;

public sealed class MediaServerConnectionTesterTests
{
    private const string PlexAnswer = """{"MediaContainer":{"size":0}}""";

    [Theory]
    [InlineData(MediaServerKind.Plex, PlexAnswer, "http://nas/library/sections")]
    [InlineData(MediaServerKind.Jellyfin, "[]", "http://nas/Library/VirtualFolders")]
    public async Task TestAsync_ServerAnswers_OnlyReadsWithTheSignIn(
        MediaServerKind server, string answer, string url)
    {
        var http = new StubServer(_ => Answer(HttpStatusCode.OK, answer));

        (await http.TestAsync(server)).Should().BeNull();

        var request = http.Requests.Should().ContainSingle().Subject;
        request.Method.Should().Be(HttpMethod.Get);
        request.RequestUri!.ToString().Should().Be(url);
        if (server == MediaServerKind.Plex)
            request.Headers.GetValues("X-Plex-Token").Should().Equal("secret");
        else
            request.Headers.Authorization!.ToString().Should().Be("MediaBrowser Token=\"secret\"");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, MediaServerProblem.SignInRefused)]
    [InlineData(HttpStatusCode.Forbidden, MediaServerProblem.SignInRefused)]
    [InlineData(HttpStatusCode.NotFound, MediaServerProblem.NotFound)]
    [InlineData(HttpStatusCode.BadGateway, MediaServerProblem.ServerError)]
    public async Task TestAsync_ErrorStatus_NamesTheProblem(HttpStatusCode status, MediaServerProblem problem) =>
        (await new StubServer(_ => Answer(status, "")).TestAsync(MediaServerKind.Jellyfin))
            .Should().Be(new MediaServerFailure(problem, (int)status));

    [Theory]
    [InlineData("<html></html>")]
    [InlineData("")]
    [InlineData("[]")]
    public async Task TestAsync_SomethingElseAnswers_IsNotAccepted(string body) =>
        (await new StubServer(_ => Answer(HttpStatusCode.OK, body)).TestAsync(MediaServerKind.Plex))!
            .Problem.Should().Be(MediaServerProblem.UnexpectedAnswer);

    [Fact]
    public async Task TestAsync_NoConnection_TellsCertificateProblemsApart()
    {
        (await new StubServer(_ => throw new HttpRequestException(HttpRequestError.ConnectionError))
            .TestAsync(MediaServerKind.Plex))!.Problem.Should().Be(MediaServerProblem.Unreachable);
        (await new StubServer(_ => throw new HttpRequestException(
                HttpRequestError.SecureConnectionError, inner: new AuthenticationException()))
            .TestAsync(MediaServerKind.Plex))!.Problem.Should().Be(MediaServerProblem.InsecureConnection);
        (await new StubServer(_ => throw new TaskCanceledException())
            .TestAsync(MediaServerKind.Plex))!.Problem.Should().Be(MediaServerProblem.TimedOut);
    }

    [Fact]
    public async Task TestAsync_RedirectThatDropsTheSignIn_NamesTheRealAddress()
    {
        var failure = await new StubServer(request =>
        {
            // What the real handler does when it follows a redirect.
            request.RequestUri = new Uri("https://media.test/Library/VirtualFolders");
            var response = Answer(HttpStatusCode.Unauthorized, "");
            response.RequestMessage = request;
            return response;
        }).TestAsync(MediaServerKind.Jellyfin);

        failure.Should().Be(new MediaServerFailure(MediaServerProblem.Redirected, Address: "https://media.test"));
    }

    [Fact]
    public async Task TestAsync_InvalidInput_SendsNothing()
    {
        var http = new StubServer(_ => Answer(HttpStatusCode.OK, PlexAnswer));

        (await http.TestAsync(MediaServerKind.Plex, "nas"))!.Problem
            .Should().Be(MediaServerProblem.InvalidAddress);
        (await http.TestAsync(MediaServerKind.Plex, credential: "a\nb"))!.Problem
            .Should().Be(MediaServerProblem.InvalidCredential);
        http.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Refresher_AfterRename_UsesTheConnectionSavedSinceTheAppStarted(bool turnedOn)
    {
        var context = new MetadataRequestContext();
        var startup = new AppSettings();
        var live = new LiveProviderConfiguration(new ApiConfiguration(), startup, context);
        var http = new StubServer(request => Answer(
            request.RequestUri!.Host == "jellyfin" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK, ""));
        var saved = new AppSettings
        {
            RefreshMediaServersAfterRename = turnedOn,
            Plex = new() { Url = "http://plex", Token = "token" },
            Jellyfin = new() { Url = "http://jellyfin", ApiKey = "wrong" }
        };
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(saved);
        var refresher = new MediaServerRefresher(repository.Object, context,
        [
            new PlexRefreshAction(http.Client, startup.Plex, liveConfiguration: live),
            new JellyfinRefreshAction(http.Client, startup.Jellyfin, liveConfiguration: live)
        ]);

        var outcomes = await refresher.RefreshAsync([File("a", false), File("b", true), File("c", true)]);

        if (!turnedOn)
        {
            outcomes.Should().BeEmpty();
            http.Requests.Should().BeEmpty();
            return;
        }

        http.Requests.Select(request => request.RequestUri!.ToString()).Should().Equal(
            "http://plex/library/sections/all/refresh", "http://jellyfin/Library/Refresh");
        outcomes.Should().HaveCount(2);
        outcomes[0].Success.Should().BeTrue();
        outcomes[1].MediaServerFailure!.Problem.Should().Be(MediaServerProblem.SignInRefused);
        context.Settings.Should().BeNull();
    }

    private static FileOrganizationResult File(string name, bool success) =>
        new($"/in/{name}.mkv", $"/out/{name}.mkv", 1, MediaType.Movie, [], success);

    private static HttpResponseMessage Answer(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private sealed class StubServer(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler, IHttpClientFactory
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        public HttpClient Client => new(this, disposeHandler: false);

        public HttpClient CreateClient(string name) => Client;

        public Task<MediaServerFailure?> TestAsync(
            MediaServerKind server, string address = "http://nas", string credential = "secret") =>
            new MediaServerConnectionTester(this).TestAsync(server, address, credential);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }
}
