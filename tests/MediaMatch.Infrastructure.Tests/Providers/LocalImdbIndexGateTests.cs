using System.IO.Compression;
using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Sqlite;
using Moq;
using Xunit;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class LocalImdbIndexGateTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            nameof(LocalImdbIndexGateTests),
            Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task DisabledInstalledIndex_SearchAndLookupMakeNoIndexQueries()
    {
        var index = new Mock<ILocalImdbIndexService>();
        index.SetupGet(service => service.IsInstalled).Returns(true);
        var provider = CreateProvider(index.Object, enabled: false, includeTv: false);

        provider.IsConfigured.Should().BeFalse();
        (await provider.SearchAsync(new("Synthetic", MediaKinds.Movie)))
            .Should().BeEmpty();
        (await provider.LookupByExternalIdAsync(
            ExternalIdType.Imdb,
            "tt9500001")).Should().BeNull();
        VerifyNoIndexQueries(index);
    }

    [Fact]
    public async Task EnabledMissingIndex_SearchAndLookupMakeNoIndexQueries()
    {
        var index = new Mock<ILocalImdbIndexService>();
        index.SetupGet(service => service.IsInstalled).Returns(false);
        var provider = CreateProvider(index.Object, enabled: true, includeTv: true);

        provider.IsConfigured.Should().BeFalse();
        (await provider.SearchAsync(new("Synthetic", MediaKinds.Movie)))
            .Should().BeEmpty();
        (await provider.LookupByExternalIdAsync(
            ExternalIdType.Imdb,
            "tt9500001")).Should().BeNull();
        VerifyNoIndexQueries(index);
    }

    [Fact]
    public async Task UpdateAsync_DefaultOptions_SyntheticFixture_SkipsTvAndKeepsMovies()
    {
        using var service = CreateService(Compress(
            Header +
            Row("tt9500001", "movie", "Synthetic Movie", "Synthetic Movie", "2024", 0) +
            Row("tt9500002", "tvMovie", "Synthetic Television Movie", "Synthetic Television Movie", "2023", 0) +
            Row("tt9500003", "tvSeries", "Synthetic Series", "Synthetic Series", "2022", 0) +
            Row("tt9500004", "tvEpisode", "Synthetic Episode", "Synthetic Episode", "2021", 0) +
            Row("tt9500005", "tvMiniSeries", "Synthetic Mini Series", "Synthetic Mini Series", "2020", 0)));

        var status = await service.UpdateAsync(
            new LocalImdbIndexOptions(IncludeTv: false),
            acceptTerms: true);

        status.IsInstalled.Should().BeTrue();
        status.TitleCount.Should().Be(2);
        status.IncludesTv.Should().BeFalse();
        (await service.SearchAsync("Synthetic Movie", 2024))
            .Should().ContainSingle(item => item.ImdbId == "tt9500001");
        (await service.SearchAsync("Synthetic Television Movie", 2023))
            .Should().ContainSingle(item => item.ImdbId == "tt9500002");
        (await service.SearchAsync("Synthetic Series", 2022)).Should().BeEmpty();
        (await service.SearchAsync("Synthetic Episode", 2021)).Should().BeEmpty();
        (await service.SearchAsync("Synthetic Mini Series", 2020)).Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateAsync_IncludeTvTrue_SyntheticFixture_IncludesTvSeriesAndMiniSeries()
    {
        using var service = CreateService(Compress(
            Header +
            Row("tt9500011", "movie", "Synthetic Movie", "Synthetic Movie", "2024", 0) +
            Row("tt9500012", "tvMovie", "Synthetic Television Movie", "Synthetic Television Movie", "2023", 0) +
            Row("tt9500013", "tvSeries", "Synthetic Series", "Synthetic Series", "2022", 0) +
            Row("tt9500014", "tvEpisode", "Synthetic Episode", "Synthetic Episode", "2021", 0) +
            Row("tt9500015", "tvMiniSeries", "Synthetic Mini Series", "Synthetic Mini Series", "2020", 0)));

        var status = await service.UpdateAsync(
            new LocalImdbIndexOptions(IncludeTv: true),
            acceptTerms: true);

        status.IsInstalled.Should().BeTrue();
        status.TitleCount.Should().Be(4);
        status.IncludesTv.Should().BeTrue();
        (await service.SearchAsync("Synthetic Series", 2022))
            .Should().ContainSingle(item => item.ImdbId == "tt9500013");
        (await service.SearchAsync("Synthetic Mini Series", 2020))
            .Should().ContainSingle(item => item.ImdbId == "tt9500015");
        (await service.SearchAsync("Synthetic Episode", 2021)).Should().BeEmpty();
    }

    private static LocalImdbMetadataProvider CreateProvider(
        ILocalImdbIndexService index,
        bool enabled,
        bool includeTv)
    {
        var configuration = new Mock<ILiveProviderConfiguration>();
        configuration.SetupGet(config => config.Current).Returns(
            new ProviderConfiguration(
                new ApiConfiguration(),
                new ApiKeySettings(),
                new LocalImdbIndexSettings
                {
                    Enabled = enabled,
                    IncludeTv = includeTv
                }));
        return new(index, configuration.Object);
    }

    private static void VerifyNoIndexQueries(Mock<ILocalImdbIndexService> index)
    {
        index.Verify(
            service => service.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        index.Verify(
            service => service.LookupAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private LocalImdbIndexService CreateService(byte[] compressed)
    {
        var handler = new ResponseHandler(compressed);
        return new(new HttpClient(handler), _directory);
    }

    private static string Row(
        string id,
        string type,
        string primary,
        string original,
        string year,
        int adult) =>
        $"{id}\t{type}\t{primary}\t{original}\t{adult}\t{year}\t\\N\t120\n";

    private static byte[] Compress(string value)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(
            output,
            CompressionLevel.Fastest,
            leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(value));
        }
        return output.ToArray();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private const string Header =
        "tconst\ttitleType\tprimaryTitle\toriginalTitle\tisAdult\tstartYear\tendYear\truntimeMinutes\tgenres\n";

    private sealed class ResponseHandler(byte[] compressed) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            request.RequestUri.Should().Be(LocalImdbIndexService.DatasetUrl);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(compressed)
            });
        }
    }
}
