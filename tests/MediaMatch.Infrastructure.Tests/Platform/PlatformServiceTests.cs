using FluentAssertions;
using MediaMatch.Infrastructure.Platform;

namespace MediaMatch.Infrastructure.Tests.Platform;

[Collection("Global diagnostics")]
public sealed class PlatformServiceTests
{
    private readonly PlatformService _sut = new();

    [Fact]
    public void IsWindows_ReturnsTrue_OnWindows()
    {
        // This test suite runs on Windows
        _sut.IsWindows.Should().BeTrue();
    }

    [Fact]
    public void IsMacOS_ReturnsFalse_OnWindows()
    {
        _sut.IsMacOS.Should().BeFalse();
    }

    [Fact]
    public void IsLinux_ReturnsFalse_OnWindows()
    {
        _sut.IsLinux.Should().BeFalse();
    }

    [Fact]
    public void PlatformName_IsNotEmpty()
    {
        _sut.PlatformName.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void PlatformName_ReturnsWindows_OnWindows()
    {
        _sut.PlatformName.Should().Be("Windows");
    }

    [Fact]
    public void GetSettingsDirectory_ReturnsValidPath()
    {
        var sentinel = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch-Platform-sentinel",
            "settings");
        var original = Environment.GetEnvironmentVariable(
            "MEDIAMATCH_SETTINGS_DIR");
        try
        {
            Environment.SetEnvironmentVariable(
                "MEDIAMATCH_SETTINGS_DIR",
                sentinel);
            var path = _sut.GetSettingsDirectory();

            path.Should().Be(Path.GetFullPath(sentinel));
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                "MEDIAMATCH_SETTINGS_DIR",
                original);
        }
    }

    [Fact]
    public void GetSettingsDirectory_UsesTestProfileOverride_OnWindows()
    {
        var path = _sut.GetSettingsDirectory();
        var settingsDirectory =
            Environment.GetEnvironmentVariable("MEDIAMATCH_SETTINGS_DIR");

        settingsDirectory.Should().NotBeNullOrWhiteSpace();
        path.Should().Be(Path.GetFullPath(settingsDirectory!));
    }

    [Fact]
    public void SupportsHardLinks_ReturnsTrue_OnWindows()
    {
        _sut.SupportsHardLinks.Should().BeTrue();
    }

    [Fact]
    public void SupportsReFsClone_ReturnsTrue_OnWindows()
    {
        _sut.SupportsReFsClone.Should().BeTrue();
    }
}
