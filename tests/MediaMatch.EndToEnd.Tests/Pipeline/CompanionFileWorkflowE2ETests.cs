using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.EndToEnd.Tests.Fixtures;

namespace MediaMatch.EndToEnd.Tests.Pipeline;

public sealed class CompanionFileWorkflowE2ETests : IDisposable
{
    private readonly TempDirectoryFixture _files = new();
    private readonly MediaMatchFixture _fixture = new();

    [Fact]
    public async Task ReviewedPlan_MoveAndUndo_CoversCompanionUnitAsOneSession()
    {
        var (organization, undo, plan) = await CreatePlanAsync();
        using (undo)
        {
            var results = await organization.ApplyAsync(plan);

            results.Should().HaveCount(5).And.OnlyContain(result => result.Success);
            results.Select(result => result.OriginalPath)
                .Should().OnlyContain(path => !File.Exists(path));
            results.Select(result => result.NewPath!)
                .Should().OnlyContain(path => File.Exists(path));
            var journal = await undo.GetJournalAsync();
            journal.Should().HaveCount(5);
            journal.Should().OnlyContain(entry =>
                entry.SessionId == plan.Id &&
                entry.State == UndoEntryState.Committed);

            var undoResult = await undo.UndoSessionAsync(plan.Id);

            undoResult.SucceededCount.Should().Be(5);
            undoResult.Entries.Should().OnlyContain(entry => entry.Success);
            results.Select(result => result.OriginalPath)
                .Should().OnlyContain(path => File.Exists(path));
            results.Select(result => result.NewPath!)
                .Should().OnlyContain(path => !File.Exists(path));
        }
    }

