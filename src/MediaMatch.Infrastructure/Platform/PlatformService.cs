using MediaMatch.Core.Paths;
using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Platform;

/// <summary>
/// Provides runtime platform detection and capability information.
/// </summary>
public sealed class PlatformService : IPlatformService
{
    /// <inheritdoc />
    public string PlatformName =>
        IsWindows ? "Windows" :
        IsMacOS ? "macOS" :
        IsLinux ? "Linux" :
        "Unknown";

    /// <inheritdoc />
    public bool IsWindows => OperatingSystem.IsWindows();

    /// <inheritdoc />
    public bool IsMacOS => OperatingSystem.IsMacOS();

    /// <inheritdoc />
    public bool IsLinux => OperatingSystem.IsLinux();

    /// <inheritdoc />
    public bool SupportsHardLinks => IsWindows || IsMacOS || IsLinux;

    /// <inheritdoc />
    public bool SupportsReFsClone => IsWindows;

    /// <inheritdoc />
    public string GetSettingsDirectory() =>
        MediaMatchPaths.ResolvePlatformSettingsDirectory();
}
