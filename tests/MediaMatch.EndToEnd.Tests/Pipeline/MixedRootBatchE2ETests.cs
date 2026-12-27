using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.EndToEnd.Tests.Fixtures;

namespace MediaMatch.EndToEnd.Tests.Pipeline;

/// <summary>
/// E2E: one reviewed plan sends movies, episodes and anime to their own roots and patterns.
/// </summary>
public sealed class MixedRootBatchE2ETests : IDisposable
{
    private readonly MediaMatchFixture _fixture = new();
    private readonly TempDirectoryFixture _files = new();
    private readonly string _movies;
    private readonly string _series;
    private readonly string _movie;
    private readonly string _subtitle;
    private readonly string _episode;
    private readonly string _anime;

    public MixedRootBatchE2ETests()
    {
        _movies = Path.Combine(_files.RootPath, "Movies");
        _series = Path.Combine(_files.RootPath, "Series");
        _movie = _files.CreateFile(Path.Combine("incoming", "Inception.2010.1080p.mkv"));
        _subtitle = _files.CreateFile(Path.Combine("incoming", "Inception.2010.1080p.en.forced.srt"));
        _episode = _files.CreateFile(Path.Combine("incoming", "Frieren.S01E01.mkv"));
        _anime = _files.CreateFile(Path.Combine("incoming", "[Group] Frieren - 02.mkv"));
        foreach (var path in Sources)
            File.WriteAllText(path, Path.GetFileName(path));
        _fixture.SetupMovieProvider("Inception", 2010, 27205);
        _fixture.SetupEpisodeProvider(
            "Frieren",
            1,
            [
                new Episode("Frieren", 1, 1, "The Journey's End", 1),
                new Episode("Frieren", 1, 2, "It Didn't Have to Be Magic", 2)
            ]);
    }

    private string[] Sources => [_movie, _subtitle, _episode, _anime];

