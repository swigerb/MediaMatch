using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class SubtitleSearchTests : IDisposable
{
    private static readonly SubtitleDescriptor Exact =
        new("Exact", "en", SubtitleFormat.SubRip, "OpenSubtitles", "1", IsExactMatch: true);
    private static readonly SubtitleDescriptor SameFileByName = Exact with { IsExactMatch = false };
    private static readonly SubtitleDescriptor Other =
        new("Other", "en", SubtitleFormat.SubRip, "OpenSubtitles", "2");

    private readonly string _root = Directory.CreateTempSubdirectory("mediamatch_subtitle_search_").FullName;
    private readonly List<string> _calls = [];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task SearchAsync_ExactMatch_SearchesHashFirstAndListsEachFileOnce()
    {
        var provider = CreateProvider(() => [Exact, Other], [Other, SameFileByName]);

        var results = await SearchAsync(provider, CreateVideo(200_003));

        results.Should().Equal(Exact, Other);
        _calls.Should().Equal("0f83f960fe71cb37/200003/en", "Movie/en");
        provider.Verify(
            item => item.DownloadAsync(It.IsAny<SubtitleDescriptor>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SearchAsync_NoExactMatch_ReturnsNameResults()
    {
        var provider = CreateProvider(() => [], [Other]);

        (await SearchAsync(provider, CreateVideo(200_003))).Should().Equal(Other);
        _calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task SearchAsync_FileCannotBeHashed_SearchesByNameOnly()
    {
        var provider = CreateProvider(() => [Exact], [Other]);

        (await SearchAsync(provider, CreateVideo(100))).Should().Equal(Other);
        _calls.Should().Equal("Movie/en");
    }

    [Fact]
    public async Task SearchAsync_HashSearchFails_ReturnsNameResults()
    {
        var provider = CreateProvider(() => throw new HttpRequestException("unavailable"), [Other]);

        (await SearchAsync(provider, CreateVideo(200_003))).Should().Equal(Other);
    }

    [Fact]
    public async Task SearchAsync_CanceledDuringHashSearch_DoesNotSearchByName()
    {
        using var cancellation = new CancellationTokenSource();
        var provider = CreateProvider(
            () =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            },
            [Other]);

        var search = () => SubtitleSearch.SearchAsync(
            provider.Object, CreateVideo(200_003), "Movie", "en", cancellation.Token);

        await search.Should().ThrowAsync<OperationCanceledException>();
        _calls.Should().ContainSingle();
    }

    private static Task<IReadOnlyList<SubtitleDescriptor>> SearchAsync(
        Mock<ISubtitleProvider> provider, string video) =>
        SubtitleSearch.SearchAsync(provider.Object, video, "Movie", "en");

    private Mock<ISubtitleProvider> CreateProvider(
        Func<IReadOnlyList<SubtitleDescriptor>> byHash,
        IReadOnlyList<SubtitleDescriptor> byName)
    {
        var provider = new Mock<ISubtitleProvider>();
        provider.Setup(item => item.SearchByHashAsync(
                It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string hash, long size, string language, CancellationToken _) =>
            {
                _calls.Add($"{hash}/{size}/{language}");
                return Task.FromResult(byHash());
            });
        provider.Setup(item => item.SearchAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string query, string language, CancellationToken _) =>
            {
                _calls.Add($"{query}/{language}");
                return Task.FromResult(byName);
            });
        return provider;
    }

    private string CreateVideo(int size)
    {
        var path = Path.Combine(_root, "Movie.mkv");
        File.WriteAllBytes(
            path,
            Enumerable.Range(0, size).Select(index => (byte)((index * 31L + 7) % 251)).ToArray());
        return path;
    }
}
