using FluentAssertions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Workflow;

public sealed class Issue34WorkflowHelperTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "MediaMatch",
        nameof(Issue34WorkflowHelperTests),
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void EpisodeIdentityHint_ExplicitSeasonEpisode_IgnoresFolderHint()
    {
        var path = Path.Combine(_directory, "Other.Show", "Season 99", "Real.Show.S02E03.mkv");

        var hint = EpisodeIdentityHint.Parse(path);

        hint.SeriesTitle.Should().Be("Real Show");
        hint.Season.Should().Be(2);
        hint.EpisodeNumber.Should().Be(3);
        hint.AirDate.Should().BeNull();
        hint.IsExplicitFilenameIdentity.Should().BeTrue();
    }

    [Fact]
    public void EpisodeIdentityHint_DateFilename_UsesDateAndDoesNotUseFolderSeason()
    {
        var path = Path.Combine(_directory, "Wrong Show", "Season 02", "Daily.Show.2026-12-12.mkv");

        var hint = EpisodeIdentityHint.Parse(path);

        hint.SeriesTitle.Should().Be("Daily Show");
        hint.AirDate.Should().Be(new DateOnly(2026, 12, 12));
        hint.Season.Should().BeNull();
        hint.EpisodeNumber.Should().BeNull();
        hint.IsExplicitFilenameIdentity.Should().BeTrue();
    }

    [Fact]
    public void EpisodeIdentityHint_SeasonFolderAndEpisodeFilename_UsesBoundedFolderHint()
    {
        var path = Path.Combine(_directory, "Example.Show", "Season 02", "03.mkv");

        var hint = EpisodeIdentityHint.Parse(path);

        hint.SeriesTitle.Should().Be("Example Show");
        hint.Season.Should().Be(2);
        hint.EpisodeNumber.Should().Be(3);
        hint.IsExplicitFilenameIdentity.Should().BeFalse();
    }

    [Theory]
    [InlineData("Extras")]
    [InlineData("03.1080p")]
    public void EpisodeIdentityHint_NonExactFolderShape_DoesNotInferIdentity(string leaf)
    {
        var path = string.Equals(leaf, "Extras", StringComparison.Ordinal)
            ? Path.Combine(_directory, "Example.Show", "Season 02", leaf, "03.mkv")
            : Path.Combine(_directory, "Example.Show", "Season 02", $"{leaf}.mkv");

        EpisodeIdentityHint.Parse(path).HasIdentity.Should().BeFalse();
    }

    [Fact]
    public void EpisodeIdentityHint_DateFilename_SelectsExactAirDate()
    {
        var hint = EpisodeIdentityHint.Parse(
            Path.Combine(_directory, "Daily.Show.2026-12-12.mkv"));
        var episodes = new[]
        {
            Episode("Daily Show", 1, 1, new SimpleDate(2026, 12, 11)),
            Episode("Daily Show", 1, 2, new SimpleDate(2026, 12, 12))
        };

        hint.Match(episodes).Should().BeSameAs(episodes[1]);
    }

    [Fact]
    public void EpisodeIdentityHint_DuplicateAirDate_ReturnsNoMatch()
    {
        var hint = EpisodeIdentityHint.Parse(
            Path.Combine(_directory, "Daily.Show.2026-12-12.mkv"));
        var episodes = new[]
        {
            Episode("Daily Show", 18, 100, new SimpleDate(2026, 12, 12)),
            Episode("Daily Show", 18, 101, new SimpleDate(2026, 12, 12))
        };

        hint.Match(episodes).Should().BeNull();
    }

    [Fact]
    public void EpisodeIdentityHint_DuplicateSeasonEpisode_ReturnsNoMatch()
    {
        var hint = EpisodeIdentityHint.Parse(
            Path.Combine(_directory, "Daily.Show.S18E100.mkv"));
        var episodes = new[]
        {
            Episode("Daily Show", 18, 100, new SimpleDate(2026, 12, 11)),
            Episode("Daily Show", 18, 100, new SimpleDate(2026, 12, 12))
        };

        hint.Match(episodes).Should().BeNull();
    }

    [Fact]
    public void EpisodeIdentityHint_ExplicitFilenameIdentity_NeverMatchesFolderEpisode()
    {
        var hint = EpisodeIdentityHint.Parse(
            Path.Combine(_directory, "Daily Show", "Season 09", "Daily.Show.S02E03.mkv"));
        var wrongFolderEpisode = Episode(
            "Daily Show",
            9,
            3,
            new SimpleDate(2026, 12, 12));
        var exactFilenameEpisode = Episode(
            "Daily Show",
            2,
            3,
            new SimpleDate(2026, 12, 13));

        hint.Match([wrongFolderEpisode, exactFilenameEpisode])
            .Should()
            .BeSameAs(exactFilenameEpisode);
    }

    [Fact]
    public void MediaPathFilter_ExcludingSamples_IsBoundedToRoot()
    {
        var root = Path.Combine(_directory, "Samples", "Library");
        var regularDirectory = Directory.CreateDirectory(
            Path.Combine(root, "Show"));
        var samplesDirectory = Directory.CreateDirectory(
            Path.Combine(regularDirectory.FullName, "Samples"));
        var regular = Path.Combine(regularDirectory.FullName, "episode.mkv");
        var sample = Path.Combine(samplesDirectory.FullName, "episode.sample.mkv");
        File.WriteAllText(regular, string.Empty);
        File.WriteAllText(sample, string.Empty);
        var filter = new MediaPathFilter();
        var options = new MediaPathFilterOptions(
            root,
            [],
            [],
            ["Samples"],
            IncludeSubtitles: true,
            IncludeSidecars: false);

        filter.IsIncluded(regular, options).Should().BeTrue();
        filter.IsIncluded(sample, options).Should().BeFalse();
        filter.IsDirectoryExcluded(root, options).Should().BeFalse();
        filter.IsDirectoryExcluded(samplesDirectory.FullName, options).Should().BeTrue();
    }

    [Fact]
    public void ProductionWorkflowSettings_ExplicitEmptyDirectoryOverride_TakesPrecedence()
    {
        var preset = new PresetDefinitionSettings
        {
            ExcludeDirectories = ["Samples"]
        };

        var options = ProductionWorkflowSettings.CreateFilterOptions(
            _directory,
            preset,
            excludeDirectories: []);

        options.ExcludeDirectories.Should().BeEmpty();
    }

    [Fact]
    public void MediaPathFilter_ExplicitEmptyIncludeList_MeansAllFiles()
    {
        var filter = new MediaPathFilter();
        var options = new MediaPathFilterOptions(
            _directory,
            [],
            [],
            [],
            IncludeSubtitles: false,
            IncludeSidecars: false);

        filter.IsIncluded(
                Path.Combine(_directory, "unrelated.bin"),
                options)
            .Should().BeTrue();
    }

    [Fact]
    public void MediaPathFilter_GlobPatterns_AreRelativeAndPlatformNormalized()
    {
        var filter = new MediaPathFilter();
        var options = new MediaPathFilterOptions(
            _directory,
            ["movies/**/*.mkv"],
            ["**/extras/**"],
            [],
            IncludeSubtitles: false,
            IncludeSidecars: false);

        filter.IsIncluded(
                Path.Combine(_directory, "movies", "Drama", "film.mkv"),
                options)
            .Should().BeTrue();
        filter.IsIncluded(
                Path.Combine(_directory, "movies", "extras", "bonus.mkv"),
                options)
            .Should().BeFalse();
        filter.IsIncluded(
                Path.Combine(_directory, "tv", "episode.mkv"),
                options)
            .Should().BeFalse();
    }

    [Fact]
    public void RenamePatternSelector_ExplicitEmptyOverride_DoesNotFallback()
    {
        var settings = new AppSettings();
        var overrides = new RenamePatternOverrides(Movie: string.Empty);

        RenamePatternSelector.Select(settings, MediaType.Movie, overrides)
            .Should().BeEmpty();
        RenamePatternSelector.Select(settings, MediaType.TvSeries, overrides)
            .Should().Be(settings.RenamePatterns.SeriesPattern);
    }

    [Fact]
    public void CompanionFileMatcher_DiscoversLanguageForcedAndSidecarsOnly()
    {
        Directory.CreateDirectory(_directory);
        var primary = WriteFile("Movie.2026.mkv");
        var english = WriteFile("Movie.2026.en.srt");
        var forced = WriteFile("Movie.2026.en.forced.ass");
        var nfo = WriteFile("Movie.2026.nfo");
        var artwork = WriteFile("Movie.2026-poster.jpg");
        WriteFile("Movie.2027.en.srt");
        WriteFile("Other.nfo");

        var all = CompanionFileMatcher.Find(
            primary,
            includeSubtitles: true,
            includeSidecars: true);
        var subtitlesOnly = CompanionFileMatcher.Find(
            primary,
            includeSubtitles: true,
            includeSidecars: false);
        var sidecarsOnly = CompanionFileMatcher.Find(
            primary,
            includeSubtitles: false,
            includeSidecars: true);

        all.Should().BeEquivalentTo([english, forced, nfo, artwork]);
        subtitlesOnly.Should().BeEquivalentTo([english, forced]);
        sidecarsOnly.Should().BeEquivalentTo([nfo, artwork]);
    }

    [Fact]
    public void CompanionFileMatcher_ExplicitFalse_ExcludesThatCompanionKind()
    {
        Directory.CreateDirectory(_directory);
        var primary = WriteFile("Episode.S01E01.mkv");
        WriteFile("Episode.S01E01.en.srt");
        WriteFile("Episode.S01E01.nfo");

        CompanionFileMatcher.Find(
                primary,
                includeSubtitles: false,
                includeSidecars: false)
            .Should().BeEmpty();
    }

    [Fact]
    public void CompanionPlanBuilder_PreservesLanguageForcedAndArtworkDestinations()
    {
        Directory.CreateDirectory(_directory);
        var primary = WriteFile("Movie.2026.mkv");
        var subtitle = WriteFile("Movie.2026.en.forced.srt");
        var nfo = WriteFile("Movie.2026.nfo");
        var poster = WriteFile("Movie.2026-poster.jpg");
        var reviewed = Path.Combine(_directory, "library", "Movie (2026).mkv");
        var item = new FileOrganizationResult(
            primary,
            reviewed,
            1f,
            MediaType.Movie,
            [],
            Success: true);

        var planItems = CompanionPlanBuilder.Expand(
            [item],
            includeSubtitles: true,
            includeSidecars: true);

        planItems.Should().HaveCount(4);
        planItems.Should().Contain(candidate =>
            candidate.OriginalPath == subtitle &&
            candidate.NewPath == Path.Combine(
                _directory,
                "library",
                "Movie (2026).en.forced.srt"));
        planItems.Should().Contain(candidate =>
            candidate.OriginalPath == nfo &&
            candidate.NewPath == Path.Combine(
                _directory,
                "library",
                "Movie (2026).nfo"));
        planItems.Should().Contain(candidate =>
            candidate.OriginalPath == poster &&
            candidate.NewPath == Path.Combine(
                _directory,
                "library",
                "Movie (2026)-poster.jpg"));
    }

    [Fact]
    public void CompanionPlanBuilder_CompanionAlreadyPrimary_IsNotPlannedTwice()
    {
        Directory.CreateDirectory(_directory);
        var primary = WriteFile("Movie.2026.mkv");
        var subtitle = WriteFile("Movie.2026.en.srt");
        var primaryItem = new FileOrganizationResult(
            primary,
            Path.Combine(_directory, "library", "Movie (2026).mkv"),
            1f,
            MediaType.Movie,
            [],
            Success: true);
        var subtitleItem = new FileOrganizationResult(
            subtitle,
            Path.Combine(_directory, "library", "Movie (2026).en.srt"),
            1f,
            MediaType.Movie,
            [],
            Success: true);

        var planItems = CompanionPlanBuilder.Expand(
            [primaryItem, subtitleItem],
            includeSubtitles: true,
            includeSidecars: true);

        planItems.Should().HaveCount(2);
        planItems.Count(item => item.OriginalPath == subtitle).Should().Be(1);
    }

    [Fact]
    public void CompanionPlanBuilder_ReviewedAmbiguousPrimary_AbsorbsScannedCompanionIdempotently()
    {
        Directory.CreateDirectory(_directory);
        var primary = WriteFile("Movie.2026.mkv");
        var subtitle = WriteFile("Movie.2026.en.forced.srt");
        var reviewedIdentity = new MatchIdentity(
            MediaType.Movie,
            "Movie",
            2026,
            null,
            null,
            null,
            "TMDb",
            "34",
            Confidence: 1);
        var reviewedPrimary = new FileOrganizationResult(
            primary,
            Path.Combine(_directory, "library", "Movie (2026).mkv"),
            1,
            MediaType.Movie,
            [],
            Success: true,
            reviewedIdentity);
        var scannedSubtitle = FileOrganizationResult.Failed(
            subtitle,
            "Ambiguous match requires explicit manual selection");
        var plan = new FileOrganizationPlan(
            Guid.NewGuid(),
            _directory,
            RenameAction.Move,
            [reviewedPrimary, scannedSubtitle]);

        var expanded = CompanionPlanBuilder.Expand(
            plan,
            includeSubtitles: true,
            includeSidecars: true);
        var repeated = CompanionPlanBuilder.Expand(
            expanded,
            includeSubtitles: true,
            includeSidecars: true);

        expanded.Id.Should().Be(plan.Id);
        expanded.Items.Should().HaveCount(2);
        repeated.Items.Should().HaveCount(2);
        expanded.Items.Should().OnlyContain(item =>
            item.UnitId != Guid.Empty);
        expanded.Items.Select(item => item.UnitId)
            .Should().OnlyContain(unitId =>
                unitId == expanded.Items[0].UnitId);
        repeated.Items.Should().BeEquivalentTo(expanded.Items);
        var plannedSubtitle = expanded.Items.Single(item =>
            item.OriginalPath == subtitle);
        plannedSubtitle.Success.Should().BeTrue();
        plannedSubtitle.NewPath.Should().Be(Path.Combine(
            _directory,
            "library",
            "Movie (2026).en.forced.srt"));
    }

    [Fact]
    public void CompanionPlanBuilder_DuplicateGroupedPrimary_IsPlannedOnce()
    {
        Directory.CreateDirectory(_directory);
        var primary = WriteFile("Movie.2026.mkv");
        WriteFile("Movie.2026.en.srt");
        var primaryItem = new FileOrganizationResult(
            primary,
            Path.Combine(_directory, "library", "Movie (2026).mkv"),
            1,
            MediaType.Movie,
            [],
            Success: true);

        var expanded = CompanionPlanBuilder.Expand(
            [primaryItem, primaryItem],
            includeSubtitles: true,
            includeSidecars: true);

        expanded.Should().HaveCount(2);
        expanded.Select(item => item.OriginalPath)
            .Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void CompanionFileMatcher_FindOwningPrimary_UsesAdjacentVideo()
    {
        Directory.CreateDirectory(_directory);
        var primary = Path.Combine(_directory, "Movie.2026.mkv");
        var subtitle = Path.Combine(_directory, "Movie.2026.en.forced.srt");
        var unrelated = Path.Combine(_directory, "Movie.2026.Extended.mkv");

        CompanionFileMatcher.FindOwningPrimary(
                subtitle,
                [unrelated, subtitle, primary])
            .Should().Be(primary);
    }

    [Theory]
    [InlineData("Movie.2026.mkv")]
    [InlineData("Movie.2026.en.srt")]
    public void CompanionPlanBuilder_SelectUnits_SelectedMemberIncludesWholeUnit(
        string selectedFile)
    {
        var unitId = Guid.NewGuid();
        var otherUnitId = Guid.NewGuid();
        var items = new[]
        {
            new FileOrganizationResult(
                "Movie.2026.mkv",
                "Movie (2026).mkv",
                1,
                MediaType.Movie,
                [],
                true,
                UnitId: unitId),
            new FileOrganizationResult(
                "Movie.2026.en.srt",
                "Movie (2026).en.srt",
                1,
                MediaType.Movie,
                [],
                true,
                UnitId: unitId),
            new FileOrganizationResult(
                "Other.2026.mkv",
                "Other (2026).mkv",
                1,
                MediaType.Movie,
                [],
                true,
                UnitId: otherUnitId)
        };

        var selected = CompanionPlanBuilder.SelectUnits(
            items,
            new HashSet<string>([selectedFile], StringComparer.Ordinal));

        selected.Select(item => item.OriginalPath)
            .Should().BeEquivalentTo(
                "Movie.2026.mkv",
                "Movie.2026.en.srt");
    }

    [Fact]
    public async Task CompanionPlanBuilder_Conflict_RejectsWholeUnitBeforeMutation()
    {
        Directory.CreateDirectory(_directory);
        var primary = WriteFile("Movie.2026.mkv");
        var subtitle = WriteFile("Movie.2026.en.srt");
        var output = Path.Combine(_directory, "library");
        var primaryItem = new FileOrganizationResult(
            primary,
            Path.Combine(output, "Movie (2026).mkv"),
            1f,
            MediaType.Movie,
            [],
            Success: true);
        var items = CompanionPlanBuilder.Expand(
            [primaryItem],
            includeSubtitles: true,
            includeSidecars: true);
        Directory.CreateDirectory(output);
        var occupiedDestination = items.Single(item => item.OriginalPath == subtitle).NewPath!;
        await File.WriteAllTextAsync(occupiedDestination, "pre-existing");
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var organization = new FileOrganizationService(
            preview.Object,
            new PhysicalFileSystem());

        var results = await organization.ApplyAsync(
            new FileOrganizationPlan(
                Guid.NewGuid(),
                output,
                RenameAction.Move,
                items));

        results.Should().OnlyContain(item => !item.Success);
        File.Exists(primary).Should().BeTrue();
        File.Exists(subtitle).Should().BeTrue();
        (await File.ReadAllTextAsync(occupiedDestination)).Should().Be("pre-existing");
        File.Exists(items[0].NewPath!).Should().BeFalse();
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private string WriteFile(string name)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, name);
        return path;
    }

    private static Episode Episode(
        string title,
        int season,
        int episode,
        SimpleDate airDate) =>
        new(
            title,
            season,
            episode,
            "Episode",
            AirDate: airDate);
}
