using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class Issue29TemplateSafetyTests
{
    [Theory]
    [InlineData("{unknown}/{n}", "unknown")]
    [InlineData("{n} ({y})", "y")]
    public async Task PreviewAndApply_UnknownOrMissingToken_MakesNoMutation(
        string pattern,
        string actionableToken)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_invalid_").FullName;
        var journalPath = Path.Combine(root, "undo.json");
        try
        {
            var source = Path.Combine(root, "movie.mkv");
            await File.WriteAllTextAsync(source, "original");

            var pipeline = new Mock<IMatchingPipeline>();
            pipeline
                .Setup(value => value.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "TMDb",
                    Movie: pattern.Contains("{y}", StringComparison.Ordinal)
                        ? new Movie("Movie", 0)
                        : new Movie("Movie", 2020)));
            var preview = new RenamePreviewService(
                pipeline.Object,
                new ScribanExpressionEngine());

            var plan = await preview.PreviewPlanAsync(
                [source],
                pattern,
                root,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeFalse();
            plan.Items[0].Warnings.Should().ContainSingle(
                warning => warning.Contains(actionableToken, StringComparison.OrdinalIgnoreCase) &&
                    warning.Contains("token", StringComparison.OrdinalIgnoreCase));

            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var organization = new FileOrganizationService(
                preview,
                new PhysicalFileSystem(),
                undoJournal: undo);
            var results = await organization.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            (await File.ReadAllTextAsync(source)).Should().Be("original");
            File.Exists(journalPath).Should().BeFalse();
            (await undo.GetJournalAsync()).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SecondApply_OfOrganizedDefaultMovie_IsNoOpWithoutNewJournalMutation()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_idempotent_").FullName;
        var outputRoot = Directory.CreateDirectory(Path.Combine(root, "library")).FullName;
        var journalPath = Path.Combine(root, "undo.json");
        try
        {
            var source = Path.Combine(root, "Inception.2010.mkv");
            await File.WriteAllTextAsync(source, "movie");

            var pipeline = new Mock<IMatchingPipeline>();
            pipeline
                .Setup(value => value.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "TMDb",
                    Movie: new Movie("Inception", 2010, TmdbId: 27205)));
            var preview = new RenamePreviewService(
                pipeline.Object,
                new ScribanExpressionEngine());
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var organization = new FileOrganizationService(
                preview,
                new PhysicalFileSystem(),
                undoJournal: undo);

            var pattern = new AppSettings().RenamePatterns.MoviePattern;
            var first = await preview.PreviewPlanAsync(
                [source],
                pattern,
                outputRoot,
                RenameAction.Move);
            var firstApply = await organization.ApplyAsync(first);
            var firstJournal = await undo.GetJournalAsync();

            var organizedPath = first.Items[0].NewPath!;
            var second = await preview.PreviewPlanAsync(
                [organizedPath],
                pattern,
                outputRoot,
                RenameAction.Move);
            var secondApply = await organization.ApplyAsync(second);
            var secondJournal = await undo.GetJournalAsync();

            firstApply.Should().ContainSingle().Which.Success.Should().BeTrue();
            second.Items[0].NewPath.Should().Be(organizedPath);
            secondApply.Should().ContainSingle();
            secondApply[0].Warnings.Should().Contain(
                warning => warning.Contains("identical", StringComparison.OrdinalIgnoreCase));
            firstJournal.Should().ContainSingle();
            secondJournal.Should().HaveCount(firstJournal.Count);
            secondJournal.Should().OnlyContain(
                entry => entry.SessionId == firstJournal[0].SessionId &&
                    entry.NewPath == firstJournal[0].NewPath);
            Directory.EnumerateFiles(outputRoot, "*", SearchOption.AllDirectories)
                .Should().ContainSingle(path =>
                    DestinationPathSafetyPublicEquivalent.PathEquals(path, organizedPath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(MediaType.Movie, "..")]
    [InlineData(MediaType.Movie, @"C:\escape")]
    [InlineData(MediaType.Movie, "CON")]
    [InlineData(MediaType.Movie, "Name.")]
    [InlineData(MediaType.TvSeries, "..")]
    [InlineData(MediaType.TvSeries, @"C:\escape")]
    [InlineData(MediaType.TvSeries, "CON")]
    [InlineData(MediaType.TvSeries, "Name.")]
    [InlineData(MediaType.Anime, "..")]
    [InlineData(MediaType.Anime, @"C:\escape")]
    [InlineData(MediaType.Anime, "CON")]
    [InlineData(MediaType.Anime, "Name.")]
    [InlineData(MediaType.Music, "..")]
    [InlineData(MediaType.Music, @"C:\escape")]
    [InlineData(MediaType.Music, "CON")]
    [InlineData(MediaType.Music, "Name.")]
    public async Task ShippedDefaultTemplate_WithHostileMetadata_ProducesContainedDestination(
        MediaType mediaType,
        string hostileMetadata)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_hostile_").FullName;
        var outputRoot = Directory.CreateDirectory(Path.Combine(root, "library")).FullName;
        try
        {
            var sourceName = mediaType == MediaType.Music
                ? hostileMetadata switch
                {
                    ".." => ".. - Song.flac",
                    @"C:\escape" => "C - escape - Song.flac",
                    "CON" => "CON - Song.flac",
                    "Name." => "Name. - Song.flac",
                    _ => "source.flac"
                }
                : "source.mkv";
            var source = Path.Combine(root, sourceName);
            await File.WriteAllTextAsync(source, "source");

            var settings = new AppSettings();
            var pattern = RenamePatternSelector.Select(settings, mediaType);
            var pipeline = new Mock<IMatchingPipeline>();
            MatchResult match = mediaType switch
            {
                MediaType.Movie => new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "TMDb",
                    Movie: new Movie(hostileMetadata, 2020)),
                MediaType.TvSeries => new MatchResult(
                    MediaType.TvSeries,
                    0.95f,
                    "TVDb",
                    Episode: new Episode(hostileMetadata, 2, 5, "Pilot")),
                MediaType.Anime => new MatchResult(
                    MediaType.Anime,
                    0.95f,
                    "AniDB",
                    Episode: new Episode(hostileMetadata, 2, 5, "Pilot")),
                MediaType.Music => new MatchResult(
                    MediaType.Music,
                    0.95f,
                    "MusicBrainz"),
                _ => throw new ArgumentOutOfRangeException(nameof(mediaType))
            };
            pipeline
                .Setup(value => value.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(match);
            var preview = new RenamePreviewService(
                pipeline.Object,
                new ScribanExpressionEngine());

            var plan = await preview.PreviewPlanAsync(
                [source],
                pattern,
                outputRoot,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeTrue(
                $"the {mediaType} default must produce a valid contained destination");
            plan.Items[0].NewPath.Should().NotBeNull();
            var relative = Path.GetRelativePath(outputRoot, plan.Items[0].NewPath!);
            relative.Should().NotStartWith("..");
            Path.IsPathRooted(relative).Should().BeFalse();

            plan.Items[0].Warnings.Should().Contain(
                warning => warning.Contains("Metadata", StringComparison.OrdinalIgnoreCase) &&
                    (warning.Contains("{n}", StringComparison.OrdinalIgnoreCase) ||
                     warning.Contains("albumartist", StringComparison.OrdinalIgnoreCase) ||
                     warning.Contains("album", StringComparison.OrdinalIgnoreCase) ||
                     warning.Contains("title", StringComparison.OrdinalIgnoreCase)),
                $"sanitizing {mediaType} metadata {hostileMetadata} must name the changed token");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PlainInvalidCharacterReplacement_IsSilent()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_plain_char_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            await File.WriteAllTextAsync(source, "source");
            var pipeline = new Mock<IMatchingPipeline>();
            pipeline
                .Setup(value => value.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "TMDb",
                    Movie: new Movie("Bad:Name", 2020)));
            var preview = new RenamePreviewService(
                pipeline.Object,
                new ScribanExpressionEngine());

            var plan = await preview.PreviewPlanAsync(
                [source],
                new AppSettings().RenamePatterns.MoviePattern,
                root,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeTrue();
            plan.Items[0].Warnings.Should().NotContain(
                warning => warning.Contains("Metadata", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(0.40f)]
    [InlineData(0.95f)]
    public async Task MusicMatch_NotApplyReady_IsRejectedAndNeverUsesUnknownFallback(
        float confidence)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_music_gate_").FullName;
        try
        {
            var source = Path.Combine(root, "01 - Song.flac");
            await File.WriteAllTextAsync(source, "flac");
            var match = confidence < 0.85f
                ? new MatchResult(MediaType.Music, confidence, "Fixture")
                : new MatchResult(
                    MediaType.Music,
                    confidence,
                    "Fixture",
                    Candidates:
                    [
                        new MatchIdentity(
                            MediaType.Music,
                            "Song A",
                            2020,
                            null,
                            null,
                            null,
                            "Fixture",
                            null),
                        new MatchIdentity(
                            MediaType.Music,
                            "Song B",
                            2020,
                            null,
                            null,
                            null,
                            "Fixture",
                            null)
                    ]);

            match.IsApplyReady.Should().BeFalse();
            var pipeline = new Mock<IMatchingPipeline>();
            pipeline
                .Setup(value => value.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(match);
            var preview = new RenamePreviewService(
                pipeline.Object,
                new ScribanExpressionEngine());

            var plan = await preview.PreviewPlanAsync(
                [source],
                new AppSettings().MusicRenamePattern,
                root,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeFalse();
            if (confidence < 0.85f)
                plan.Items[0].Warnings.Should().Contain(
                    warning => warning.Contains("Low confidence", StringComparison.OrdinalIgnoreCase));
            plan.Items[0].NewPath.Should().NotContain("Unknown Artist");
            plan.Items[0].NewPath.Should().NotContain("Unknown Album");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MultiDiscMusicTracks_SameTrackNumber_ProduceDistinctDestinations()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_multidisc_").FullName;
        var outputRoot = Directory.CreateDirectory(Path.Combine(root, "library")).FullName;
        try
        {
            var disc1 = Directory.CreateDirectory(Path.Combine(root, "CD1")).FullName;
            var disc2 = Directory.CreateDirectory(Path.Combine(root, "CD2")).FullName;
            var first = Path.Combine(disc1, "01 - Same Song.flac");
            var second = Path.Combine(disc2, "01 - Same Song.flac");
            await File.WriteAllTextAsync(first, "disc 1");
            await File.WriteAllTextAsync(second, "disc 2");
            var pipeline = new Mock<IMatchingPipeline>();
            pipeline
                .Setup(value => value.ProcessAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((string path, CancellationToken _) =>
                    new MatchResult(
                        MediaType.Music,
                        0.95f,
                        "Fixture"));

            var preview = new RenamePreviewService(
                pipeline.Object,
                new ScribanExpressionEngine());
            var plan = await preview.PreviewPlanAsync(
                [first, second],
                new AppSettings().MusicRenamePattern,
                outputRoot,
                RenameAction.Move);

            plan.Items.Should().HaveCount(2);
            plan.Items.Should().OnlyContain(item => item.Success);
            plan.Items.Select(item => item.NewPath).Should().OnlyHaveUniqueItems();
            plan.Items[0].NewPath.Should().Contain(
                $"{Path.DirectorySeparatorChar}1{Path.DirectorySeparatorChar}01",
                because: "disc 1 and disc 2 must use distinct disc segments");
            plan.Items[1].NewPath.Should().Contain(
                $"{Path.DirectorySeparatorChar}2{Path.DirectorySeparatorChar}01",
                because: "disc 1 and disc 2 must use distinct disc segments");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SupportedBindingValues_EqualUnionOfRealMediaBindings()
    {
        var engineType = typeof(ScribanExpressionEngine);
        var field = engineType.GetField(
            "SupportedBindingValues",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        field.Should().NotBeNull();
        var supported = (IReadOnlyDictionary<string, object>)field!.GetValue(null)!;

        var file = Path.Combine("library", "source.mkv");
        var movie = MediaBindings.ForMovie(
            new Movie("Movie", 2020),
            new MovieInfo(
                "Movie",
                2020,
                1,
                "tt0000001",
                null,
                null,
                null,
                1f,
                null,
                "Rating",
                ["Genre"],
                [new Person("Actor", "Actor", "Actor")],
                [new Person("Director", "Director", "Director", "Director")]),
            techInfo: MediaTechnicalInfo.Unknown,
            filePath: file);
        var episode = MediaBindings.ForEpisode(
            new Episode("Series", 1, 2, "Title"),
            new SeriesInfo(
                "Series",
                "1",
                null,
                null,
                null,
                null,
                null,
                ["Genre"]),
            techInfo: MediaTechnicalInfo.Unknown,
            filePath: file);
        var music = MediaBindings.ForMusic(
            new MusicTrack(
                "Title",
                "Artist",
                Album: "Album",
                AlbumArtist: "Album Artist",
                TrackNumber: 1,
                DiscNumber: 1,
                Year: 2020),
            file);

        var realKeys = movie.GetAllBindings().Keys
            .Concat(episode.GetAllBindings().Keys)
            .Concat(music.GetAllBindings().Keys)
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);

        supported.Keys.Should().BeEquivalentTo(realKeys);
    }

    [Fact]
    public void MatchResult_HasApplyReadyMusicIdentity()
    {
        typeof(MatchResult)
            .GetProperty("Music")
            .Should().NotBeNull(
                "music matches need an explicit apply-ready identity instead of a local-file bypass");
    }

    private static class DestinationPathSafetyPublicEquivalent
    {
        public static bool PathEquals(string left, string right) =>
            string.Equals(
                Path.GetFullPath(left),
                Path.GetFullPath(right),
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal);
    }
}
