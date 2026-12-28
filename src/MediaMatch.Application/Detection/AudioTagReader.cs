using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace MediaMatch.Application.Detection;

/// <summary>The embedded tags that naming uses. A missing or blank tag is <see langword="null"/>.</summary>
internal sealed class AudioTags
{
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public string? AlbumArtist { get; set; }
    public int? TrackNumber { get; set; }
    public int? DiscNumber { get; set; }
    public string? Genre { get; set; }
    public int? Year { get; set; }
}

/// <summary>
/// Reads ID3v2 (MP3, AAC), Vorbis comments (FLAC, Ogg, Opus) and iTunes tags (M4A). Large values such as
/// embedded pictures are skipped without being loaded.
/// </summary>
internal static class AudioTagReader
{
    private const int MaxTextLength = 64 * 1024;
    private const int MaxOggHeaderLength = 32 * 1024 * 1024;

    /// <summary>Reads the tags of a seekable audio stream; returns <see langword="null"/> when it has none.</summary>
    /// <exception cref="IOException">The stream couldn't be read or ends in the middle of a tag.</exception>
    public static AudioTags? Read(Stream stream)
    {
        var tags = new AudioTags();
        var start = new byte[12];
        var length = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        if (length < 10)
            return null;

        if (StartsWith(start, "ID3"))
        {
            var end = 10 + ReadSynchsafe(start.AsSpan(6));
            ReadId3(stream, start, end, tags);

            // Some FLAC files carry an ID3 tag in front of their own tags.
            stream.Position = Math.Min(end, stream.Length);
            if (stream.ReadAtLeast(start, 4, throwOnEndOfStream: false) >= 4 && StartsWith(start, "fLaC"))
                ReadFlac(stream, end + 4, tags);
        }
        else if (StartsWith(start, "fLaC"))
        {
            ReadFlac(stream, 4, tags);
        }
        else if (StartsWith(start, "OggS"))
        {
            ReadOgg(stream, tags);
        }
        else if (StartsWith(start.AsSpan(4), "ftyp"))
        {
            ReadMp4(stream, tags);
        }

        return tags is { Title: null, Artist: null, Album: null } ? null : tags;
    }

    // ── ID3v2 ───────────────────────────────────────────────────

