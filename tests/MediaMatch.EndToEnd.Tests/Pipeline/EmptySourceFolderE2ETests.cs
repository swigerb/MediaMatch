using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.EndToEnd.Tests.Fixtures;

namespace MediaMatch.EndToEnd.Tests.Pipeline;

/// <summary>
/// E2E: a Move removes the folders it emptied only when asked, and undo brings them back.
/// </summary>
public sealed class EmptySourceFolderE2ETests : IDisposable
{
    private readonly MediaMatchFixture _fixture = new();
    private readonly TempDirectoryFixture _files = new();
    private readonly string _incoming;
    private readonly string _season;
    private readonly string _episode;

    public EmptySourceFolderE2ETests()
    {
        _episode = _files.CreateFile("incoming/Show/Season 1/Show.S01E01.mkv");
        _season = Path.GetDirectoryName(_episode)!;
        _incoming = Path.Combine(_files.RootPath, "incoming");
        File.WriteAllText(_episode, "episode");
    }

    [Fact]
    public async Task Move_CleanupOn_RemovesEmptiedFoldersBelowTheRootAndUndoRecreatesThem()
    {
        using var undo = CreateUndo();
        var plan = CreatePlan(RenameAction.Move, [_incoming]);

        var results = await CreateService(undo).ApplyAsync(plan);

        results.Should().OnlyContain(result => result.Success && result.Warnings.Count == 0);
        Directory.Exists(_incoming).Should().BeTrue();
        Directory.Exists(Path.Combine(_incoming, "Show")).Should().BeFalse();
        (await undo.GetJournalAsync()).Single().RemovedDirectories
            .Should().Equal(_season, Path.Combine(_incoming, "Show"));

        (await undo.UndoSessionAsync(plan.Id)).SucceededCount.Should().Be(1);
        File.Exists(_episode).Should().BeTrue();
    }

    [Theory]
    [InlineData(RenameAction.Move, false)]
    [InlineData(RenameAction.Copy, true)]
    public async Task Apply_CleanupOffOrNotAMove_KeepsEverySourceFolder(RenameAction action, bool cleanup)
    {
        var results = await CreateService().ApplyAsync(CreatePlan(action, cleanup ? [_incoming] : null));

        results.Should().OnlyContain(result => result.Success);
        Directory.Exists(_season).Should().BeTrue();
    }

    [Theory]
    [InlineData("incoming/Show/Season 1", true, true)]
    [InlineData("elsewhere", true, true)]
    [InlineData("incoming/Show", false, true)]
    public async Task Move_FolderIsTheChosenRootOrOutsideIt_IsNeverRemoved(
        string root, bool seasonStays, bool showStays)
    {
        var results = await CreateService().ApplyAsync(
            CreatePlan(RenameAction.Move, [_files.CreateDirectory(root)]));

        results.Should().OnlyContain(result => result.Success);
        Directory.Exists(_season).Should().Be(seasonStays);
        Directory.Exists(Path.Combine(_incoming, "Show")).Should().Be(showStays);
    }

    [Fact]
    public async Task Move_FolderStillHoldsAnyFile_StaysWithItsParents()
    {
        var extra = _files.CreateFile("incoming/Show/Season 1/notes.txt");

        var results = await CreateService().ApplyAsync(CreatePlan(RenameAction.Move, [_incoming]));

        results.Should().OnlyContain(result => result.Success && result.Warnings.Count == 0);
        File.Exists(extra).Should().BeTrue();
    }

    [Fact]
    public async Task Move_LaterFileFails_RollsBackWithoutRemovingFolders()
    {
        var second = _files.CreateFile("incoming/Show/Season 2/Show.S02E01.mkv");
        var plan = CreatePlan(RenameAction.Move, [_incoming], second);
        var service = new FileOrganizationService(
            _fixture.CreatePreviewService(),
            new CompanionFileWorkflowE2ETests.FailingMoveFileSystem(new PhysicalFileSystem(), plan.Items[1].NewPath!));

        var results = await service.ApplyAsync(plan);

        results.Should().OnlyContain(result => !result.Success);
        File.Exists(_episode).Should().BeTrue();
        File.Exists(second).Should().BeTrue();
    }

