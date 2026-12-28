using System.Buffers.Binary;
using System.Globalization;
using System.Security;

namespace MediaMatch.Application.Services;

/// <summary>A video's OpenSubtitles hash and the file size it was calculated from.</summary>
public sealed record VideoFileHash(string Value, long FileSize);

/// <summary>
/// Calculates the hash OpenSubtitles uses to recognize an exact video file: the file size plus every
/// little-endian 64-bit word of the first and last 64 KB. See https://opensubtitles.github.io/oshash/.
/// </summary>
public static class OpenSubtitlesHash
{
    private const int ChunkSize = 64 * 1024;
    private const int MinimumFileSize = 2 * ChunkSize;

    // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS, which .NET does not name.
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    /// <summary>
    /// Returns the hash, or <see langword="null"/> when the file is too small, unreadable, only stored
    /// online, or has a chunk without identifying content (such as an unfinished download).
    /// </summary>
    public static Task<VideoFileHash?> TryComputeAsync(string filePath, CancellationToken ct = default) =>
        Task.Run(() => TryCompute(filePath, ct), ct);

    private static VideoFileHash? TryCompute(string filePath, CancellationToken ct)
    {
        try
        {
            // Reading an online-only cloud file would download it.
            if ((File.GetAttributes(filePath) & (FileAttributes.Offline | RecallOnDataAccess)) != 0)
                return null;

            using var file = File.OpenHandle(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var size = RandomAccess.GetLength(file);
            if (size < MinimumFileSize)
                return null;

            var hash = (ulong)size;
            var chunk = new byte[ChunkSize];
            foreach (var offset in (long[])[0, size - ChunkSize])
            {
                ct.ThrowIfCancellationRequested();
                for (var filled = 0; filled < ChunkSize;)
                {
                    var read = RandomAccess.Read(file, chunk.AsSpan(filled), offset + filled);
                    if (read == 0)
                        return null;
                    filled += read;
                }

                if (IsRepeatedWord(chunk))
                    return null;

                for (var index = 0; index < ChunkSize; index += sizeof(ulong))
                    hash = unchecked(hash + BinaryPrimitives.ReadUInt64LittleEndian(chunk.AsSpan(index)));
            }

            return new VideoFileHash(hash.ToString("x16", CultureInfo.InvariantCulture), size);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException
                                       or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsRepeatedWord(ReadOnlySpan<byte> chunk) =>
        chunk[sizeof(ulong)..].SequenceEqual(chunk[..^sizeof(ulong)]);
}