    private static void ReadId3(Stream stream, ReadOnlySpan<byte> header, long end, AudioTags tags)
    {
        var version = header[3];
        if (version is < 2 or > 4)
            return;

        var flags = header[5];
        var wholeTagUnsynchronized = version < 4 && (flags & 0x80) != 0;
        stream.Position = 10;
        if (wholeTagUnsynchronized)
        {
            // Positions count the original bytes, so the whole tag has to be decoded first.
            if (end > MaxOggHeaderLength)
                return;
            var decoded = RemoveUnsynchronization(ReadBytes(stream, (int)(Math.Min(end, stream.Length) - 10)));
            stream = new MemoryStream(decoded, writable: false);
            end = decoded.Length;
        }

        end = Math.Min(end, stream.Length);
        if (version > 2 && (flags & 0x40) != 0)
        {
            var size = ReadBytes(stream, 4);
            // The 2.4 size includes its own four bytes; the 2.3 size doesn't.
            stream.Position += version == 4
                ? Math.Max(0, ReadSynchsafe(size) - 4)
                : BinaryPrimitives.ReadUInt32BigEndian(size);
        }

        var frameHeaderLength = version == 2 ? 6 : 10;
        while (stream.Position + frameHeaderLength < end)
        {
            var frame = ReadBytes(stream, frameHeaderLength);
            if (frame[0] == 0)
                return;

            var id = Encoding.ASCII.GetString(frame, 0, version == 2 ? 3 : 4);
            long size = version switch
            {
                2 => (frame[3] << 16) | (frame[4] << 8) | frame[5],
                3 => BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(4)),
                _ => ReadId3v24FrameSize(stream, frame, end)
            };
            var next = stream.Position + size;
            if (size <= 0 || next > end)
                return;

            var formatFlags = version == 2 ? 0 : frame[9];
            var encodedOrCompressed = version == 3 ? 0xC0 : 0x0C;
            if (id[0] == 'T' && size <= MaxTextLength && (formatFlags & encodedOrCompressed) == 0)
            {
                var data = ReadBytes(stream, (int)size);
                if (version == 4 && (formatFlags & 0x01) != 0 && data.Length > 4)
                    data = data[4..];
                if (version == 4 && (formatFlags & 0x02) != 0)
                    data = RemoveUnsynchronization(data);
                Set(tags, id, DecodeId3Text(data));
            }

            stream.Position = next;
        }
    }

    // Some programs write 2.4 tags with plain sizes. The right reading leads to another frame or the end.
    private static long ReadId3v24FrameSize(Stream stream, byte[] frame, long end)
    {
        var synchsafe = ReadSynchsafe(frame.AsSpan(4));
        var plain = BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(4));
        if (synchsafe == plain)
            return synchsafe;

        var position = stream.Position;
        var usePlain = !LeadsToFrame(synchsafe) && LeadsToFrame(plain);
        stream.Position = position;
        return usePlain ? plain : synchsafe;

        bool LeadsToFrame(long size)
        {
            var next = position + size;
            if (next >= end)
                return next == end;
            stream.Position = next;
            var value = stream.ReadByte();
            return value is 0 or >= 'A' and <= 'Z';
        }
    }

    private static string? DecodeId3Text(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
            return null;

        var text = data[1..];
        var decoded = data[0] switch
        {
            1 when text is [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode.GetString(text[2..]),
            1 when text is [0xFF, 0xFE, ..] => Encoding.Unicode.GetString(text[2..]),
            1 => Encoding.Unicode.GetString(text),
            2 => Encoding.BigEndianUnicode.GetString(text),
            3 => Encoding.UTF8.GetString(text),
            _ => Encoding.Latin1.GetString(text)
        };

        // Several values are separated by a null character; naming uses the first one.
        return decoded.Split('\0')[0].TrimStart('\uFEFF');
    }

    private static byte[] RemoveUnsynchronization(byte[] data)
    {
        var result = new byte[data.Length];
        var length = 0;
        for (var index = 0; index < data.Length; index++)
        {
            result[length++] = data[index];
            if (data[index] == 0xFF && index + 1 < data.Length && data[index + 1] == 0)
                index++;
        }

        return result[..length];
    }

    private static int ReadSynchsafe(ReadOnlySpan<byte> data) =>
        ((data[0] & 0x7F) << 21) | ((data[1] & 0x7F) << 14) | ((data[2] & 0x7F) << 7) | (data[3] & 0x7F);

    // ── Vorbis comments ─────────────────────────────────────────

    private static void ReadFlac(Stream stream, long position, AudioTags tags)
    {
        stream.Position = position;
        while (stream.Position + 4 <= stream.Length)
        {
            var header = ReadBytes(stream, 4);
            var next = stream.Position + ((header[1] << 16) | (header[2] << 8) | header[3]);
            if ((header[0] & 0x7F) == 4)
            {
                ReadVorbisComments(stream, tags);
                return;
            }

            if ((header[0] & 0x80) != 0 || next > stream.Length)
                return;
            stream.Position = next;
        }
    }

    // The comments are the second packet of the first logical stream.
    private static void ReadOgg(Stream stream, AudioTags tags)
    {
        stream.Position = 0;
        using var packet = new MemoryStream();
        var packetIndex = 0;
        byte[]? serial = null;
        while (packetIndex < 2 && stream.Position + 27 <= stream.Length)
        {
            var page = ReadBytes(stream, 27);
            if (!StartsWith(page, "OggS"))
                return;

            var segments = ReadBytes(stream, page[26]);
            serial ??= page[14..18];
            if (!page.AsSpan(14, 4).SequenceEqual(serial))
            {
                stream.Position += segments.Sum(segment => segment);
                continue;
            }

            foreach (var segment in segments)
            {
                if (packetIndex == 1)
                    packet.Write(ReadBytes(stream, segment));
                else
                    stream.Position += segment;
                if (segment < 255 && ++packetIndex == 2)
                    break;
            }

            if (packet.Length > MaxOggHeaderLength)
                return;
        }

        var data = packet.GetBuffer().AsSpan(0, (int)packet.Length);
        packet.Position = StartsWith(data, "OpusTags") ? 8
            : data.Length > 7 && StartsWith(data[1..], "vorbis") ? 7
            : packet.Length;
        ReadVorbisComments(packet, tags);
    }

    private static void ReadVorbisComments(Stream stream, AudioTags tags)
    {
        if (stream.Position + 8 > stream.Length)
            return;

        var vendorLength = ReadLength(stream);
        if (stream.Position + vendorLength + 4 > stream.Length)
            return;

        stream.Position += vendorLength;
        var count = ReadLength(stream);
        for (var index = 0L; index < count && stream.Position + 4 <= stream.Length; index++)
        {
            var length = ReadLength(stream);
            var next = stream.Position + length;
            if (next > stream.Length)
                return;

            if (length <= MaxTextLength)
            {
                var comment = Encoding.UTF8.GetString(ReadBytes(stream, (int)length));
                var separator = comment.IndexOf('=');
                if (separator > 0)
                    Set(tags, comment[..separator].ToUpperInvariant(), comment[(separator + 1)..]);
            }

            stream.Position = next;
        }

        static long ReadLength(Stream stream) => BinaryPrimitives.ReadUInt32LittleEndian(ReadBytes(stream, 4));
    }

    // ── iTunes tags ─────────────────────────────────────────────

    private static void ReadMp4(Stream stream, AudioTags tags)
    {
        var position = 0L;
        var end = stream.Length;
        foreach (var name in new[] { "moov", "udta", "meta", "ilst" })
        {
            if (FindAtom(stream, name, position, end) is not { } atom)
                return;
            (position, end) = atom;
            if (name == "meta")
                position += 4;
        }

        while (ReadAtom(stream, position, end) is { } item)
        {
            position = item.End;
            if (item.Name is not ("\u00A9nam" or "\u00A9ART" or "\u00A9alb" or "aART" or
                    "\u00A9gen" or "\u00A9day" or "trkn" or "disk") ||
                ReadAtom(stream, item.Start, item.End) is not { Name: "data" } data ||
                data.End - data.Start is < 8 or > MaxTextLength)
            {
                continue;
            }

            stream.Position = data.Start + 8;
            var value = ReadBytes(stream, (int)(data.End - data.Start - 8));
            Set(
                tags,
                item.Name,
                item.Name is "trkn" or "disk"
                    ? value.Length < 4
                        ? null
                        : BinaryPrimitives.ReadUInt16BigEndian(value.AsSpan(2)).ToString(CultureInfo.InvariantCulture)
                    : Encoding.UTF8.GetString(value));
        }
    }

    private static (long Start, long End)? FindAtom(Stream stream, string name, long position, long end)
    {
        while (ReadAtom(stream, position, end) is { } atom)
        {
            if (atom.Name == name)
                return (atom.Start, atom.End);
            position = atom.End;
        }

        return null;
    }

    private static (string Name, long Start, long End)? ReadAtom(Stream stream, long position, long end)
    {
        if (position + 8 > end)
            return null;

        stream.Position = position;
        var header = ReadBytes(stream, 8);
        long size = BinaryPrimitives.ReadUInt32BigEndian(header);
        var start = position + 8;
        if (size == 1)
        {
            if (position + 16 > end)
                return null;
            size = BinaryPrimitives.ReadInt64BigEndian(ReadBytes(stream, 8));
            start += 8;
        }

        var atomEnd = size == 0 ? end : position + size;
        return atomEnd < start || atomEnd > end
            ? null
            : (Encoding.Latin1.GetString(header, 4, 4), start, atomEnd);
    }

    // ── Shared ──────────────────────────────────────────────────

    // The first value of a tag wins, so an artist list doesn't end with its last name.
    private static void Set(AudioTags tags, string name, string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value))
            return;

        switch (name)
        {
            case "TIT2" or "TT2" or "TITLE" or "\u00A9nam": tags.Title ??= value; break;
            case "TPE1" or "TP1" or "ARTIST" or "\u00A9ART": tags.Artist ??= value; break;
            case "TALB" or "TAL" or "ALBUM" or "\u00A9alb": tags.Album ??= value; break;
            case "TPE2" or "TP2" or "ALBUMARTIST" or "ALBUM ARTIST" or "aART": tags.AlbumArtist ??= value; break;
            case "TCON" or "TCO" or "GENRE" or "\u00A9gen": tags.Genre ??= value; break;
            case "TRCK" or "TRK" or "TRACKNUMBER" or "trkn": tags.TrackNumber ??= ParseNumber(value); break;
            case "TPOS" or "TPA" or "DISCNUMBER" or "disk": tags.DiscNumber ??= ParseNumber(value); break;
            case "TDRC" or "TYER" or "TYE" or "DATE" or "YEAR" or "\u00A9day":
                tags.Year ??= value.Length >= 4 ? ParseNumber(value[..4]) : null;
                break;
        }
    }

    // "3/12" means track 3 of 12.
    private static int? ParseNumber(string value) =>
        int.TryParse(value.Split('/')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) &&
        number > 0
            ? number
            : null;

    private static byte[] ReadBytes(Stream stream, int count)
    {
        var data = new byte[count];
        stream.ReadExactly(data);
        return data;
    }

    private static bool StartsWith(ReadOnlySpan<byte> data, string text)
    {
        if (data.Length < text.Length)
            return false;
        for (var index = 0; index < text.Length; index++)
        {
            if (data[index] != text[index])
                return false;
        }

        return true;
    }
}