    [Fact]
    public async Task Move_SourceFolderIsBehindALink_IsNotFollowed()
    {
        if (OperatingSystem.IsWindows())
            return; // Creating links needs a privilege that test hosts may not have.
        var linked = Path.Combine(_files.RootPath, "linked");
        Directory.CreateSymbolicLink(linked, Path.Combine(_incoming, "Show"));
        var plan = CreatePlan(RenameAction.Move, [_files.RootPath]);
        plan = plan with
        {
            Items = [plan.Items[0] with { OriginalPath = Path.Combine(linked, "Season 1", "Show.S01E01.mkv") }]
        };

        var results = await CreateService().ApplyAsync(plan);

        results.Should().OnlyContain(result => result.Success);
        Directory.Exists(_season).Should().BeTrue();
    }

    [Fact]
    public async Task Move_RemovalIsRefused_ReportsTheFolderAndKeepsTheMove()
    {
        var plan = CreatePlan(RenameAction.Move, [_incoming]);
        var batch = new BatchOperationService(new FileOrganizationService(
            _fixture.CreatePreviewService(), new RefusingFileSystem(new PhysicalFileSystem())));

        var job = await batch.ExecuteAsync(plan);

        job.Status.Should().Be(BatchStatus.Completed);
        job.FailedCount.Should().Be(0);
        job.FoldersNotRemoved.Should().Equal(_season);
        File.Exists(plan.Items[0].NewPath).Should().BeTrue();
    }

    [Fact]
    public async Task SavedPlan_CleanupRoots_AreKeptAndProtected()
    {
        var plans = new ReviewedPlanService(new ChecksumService());
        var path = Path.Combine(_files.RootPath, "plan.json");
        await plans.SaveAsync(CreatePlan(RenameAction.Move, [_incoming]), path);

        (await plans.LoadAsync(path)).CleanupRoots.Should().Equal(_incoming);
        await File.WriteAllTextAsync(
            path,
            (await File.ReadAllTextAsync(path)).Replace(
                System.Text.Json.JsonSerializer.Serialize(_incoming),
                System.Text.Json.JsonSerializer.Serialize(_files.RootPath),
                StringComparison.Ordinal));
        await plans.Invoking(service => service.LoadAsync(path))
            .Should().ThrowAsync<ReviewedPlanValidationException>();
    }

    public void Dispose()
    {
        _fixture.Dispose();
        _files.Dispose();
    }

    private UndoService CreateUndo() =>
        new(new PhysicalFileSystem(), journalPath: Path.Combine(_files.RootPath, "undo.json"));

    private FileOrganizationService CreateService(UndoService? undo = null) =>
        new(_fixture.CreatePreviewService(), new PhysicalFileSystem(), undoJournal: undo);

    private FileOrganizationPlan CreatePlan(
        RenameAction action, IReadOnlyList<string>? cleanupRoots, params string[] more)
    {
        var library = Path.Combine(_files.RootPath, "library");
        return new FileOrganizationPlan(
            Guid.NewGuid(),
            library,
            action,
            [
                .. new[] { _episode }.Concat(more).Select(source => new FileOrganizationResult(
                    source, Path.Combine(library, Path.GetFileName(source)), 1f, MediaType.TvSeries, [], Success: true))
            ],
            cleanupRoots);
    }

    private sealed class RefusingFileSystem(PhysicalFileSystem inner) : IFileSystem
    {
        public bool FileExists(string path) => inner.FileExists(path);

        public FileArtifactIdentity? GetFileArtifactIdentity(string path) => inner.GetFileArtifactIdentity(path);

        public void MoveFile(string source, string destination) => inner.MoveFile(source, destination);

        public void CopyFile(string source, string destination) => inner.CopyFile(source, destination);

        public void CreateHardLink(string linkPath, string targetPath) => inner.CreateHardLink(linkPath, targetPath);

        public void CreateSymbolicLink(string linkPath, string targetPath) =>
            inner.CreateSymbolicLink(linkPath, targetPath);

        public void DeleteFile(string path) => inner.DeleteFile(path);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public void DeleteDirectoryIfEmpty(string path) => throw new UnauthorizedAccessException("Injected refusal.");

        public Task CloneFileAsync(string source, string destination, CancellationToken ct = default) =>
            inner.CloneFileAsync(source, destination, ct);
    }
}
