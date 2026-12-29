using System.Net;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Actions;
using MediaMatch.Infrastructure.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Actions;

public sealed class PlexRefreshActionTests
{
    private static PlexSettings ConfiguredSettings => new()
    {
        Url = "http://plex.test:32400",
        Token = "plex-token",
        LibrarySectionIds = ["1", "2"]
    };

    private static PlexSettings UnconfiguredSettings => new()
    {
        Url = "",
        Token = ""
    };

    private static FileOrganizationResult SuccessResult => new(
        @"C:\media\movie.mkv", @"C:\media\Movie (2024)\Movie (2024).mkv",
        0.95f, MediaType.Movie, Array.Empty<string>(), true);

    [Fact]
    public void Name_ShouldBePlexRefresh()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));
        var action = new PlexRefreshAction(new HttpClient(handler.Object), ConfiguredSettings);
        action.Name.Should().Be("plex-refresh");
    }

    [Fact]
    public void IsAvailable_WhenConfigured_ReturnsTrue()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));
        var action = new PlexRefreshAction(new HttpClient(handler.Object), ConfiguredSettings);
        action.IsAvailable.Should().BeTrue();
    }

    [Fact]
    public void IsAvailable_WhenNotConfigured_ReturnsFalse()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));
        var action = new PlexRefreshAction(new HttpClient(handler.Object), UnconfiguredSettings);
        action.IsAvailable.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_RefreshesAllConfiguredSections()
    {
        var capturedUrls = new List<string>();
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((req, _) =>
                capturedUrls.Add(req.RequestUri!.ToString()))
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));

        var action = new PlexRefreshAction(new HttpClient(handler.Object), ConfiguredSettings);
        await action.ExecuteAsync(SuccessResult);

        capturedUrls.Should().HaveCount(2);
        capturedUrls[0].Should().Contain("/library/sections/1/refresh");
        capturedUrls[1].Should().Contain("/library/sections/2/refresh");
    }

    [Fact]
    public async Task ExecuteAsync_SendsPlexToken()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.Is<HttpRequestMessage>(r =>
                    r.Headers.GetValues("X-Plex-Token").First() == "plex-token"),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));

        var action = new PlexRefreshAction(new HttpClient(handler.Object), ConfiguredSettings);
        await action.ExecuteAsync(SuccessResult);

        handler.Protected().Verify("SendAsync", Times.Exactly(2),
            ItExpr.Is<HttpRequestMessage>(r => r.Headers.Contains("X-Plex-Token")),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_WhenUnavailable_DoesNothing()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));

        var action = new PlexRefreshAction(new HttpClient(handler.Object), UnconfiguredSettings);
        await action.ExecuteAsync(SuccessResult);

        handler.Protected().Verify("SendAsync", Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteBatchAsync_500Files_SendsOneRequestPerSection()
    {
        var server = new FakeMediaServer(HttpStatusCode.OK);
        var action = new PlexRefreshAction(server.Client, ConfiguredSettings);

        await action.ExecuteBatchAsync([.. Enumerable.Repeat(SuccessResult, 500)]);

        server.Requests.Select(request => request.RequestUri!.AbsolutePath).Should().Equal(
            "/library/sections/1/refresh",
            "/library/sections/2/refresh");
    }

    [Fact]
    public async Task ExecuteBatchAsync_NoSectionConfigured_RefreshesEveryLibrary()
    {
        var server = new FakeMediaServer(HttpStatusCode.OK);
        var action = new PlexRefreshAction(server.Client, Settings());

        await action.ExecuteBatchAsync([SuccessResult]);

        server.Requests.Should().ContainSingle()
            .Which.RequestUri!.AbsolutePath.Should().Be("/library/sections/all/refresh");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "*refused the sign-in (HTTP 401)*")]
    [InlineData(HttpStatusCode.NotFound, "*did not find*(HTTP 404)*")]
    [InlineData(HttpStatusCode.InternalServerError, "*answered with an error (HTTP 500)*")]
    public async Task ExecuteBatchAsync_RequestNotAccepted_Throws(HttpStatusCode status, string message)
    {
        var action = new PlexRefreshAction(new FakeMediaServer(status).Client, Settings("1"));

        await action.Invoking(a => a.ExecuteBatchAsync([SuccessResult]))
            .Should().ThrowAsync<PostProcessActionException>().WithMessage(message);
    }

    [Fact]
    public async Task ExecuteBatchAsync_OneSectionFails_RefreshesTheOthersAndNamesTheFailure()
    {
        var server = new FakeMediaServer(request =>
            request.RequestUri!.AbsolutePath.Contains("/99/") ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        var action = new PlexRefreshAction(server.Client, Settings("99", "2"));

        var thrown = await action.Invoking(a => a.ExecuteBatchAsync([SuccessResult]))
            .Should().ThrowAsync<PostProcessActionException>();

        thrown.Which.Message.Should().Contain("Library 99").And.NotContain("Library 2");
        server.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task ExecuteBatchAsync_ServerUnreachable_ThrowsAfterOneAttempt()
    {
        var server = new FakeMediaServer(_ => throw new HttpRequestException("Connection refused"));
        var action = new PlexRefreshAction(server.Client, ConfiguredSettings);

        await action.Invoking(a => a.ExecuteBatchAsync([SuccessResult]))
            .Should().ThrowAsync<PostProcessActionException>().WithMessage("*could not be reached*");
        server.Requests.Should().ContainSingle("the other section is on the same server");
    }

    private static PlexSettings Settings(params string[] sections) => new()
    {
        Url = "http://plex.test:32400",
        Token = "plex-token",
        LibrarySectionIds = [.. sections]
    };
}

public sealed class JellyfinRefreshActionTests
{
    private static JellyfinSettings ConfiguredSettings => new()
    {
        Url = "http://jellyfin.test:8096",
        ApiKey = "jf-api-key"
    };

    private static FileOrganizationResult SuccessResult => new(
        @"C:\media\show.mkv", @"C:\media\Show\S01\Show S01E01.mkv",
        0.90f, MediaType.TvSeries, Array.Empty<string>(), true);

    [Fact]
    public void Name_ShouldBeJellyfinRefresh()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));
        var action = new JellyfinRefreshAction(new HttpClient(handler.Object), ConfiguredSettings);
        action.Name.Should().Be("jellyfin-refresh");
    }

    [Fact]
    public void IsAvailable_WhenConfigured_ReturnsTrue()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));
        var action = new JellyfinRefreshAction(new HttpClient(handler.Object), ConfiguredSettings);
        action.IsAvailable.Should().BeTrue();
    }

    [Fact]
    public void IsAvailable_MissingApiKey_ReturnsFalse()
    {
        var settings = new JellyfinSettings { Url = "http://localhost", ApiKey = "" };
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));
        var action = new JellyfinRefreshAction(new HttpClient(handler.Object), settings);
        action.IsAvailable.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_PostsToLibraryRefresh()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.Is<HttpRequestMessage>(r =>
                    r.Method == HttpMethod.Post &&
                    r.RequestUri!.ToString().Contains("/Library/Refresh")),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));

        var action = new JellyfinRefreshAction(new HttpClient(handler.Object), ConfiguredSettings);
        await action.ExecuteAsync(SuccessResult);

        handler.Protected().Verify("SendAsync", Times.Once(),
            ItExpr.Is<HttpRequestMessage>(r => r.RequestUri!.ToString().Contains("/Library/Refresh")),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteBatchAsync_SendsCurrentAuthorizationHeaderOnly()
    {
        var server = new FakeMediaServer(HttpStatusCode.NoContent);
        var action = new JellyfinRefreshAction(server.Client, ConfiguredSettings);

        await action.ExecuteBatchAsync([SuccessResult]);

        var request = server.Requests.Should().ContainSingle().Subject;
        request.Headers.Authorization!.ToString().Should().Be("MediaBrowser Token=\"jf-api-key\"");
        request.Headers.Should().ContainSingle("Jellyfin 12 refuses the older sign-in headers");
    }

    [Fact]
    public async Task ExecuteBatchAsync_500Files_SendsOneRequest()
    {
        var server = new FakeMediaServer(HttpStatusCode.NoContent);
        var action = new JellyfinRefreshAction(server.Client, ConfiguredSettings);

        await action.ExecuteBatchAsync([.. Enumerable.Repeat(SuccessResult, 500)]);

        server.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "*refused the sign-in (HTTP 401)*")]
    [InlineData(HttpStatusCode.Forbidden, "*refused the sign-in (HTTP 403)*")]
    [InlineData(HttpStatusCode.NotFound, "*did not find*(HTTP 404)*")]
    [InlineData(HttpStatusCode.InternalServerError, "*answered with an error (HTTP 500)*")]
    public async Task ExecuteBatchAsync_RequestNotAccepted_Throws(HttpStatusCode status, string message)
    {
        var action = new JellyfinRefreshAction(new FakeMediaServer(status).Client, ConfiguredSettings);

        await action.Invoking(a => a.ExecuteBatchAsync([SuccessResult]))
            .Should().ThrowAsync<PostProcessActionException>().WithMessage(message);
    }

    [Fact]
    public async Task ExecuteBatchAsync_ServerUnreachable_Throws()
    {
        var server = new FakeMediaServer(_ => throw new HttpRequestException("Down"));
        var action = new JellyfinRefreshAction(server.Client, ConfiguredSettings);

        await action.Invoking(a => a.ExecuteBatchAsync([SuccessResult]))
            .Should().ThrowAsync<PostProcessActionException>().WithMessage("*could not be reached*");
    }

    [Fact]
    public async Task ExecuteBatchAsync_Timeout_IsAFailureAndNotACancellation()
    {
        var server = new FakeMediaServer(_ => throw new TaskCanceledException("Timed out"));
        var action = new JellyfinRefreshAction(server.Client, ConfiguredSettings);

        await action.Invoking(a => a.ExecuteBatchAsync([SuccessResult]))
            .Should().ThrowAsync<PostProcessActionException>().WithMessage("*did not answer in time*");
    }

    [Fact]
    public async Task ExecuteBatchAsync_CallerCancels_PropagatesCancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var action = new JellyfinRefreshAction(
            new FakeMediaServer(HttpStatusCode.NoContent).Client, ConfiguredSettings);

        await action.Invoking(a => a.ExecuteBatchAsync([SuccessResult], cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ExecuteBatchAsync_AddressWithoutScheme_ThrowsWithoutSending()
    {
        var server = new FakeMediaServer(HttpStatusCode.NoContent);
        var action = new JellyfinRefreshAction(
            server.Client, new JellyfinSettings { Url = "jellyfin.test:8096", ApiKey = "key" });

        await action.Invoking(a => a.ExecuteBatchAsync([SuccessResult]))
            .Should().ThrowAsync<PostProcessActionException>().WithMessage("*address is not valid*");
        server.Requests.Should().BeEmpty();
    }
}

/// <summary>Records requests and answers them without a network.</summary>
internal sealed class FakeMediaServer(Func<HttpRequestMessage, HttpStatusCode> respond) : HttpMessageHandler
{
    public FakeMediaServer(HttpStatusCode status)
        : this(_ => status)
    {
    }

    public List<HttpRequestMessage> Requests { get; } = [];

    public HttpClient Client => new(this);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        return Task.FromResult(new HttpResponseMessage(respond(request)));
    }
}

