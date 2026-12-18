using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;

namespace MediaMatch.Infrastructure.FileSystem;

/// <summary>Compares Windows files by volume serial number and file index.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class FileIdentityProvider : IFileIdentityProvider
{
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;

    private readonly ILogger<FileIdentityProvider> _logger;

    public FileIdentityProvider(ILogger<FileIdentityProvider>? logger = null)
    {
        _logger = logger ?? NullLogger<FileIdentityProvider>.Instance;
    }

    /// <inheritdoc />
    public bool? AreSameFile(string left, string right)
    {
        try
        {
            using var leftHandle = Open(left);
            if (leftHandle is null)
                return null;

            using var rightHandle = Open(right);
            if (rightHandle is null)
                return null;

            if (!TryGetIdentity(leftHandle, out var leftIdentity) ||
                !TryGetIdentity(rightHandle, out var rightIdentity))
            {
                return null;
            }

            return leftIdentity == rightIdentity;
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

    private SafeFileHandle? Open(string path)
    {
        var handle = NativeMethods.CreateFile(
            path,
            desiredAccess: 0,
            FileShareRead | FileShareWrite | FileShareDelete,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics,
            IntPtr.Zero);
        if (!handle.IsInvalid)
            return handle;

        var error = Marshal.GetLastWin32Error();
        handle.Dispose();
        _logger.LogDebug(
            "Could not open {Path} for file identity comparison (Windows error {Error}); path comparison will be used",
            path,
            error);
        return null;
    }

    private bool TryGetIdentity(
        SafeFileHandle handle,
        out FileIdentity identity)
    {
        if (NativeMethods.GetFileInformationByHandle(
                handle,
                out var information))
        {
            identity = new FileIdentity(
                information.VolumeSerialNumber,
                ((ulong)information.FileIndexHigh << 32) |
                information.FileIndexLow);
            return true;
        }

        identity = default;
        _logger.LogDebug(
            "GetFileInformationByHandle failed (Windows error {Error}); path comparison will be used",
            Marshal.GetLastWin32Error());
        return false;
    }

    private readonly record struct FileIdentity(
        uint VolumeSerialNumber,
        ulong FileIndex);

    private static partial class NativeMethods
    {
        [LibraryImport(
            "kernel32.dll",
            EntryPoint = "CreateFileW",
            SetLastError = true,
            StringMarshalling = StringMarshalling.Utf16)]
        internal static partial SafeFileHandle CreateFile(
            string fileName,
            uint desiredAccess,
            uint shareMode,
            IntPtr securityAttributes,
            uint creationDisposition,
            uint flagsAndAttributes,
            IntPtr templateFile);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetFileInformationByHandle(
            SafeFileHandle file,
            out ByHandleFileInformation fileInformation);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public FileTime CreationTime;
        public FileTime LastAccessTime;
        public FileTime LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime
    {
        public uint Low;
        public uint High;
    }
}
