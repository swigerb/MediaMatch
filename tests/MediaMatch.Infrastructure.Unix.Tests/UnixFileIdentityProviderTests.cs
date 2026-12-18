using System.Runtime.InteropServices;
using FluentAssertions;
using MediaMatch.Infrastructure.Unix.FileSystem;
using Xunit;

namespace MediaMatch.Infrastructure.Unix.Tests;

public sealed class UnixFileIdentityProviderTests
{
    [Theory]
    [InlineData(true, false, Architecture.X64, true)]
    [InlineData(true, false, Architecture.Arm64, true)]
    [InlineData(false, true, Architecture.Arm64, true)]
    [InlineData(false, true, Architecture.X64, false)]
    [InlineData(false, false, Architecture.X64, false)]
    public void IsNativeStatLayoutSupported_SelectsOnlyKnown64BitLayouts(
        bool isLinux,
        bool isOsx,
        Architecture architecture,
        bool expected)
    {
        UnixFileIdentityProvider.IsNativeStatLayoutSupported(
            isLinux,
            isOsx,
            architecture).Should().Be(expected);
    }

    [UnixFact]
    public void HardLinkAlias_UsesSupportedIdentityOrReturnsUnknown()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch-unix-identity-hardlink-");
        try
        {
            var filePath = Path.Combine(root.FullName, "identity.mkv");
            File.WriteAllText(filePath, "hardlink");
            var linkPath = Path.Combine(root.FullName, "identity-link.mkv");
            File.CreateHardLink(linkPath, filePath);
            var provider = new UnixFileIdentityProvider();

            var expected = UnixFileIdentityProvider.IsNativeStatLayoutSupported(
                RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
                RuntimeInformation.IsOSPlatform(OSPlatform.OSX),
                RuntimeInformation.ProcessArchitecture)
                ? true
                : (bool?)null;

            provider.AreSameFile(filePath, linkPath).Should().Be(expected);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [UnixSymlinkFact]
    public void SymlinkAlias_UsesSupportedIdentityOrReturnsUnknown()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch-unix-identity-symlink-");
        try
        {
            var filePath = Path.Combine(root.FullName, "identity.mkv");
            File.WriteAllText(filePath, "symlink");
            var linkPath = Path.Combine(root.FullName, "identity-link.mkv");
            File.CreateSymbolicLink(linkPath, filePath);
            var provider = new UnixFileIdentityProvider();

            var expected = UnixFileIdentityProvider.IsNativeStatLayoutSupported(
                RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
                RuntimeInformation.IsOSPlatform(OSPlatform.OSX),
                RuntimeInformation.ProcessArchitecture)
                ? true
                : (bool?)null;

            provider.AreSameFile(filePath, linkPath).Should().Be(expected);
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
