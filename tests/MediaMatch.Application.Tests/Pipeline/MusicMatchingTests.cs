using System.Text;
using FluentAssertions;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Pipeline;

public sealed class MusicMatchingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mediamatch_music_").FullName;
    private readonly Mock<IMusicIdentifier> _identifier = new(MockBehavior.Strict);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task ProcessAsync_CompleteTags_StaysOffline()
    {
        var file = CreateSong("title", "artist", "album");

        var result = await CreatePipeline().ProcessAsync(file);

        result.IsApplyReady.Should().BeTrue();
        result.ProviderSource.Should().Be("Tags");
        result.Music!.Album.Should().Be("album");
    }

    [Fact]
    public async Task ProcessAsync_NoTags_UsesTheSound()
    {
        var file = CreateSong(null, null, null);
        SetIdentified(new MusicTrack("Karma Police", "Radiohead", "OK Computer", MusicBrainzId: "id"));

        var result = await CreatePipeline().ProcessAsync(file);

        result.IsApplyReady.Should().BeTrue();
        result.Music!.Title.Should().Be("Karma Police");
        MatchIdentity.From(result)!.ProviderId.Should().Be("id");
    }

    [Fact]
    public async Task ProcessAsync_SeveralSongs_NeedsAChoice()
    {
        var file = CreateSong(null, null, null);
        SetIdentified(
            new MusicTrack("One", "A", MusicBrainzId: "1"),
            new MusicTrack("Two", "B", MusicBrainzId: "2"));

        var result = await CreatePipeline().ProcessAsync(file);

        result.IsApplyReady.Should().BeFalse();
        result.IsAmbiguous.Should().BeTrue();
        result.Candidates.Should().HaveCount(2);
    }

    [Fact]
    public async Task ProcessAsync_ChosenSong_GetsItsDetails()
    {
        var file = CreateSong(null, null, null);
        _identifier
            .Setup(identifier => identifier.GetTrackAsync(
                "2", file, It.IsAny<MusicTrack?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicTrack("Two", "B", "Album", MusicBrainzId: "2"));

        var result = await CreatePipeline().ProcessAsync(file, MatchSelection.FromIdentity(
            MatchIdentity.From(new MusicTrack("Two", "B", MusicBrainzId: "2"), "AcoustID", "musicbrainz", 0.9f)));

        result.IsApplyReady.Should().BeTrue();
        result.Music!.Title.Should().Be("Two");
    }

    [Theory]
    [InlineData(MusicIdentificationStatus.ToolMissing, "fpcalc")]
    [InlineData(MusicIdentificationStatus.UserKeyMissing, "AcoustID key")]
    public async Task Preview_WithoutToolOrKey_SaysWhatIsMissing(MusicIdentificationStatus status, string expected)
    {
        var file = CreateSong(null, null, null);
        SetStatus(status);

        var preview = await new RenamePreviewService(CreatePipeline(), new Application.Expressions.ScribanExpressionEngine())
            .PreviewAsync([file], "{artist} - {t}");

        preview.Should().ContainSingle().Which.Warnings[0].Should().Contain(expected);
    }

    [Fact]
    public async Task ProcessAsync_TagsWithoutAlbumAndNoTool_KeepsTheTags()
    {
        var file = CreateSong("title", "artist", null);
        SetStatus(MusicIdentificationStatus.ToolMissing);

        var result = await CreatePipeline().ProcessAsync(file);

        result.IsApplyReady.Should().BeTrue();
        result.Music!.Title.Should().Be("title");
    }

    [Fact]
    public void Plan_Music_UsesTheMusicFolderAndNeverTheSeriesFolder()
    {
        var file = CreateSong(null, null, null);
        var planner = new ProductionWorkflowSettings(new MediaDetector());
        var settings = new AppSettings
        {
            OutputFolders = new OutputFolderSettings { SeriesRoot = Path.Combine(_folder, "TV") }
        };

        planner.Plan(settings, [file], new()).Targets[file].OutputRoot.Should().Be(_folder);

        settings.OutputFolders.MusicRoot = Path.Combine(_folder, "Songs");
        planner.Plan(settings, [file], new()).Targets[file].OutputRoot
            .Should().Be(Path.Combine(_folder, "Songs"));
    }

    private MatchingPipeline CreatePipeline() => new([], [], musicIdentifier: _identifier.Object);

    private void SetStatus(MusicIdentificationStatus status) => Set(MusicIdentification.None(status));

    private void SetIdentified(params MusicTrack[] tracks) => Set(new MusicIdentification(
        MusicIdentificationStatus.Identified,
        tracks.Select(track => new MusicCandidate(track, 0.95f)).ToArray()));

    private void Set(MusicIdentification result) =>
        _identifier
            .Setup(identifier => identifier.IdentifyAsync(
                It.IsAny<string>(), It.IsAny<MusicTrack?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private string CreateSong(string? title, string? artist, string? album)
    {
        var path = Path.Combine(_folder, "unknown.mp3");
        byte[] body = [.. Frame("TIT2", title), .. Frame("TPE1", artist), .. Frame("TALB", album)];
        File.WriteAllBytes(path, [.. "ID3"u8, 4, 0, 0, 0, 0, 0, (byte)body.Length, .. body, 0xFF, 0xFB]);
        return path;

        static byte[] Frame(string id, string? text) => text is null
            ? []
            : [.. Encoding.ASCII.GetBytes(id), 0, 0, 0, (byte)(text.Length + 1), 0, 0, 3, .. Encoding.UTF8.GetBytes(text)];
    }
}
