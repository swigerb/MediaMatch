using FluentAssertions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.EndToEnd.Tests.Fixtures;
using Moq;

namespace MediaMatch.EndToEnd.Tests.Pipeline;

public sealed class CompanionFileWorkflowE2ETests : IDisposable
{
    private readonly TempDirectoryFixture _files = new();
    private readonly MediaMatchFixture _fixture = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverlappingPrimaries_SelectedPreviewApplyAndUndo_AssignsEveryCompanionToLongestOwner(
        bool extendedFirst)
    {
        var (organization, undo, plan, outputRoot) =
            await CreateOverlappingPlanAsync(extendedFirst);
        using (undo)
        {
            var alphaItems = plan.Items
                .Where(item => item.NewPath!.StartsWith(
                    Path.Combine(outputRoot, "Alpha (2001)"),
                    OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal))
                .ToList();
            var betaItems = plan.Items
                .Where(item => item.NewPath!.StartsWith(
                    Path.Combine(outputRoot, "Beta (2002)"),
                    OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal))
                .ToList();

            plan.Items.Should().HaveCount(6);
            alphaItems.Select(item => Path.GetFileName(item.OriginalPath))
                .Should().BeEquivalentTo(
                    "Movie.mkv",
                    "Movie.en.srt",
                    "Movie-poster.jpg");
            betaItems.Select(item => Path.GetFileName(item.OriginalPath))
                .Should().BeEquivalentTo(
                    "Movie.Extended.mkv",
                    "Movie.Extended.en.srt",
                    "Movie.Extended.nfo");
            alphaItems.Select(item => item.UnitId).Distinct()
                .Should().ContainSingle(unitId => unitId != Guid.Empty);
            betaItems.Select(item => item.UnitId).Distinct()
                .Should().ContainSingle(unitId => unitId != Guid.Empty)
                .And.NotContain(alphaItems[0].UnitId);

            var results = await organization.ApplyAsync(plan);

            results.Should().HaveCount(6).And.OnlyContain(result => result.Success);
            plan.Items.Select(item => item.OriginalPath)
                .Should().OnlyContain(path => !File.Exists(path));
            plan.Items.Select(item => item.NewPath!)
                .Should().OnlyContain(path => File.Exists(path));
            (await undo.GetJournalAsync()).Should().HaveCount(6)
                .And.OnlyContain(entry =>
                    entry.SessionId == plan.Id &&
                    entry.State == UndoEntryState.Committed);

            var undoResult = await undo.UndoSessionAsync(plan.Id);

            undoResult.SucceededCount.Should().Be(6);
            plan.Items.Select(item => item.OriginalPath)
                .Should().OnlyContain(path => File.Exists(path));
            plan.Items.Select(item => item.NewPath!)
                .Should().OnlyContain(path => !File.Exists(path));
        }
    }

    [Fact]
    public async Task OverlappingPrimaries_SelectedShorterPrimary_LeavesUnselectedLongerUnitIntact()
    {
        var (organization, undo, plan, outputRoot) =
            await CreateOverlappingPlanAsync(
                extendedFirst: false,
                includeExtended: false);
        using (undo)
        {
            plan.Items.Select(item => Path.GetFileName(item.OriginalPath))
                .Should().BeEquivalentTo(
                    "Movie.mkv",
                    "Movie.en.srt",
                    "Movie-poster.jpg");
            plan.Items.Select(item => item.UnitId).Distinct()
                .Should().ContainSingle(unitId => unitId != Guid.Empty);

            var results = await organization.ApplyAsync(plan);

            results.Should().HaveCount(3).And.OnlyContain(result => result.Success);
            plan.Items.Select(item => item.OriginalPath)
                .Should().OnlyContain(path => !File.Exists(path));
            plan.Items.Select(item => item.NewPath!)
                .Should().OnlyContain(path => File.Exists(path));
            var incoming = Path.Combine(_files.RootPath, "incoming");
            new[]
                {
                    "Movie.Extended.mkv",
                    "Movie.Extended.en.srt",
                    "Movie.Extended.nfo"
                }
                .Select(name => Path.Combine(incoming, name))
                .Should().OnlyContain(path => File.Exists(path));
            Directory.EnumerateFiles(outputRoot, "Beta*", SearchOption.AllDirectories)
                .Should().BeEmpty();

            var undoResult = await undo.UndoSessionAsync(plan.Id);

            undoResult.SucceededCount.Should().Be(3);
            plan.Items.Select(item => item.OriginalPath)
                .Should().OnlyContain(path => File.Exists(path));
        }
    }

