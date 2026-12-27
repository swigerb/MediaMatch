using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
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

    [Fact]
    public async Task RepeatCopy_OfOrganizedMovieAndEpisode_CountsNoWorkAndKeepsFiles()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_repeat_copy_").FullName;
        var outputRoot = Directory.CreateDirectory(Path.Combine(root, "library")).FullName;
        var journalPath = Path.Combine(root, "undo.json");
        try
        {
            var movieSource = Path.Combine(root, "Movie.1999.mkv");
            var episodeSource = Path.Combine(root, "Show.S01E02.mkv");
            await File.WriteAllTextAsync(movieSource, "movie");
            await File.WriteAllTextAsync(episodeSource, "episode");

            var pipeline = new Mock<IMatchingPipeline>();
            pipeline
                .Setup(value => value.ProcessAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((string path, CancellationToken _) =>
                    Path.GetFileName(path).Contains("Show", StringComparison.OrdinalIgnoreCase)
                        ? new MatchResult(
                            MediaType.TvSeries,
                            0.99f,
                            "TVmaze",
                            Episode: new Episode("Show", 1, 2, "Pilot"))
                        : new MatchResult(
                            MediaType.Movie,
                            0.99f,
                            "Wikidata",
                            Movie: new Movie("Movie", 1999, ProviderId: "Q83495")));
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
            var batch = new BatchOperationService(
                organization,
                undoService: undo);

            var moviePlan = await preview.PreviewPlanAsync(
                [movieSource],
                "Movies/{n} ({y})/{n} ({y}){extension}",
                outputRoot,
                RenameAction.Copy);
            var episodePlan = await preview.PreviewPlanAsync(
                [episodeSource],
                "Series/{n}/Season {s00}/{n} - {s00e00} - {t}{extension}",
                outputRoot,
                RenameAction.Copy);

            var firstMovie = await batch.ExecuteAsync(moviePlan);
            var firstEpisode = await batch.ExecuteAsync(episodePlan);
            var firstJournal = await undo.GetJournalAsync();
            var organizedPaths = new[] {
                moviePlan.Items[0].NewPath!,
                episodePlan.Items[0].NewPath!
            };
            var before = organizedPaths
                .Select(path => new FileInfo(path))
                .Select(info => (
                    Path: info.FullName,
                    Bytes: File.ReadAllBytes(info.FullName),
                    Length: info.Length,
                    LastWrite: info.LastWriteTimeUtc,
                    Creation: info.CreationTimeUtc))
                .ToArray();

            var repeatMovie = await preview.PreviewPlanAsync(
                [organizedPaths[0]],
                "Movies/{n} ({y})/{n} ({y}){extension}",
                outputRoot,
                RenameAction.Copy);
            var repeatEpisode = await preview.PreviewPlanAsync(
                [organizedPaths[1]],
                "Series/{n}/Season {s00}/{n} - {s00e00} - {t}{extension}",
                outputRoot,
                RenameAction.Copy);
            var repeatPlan = new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                RenameAction.Copy,
                [.. repeatMovie.Items, .. repeatEpisode.Items]);

            var repeated = await batch.ExecuteAsync(repeatPlan);
            var secondJournal = await undo.GetJournalAsync();

            firstMovie.CompletedCount.Should().Be(1);
            firstEpisode.CompletedCount.Should().Be(1);
            firstJournal.Should().HaveCount(2);
            repeated.CompletedCount.Should().Be(0);
            repeated.FailedCount.Should().Be(0);
            repeated.Files.Should().OnlyContain(file =>
                file.Status == BatchFileStatus.Skipped);
            secondJournal.Select(entry => entry.EntryId)
                .Should().BeEquivalentTo(firstJournal.Select(entry => entry.EntryId));
            foreach (var expected in before)
            {
                var current = new FileInfo(expected.Path);
                File.ReadAllBytes(expected.Path).Should().Equal(expected.Bytes);
                current.Length.Should().Be(expected.Length);
                current.LastWriteTimeUtc.Should().Be(expected.LastWrite);
                current.CreationTimeUtc.Should().Be(expected.Creation);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MixedRepeatCopy_JournalsAndCountsOnlyRealOperation()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_mixed_copy_").FullName;
        var outputRoot = Directory.CreateDirectory(Path.Combine(root, "library")).FullName;
        var journalPath = Path.Combine(root, "undo.json");
        try
        {
            var organized = Path.Combine(outputRoot, "organized.mkv");
            var source = Path.Combine(root, "source.mkv");
            var destination = Path.Combine(outputRoot, "destination.mkv");
            await File.WriteAllTextAsync(organized, "organized");
            await File.WriteAllTextAsync(source, "source");
            var identity = new MatchIdentity(
                MediaType.Movie,
                "Movie",
                1999,
                null,
                null,
                null,
                "fixture",
                "Q83495",
                Confidence: 1);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                RenameAction.Copy,
                [
                    new FileOrganizationResult(
                        organized,
                        organized,
                        1,
                        MediaType.Movie,
                        [],
                        true,
                        identity),
                    new FileOrganizationResult(
                        source,
                        destination,
                        1,
                        MediaType.Movie,
                        [],
                        true,
                        identity)
                ]);
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var organization = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem(),
                undoJournal: undo);
            var batch = new BatchOperationService(
                organization,
                undoService: undo);

            var result = await batch.ExecuteAsync(plan);
            var journal = await undo.GetJournalAsync();

            result.CompletedCount.Should().Be(1);
            result.FailedCount.Should().Be(0);
            result.Files[0].Status.Should().Be(BatchFileStatus.Skipped);
            result.Files[1].Status.Should().Be(BatchFileStatus.Success);
            journal.Should().ContainSingle().Which.OriginalPath.Should().Be(source);
            (await File.ReadAllTextAsync(organized)).Should().Be("organized");
            (await File.ReadAllTextAsync(destination)).Should().Be("source");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(RenameAction.Copy)]
    [InlineData(RenameAction.Hardlink)]
    [InlineData(RenameAction.Symlink)]
    [InlineData(RenameAction.Reflink)]
    [InlineData(RenameAction.Clone)]
    public async Task LegacySamePathCopyLikeJournal_UndoRefusesAndPreservesFile(
        RenameAction action)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_legacy_").FullName;
        var journalPath = Path.Combine(root, "undo.json");
        try
        {
            var path = Path.Combine(root, "organized.mkv");
            await File.WriteAllTextAsync(path, "keep me");
            var info = new FileInfo(path);
            var sessionId = Guid.NewGuid();
            var entry = new UndoEntry(
                path,
                path,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                EntryId: Guid.NewGuid(),
                SessionId: sessionId,
                Action: action,
                DestinationLength: info.Length,
                DestinationCreationTimeUtc: info.CreationTimeUtc,
                DestinationLastWriteTimeUtc: info.LastWriteTimeUtc,
                State: UndoEntryState.Committed);
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                WriteIndented = true
            };
            await File.WriteAllTextAsync(
                journalPath,
                JsonSerializer.Serialize(new List<UndoEntry> { entry }, options));
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);

            var result = await undo.UndoSessionAsync(sessionId);

            result.SucceededCount.Should().Be(0);
            result.Entries.Should().ContainSingle().Which.Success.Should().BeFalse();
            result.Entries[0].Reason.Should().Contain("same file");
            result.Entries[0].Reason.Should().Contain("not undoable");
            File.Exists(path).Should().BeTrue();
            (await File.ReadAllTextAsync(path)).Should().Be("keep me");
            (await undo.GetJournalAsync()).Should().ContainSingle()
                .Which.State.Should().Be(UndoEntryState.Failed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(RenameAction.Copy)]
    [InlineData(RenameAction.Hardlink)]
    [InlineData(RenameAction.Symlink)]
    [InlineData(RenameAction.Reflink)]
    [InlineData(RenameAction.Clone)]
    public async Task LegacyCaseVariantCopyLikeJournal_UndoRefusesAndPreservesFile(
        RenameAction action)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_legacy_case_").FullName;
        var journalPath = Path.Combine(root, "undo.json");
        try
        {
            var path = Path.Combine(root, "organized.mkv");
            await File.WriteAllTextAsync(path, "keep me");
            var info = new FileInfo(path);
            var sessionId = Guid.NewGuid();
            var entry = new UndoEntry(
                path,
                Path.Combine(root.ToUpperInvariant(), "ORGANIZED.MKV"),
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                EntryId: Guid.NewGuid(),
                SessionId: sessionId,
                Action: action,
                DestinationLength: info.Length,
                DestinationCreationTimeUtc: info.CreationTimeUtc,
                DestinationLastWriteTimeUtc: info.LastWriteTimeUtc,
                State: UndoEntryState.Committed);
            await File.WriteAllTextAsync(
                journalPath,
                JsonSerializer.Serialize(
                    new List<UndoEntry> { entry },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);

            var first = await undo.UndoSessionAsync(sessionId);
            var second = await undo.UndoAsync(1);

            first.SucceededCount.Should().Be(0);
            first.Entries.Should().ContainSingle().Which.Reason.Should().Contain("not undoable");
            second.Should().Be(0);
            (await undo.CanUndoAsync()).Should().BeFalse();
            (await File.ReadAllTextAsync(path)).Should().Be("keep me");
            (await undo.GetJournalAsync()).Should().ContainSingle()
                .Which.State.Should().Be(UndoEntryState.Failed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TestAction_CaseOnlyMoveDestination_IsCountedAsValidatedWork()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_test_case_").FullName;
        try
        {
            var source = Path.Combine(root, "movie.mkv");
            await File.WriteAllTextAsync(source, "payload");
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Test,
                [
                    new FileOrganizationResult(
                        source,
                        Path.Combine(root, "Movie.mkv"),
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);
            var batch = new BatchOperationService(new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem()));

            var job = await batch.ExecuteAsync(plan);

            job.CompletedCount.Should().Be(1);
            job.Files[0].Status.Should().Be(BatchFileStatus.Success);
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

            var expectedField = mediaType == MediaType.Movie ? "Movie title" : "Series name";
            plan.Items[0].Warnings.Should().Contain(
                warning => warning.StartsWith(
                    $"{expectedField} was adjusted for safe file naming: '{hostileMetadata}' became '",
                    StringComparison.Ordinal),
                $"sanitizing {mediaType} metadata {hostileMetadata} must name the changed field");
            plan.Items[0].Warnings
                .Select(warning => SafeNamingAdjustment.TryParse(warning, out var field, out var original, out _)
                    ? (field, original)
                    : default)
                .Should().Contain(
                    (expectedField, hostileMetadata),
                    "the desktop must recognize every sanitization as an informational note");
            plan.Items[0].Warnings.Should().OnlyContain(
                warning => !warning.Contains('{'),
                "user-facing warnings must not expose raw expression token syntax");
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
                warning => warning.Contains("adjusted for safe file naming", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("..")]
    [InlineData(@"C:\escape")]
    [InlineData("CON")]
    [InlineData("Name.")]
    public void ShippedMusicDefault_WithHostileMetadata_ProducesContainedDestination(
        string hostileMetadata)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_music_hostile_").FullName;
        try
        {
            var track = new MusicTrack(
                "Song",
                hostileMetadata,
                Album: hostileMetadata,
                AlbumArtist: hostileMetadata,
                TrackNumber: 1,
                DiscNumber: 1,
                Year: 2020);
            var bindings = MediaBindings.ForMusic(track, Path.Combine(root, "source.flac"));
            var engine = new ScribanExpressionEngine();
            var warnings = new List<string>();
            var sanitized = CreateSanitizedBindings(
                bindings,
                new AppSettings().MusicRenamePattern,
                warnings);
            var rendered = engine.Evaluate(new AppSettings().MusicRenamePattern, sanitized);
            var destinationResult = TryCreateDestination(root, rendered);
            destinationResult.Success.Should().BeTrue(destinationResult.Error);
            var destination = destinationResult.Destination;
            var relative = Path.GetRelativePath(root, destination);
            relative.Should().NotStartWith("..");
            Path.IsPathRooted(relative).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(null, "1")]
    [InlineData(1, "1-1")]
    [InlineData(2, "2-1")]
    public void DefaultMusicPattern_DiscAndTrack_ProducesDistinctContainedNames(
        int? disc,
        string expectedPrefix)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_music_disc_").FullName;
        try
        {
            var track = new MusicTrack(
                "Same Song",
                "Artist",
                Album: "Album",
                AlbumArtist: "Album Artist",
                TrackNumber: 1,
                DiscNumber: disc,
                Year: 2020);
            var bindings = MediaBindings.ForMusic(track, Path.Combine(root, "01 - Same Song.flac"));
            var engine = new ScribanExpressionEngine();
            var warnings = new List<string>();
            var sanitized = CreateSanitizedBindings(
                bindings,
                new AppSettings().MusicRenamePattern,
                warnings);
            var rendered = engine.Evaluate(new AppSettings().MusicRenamePattern, sanitized);
            var destinationResult = TryCreateDestination(root, rendered);
            destinationResult.Success.Should().BeTrue(destinationResult.Error);
            rendered.Should().Contain(expectedPrefix);
            if (disc is null)
            {
                rendered.Should().NotContain("-1");
                rendered.Should().EndWith("1 Same Song.flac");
            }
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
    public void MatchResult_MusicIdentity_RemainsNonReady()
    {
        var match = new MatchResult(
            MediaType.Music,
            0.95f,
            "Fixture");

        match.IsApplyReady.Should().BeFalse();
        match.Movie.Should().BeNull();
        match.Episode.Should().BeNull();
    }

    [Fact]
    public async Task MusicMatchWithoutIdentity_PreviewIsFailureAndDoesNotReadTags()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_music_preview_").FullName;
        try
        {
            var source = Path.Combine(root, "Unknown.flac");
            await File.WriteAllTextAsync(source, "not a valid flac file");
            var match = new MatchResult(MediaType.Music, 0.95f, "Fixture");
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
            plan.Items[0].Warnings.Should().NotBeEmpty();
            plan.Items[0].Warnings[0].Should().Contain(
                "Low confidence or incomplete match",
                because: "the actionable identity failure must be Warnings[0]");
            plan.Items[0].NewPath.Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task LowConfidenceNonReadyPreview_Warnings0IsFailureReason()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_low_confidence_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            await File.WriteAllTextAsync(source, "source");
            var pipeline = new Mock<IMatchingPipeline>();
            pipeline
                .Setup(value => value.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(MediaType.Movie, 0.40f, "Fixture"));
            var preview = new RenamePreviewService(
                pipeline.Object,
                new ScribanExpressionEngine());

            var plan = await preview.PreviewPlanAsync(
                [source],
                new AppSettings().RenamePatterns.MoviePattern,
                root,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeFalse();
            plan.Items[0].Warnings.Should().NotBeEmpty();
            plan.Items[0].Warnings[0].Should().Be(
                "Low confidence or incomplete match requires explicit manual approval");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SanitizedMetadataWithInvalidPattern_Warnings0IsInvalidPattern()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_sanitized_invalid_").FullName;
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
                    "Fixture",
                    Movie: new Movie("..", 2020)));
            var preview = new RenamePreviewService(
                pipeline.Object,
                new ScribanExpressionEngine());

            var plan = await preview.PreviewPlanAsync(
                [source],
                "{unknown}",
                root,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeFalse();
            plan.Items[0].Warnings.Should().NotBeEmpty();
            plan.Items[0].Warnings[0].Should().StartWith(
                "Invalid pattern");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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

    private static IMediaBindings CreateSanitizedBindings(
        IMediaBindings bindings,
        string pattern,
        List<string> warnings)
    {
        var wrapperType = typeof(RenamePreviewService).Assembly
            .GetType("MediaMatch.Application.Services.RenamePreviewService+SanitizedMediaBindings");
        wrapperType.Should().NotBeNull();
        var constructor = wrapperType!.GetConstructors(
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance).Single(
                candidate => candidate.GetParameters().Length == 3);
        return (IMediaBindings)constructor.Invoke(
            [bindings, pattern, warnings]);
    }

    private static DestinationResult TryCreateDestination(string root, string relativeName)
    {
        var safetyType = typeof(RenamePreviewService).Assembly
            .GetType("MediaMatch.Application.Services.DestinationPathSafety");
        safetyType.Should().NotBeNull();
        var method = safetyType!.GetMethod(
            "TryCreateDestination",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        method.Should().NotBeNull();
        object?[] arguments = [root, relativeName, null, null];
        var success = (bool)method!.Invoke(null, arguments)!;
        return new DestinationResult(
            success,
            (string)arguments[2]!,
            (string)arguments[3]!);
    }

    private sealed record DestinationResult(
        bool Success,
        string Destination,
        string Error);
}