    [Fact]
    public async Task SavedMixedPlan_ApplyAndUndo_RoutesEveryItemToItsOwnRootAsOneSession()
    {
        var plan = await PreviewAsync(new OutputFolderSettings { MoviesRoot = _movies, SeriesRoot = _series });

        plan.Items.Should().OnlyContain(item => item.Success);
        Destinations(plan).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [_movie] = Path.Combine(_movies, "Inception (2010).mkv"),
            [_subtitle] = Path.Combine(_movies, "Inception (2010).en.forced.srt"),
            [_episode] = Path.Combine(_series, "Frieren", "S01E01.mkv"),
            [_anime] = Path.Combine(_series, "Anime", "Frieren - 2.mkv")
        });
        plan.Items.Should().OnlyContain(item => plan.RootFor(item) ==
            (item.MediaType == MediaType.Movie ? _movies : _series));

        var reviewedPlans = new ReviewedPlanService(new ChecksumService());
        var planPath = Path.Combine(_files.RootPath, "mixed.json");
        await reviewedPlans.SaveAsync(plan, planPath);
        (await File.ReadAllTextAsync(planPath)).Should().Contain("\"schemaVersion\": 3");
        using var undo = CreateUndo();
        var organization = new FileOrganizationService(
            _fixture.CreatePreviewService(), new PhysicalFileSystem(), undoJournal: undo);

        var results = await reviewedPlans.ApplyAsync(planPath, organization);

        results.Should().HaveCount(4).And.OnlyContain(result => result.Success);
        Destinations(plan).Should().OnlyContain(pair => !File.Exists(pair.Key) && File.Exists(pair.Value));

        var undone = await undo.UndoSessionAsync(plan.Id);

        undone.SucceededCount.Should().Be(4);
        Sources.Should().OnlyContain(path => File.Exists(path));
        Directory.Exists(_movies).Should().BeFalse();
        Directory.Exists(_series).Should().BeFalse();
    }

    [Fact]
    public async Task MixedPlan_FailureInSecondRoot_RollsBackTheFirstRootToo()
    {
        var plan = await PreviewAsync(new OutputFolderSettings { MoviesRoot = _movies, SeriesRoot = _series });
        using var undo = CreateUndo();
        var organization = new FileOrganizationService(
            _fixture.CreatePreviewService(),
            new CompanionFileWorkflowE2ETests.FailingMoveFileSystem(
                new PhysicalFileSystem(), Destinations(plan)[_anime]),
            undoJournal: undo);

        var results = await organization.ApplyAsync(plan);

        results.Should().HaveCount(4).And.OnlyContain(result => !result.Success);
        Sources.Should().OnlyContain(path => File.Exists(path));
        Destinations(plan).Values.Should().OnlyContain(path => !File.Exists(path));
    }

    [Fact]
    public async Task MixedPlan_ItemOutsideItsOwnRoot_IsRefusedEvenInsideAnotherPlannedRoot()
    {
        var plan = await PreviewAsync(new OutputFolderSettings { MoviesRoot = _movies, SeriesRoot = _series });
        plan = plan with
        {
            Items = plan.Items
                .Select(item => item.OriginalPath == _episode
                    ? item with { NewPath = Path.Combine(_movies, "S01E01.mkv") }
                    : item)
                .ToArray()
        };
        var organization = new FileOrganizationService(
            _fixture.CreatePreviewService(), new PhysicalFileSystem());

        var results = await organization.ApplyAsync(plan);

        results.Should().OnlyContain(result => !result.Success);
        Sources.Should().OnlyContain(path => File.Exists(path));
        await new ReviewedPlanService(new ChecksumService())
            .Invoking(service => service.SaveAsync(plan, Path.Combine(_files.RootPath, "outside.json")))
            .Should().ThrowAsync<ReviewedPlanValidationException>();
    }

    [Fact]
    public async Task MixedPlan_OnlyMoviesRootConfigured_KeepsEpisodesBesideTheirSource()
    {
        var plan = await PreviewAsync(new OutputFolderSettings { MoviesRoot = _movies });

        var incoming = Path.GetDirectoryName(_episode)!;
        Destinations(plan).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [_movie] = Path.Combine(_movies, "Inception (2010).mkv"),
            [_subtitle] = Path.Combine(_movies, "Inception (2010).en.forced.srt"),
            [_episode] = Path.Combine(incoming, "S01E01.mkv"),
            [_anime] = Path.Combine(incoming, "Frieren - 2.mkv")
        });
    }

    public void Dispose()
    {
        _fixture.Dispose();
        _files.Dispose();
    }

    private static Dictionary<string, string> Destinations(FileOrganizationPlan plan) =>
        plan.Items.ToDictionary(item => item.OriginalPath, item => item.NewPath!);

    private UndoService CreateUndo() =>
        new(new PhysicalFileSystem(), journalPath: Path.Combine(_files.RootPath, "undo.json"));

    private async Task<FileOrganizationPlan> PreviewAsync(OutputFolderSettings folders)
    {
        var settings = new AppSettings
        {
            OutputFolders = folders,
            RenamePatterns = new RenameSettings
            {
                MoviePattern = "{n} ({y})",
                SeriesPattern = "{n}/{s00e00}",
                AnimePattern = "Anime/{n} - {e}"
            }
        };
        string[] files = [_movie, _episode, _anime];
        var request = new ProductionWorkflowSettings(_fixture.Detector).Plan(settings, files, new());
        var destinations = request.CreateDestinations();
        var preview = _fixture.CreatePreviewService();
        var items = new List<FileOrganizationResult>();
        foreach (var file in files)
        {
            var single = await preview.PreviewPlanAsync(
                [file], request.Targets[file].Pattern, destinations.RootFor(file), RenameAction.Move);
            items.AddRange(single.Items);
        }

        return destinations.Resolve(CompanionPlanBuilder.Expand(
            destinations.Resolve(new FileOrganizationPlan(
                Guid.NewGuid(), destinations.OutputRoot, RenameAction.Move, items)),
            includeSubtitles: true,
            includeSidecars: true));
    }
}
