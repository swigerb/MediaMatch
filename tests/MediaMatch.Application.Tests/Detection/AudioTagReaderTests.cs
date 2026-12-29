using System.Buffers.Binary;
using System.Text;
using FluentAssertions;
using MediaMatch.Application.Detection;

namespace MediaMatch.Application.Tests.Detection;

public sealed class AudioTagReaderTests
{
    private static readonly string[] Comments =
    [
        "TITLE=Hoppípolla", "ARTIST=Sigur Rós", "ALBUM=Takk...", "ALBUMARTIST=Sigur Rós",
        "TRACKNUMBER=3/11", "DISCNUMBER=1", "DATE=2005-09-12"
    ];

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Read_Id3_ReadsEveryTag(byte version)
    {
        // Encoding 1 is UTF-16 with a byte order mark.
        static byte[] Text(string value) => [1, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes(value)];
        byte[] body =
        [
            .. Frame("TIT2", Text("Hoppípolla")), .. Frame("TPE1", Text("Sigur Rós")),
            .. Frame("TALB", Text("Takk...")), .. Frame("TPE2", Text("Sigur Rós")),
            .. Frame("TRCK", Text("3/11")), .. Frame("TPOS", Text("1/1")),
            .. Frame(version == 4 ? "TDRC" : "TYER", Text("2005"))
        ];

        ShouldHaveAllTags(Read([.. "ID3"u8, version, 0, 0, .. Synchsafe(body.Length), .. body, 0xFF, 0xFB]));

        byte[] Frame(string id, byte[] data) =>
        [
            .. Encoding.ASCII.GetBytes(id),
            .. version == 4 ? Synchsafe(data.Length) : BigEndian(data.Length),
            0, 0, .. data
        ];
    }

    [Fact]
    public void Read_Flac_SkipsOtherBlocks()
    {
        var comments = VorbisComment();
        ShouldHaveAllTags(Read(
        [
            .. "fLaC"u8, 0, 0, 0, 34, .. new byte[34],
            0x84, .. BigEndian(comments.Length)[1..], .. comments
        ]));
    }

    [Fact]
    public void Read_Mp4_ReadsItunesTags()
    {
        byte[] list = Atom("ilst",
        [
            .. Item("\u00A9nam", "Hoppípolla"), .. Item("\u00A9ART", "Sigur Rós"), .. Item("\u00A9alb", "Takk..."),
            .. Item("aART", "Sigur Rós"), .. Item("\u00A9day", "2005-09-12"),
            .. Atom("trkn", Atom("data", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 11, 0, 0])),
            .. Atom("disk", Atom("data", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1]))
        ]);
        byte[] meta = Atom("meta", [0, 0, 0, 0, .. list]);

        ShouldHaveAllTags(Read(
        [
            .. Atom("ftyp", "M4A \0\0\0\0"u8.ToArray()), .. Atom("mdat", new byte[50]),
            .. Atom("moov", Atom("udta", meta))
        ]));

        static byte[] Item(string name, string value) =>
            Atom(name, Atom("data", [0, 0, 0, 1, 0, 0, 0, 0, .. Encoding.UTF8.GetBytes(value)]));
    }

    [Fact]
    public void Read_DamagedFiles_NeverFailsUnexpectedly()
    {
        var random = new Random(315);
        var comments = VorbisComment();
        byte[] good = [.. "fLaC"u8, 0x84, .. BigEndian(comments.Length)[1..], .. comments];
        byte[][] starts = [good, [.. "ID3"u8, 3, 0x80, 0, 0, 0, 2, 0, .. "TIT2"u8], [0, 0, 0, 8, .. "ftyp"u8], [.. "OggS"u8]];
        for (var i = 0; i < 2000; i++)
        {
            byte[] bytes = [.. starts[i % starts.Length], .. new byte[200]];
            for (var change = 0; change < 5; change++)
                bytes[random.Next(4, bytes.Length)] = (byte)random.Next(256);

            var read = () =>
            {
                try
                {
                    Read(bytes);
                }
                catch (IOException)
                {
                    // The caller handles a file that ends early.
                }
            };
            read.Should().NotThrow($"round {i}");
        }
    }

    private static AudioTags? Read(byte[] bytes) => AudioTagReader.Read(new MemoryStream(bytes));

    private static void ShouldHaveAllTags(AudioTags? tags)
    {
        tags!.Title.Should().Be("Hoppípolla");
        tags.Artist.Should().Be("Sigur Rós");
        tags.Album.Should().Be("Takk...");
        tags.AlbumArtist.Should().Be("Sigur Rós");
        tags.TrackNumber.Should().Be(3);
        tags.DiscNumber.Should().Be(1);
        tags.Year.Should().Be(2005);
    }

    private static byte[] VorbisComment() =>
    [
        .. LittleEndian(0), .. LittleEndian(Comments.Length),
        .. Comments.SelectMany(comment =>
        {
            var text = Encoding.UTF8.GetBytes(comment);
            return LittleEndian(text.Length).Concat(text);
        })
    ];

    private static byte[] Atom(string name, byte[] data) =>
        [.. BigEndian(data.Length + 8), .. Encoding.Latin1.GetBytes(name), .. data];

    private static byte[] Synchsafe(int value) =>
        [(byte)(value >> 21 & 0x7F), (byte)(value >> 14 & 0x7F), (byte)(value >> 7 & 0x7F), (byte)(value & 0x7F)];

    private static byte[] BigEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] LittleEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }
}
