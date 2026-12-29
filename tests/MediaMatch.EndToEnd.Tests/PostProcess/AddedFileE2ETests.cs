using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.FileSystem;

namespace MediaMatch.EndToEnd.Tests.PostProcess;

/// <summary>E2E: files added beside a video keep existing files and can be reverted.</summary>
public sealed class AddedFileE2ETests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mediamatch_added_").FullName;
    private readonly UndoService _undo;
    private readonly AddedFileWriter _writer;

    public AddedFileE2ETests()
    {
        _undo = new UndoService(new PhysicalFileSystem(), journalPath: Path.Combine(_root, "data", "undo.json"));
        _writer = new AddedFileWriter(_undo, _undo);
    }

    private string Picture => Path.Combine(_root, "library", "Movie.jpg");

    [Fact]
    public async Task AddAsync_NameInUse_KeepsExistingFileWithoutCreatingContent()
    {
        var video = await RenameVideoAsync();
        await File.WriteAllTextAsync(Picture, "mine");
        var created = false;

        var outcome = await _writer.AddAsync(video, Picture, (_, _) => Task.FromResult(created = true));

        outcome.Should().Be(AddedFileOutcome.KeptExisting);
        created.Should().BeFalse();
        (await File.ReadAllTextAsync(Picture)).Should().Be("mine");
        (await _undo.GetJournalAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task AddAsync_NameTakenWhileCreating_KeepsExistingFile()
    {
        var video = await RenameVideoAsync();

        var outcome = await _writer.AddAsync(video, Picture, async (path, ct) =>
        {
            await File.WriteAllTextAsync(path, "generated", ct);
            await File.WriteAllTextAsync(Picture, "mine", ct);
            return true;
        });

        outcome.Should().Be(AddedFileOutcome.KeptExisting);
        (await File.ReadAllTextAsync(Picture)).Should().Be("mine");
        LibraryFiles().Should().BeEquivalentTo("Movie.mkv", "Movie.jpg");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddAsync_ContentNotCreated_LeavesNothingBehind(bool throws)
    {
        var video = await RenameVideoAsync();

        var add = () => _writer.AddAsync(video, Picture, async (path, ct) =>
        {
            await File.WriteAllTextAsync(path, "partial", ct);
            return throws ? throw new OperationCanceledException() : false;
        });

        if (throws)
            await add.Should().ThrowAsync<OperationCanceledException>();
        else
            (await add()).Should().Be(AddedFileOutcome.NotCreated);
        LibraryFiles().Should().BeEquivalentTo("Movie.mkv");
        (await _undo.GetJournalAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task Undo_Session_RemovesAddedFileAndRestoresVideo()
    {
        var video = await RenameVideoAsync();
        await AddPictureAsync(video);
        var journal = await _undo.GetJournalAsync();
        journal.Should().HaveCount(2);
        journal.Select(entry => entry.SessionId).Distinct().Should().ContainSingle();
        journal[0].GetActionName().Should().Be("Added");

        var result = await _undo.UndoSessionAsync(journal[0].SessionId);

        result.NotUndoneCount.Should().Be(0);
        File.Exists(video.OriginalPath).Should().BeTrue();
        Directory.Exists(Path.Combine(_root, "library")).Should().BeFalse();
    }

    [Fact]
    public async Task AddAsync_RenameRecordedWithAnotherSpellingOfThePath_JoinsItsSession()
    {
        // On Windows, a mix of slashes and backslashes has the same effect.
        var video = await RenameVideoAsync(Path.Combine(_root, "library", ".", "Movie.mkv"));
        await AddPictureAsync(video);

        var journal = await _undo.GetJournalAsync();
        journal.Should().HaveCount(2);
        journal.Select(entry => entry.SessionId).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task Undo_VideoFirst_AddedFileCanStillBeReverted()
    {
        var video = await RenameVideoAsync();
        await AddPictureAsync(video);
        var journal = await _undo.GetJournalAsync();
        var sessionId = journal[0].SessionId;

        await _undo.UndoSessionAsync(sessionId, [journal[1].EntryId]);
        File.Exists(Picture).Should().BeTrue();
        var result = await _undo.UndoSessionAsync(sessionId);

        result.SucceededCount.Should().Be(1);
        File.Exists(video.OriginalPath).Should().BeTrue();
        Directory.Exists(Path.Combine(_root, "library")).Should().BeFalse();
    }

    [Fact]
    public async Task Undo_AddedFileChanged_KeepsIt()
    {
        var video = await RenameVideoAsync();
        await AddPictureAsync(video);
        await File.WriteAllTextAsync(Picture, "edited by the user");
        var added = (await _undo.GetJournalAsync())[0];

        var result = await _undo.UndoSessionAsync(added.SessionId, [added.EntryId]);

        result.NotUndoneCount.Should().Be(1);
        (await File.ReadAllTextAsync(Picture)).Should().Be("edited by the user");
    }

    [Fact]
    public async Task AddAsync_VideoWithoutHistory_RecordsItsOwnSession()
    {
        var path = Path.Combine(_root, "Film.mkv");
        await File.WriteAllTextAsync(path, "video");
        var picture = Path.Combine(_root, "Film.jpg");

        await _writer.AddAsync(Result(path, path), picture, WriteAsync);
        (await _undo.UndoAsync()).Should().Be(1);

        File.Exists(picture).Should().BeFalse();
        File.Exists(path).Should().BeTrue();
    }

    private async Task<FileOrganizationResult> RenameVideoAsync(string? recordedTarget = null)
    {
        var source = Path.Combine(_root, "download.mkv");
        var library = Path.Combine(_root, "library");
        var target = recordedTarget ?? Path.Combine(library, "Movie.mkv");
        await File.WriteAllTextAsync(source, "video");
        Directory.CreateDirectory(library);
        File.Move(source, target);
        await _undo.RecordAsync([new UndoEntry(
            source, target, DateTimeOffset.UtcNow, MediaType.Movie, CreatedDirectories: [library])]);
        return Result(source, target);
    }

    private async Task AddPictureAsync(FileOrganizationResult video) =>
        (await _writer.AddAsync(video, Picture, WriteAsync)).Should().Be(AddedFileOutcome.Added);

    private static async Task<bool> WriteAsync(string path, CancellationToken ct)
    {
        await File.WriteAllTextAsync(path, "generated", ct);
        return true;
    }

    private static FileOrganizationResult Result(string source, string target) =>
        new(source, target, 0.9f, MediaType.Movie, [], true);

    private IEnumerable<string?> LibraryFiles() =>
        Directory.GetFiles(Path.Combine(_root, "library")).Select(Path.GetFileName);

    public void Dispose()
    {
        _undo.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}
