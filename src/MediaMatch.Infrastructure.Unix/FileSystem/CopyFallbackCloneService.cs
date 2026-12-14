using MediaMatch.Core.Enums;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Unix.FileSystem;

/// <summary>
/// File clone service for Unix/macOS using an independent file copy.
/// Hard links are reserved for the explicit Hardlink rename action.
/// </summary>
public sealed class CopyFallbackCloneService : IFileCloneService
{
    private readonly IUnixHardLinkHandler _hardLinkHandler;
    private readonly ILogger<CopyFallbackCloneService> _logger;

    public CopyFallbackCloneService(
        IUnixHardLinkHandler hardLinkHandler,
        ILogger<CopyFallbackCloneService>? logger = null)
    {
        _hardLinkHandler = hardLinkHandler;
        _logger = logger ?? NullLogger<CopyFallbackCloneService>.Instance;
    }

    /// <inheritdoc />
    public CloneCapability CloneFile(string source, string destination)
    {
        if (File.Exists(destination))
            throw new IOException($"Destination already exists: {destination}");

        var destDir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        _ = _hardLinkHandler;
        CopyWithoutClobber(source, destination, beforeCommit: null);
        _logger.LogDebug("Used standard copy for {Source}", source);
        return CloneCapability.Copy;
    }

    /// <summary>Invokes <paramref name="beforeCommit"/> after the temporary copy closes and before the no-overwrite commit.</summary>
    internal static void CopyWithoutClobber(string source, string destination, Action<string, string>? beforeCommit)
    {
        var destinationDirectory =
            Path.GetDirectoryName(destination) ?? Directory.GetCurrentDirectory();
        var temporaryPath = Path.Combine(
            destinationDirectory,
            $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(source, temporaryPath, overwrite: false);
            beforeCommit?.Invoke(temporaryPath, destination);
            File.Move(temporaryPath, destination, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
