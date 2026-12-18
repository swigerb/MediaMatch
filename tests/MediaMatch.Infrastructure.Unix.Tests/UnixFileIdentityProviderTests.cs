using System.Runtime.InteropServices;
using FluentAssertions;
using MediaMatch.Infrastructure.Unix.FileSystem;
using Xunit;

namespace MediaMatch.Infrastructure.Unix.Tests;

public sealed class UnixFileIdentityProviderTests
{
    [UnixFact]
    public void HardLinkAlias_IsSameFile()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch-unix-identity-hardlink-");
        try
        {
            var filePath = Path.Combine(root.FullName, "identity.mkv");
            File.WriteAllText(filePath, "hardlink");
            var linkPath = Path.Combine(root.FullName, "identity-link.mkv");
            File.CreateHardLink(linkPath, filePath);
            var provider = new UnixFileIdentityProvider();

            provider.AreSameFile(filePath, linkPath).Should().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [UnixSymlinkFact]
    public void SymlinkAlias_IsSameFile()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch-unix-identity-symlink-");
        try
        {
            var filePath = Path.Combine(root.FullName, "identity.mkv");
            File.WriteAllText(filePath, "symlink");
            var linkPath = Path.Combine(root.FullName, "identity-link.mkv");
            File.CreateSymbolicLink(linkPath, filePath);
            var provider = new UnixFileIdentityProvider();

            provider.AreSameFile(filePath, linkPath).Should().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [UnixFact]
    public void MissingPath_ReturnsNull()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch-unix-identity-missing-");
        try
        {
            var existing = Path.Combine(root.FullName, "existing.mkv");
            var missing = Path.Combine(root.FullName, "missing.mkv");
            File.WriteAllText(existing, "existing");
            var provider = new UnixFileIdentityProvider();

            provider.AreSameFile(existing, missing).Should().BeNull();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class UnixFactAttribute : FactAttribute
{
    public UnixFactAttribute()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) &&
            !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            Skip = "Unix file identity tests require Linux or macOS.";
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class UnixSymlinkFactAttribute : FactAttribute
{
    public UnixSymlinkFactAttribute()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) &&
            !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            Skip = "Unix symlink identity tests require Linux or macOS.";
            return;
        }

        var root = Directory.CreateTempSubdirectory("mediamatch-unix-symlink-probe-");
        try
        {
            var target = Path.Combine(root.FullName, "target");
            var link = Path.Combine(root.FullName, "link");
            File.WriteAllText(target, "probe");
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception exception)
        {
            Skip = $"The host cannot create a symbolic link: {exception.Message}";
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
