using FluentAssertions;
using MediaMatch.Application.Services;

namespace MediaMatch.Application.Tests.Services;

public sealed class OpenSubtitlesHashTests : IDisposable
{
    private const int MinimumSize = 131_072;
    private readonly string _root = Directory.CreateTempSubdirectory("mediamatch_oshash_").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // The published reference file, breakdance.avi, is checked in CredentialedProviderLiveTests.
    // These values come from a separate implementation of the published formula.
    [Theory]
    [InlineData(MinimumSize, "8b1d930276ee3c6a")]
    [InlineData(200_003, "0f83f960fe71cb37")]
    public async Task TryComputeAsync_KnownContent_ReturnsPaddedLowercaseHash(int size, string expected)
    {
        var path = await WriteAsync(Pattern(size));

        var hash = await OpenSubtitlesHash.TryComputeAsync(path);

        hash.Should().Be(new VideoFileHash(expected, size));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(MinimumSize - 1)]
    public async Task TryComputeAsync_FileBelowMinimumSize_ReturnsNull(int size)
    {
        var path = await WriteAsync(Pattern(size));

        (await OpenSubtitlesHash.TryComputeAsync(path)).Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TryComputeAsync_BlankFirstOrLastChunk_ReturnsNull(bool first)
    {
        var content = Pattern(200_003);
        content.AsSpan(first ? 0 : content.Length - 65_536, 65_536).Clear();
        var path = await WriteAsync(content);

        (await OpenSubtitlesHash.TryComputeAsync(path)).Should().BeNull();
    }

    [Fact]
    public async Task TryComputeAsync_LockedFile_ReturnsNull()
    {
        var path = await WriteAsync(Pattern(MinimumSize));
        await using var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        (await OpenSubtitlesHash.TryComputeAsync(path)).Should().BeNull();
    }

    [Fact]
    public async Task TryComputeAsync_MissingFileOrFolder_ReturnsNull()
    {
        (await OpenSubtitlesHash.TryComputeAsync(Path.Combine(_root, "missing.mkv"))).Should().BeNull();
        (await OpenSubtitlesHash.TryComputeAsync(_root)).Should().BeNull();
    }

    private static byte[] Pattern(int size) =>
        Enumerable.Range(0, size).Select(index => (byte)((index * 31L + 7) % 251)).ToArray();

    private async Task<string> WriteAsync(byte[] content)
    {
        var path = Path.Combine(_root, "Movie.mkv");
        await File.WriteAllBytesAsync(path, content);
        return path;
    }
}
