using FluentAssertions;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Unix.FileSystem;
using Moq;

namespace MediaMatch.Infrastructure.Unix.Tests;

public sealed class CopyFallbackCloneServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly Mock<IUnixHardLinkHandler> _mockHardLinkHandler;
    private readonly CopyFallbackCloneService _service;

    public CopyFallbackCloneServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MediaMatch_CloneTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        _mockHardLinkHandler = new Mock<IUnixHardLinkHandler>();
        _service = new CopyFallbackCloneService(_mockHardLinkHandler.Object);
    }

    [Fact]
    public void CloneFile_UsesIndependentCopy()
    {
        // Arrange
        var source = Path.Combine(_tempDir, "source.txt");
        var dest = Path.Combine(_tempDir, "dest.txt");
        File.WriteAllText(source, "test content");
        _mockHardLinkHandler.Setup(h => h.TryCreateHardLinkWithResult(It.IsAny<string>(), It.IsAny<string>()))
            .Returns(HardLinkResult.FilesystemUnsupported);

        // Act
        var result = _service.CloneFile(source, dest);

        // Assert
        result.Should().Be(CloneCapability.Copy);
        File.Exists(dest).Should().BeTrue();
        File.ReadAllText(dest).Should().Be("test content");
    }

    [Fact]
    public void CloneFile_DoesNotUseHardLinkSemantics()
    {
        // Arrange
        var source = Path.Combine(_tempDir, "source2.txt");
        var dest = Path.Combine(_tempDir, "dest2.txt");
        File.WriteAllText(source, "test content");
        _mockHardLinkHandler.Setup(h => h.TryCreateHardLinkWithResult(dest, source))
            .Returns(HardLinkResult.Success);

        // Act
        var result = _service.CloneFile(source, dest);

        // Assert
        result.Should().Be(CloneCapability.Copy);
        File.ReadAllText(dest).Should().Be("test content");
        _mockHardLinkHandler.Verify(
            handler => handler.TryCreateHardLinkWithResult(
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public void CloneFile_CreatesDestinationDirectory()
    {
        // Arrange
        var source = Path.Combine(_tempDir, "source3.txt");
        var dest = Path.Combine(_tempDir, "subdir", "nested", "dest3.txt");
        File.WriteAllText(source, "test content");
        _mockHardLinkHandler.Setup(h => h.TryCreateHardLinkWithResult(It.IsAny<string>(), It.IsAny<string>()))
            .Returns(HardLinkResult.FilesystemUnsupported);

        // Act
        _service.CloneFile(source, dest);

        // Assert
        File.Exists(dest).Should().BeTrue();
        File.ReadAllText(dest).Should().Be("test content");
    }

    [Fact]
    public void CloneFile_CopyPreservesExistingDestination()
    {
        // Arrange
        var source = Path.Combine(_tempDir, "source4.txt");
        var dest = Path.Combine(_tempDir, "dest4.txt");
        File.WriteAllText(source, "new content");
        File.WriteAllText(dest, "old content");
        _mockHardLinkHandler.Setup(h => h.TryCreateHardLinkWithResult(It.IsAny<string>(), It.IsAny<string>()))
            .Returns(HardLinkResult.FilesystemUnsupported);

        // Act
        var act = () => _service.CloneFile(source, dest);

        // Assert
        act.Should().Throw<IOException>();
        File.ReadAllText(dest).Should().Be("old content");
    }

    [Fact]
    public async Task CloneFile_DestinationRace_PreservesRaceWinner()
    {
        var sourceBytes = Enumerable.Repeat((byte)0x5A, 64 * 1024 * 1024).ToArray();
        var raceWinnerObserved = false;

        for (var attempt = 0; attempt < 20; attempt++)
        {
            var source = Path.Combine(_tempDir, $"source-race-{attempt}.txt");
            var dest = Path.Combine(_tempDir, $"dest-race-{attempt}.txt");
            await File.WriteAllBytesAsync(source, sourceBytes);

            using var raceCancellation = new CancellationTokenSource();
            var raceTask = Task.Run(async () =>
            {
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < deadline)
                {
                    raceCancellation.Token.ThrowIfCancellationRequested();
                    var temporary = Directory.EnumerateFiles(_tempDir)
                        .FirstOrDefault(path =>
                        {
                            var name = Path.GetFileName(path);
                            return name.StartsWith("." + Path.GetFileName(dest), StringComparison.Ordinal) &&
                                   name.EndsWith(".tmp", StringComparison.Ordinal);
                        });
                    if (temporary is not null)
                    {
                        try
                        {
                            await using var destinationStream = new FileStream(
                                dest,
                                FileMode.CreateNew,
                                FileAccess.Write,
                                FileShare.None,
                                bufferSize: 4096,
                                FileOptions.Asynchronous);
                            await destinationStream.WriteAsync(
                                new byte[] { 0xCC, 0xDD, 0xEE },
                                CancellationToken.None);
                            await destinationStream.FlushAsync(CancellationToken.None);
                            return true;
                        }
                        catch (IOException)
                        {
                            return false;
                        }
                    }

                    await Task.Delay(1, raceCancellation.Token);
                }

                return false;
            }, raceCancellation.Token);

            IOException? cloneException = null;
            try
            {
                _service.CloneFile(source, dest);
            }
            catch (IOException ex)
            {
                cloneException = ex;
            }
            finally
            {
                raceCancellation.Cancel();
            }

            bool raceWon;
            try
            {
                raceWon = await raceTask.WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (OperationCanceledException)
            {
                raceWon = false;
            }
            if (cloneException is not null)
            {
                raceWon.Should().BeTrue(
                    "if the no-clobber clone loses the destination race, the racer must own the destination");
                raceWinnerObserved = true;
                (await File.ReadAllBytesAsync(dest)).Should().Equal(0xCC, 0xDD, 0xEE);
            }
            else
            {
                raceWon.Should().BeFalse(
                    "a successful clone must be the only writer to the destination");
                (await File.ReadAllBytesAsync(dest)).Should().Equal(sourceBytes);
            }

            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
        }

        raceWinnerObserved.Should().BeTrue(
            "the test should exercise at least one destination race winner");
        Directory.EnumerateFiles(_tempDir, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public void CloneFile_PathSpecificFailure_DoesNotPoisonCache()
    {
        // Arrange — first call fails for path-specific reason, second succeeds.
        var source1 = Path.Combine(_tempDir, "source-a.txt");
        var dest1 = Path.Combine(_tempDir, "dest-a.txt");
        var source2 = Path.Combine(_tempDir, "source-b.txt");
        var dest2 = Path.Combine(_tempDir, "dest-b.txt");
        File.WriteAllText(source1, "a");
        File.WriteAllText(source2, "b");

        _mockHardLinkHandler.Setup(h => h.TryCreateHardLinkWithResult(dest1, source1))
            .Returns(HardLinkResult.PathSpecificFailure);
        _mockHardLinkHandler.Setup(h => h.TryCreateHardLinkWithResult(dest2, source2))
            .Returns(HardLinkResult.Success);

        // Act
        var r1 = _service.CloneFile(source1, dest1);
        var r2 = _service.CloneFile(source2, dest2);

        // Assert — Clone is independent-copy semantics and never requests a hard link.
        r1.Should().Be(CloneCapability.Copy);
        r2.Should().Be(CloneCapability.Copy);
        _mockHardLinkHandler.Verify(
            h => h.TryCreateHardLinkWithResult(
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public void CloneFile_FilesystemUnsupported_PoisonsCacheForMount()
    {
        // Arrange — first call reports filesystem doesn't support hard links.
        var source1 = Path.Combine(_tempDir, "fs-a.txt");
        var dest1 = Path.Combine(_tempDir, "fs-dest-a.txt");
        var source2 = Path.Combine(_tempDir, "fs-b.txt");
        var dest2 = Path.Combine(_tempDir, "fs-dest-b.txt");
        File.WriteAllText(source1, "a");
        File.WriteAllText(source2, "b");

        _mockHardLinkHandler.Setup(h => h.TryCreateHardLinkWithResult(It.IsAny<string>(), It.IsAny<string>()))
            .Returns(HardLinkResult.FilesystemUnsupported);

        // Act
        _service.CloneFile(source1, dest1);
        _service.CloneFile(source2, dest2);

        // Assert — clone never requests hard-link semantics.
        _mockHardLinkHandler.Verify(
            h => h.TryCreateHardLinkWithResult(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch { /* best effort cleanup */ }
    }
}
