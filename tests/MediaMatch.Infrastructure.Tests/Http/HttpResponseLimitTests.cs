using System.Net;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Tests.Http;

public sealed class HttpResponseLimitTests
{
    private const string Url = "https://api.test.local/item";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetStreamAsync_ReplyAtLimit_ReturnsWholeReply(bool statesLength)
    {
        var body = new CountingBody(1000);
        var sut = CreateClient(new Handler(_ => body.ToResponse(statesLength)));

        await using var stream = await sut.GetStreamAsync(Url, maxBytes: 1000);

        stream!.Length.Should().Be(1000);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetStreamAsync_ReplyOverLimit_StopsReadingAndIsNotRetried(bool statesLength)
    {
        var body = new CountingBody(50_000_000);
        var handler = new Handler(_ => body.ToResponse(statesLength));
        var diagnostics = new ProviderFailureDiagnostics();
        var sut = CreateClient(handler, diagnostics);
        using var scope = diagnostics.BeginScope(captureUnavailable: true);

        var act = () => sut.GetStreamAsync(Url, maxBytes: 1_000_000);

        var failure = (await act.Should().ThrowAsync<HttpRequestException>()).Which;
        failure.HttpRequestError.Should().Be(HttpRequestError.ConfigurationLimitExceeded);
        failure.Message.Should().Contain("TMDB");
        handler.Requests.Should().Be(1);
        body.BytesRead.Should().BeLessThan(statesLength ? 1 : 2_000_000);
        scope.Failures.Should().ContainSingle()
            .Which.Should().Be(new ProviderFailure("TMDB", ProviderFailureKind.ReplyTooLarge));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetStringAsync_ReplyOverMetadataLimit_IsRefused(bool statesLength)
    {
        var body = new CountingBody(HttpResponseLimits.Metadata + 1);
        var sut = CreateClient(new Handler(_ => body.ToResponse(statesLength)));

        var act = () => sut.GetStringAsync(Url);

        (await act.Should().ThrowAsync<HttpRequestException>())
            .Which.HttpRequestError.Should().Be(HttpRequestError.ConfigurationLimitExceeded);
    }

    [Fact]
    public async Task ProviderClient_RepeatedOversizedReplies_DoNotPauseProvider()
    {
        var handler = new Handler(_ => new CountingBody(HttpResponseLimits.Metadata + 1).ToResponse(statesLength: true));
        await using var services = CreateServices(ProviderHttpClientNames.Tmdb, handler);
        var client = ProviderHttpClients.CreateClient(services, ProviderHttpClientNames.Tmdb);

        for (var file = 0; file < 10; file++)
        {
            var act = () => client.GetStringAsync(Url);
            (await act.Should().ThrowAsync<HttpRequestException>())
                .Which.Should().NotBeOfType<ProviderPausedException>();
        }

        handler.Requests.Should().Be(10);
        services.GetRequiredService<ProviderOutageTracker>()
            .IsPaused(ProviderHttpClientNames.Tmdb, new Uri(Url)).Should().BeFalse();
    }

    [Fact]
    public async Task ProviderClient_OversizedHeaders_AreNotRetriedAndDoNotPauseProvider()
    {
        var handler = new Handler(_ => throw new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded));
        await using var services = CreateServices(ProviderHttpClientNames.Tmdb, handler);
        var client = ProviderHttpClients.CreateClient(services, ProviderHttpClientNames.Tmdb);

        for (var file = 0; file < 10; file++)
        {
            var act = () => client.GetStringAsync(Url);
            await act.Should().ThrowAsync<HttpRequestException>();
        }

        handler.Requests.Should().Be(10);
        services.GetRequiredService<ProviderOutageTracker>()
            .IsPaused(ProviderHttpClientNames.Tmdb, new Uri(Url)).Should().BeFalse();
    }

    [Theory]
    [InlineData("OpenAI")]
    [InlineData("MusicBrainz")]
    [InlineData("Plex")]
    [InlineData(ProviderHttpClientNames.Omdb)]
    public async Task FactoryClient_ReplyOverMetadataLimit_IsRefused(string name)
    {
        var handler = new Handler(_ => new CountingBody(HttpResponseLimits.Metadata + 1).ToResponse(statesLength: false));
        await using var services = CreateServices(name, handler);
        using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(name);

        var act = () => client.GetAsync(Url);

        (await act.Should().ThrowAsync<HttpRequestException>())
            .Which.HttpRequestError.Should().Be(HttpRequestError.ConfigurationLimitExceeded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpenSubtitlesDownload_SubtitleOverLimit_IsReportedByName(bool statesLength)
    {
        var handler = new Handler(request => request.Method == HttpMethod.Post
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"link":"https://download.test/file.srt"}""")
            }
            : new CountingBody(HttpResponseLimits.Subtitle + 1).ToResponse(statesLength));
        var diagnostics = new ProviderFailureDiagnostics();
        var provider = new OpenSubtitlesProvider(
            CreateClient(handler, diagnostics),
            new ApiConfiguration(),
            new ApiKeySettings { OpenSubtitlesApiKey = "test-key" },
            NullLogger<OpenSubtitlesProvider>.Instance,
            failureDiagnostics: diagnostics);
        using var scope = diagnostics.BeginScope();

        var act = () => provider.DownloadAsync(
            new SubtitleDescriptor("Test", "en", SubtitleFormat.SubRip, "OpenSubtitles", "42"));

        await act.Should().ThrowAsync<HttpRequestException>();
        scope.Failures.Should().ContainSingle()
            .Which.Kind.Should().Be(ProviderFailureKind.ReplyTooLarge);
    }

    private static MediaMatchHttpClient CreateClient(
        HttpMessageHandler handler,
        IProviderFailureDiagnostics? diagnostics = null) =>
        new(
            new HttpClient(handler),
            NullLogger<MediaMatchHttpClient>.Instance,
            failureDiagnostics: diagnostics,
            providerName: ProviderHttpClientNames.Tmdb);

    private static ServiceProvider CreateServices(string name, HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        services.AddMediaMatchInfrastructure(new ApiConfiguration());
        services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(respond(request));
        }
    }

    /// <summary>Produces a body on demand and counts how much of it was read.</summary>
    private sealed class CountingBody(long length) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => BytesRead;
            set => throw new NotSupportedException();
        }

        public HttpResponseMessage ToResponse(bool statesLength)
        {
            var content = new StreamContent(this);
            if (statesLength)
                content.Headers.ContentLength = length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = (int)Math.Min(count, length - BytesRead);
            buffer.AsSpan(offset, read).Fill((byte)' ');
            BytesRead += read;
            return read;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