    [Fact]
    public async Task ReviewedPlan_CompanionConflict_PreservesEverySourceAndTarget()
    {
        var (organization, undo, plan) = await CreatePlanAsync();
        using (undo)
        {
            var occupiedSubtitle = plan.Items.Single(item =>
                item.OriginalPath.EndsWith(".en.forced.srt", StringComparison.Ordinal));
            Directory.CreateDirectory(Path.GetDirectoryName(occupiedSubtitle.NewPath!)!);
            await File.WriteAllTextAsync(occupiedSubtitle.NewPath!, "pre-existing-target");

            var results = await organization.ApplyAsync(plan);

            results.Should().HaveCount(5).And.OnlyContain(result => !result.Success);
            plan.Items.Select(item => item.OriginalPath)
                .Should().OnlyContain(path => File.Exists(path));
            (await File.ReadAllTextAsync(occupiedSubtitle.NewPath!))
                .Should().Be("pre-existing-target");
            plan.Items
                .Where(item =>
                    item.NewPath != occupiedSubtitle.NewPath &&
                    File.Exists(item.NewPath))
                .Should().BeEmpty();
            (await undo.GetJournalAsync()).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task AmbiguousVideoReviewedAfterScan_AbsorbsSubtitleIntoMovableUnit()
    {
        var video = _files.CreateFile("incoming/Movie.2026.mkv");
        var subtitle = _files.CreateFile("incoming/Movie.2026.en.forced.srt");
        await File.WriteAllTextAsync(video, "video");
        await File.WriteAllTextAsync(subtitle, "subtitle");
        var outputRoot = Path.Combine(_files.RootPath, "library");
        Directory.CreateDirectory(outputRoot);
        var ambiguous = new MediaMatch.Core.Models.FileOrganizationResult(
            video,
            null,
            0.9f,
            MediaType.Movie,
            ["Ambiguous match requires explicit manual selection"],
            false,
            Candidates:
            [
                new MediaMatch.Core.Models.MatchIdentity(
                    MediaType.Movie, "Movie", 2026, null, null, null, "TMDb", "34"),
                new MediaMatch.Core.Models.MatchIdentity(
                    MediaType.Movie, "Movie", 2026, null, null, null, "TMDb", "35")
            ]);
        var reviewedIdentity = ambiguous.Candidates![0];
        var reviewed = ambiguous with
        {
            NewPath = Path.Combine(outputRoot, "Movie (2026).mkv"),
            MatchConfidence = reviewedIdentity.Confidence ?? ambiguous.MatchConfidence,
            Warnings = [],
            Success = true,
            Identity = reviewedIdentity,
            Candidates = null
        };
        var scannedSubtitle = FileOrganizationResult.Failed(
            subtitle,
            "No match found from any provider");
        var initialPlan = new MediaMatch.Core.Models.FileOrganizationPlan(
            Guid.NewGuid(),
            outputRoot,
            RenameAction.Move,
            [ambiguous, scannedSubtitle]);
        var reviewedPlan = initialPlan with
        {
            Items = [reviewed, scannedSubtitle]
        };

        var expanded = CompanionPlanBuilder.Expand(
            reviewedPlan,
            includeSubtitles: true,
            includeSidecars: true);
        var journal = Path.Combine(_files.RootPath, "ambiguous-undo.json");
        var fileSystem = new PhysicalFileSystem();
        using var undo = new UndoService(fileSystem, journalPath: journal);
        var organization = new FileOrganizationService(
            _fixture.CreatePreviewService(),
            fileSystem,
            undoJournal: undo);

        expanded.Items.Should().HaveCount(2);
        expanded.Items.Select(item => item.UnitId).Distinct()
            .Should().ContainSingle(unitId => unitId != Guid.Empty);
        var results = await organization.ApplyAsync(expanded);

        results.Should().HaveCount(2).And.OnlyContain(result => result.Success);
        File.Exists(video).Should().BeFalse();
        File.Exists(subtitle).Should().BeFalse();
        (await undo.GetJournalAsync()).Should().HaveCount(2)
            .And.OnlyContain(entry => entry.SessionId == expanded.Id);
    }

    public void Dispose()
    {
        _fixture.Dispose();
        _files.Dispose();
    }

    private async Task<(
        FileOrganizationService Organization,
        UndoService Undo,
        MediaMatch.Core.Models.FileOrganizationPlan Plan)> CreatePlanAsync()
    {
        _fixture.SetupMovieProvider("Inception", 2010, 27205);
        var video = _files.CreateFile("incoming/Inception.2010.mkv");
        await File.WriteAllTextAsync(video, "video");
        var subtitle = _files.CreateFile("incoming/Inception.2010.en.forced.srt");
        await File.WriteAllTextAsync(subtitle, "subtitle");
        var nfo = _files.CreateFile("incoming/Inception.2010.nfo");
        await File.WriteAllTextAsync(nfo, "nfo");
        var artwork = _files.CreateFile("incoming/Inception.2010-poster.jpg");
        await File.WriteAllTextAsync(artwork, "artwork");
        var sidecar = _files.CreateFile("incoming/Inception.2010.xml");
        await File.WriteAllTextAsync(sidecar, "sidecar");
        var outputRoot = Path.Combine(_files.RootPath, "library");
        Directory.CreateDirectory(outputRoot);
        var preview = _fixture.CreatePreviewService();
        var fileSystem = new PhysicalFileSystem();
        var journalPath = Path.Combine(_files.RootPath, $"undo-{Guid.NewGuid():N}.json");
        var undo = new UndoService(fileSystem, journalPath: journalPath);
        var organization = new FileOrganizationService(
            preview,
            fileSystem,
            undoJournal: undo);
        var plan = await preview.PreviewPlanAsync(
            [video],
            "{n} ({y})",
            outputRoot,
            RenameAction.Move);

        plan.Items.Should().HaveCount(5);
        plan.Items.Single(item => PathsEqual(item.OriginalPath, subtitle)).NewPath.Should().EndWith(
            "Inception (2010).en.forced.srt");
        plan.Items.Single(item => PathsEqual(item.OriginalPath, nfo)).NewPath.Should().EndWith(
            "Inception (2010).nfo");
        plan.Items.Single(item => PathsEqual(item.OriginalPath, artwork)).NewPath.Should().EndWith(
            "Inception (2010)-poster.jpg");
        plan.Items.Single(item => PathsEqual(item.OriginalPath, sidecar)).NewPath.Should().EndWith(
            "Inception (2010).xml");
        return (organization, undo, plan);
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
}
