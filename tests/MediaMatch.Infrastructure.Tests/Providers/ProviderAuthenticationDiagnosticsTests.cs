using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using MediaMatch.Infrastructure.Tests.Caching;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class ProviderAuthenticationDiagnosticsTests
{
    private const string SyntheticSecret = "MEDIAMATCH_SYNTHETIC_SECRET_MARKER";

    [Fact]
    public async Task Tmdb_Unauthorized_RecordsSecretFreeConfigurationFailure()
    {
        var diagnostics = new ProviderFailureDiagnostics();
        using var scope = diagnostics.BeginScope();
        var provider = new TmdbMovieProvider(
            CreateHttp(HttpStatusCode.Unauthorized),
            MetadataCacheTestFactory.Create(),
            new ApiConfiguration
            {
                TmdbApiKey = SyntheticSecret,
                TmdbBaseUrl = "https://tmdb.invalid/3"
            },
            NullLogger<TmdbMovieProvider>.Instance,
            failureDiagnostics: diagnostics);

        var results = await provider.SearchAsync("Synthetic Movie");

        results.Should().BeEmpty();
        scope.Failures.Should().ContainSingle()
            .Which.Message.Should().Be(
                "TMDB rejected the configured API key (HTTP 401). Update tmdb_api_key.")
            .And.NotContain(SyntheticSecret);
    }

    [Fact]
    public async Task Omdb_Unauthorized_RecordsSecretFreeConfigurationFailure()
    {
        var diagnostics = new ProviderFailureDiagnostics();
        using var scope = diagnostics.BeginScope();
        var provider = new OmdbMovieProvider(
            CreateHttp(HttpStatusCode.Unauthorized),
            MetadataCacheTestFactory.Create(),
            new ApiConfiguration
            {
                OmdbApiKey = SyntheticSecret,
                OmdbBaseUrl = "https://omdb.invalid"
            },
            NullLogger<OmdbMovieProvider>.Instance,
            failureDiagnostics: diagnostics);

        var results = await provider.SearchAsync("Synthetic Movie");

        results.Should().BeEmpty();
        scope.Failures.Should().ContainSingle()
            .Which.Message.Should().Be(
                "OMDb rejected the configured API key (HTTP 401). Update omdb_api_key.")
            .And.NotContain(SyntheticSecret);
    }

    [Fact]
    public async Task Tvdb_Unauthorized_RecordsSecretFreeConfigurationFailure()
    {
        var diagnostics = new ProviderFailureDiagnostics();
        using var scope = diagnostics.BeginScope();
        var provider = new TvdbEpisodeProvider(
            CreateHttp(HttpStatusCode.Unauthorized),
            MetadataCacheTestFactory.Create(),
            new ApiConfiguration
            {
                TvdbApiKey = SyntheticSecret,
                TvdbBaseUrl = "https://tvdb.invalid/v4"
            },
            NullLogger<TvdbEpisodeProvider>.Instance,
            failureDiagnostics: diagnostics);

        var results = await provider.SearchAsync("Synthetic Series");

        results.Should().BeEmpty();
        scope.Failures.Should().ContainSingle()
            .Which.Message.Should().Be(
                "TheTVDB rejected the configured API key (HTTP 401). Update tvdb_api_key.")
            .And.NotContain(SyntheticSecret);
    }

    [Fact]
    public async Task OpenSubtitles_Forbidden_RecordsSecretFreeConfigurationFailure()
    {
        var diagnostics = new ProviderFailureDiagnostics();
        using var scope = diagnostics.BeginScope();
        var provider = new OpenSubtitlesProvider(
            CreateHttp(HttpStatusCode.Forbidden),
            new ApiConfiguration(),
            new ApiKeySettings { OpenSubtitlesApiKey = SyntheticSecret },
            NullLogger<OpenSubtitlesProvider>.Instance,
            failureDiagnostics: diagnostics);

        var results = await provider.SearchAsync("Synthetic Movie", "en");

        results.Should().BeEmpty();
        scope.Failures.Should().ContainSingle()
            .Which.Message.Should().Be(
                "OpenSubtitles rejected the configured API key (HTTP 403). Update opensubtitles_api_key.")
            .And.NotContain(SyntheticSecret);
    }

    [Fact]
    public async Task OpenSubtitles_DownloadNotAcceptable_RecordsDailyLimit()
    {
        // OpenSubtitles answers /download with 406 once the 100-per-day quota is used, which
        // previously surfaced as "request failed (HTTP 406). Check the request and try again."
        var diagnostics = new ProviderFailureDiagnostics();
        using var scope = diagnostics.BeginScope();
        var provider = new OpenSubtitlesProvider(
            CreateHttp(HttpStatusCode.NotAcceptable),
            new ApiConfiguration(),
            new ApiKeySettings { OpenSubtitlesApiKey = SyntheticSecret },
            NullLogger<OpenSubtitlesProvider>.Instance,
            failureDiagnostics: diagnostics);

        var download = () => provider.DownloadAsync(new MediaMatch.Core.Models.SubtitleDescriptor(
            "Synthetic Movie",
            "en",
            MediaMatch.Core.Models.SubtitleFormat.SubRip,
            "OpenSubtitles",
            "42"));

        await download.Should().ThrowAsync<HttpRequestException>();
        scope.Failures.Should().ContainSingle()
            .Which.Message.Should().Be(
                "OpenSubtitles daily download limit reached. Try again after it resets.")
            .And.NotContain(SyntheticSecret);
    }

    private static MediaMatchHttpClient CreateHttp(HttpStatusCode statusCode)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
        return new MediaMatchHttpClient(
            new HttpClient(handler.Object),
            NullLogger<MediaMatchHttpClient>.Instance,
            maxRetries: 0);
    }
}
