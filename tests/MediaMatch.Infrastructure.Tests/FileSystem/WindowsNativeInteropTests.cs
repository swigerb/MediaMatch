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
    public void FileCloneService_OnNtfs_DestinationRace_PreservesRaceWinner()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var directory = Directory.CreateTempSubdirectory("MediaMatch-clone-race-");
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(directory.FullName)!);
            if (!string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                return;

            var sourceBytes = new byte[16 * 1024 * 1024];
            Array.Fill(sourceBytes, (byte)0x5A);
            var source = Path.Combine(directory.FullName, "source.bin");
            var destination = Path.Combine(directory.FullName, "destination.bin");
            File.WriteAllBytes(source, sourceBytes);

            byte[] racerBytes = [0xCC, 0xDD, 0xEE];
            var act = () => FileCloneService.CopyWithoutClobber(
                source,
                destination,
                (_, destinationPath) =>
                {
                    using var destinationStream = new FileStream(
                        destinationPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None);
                    destinationStream.Write(racerBytes, 0, racerBytes.Length);
                    destinationStream.Flush(flushToDisk: true);
                });

            act.Should().Throw<IOException>();
            File.ReadAllBytes(destination).Should().Equal(racerBytes);
            File.ReadAllBytes(source).Should().Equal(sourceBytes);
            Directory.EnumerateFiles(directory.FullName, "*.tmp").Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(directory.FullName, recursive: true);
        }
    }

    private const string ReFsRoot = "MEDIAMATCH_REFS_TEST_ROOT";
    private const string MappedDriveRoot = "MEDIAMATCH_MAPPED_TEST_ROOT";

    [WindowsVolumeFact(MappedDriveRoot)]
    public void NetworkPathDetector_OnConfiguredMappedDrive_RecognizesRemoteDriveLetter()
    {
        var path = Environment.GetEnvironmentVariable(MappedDriveRoot)!;
        Path.IsPathFullyQualified(path).Should().BeTrue();
        path.Should().MatchRegex(@"^[a-zA-Z]:\\", "a UNC path bypasses GetDriveTypeW");
        Directory.Exists(path).Should().BeTrue();
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        drive.DriveType.Should().Be(DriveType.Network);

        var detector = new NetworkPathDetector();
        detector.IsNetworkPath(Path.Combine(path, "MediaMatch.mkv")).Should().BeTrue();
        detector.IsNetworkPath(Environment.SystemDirectory).Should().BeFalse();
    }

    [WindowsVolumeFact(ReFsRoot)]
    public void FileCloneService_OnConfiguredReFs_UsesBlockCloneWithIndependentWrites()
    {
        var configuredRoot = Environment.GetEnvironmentVariable(ReFsRoot);
        configuredRoot.Should().NotBeNullOrWhiteSpace();
        Directory.Exists(configuredRoot).Should().BeTrue(
            $"{ReFsRoot} must name an existing directory");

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

    public sealed class WindowsVolumeFactAttribute : FactAttribute
    {
        public WindowsVolumeFactAttribute(string variable)
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "Requires Windows and a configured validation volume.";
            }
            else if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
            {
                Skip = $"Set {variable} to an existing validation directory.";
            }
        }
    }
}