public sealed class CustomScriptActionTests
{
    private static CustomScriptAction Create(string scriptPath) =>
        new(scriptPath, new HelperToolLocator(), new HelperToolRunner());

    [Fact]
    public async Task ExecuteAsync_Script_ReceivesTheFileName()
    {
        var folder = Directory.CreateTempSubdirectory("mediamatch_script_").FullName;
        try
        {
            var output = Path.Combine(folder, "it's done.txt");
            var script = Path.Combine(folder, "my script.ps1");
            await File.WriteAllTextAsync(script, OperatingSystem.IsWindows()
                ? "[IO.File]::WriteAllText((Join-Path $PSScriptRoot \"it's done.txt\"), $env:MEDIAMATCH_FILE)"
                : "printf %s \"$MEDIAMATCH_FILE\" > \"$(dirname \"$0\")/it's done.txt\"");
            var file = Path.Combine(folder, "Movie 'a' $b.mkv");

            await Create(script).ExecuteAsync(new FileOrganizationResult(
                file, file, 0.9f, MediaType.Movie, Array.Empty<string>(), true));

            (await File.ReadAllTextAsync(output)).Should().Be(file);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Name_ShouldBeCustomScript()
    {
        var action = Create("nonexistent.ps1");
        action.Name.Should().Be("custom-script");
    }

    [Fact]
    public void IsAvailable_ScriptNotExists_ReturnsFalse()
    {
        var action = Create(@"C:\nonexistent\path\script.ps1");
        action.IsAvailable.Should().BeFalse();
    }

    [Fact]
    public void IsAvailable_EmptyPath_ReturnsFalse()
    {
        var action = Create("");
        action.IsAvailable.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WhenUnavailable_DoesNotThrow()
    {
        var action = Create(@"C:\nonexistent\script.ps1");
        var result = new FileOrganizationResult(
            @"C:\test.mkv", @"C:\output\test.mkv",
            0.9f, MediaType.Movie, Array.Empty<string>(), true);

        await action.Invoking(a => a.ExecuteAsync(result))
            .Should().NotThrowAsync();
    }
}
