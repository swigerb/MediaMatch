using System.Runtime.Versioning;
using FluentAssertions;
using MediaMatch.Infrastructure.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;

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
    public void TryClone_OnAvailableReFsVolume_CreatesIndependentDestination()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var directory = Directory.CreateTempSubdirectory("MediaMatch-refs-");
        try
        {
            var handler = new ReFsCloneHandler();
            if (!handler.IsReFs(directory.FullName))
                return;

            var source = Path.Combine(directory.FullName, "source.bin");
            var destination = Path.Combine(directory.FullName, "destination.bin");
            File.WriteAllBytes(source, [1, 2, 3, 4]);

            handler.TryClone(source, destination).Should().BeTrue();
            File.ReadAllBytes(destination).Should().Equal(1, 2, 3, 4);
        }
        finally
        {
            Directory.Delete(directory.FullName, recursive: true);
        }
    }
}
