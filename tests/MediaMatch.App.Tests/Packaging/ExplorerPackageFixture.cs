using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;

namespace MediaMatch.App.Tests.Packaging;

internal static class ExplorerPackageFixture
{
    internal static XElement Extensions(string root) =>
        XDocument.Load(Path.Combine(root, "src", "MediaMatch.App", "Package.appxmanifest"))
            .Descendants().Single(e => e.Name.LocalName == "Extensions");

    internal static void WriteDll(ZipArchive archive, string architecture)
    {
        // Header-only fixture for PEReader; the Store build validates the actual native DLL.
        var bytes = new byte[512];
        "MZ"u8.CopyTo(bytes);
        bytes[0x3c] = 0x80;
        "PE\0\0"u8.CopyTo(bytes.AsSpan(0x80));
        var machine = architecture == "arm64" ? Machine.Arm64 : Machine.Amd64;
        BitConverter.GetBytes((ushort)machine).CopyTo(bytes, 0x84);
        bytes[0x94] = 240;
        BitConverter.GetBytes((ushort)Characteristics.Dll).CopyTo(bytes, 0x96);
        BitConverter.GetBytes((ushort)PEMagic.PE32Plus).CopyTo(bytes, 0x98);
        bytes[0x98 + 108] = 16; // Data directories
        bytes[0x98 + 116] = 40; // Export table size
        using var entry = archive.CreateEntry("MediaMatch.ExplorerCommand.dll").Open();
        entry.Write(bytes);
    }
}
