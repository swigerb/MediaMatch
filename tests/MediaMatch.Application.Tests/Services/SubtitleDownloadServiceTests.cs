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

    [Fact]
    public async Task DownloadAndSaveAsync_FileAppearsDuringDownload_PreservesForeignFile()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitle_").FullName;
        try
        {
            var expectedPath = Path.Combine(root, "Episode.Release.en.srt");
            var provider = CreateProvider("new subtitle");
            provider
                .Setup(p => p.DownloadAsync(
                    It.IsAny<SubtitleDescriptor>(),
                    It.IsAny<CancellationToken>()))
                .Callback(() => File.WriteAllText(expectedPath, "foreign"))
                .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes("new subtitle")));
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
            (await File.ReadAllTextAsync(expectedPath)).Should().Be("foreign");
            (await File.ReadAllTextAsync(path)).Should().StartWith("new subtitle");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadAndSaveAsync_CancelledWrite_RemovesOperationOwnedTemporaryFile()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subtitle_").FullName;
        try
        {
            using var cts = new CancellationTokenSource();
            var provider = CreateProvider("unused");
            provider
                .Setup(p => p.DownloadAsync(
                    It.IsAny<SubtitleDescriptor>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new CancelOnOutputCreatedStream(
                    Encoding.UTF8.GetBytes(new string('x', 4 * 1024 * 1024)),
                    cts,
                    root));
            var service = new SubtitleDownloadService(
                [provider.Object], NullLogger<SubtitleDownloadService>.Instance);
            var descriptor = new SubtitleDescriptor(
                "Episode.Release",
                "en",
                SubtitleFormat.SubRip,
                "OpenSubtitles",
                "42",
                FileName: "Episode.Release.srt");

            var act = () => service.DownloadAndSaveAsync(descriptor, root, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
            Directory.EnumerateFiles(root).Should().BeEmpty();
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

    private sealed class CancelOnOutputCreatedStream : Stream
    {
        private readonly MemoryStream _inner;
        private readonly CancellationTokenSource _cancellation;
        private readonly string _destinationDirectory;
        private bool _cancelled;

        public CancelOnOutputCreatedStream(
            byte[] content,
            CancellationTokenSource cancellation,
            string destinationDirectory)
        {
            _inner = new MemoryStream(content);
            _cancellation = cancellation;
            _destinationDirectory = destinationDirectory;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            CancelAtEnd(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var read = await _inner.ReadAsync(buffer, cancellationToken);
            CancelAtEnd(read);
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            _inner.Seek(offset, origin);

        public override void SetLength(long value) =>
            throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }

        private void CancelAtEnd(int read)
        {
            if (read == 0 && !_cancelled)
            {
                _cancelled = true;
                _ = Task.Run(async () =>
                {
                    while (!_cancellation.IsCancellationRequested)
                    {
                        if (Directory.EnumerateFiles(_destinationDirectory).Any())
                        {
                            _cancellation.Cancel();
                            return;
                        }

                        await Task.Delay(1);
                    }
                });
            }
        }
    }
}
