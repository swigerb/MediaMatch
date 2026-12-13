using System.Text;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class SubtitleDownloadServiceTests
{
    [Fact]
    public async Task DownloadAndSaveAsync_EmptyFormatWithSrtMetadata_UsesContainedLanguageFileName()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitle_").FullName;
        try
        {
            var provider = CreateProvider("subtitle text");
            var service = new SubtitleDownloadService(
                [provider.Object], NullLogger<SubtitleDownloadService>.Instance);
            var descriptor = new SubtitleDescriptor(
                "Episode.Release",
                "en",
                SubtitleFormat.Unknown,
                "OpenSubtitles",
                "42",
                FileName: "Episode.Release.srt");

            var path = await service.DownloadAndSaveAsync(descriptor, root);

            path.Should().StartWith(root);
            Path.GetFileName(path).Should().Be("Episode.Release.en.srt");
            var saved = await File.ReadAllTextAsync(path);
            saved.Should().NotBeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadAndSaveAsync_ExistingFile_CreatesNumberedVariant()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitle_").FullName;
        try
        {
            var existing = Path.Combine(root, "Episode.Release.en.srt");
            await File.WriteAllTextAsync(existing, "keep");
            var provider = CreateProvider("new subtitle");
            var service = new SubtitleDownloadService(
                [provider.Object], NullLogger<SubtitleDownloadService>.Instance);
            var descriptor = new SubtitleDescriptor(
                "Episode.Release",
                "en",
                SubtitleFormat.SubRip,
                "OpenSubtitles",
                "42",
                FileName: "Episode.Release.srt");

            var path = await service.DownloadAndSaveAsync(descriptor, root);

            Path.GetFileName(path).Should().Be("Episode.Release.en (2).srt");
            (await File.ReadAllTextAsync(existing)).Should().Be("keep");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("../escaped.srt")]
    [InlineData(@"folder\escaped.srt")]
    [InlineData("/absolute.srt")]
    public async Task DownloadAndSaveAsync_ProviderPathSeparator_IsRejected(string fileName)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitle_").FullName;
        try
        {
            var provider = CreateProvider("unsafe");
            var service = new SubtitleDownloadService(
                [provider.Object], NullLogger<SubtitleDownloadService>.Instance);
            var descriptor = new SubtitleDescriptor(
                "Safe Name",
                "en",
                SubtitleFormat.SubRip,
                "OpenSubtitles",
                "42",
                FileName: fileName);

            var act = () => service.DownloadAndSaveAsync(descriptor, root);

            await act.Should().ThrowAsync<IOException>()
                .WithMessage("*path separator*");
            provider.Verify(
                p => p.DownloadAsync(It.IsAny<SubtitleDescriptor>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadAndSaveAsync_ForcedFile_PreservesForcedVariant()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitle_").FullName;
        try
        {
            var provider = CreateProvider("forced");
            var service = new SubtitleDownloadService(
                [provider.Object], NullLogger<SubtitleDownloadService>.Instance);
            var descriptor = new SubtitleDescriptor(
                "Episode.Release",
                "pt",
                SubtitleFormat.SubStationAlpha,
                "OpenSubtitles",
                "42",
                FileName: "Episode.Release.forced.ssa");

            var path = await service.DownloadAndSaveAsync(descriptor, root);

            Path.GetFileName(path).Should().Be("Episode.Release.pt.forced.ssa");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static Mock<ISubtitleProvider> CreateProvider(string content)
    {
        var provider = new Mock<ISubtitleProvider>();
        provider.SetupGet(p => p.Name).Returns("OpenSubtitles");
        provider
            .Setup(p => p.DownloadAsync(
                It.IsAny<SubtitleDescriptor>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes(content)));
        return provider;
    }
}