    [Fact]
    public async Task OverlappingPrimaries_CompanionConflict_PreservesEverySourceAndOccupiedTarget()
    {
        var (organization, undo, plan, _) =
            await CreateOverlappingPlanAsync(extendedFirst: false);
        using (undo)
        {
            var occupied = plan.Items.Single(item =>
                item.OriginalPath.EndsWith(
                    "Movie.Extended.en.srt",
                    StringComparison.Ordinal));
            Directory.CreateDirectory(Path.GetDirectoryName(occupied.NewPath!)!);
            await File.WriteAllTextAsync(occupied.NewPath!, "pre-existing");

            var results = await organization.ApplyAsync(plan);

            results.Should().HaveCount(6).And.OnlyContain(result => !result.Success);
            plan.Items.Select(item => item.OriginalPath)
                .Should().OnlyContain(path => File.Exists(path));
            (await File.ReadAllTextAsync(occupied.NewPath!)).Should().Be("pre-existing");
            plan.Items
                .Where(item => item.NewPath != occupied.NewPath)
                .Select(item => item.NewPath!)
                .Should().OnlyContain(path => !File.Exists(path));
            (await undo.GetJournalAsync()).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task OverlappingPrimaries_RuntimeFailure_RollsBackCompletedCompanionUnits()
    {
        var (_, _, plan, _) = await CreateOverlappingPlanAsync(extendedFirst: false);
        var failedDestination = plan.Items.Single(item =>
            item.OriginalPath.EndsWith(
                "Movie.Extended.en.srt",
                StringComparison.Ordinal)).NewPath!;
        var physical = new PhysicalFileSystem();
        var journal = Path.Combine(_files.RootPath, $"rollback-{Guid.NewGuid():N}.json");
        using var undo = new UndoService(physical, journalPath: journal);
        var organization = new FileOrganizationService(
            _fixture.CreatePreviewService(),
            new FailingMoveFileSystem(physical, failedDestination),
            undoJournal: undo);

        var results = await organization.ApplyAsync(plan);

        results.Should().HaveCount(6).And.OnlyContain(result => !result.Success);
        plan.Items.Select(item => item.OriginalPath)
            .Should().OnlyContain(path => File.Exists(path));
        plan.Items.Select(item => item.NewPath!)
            .Should().OnlyContain(path => !File.Exists(path));
        (await undo.GetJournalAsync()).Should().NotContain(entry =>
            entry.State == UndoEntryState.Committed);
    }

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
        FileOrganizationPlan Plan,
        string OutputRoot)> CreateOverlappingPlanAsync(
            bool extendedFirst,
            bool includeExtended = true)
    {
        var movie = _files.CreateFile("incoming/Movie.mkv");
        var subtitle = _files.CreateFile("incoming/Movie.en.srt");
        var poster = _files.CreateFile("incoming/Movie-poster.jpg");
        var extended = _files.CreateFile("incoming/Movie.Extended.mkv");
        var extendedSubtitle = _files.CreateFile("incoming/Movie.Extended.en.srt");
        var extendedNfo = _files.CreateFile("incoming/Movie.Extended.nfo");
        await File.WriteAllTextAsync(movie, "alpha-video");
        await File.WriteAllTextAsync(subtitle, "alpha-subtitle");
        await File.WriteAllTextAsync(poster, "alpha-poster");
        await File.WriteAllTextAsync(extended, "beta-video");
        await File.WriteAllTextAsync(extendedSubtitle, "beta-subtitle");
        await File.WriteAllTextAsync(extendedNfo, "beta-nfo");

        const string providerName = "ExplicitMovieProvider";
        _fixture.MovieProvider.Setup(provider => provider.Name).Returns(providerName);
        _fixture.MovieProvider.As<IMetadataProviderIdentity>()
            .SetupGet(provider => provider.ProviderId)
            .Returns("explicitmovieprovider");
        _fixture.MovieProvider
            .Setup(provider => provider.GetMovieInfoAsync(
                It.IsAny<Movie>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Movie selected, CancellationToken _) =>
                new MovieInfo(
                    selected.Name,
                    selected.Year,
                    selected.TmdbId,
                    selected.ImdbId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    [],
                    [],
                    []));

        var outputRoot = Path.Combine(_files.RootPath, "library");
        Directory.CreateDirectory(outputRoot);
        var preview = _fixture.CreatePreviewService();
        var alpha = await preview.PreviewSelectedAsync(
            movie,
            new MatchSelection(providerName, "101", title: "Alpha", year: 2001),
            "{n} ({y})",
            outputRoot);
        var primaryItems = new List<FileOrganizationResult> { alpha };
        if (includeExtended)
        {
            var beta = await preview.PreviewSelectedAsync(
                extended,
                new MatchSelection(providerName, "202", title: "Beta", year: 2002),
                "{n} ({y})",
                outputRoot);
            primaryItems = extendedFirst ? [beta, alpha] : [alpha, beta];
        }

        var plan = CompanionPlanBuilder.Expand(
            new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                RenameAction.Move,
                primaryItems),
            includeSubtitles: true,
            includeSidecars: true);
        var fileSystem = new PhysicalFileSystem();
        var undo = new UndoService(
            fileSystem,
            journalPath: Path.Combine(_files.RootPath, $"undo-{Guid.NewGuid():N}.json"));
        var organization = new FileOrganizationService(
            preview,
            fileSystem,
            undoJournal: undo);
        return (organization, undo, plan, outputRoot);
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

    private sealed class FailingMoveFileSystem(
        PhysicalFileSystem inner,
        string failedDestination) : IFileSystem
    {
        public bool FileExists(string path) => inner.FileExists(path);

        public FileArtifactIdentity? GetFileArtifactIdentity(string path) =>
            inner.GetFileArtifactIdentity(path);

        public void MoveFile(string source, string destination)
        {
            if (PathsEqual(destination, failedDestination))
                throw new IOException("Injected move failure.");

            inner.MoveFile(source, destination);
        }

        public void CopyFile(string source, string destination) =>
            inner.CopyFile(source, destination);

        public void CreateHardLink(string linkPath, string targetPath) =>
            inner.CreateHardLink(linkPath, targetPath);

        public void CreateSymbolicLink(string linkPath, string targetPath) =>
            inner.CreateSymbolicLink(linkPath, targetPath);

        public void DeleteFile(string path) => inner.DeleteFile(path);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public void DeleteDirectoryIfEmpty(string path) =>
            inner.DeleteDirectoryIfEmpty(path);

        public Task CloneFileAsync(
            string source,
            string destination,
            CancellationToken ct = default) =>
            inner.CloneFileAsync(source, destination, ct);
    }
}
