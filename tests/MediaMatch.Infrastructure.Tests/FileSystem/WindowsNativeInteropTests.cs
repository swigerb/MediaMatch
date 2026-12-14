using System.Runtime.Versioning;
using System.Security.Cryptography;
using FluentAssertions;
using MediaMatch.Core.Enums;
using MediaMatch.Infrastructure.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MediaMatch.Infrastructure.Tests.FileSystem;

[SupportedOSPlatform("windows")]
public sealed class WindowsNativeInteropTests
{
    [Fact]
    public void TryCreateHardLink_OnNtfs_CreatesRealLinkAndRejectsDuplicate()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var directory = Directory.CreateTempSubdirectory("MediaMatch-hardlink-");
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(directory.FullName)!);
            if (!string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                return;

            var source = Path.Combine(directory.FullName, "source.txt");
            var link = Path.Combine(directory.FullName, "link.txt");
            File.WriteAllText(source, "before");

            var handler = new HardLinkHandler();

            handler.TryCreateHardLink(link, source).Should().BeTrue();
            handler.TryCreateHardLink(link, source).Should().BeFalse();
            File.ReadAllText(link).Should().Be("before");

            File.AppendAllText(source, "-after");
            File.ReadAllText(link).Should().Be("before-after");
        }
        finally
        {
            Directory.Delete(directory.FullName, recursive: true);
        }
    }

    [Fact]
    public void TryCreateHardLink_WithMissingSource_ReturnsFalseWithoutThrowing()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var directory = Directory.CreateTempSubdirectory("MediaMatch-hardlink-missing-");
        try
        {
            var link = Path.Combine(directory.FullName, "link.txt");
            var missingSource = Path.Combine(directory.FullName, "missing.txt");

            var act = () => new HardLinkHandler().TryCreateHardLink(link, missingSource);

            act.Should().NotThrow();
            act().Should().BeFalse();
            File.Exists(link).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(directory.FullName, recursive: true);
        }
    }

    [Fact]
    public void NativeVolumeAndDriveProbes_OnWindows_DoNotThrow()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var path = Path.GetTempPath();
        var volumeProbe = () => new ReFsCloneHandler().IsReFs(path);
        var driveProbe = () => new NetworkPathDetector(
            NullLogger<NetworkPathDetector>.Instance).IsNetworkPath(path);

        volumeProbe.Should().NotThrow();
        driveProbe.Should().NotThrow();
    }

    [Fact]
    public void FileCloneService_OnNtfs_PreservesExistingDestination()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var directory = Directory.CreateTempSubdirectory("MediaMatch-clone-");
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(directory.FullName)!);
            if (!string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                return;

            var source = Path.Combine(directory.FullName, "source.bin");
            var destination = Path.Combine(directory.FullName, "destination.bin");
            File.WriteAllBytes(source, [1, 2, 3, 4]);
            File.WriteAllBytes(destination, [9, 8, 7, 6]);

            var service = new FileCloneService(
                new ReFsCloneHandler(),
                new HardLinkHandler(),
                NullLogger<FileCloneService>.Instance);

            var act = () => service.CloneFile(source, destination);

            act.Should().Throw<IOException>()
                .Where(error => error.Message.Contains("Destination already exists", StringComparison.Ordinal));
            File.ReadAllBytes(destination).Should().Equal(9, 8, 7, 6);
            File.ReadAllBytes(source).Should().Equal(1, 2, 3, 4);
        }
        finally
        {
            Directory.Delete(directory.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task FileCloneService_OnNtfs_DestinationRace_PreservesRaceWinner()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var directory = Directory.CreateTempSubdirectory("MediaMatch-clone-race-");
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(directory.FullName)!);
            if (!string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                return;

            var bytes = new byte[16 * 1024 * 1024];
            Array.Fill(bytes, (byte)0x5A);
            var service = new FileCloneService(
                new ReFsCloneHandler(),
                new HardLinkHandler(),
                NullLogger<FileCloneService>.Instance);
            var raceWinnerObserved = false;

            for (var attempt = 0; attempt < 20; attempt++)
            {
                var source = Path.Combine(directory.FullName, $"source-{attempt}.bin");
                var destination = Path.Combine(directory.FullName, $"destination-{attempt}.bin");
                await File.WriteAllBytesAsync(source, bytes);

                using var raceCancellation = new CancellationTokenSource();
                var raceTask = Task.Run(async () =>
                {
                    var deadline = DateTime.UtcNow.AddSeconds(10);
                    while (DateTime.UtcNow < deadline)
                    {
                        raceCancellation.Token.ThrowIfCancellationRequested();
                        var temporary = Directory.EnumerateFiles(
                                directory.FullName,
                                "." + Path.GetFileName(destination) + "*.tmp",
                                SearchOption.TopDirectoryOnly)
                            .FirstOrDefault();
                        if (temporary is not null)
                        {
                            try
                            {
                                await using var destinationStream = new FileStream(
                                    destination,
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
                    service.CloneFile(source, destination);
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
                    File.ReadAllBytes(destination).Should().Equal(0xCC, 0xDD, 0xEE);
                }
                else
                {
                    raceWon.Should().BeFalse(
                        "a successful clone must be the only writer to the destination");
                    File.ReadAllBytes(destination).Should().Equal(bytes);
                }

                File.ReadAllBytes(source).Should().Equal(bytes);
            }

            raceWinnerObserved.Should().BeTrue(
                "the test should exercise at least one destination race winner");
            Directory.EnumerateFiles(directory.FullName, "*.tmp").Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(directory.FullName, recursive: true);
        }
    }

    [ReFsFact]
    public void FileCloneService_OnConfiguredReFs_UsesBlockCloneWithIndependentWrites()
    {
        var configuredRoot = Environment.GetEnvironmentVariable(
            ReFsFactAttribute.TestRootEnvironmentVariable);
        configuredRoot.Should().NotBeNullOrWhiteSpace();
        Directory.Exists(configuredRoot).Should().BeTrue(
            $"{ReFsFactAttribute.TestRootEnvironmentVariable} must name an existing directory");

        var directory = Directory.CreateDirectory(
            Path.Combine(configuredRoot!, $"MediaMatch-refs-{Guid.NewGuid():N}"));
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(directory.FullName)!);
            drive.DriveFormat.Should().BeEquivalentTo(
                "ReFS",
                "the configured validation root must really use ReFS");

            var handler = new ReFsCloneHandler();
            handler.IsReFs(directory.FullName).Should().BeTrue();

            var source = Path.Combine(directory.FullName, "source.bin");
            var destination = Path.Combine(directory.FullName, "destination.bin");
            var bytes = new byte[6 * 1024 * 1024];
            for (var index = 0; index < bytes.Length; index++)
                bytes[index] = (byte)((index * 31 + 17) % 251);
            File.WriteAllBytes(source, bytes);
            var originalHash = Convert.ToHexString(SHA256.HashData(bytes));

            var service = new FileCloneService(
                handler,
                new HardLinkHandler(),
                NullLogger<FileCloneService>.Instance);

            service.CloneFile(source, destination).Should().Be(
                CloneCapability.CoW,
                "a Copy fallback would not prove native ReFS block cloning");
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(destination)))
                .Should().Be(originalHash);

            WriteByte(source, 0, 0xA5);
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(destination)))
                .Should().Be(originalHash);
            ReadByte(destination, 0).Should().Be(bytes[0]);

            WriteByte(destination, 1024 * 1024, 0x5A);
            ReadByte(source, 1024 * 1024).Should().Be(bytes[1024 * 1024]);
            ReadByte(destination, 1024 * 1024).Should().Be(0x5A);
        }
        finally
        {
            Directory.Delete(directory.FullName, recursive: true);
        }
    }

    private static byte ReadByte(string path, long offset)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);
        stream.Position = offset;
        return (byte)stream.ReadByte();
    }

    private static void WriteByte(string path, long offset, byte value)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Write,
            FileShare.None);
        stream.Position = offset;
        stream.WriteByte(value);
        stream.Flush(flushToDisk: true);
    }

    public sealed class ReFsFactAttribute : FactAttribute
    {
        internal const string TestRootEnvironmentVariable = "MEDIAMATCH_REFS_TEST_ROOT";

        public ReFsFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "Requires Windows and a configured ReFS validation volume.";
            }
            else if (string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable(TestRootEnvironmentVariable)))
            {
                Skip =
                    $"Set {TestRootEnvironmentVariable} to an existing ReFS directory.";
            }
        }
    }
}
