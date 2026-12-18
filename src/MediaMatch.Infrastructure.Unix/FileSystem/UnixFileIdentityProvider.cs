using System.Runtime.InteropServices;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Unix.FileSystem;

/// <summary>Compares Unix files by device and inode.</summary>
public sealed partial class UnixFileIdentityProvider : IFileIdentityProvider
{
    private const int StatBufferSize = 512;
    private readonly ILogger<UnixFileIdentityProvider> _logger;

    public UnixFileIdentityProvider(
        ILogger<UnixFileIdentityProvider>? logger = null)
    {
        _logger = logger ?? NullLogger<UnixFileIdentityProvider>.Instance;
    }

    /// <inheritdoc />
    public bool? AreSameFile(string left, string right)
    {
        try
        {
            var leftIdentity = TryGetIdentity(left);
            var rightIdentity = TryGetIdentity(right);
            return leftIdentity is null || rightIdentity is null
                ? null
                : leftIdentity == rightIdentity;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not compare file identities for {LeftPath} and {RightPath}; path comparison will be used",
                left,
                right);
            return null;
        }
    }

    private FileIdentity? TryGetIdentity(string path)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) &&
            !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            _logger.LogDebug(
                "Unix file identity is unavailable on this platform; path comparison will be used");
            return null;
        }

        var buffer = Marshal.AllocHGlobal(StatBufferSize);
        try
        {
            if (NativeMethods.stat(path, buffer) != 0)
            {
                _logger.LogDebug(
                    "stat failed for {Path} (errno {Error}); path comparison will be used",
                    path,
                    Marshal.GetLastPInvokeError());
                return null;
            }

            // Linux's 64-bit ABI stores dev_t and ino_t as 64-bit values at offsets
            // 0 and 8. Darwin stores dev_t at offset 0 and ino_t at offset 8.
            var device = RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? (ulong)(uint)Marshal.ReadInt32(buffer)
                : unchecked((ulong)Marshal.ReadInt64(buffer));
            var inode = unchecked((ulong)Marshal.ReadInt64(buffer, 8));
            return new FileIdentity(device, inode);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private readonly record struct FileIdentity(ulong Device, ulong Inode);

    private static partial class NativeMethods
    {
        [LibraryImport(
            "libc",
            SetLastError = true,
            StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int stat(string path, IntPtr statBuffer);
    }
}
