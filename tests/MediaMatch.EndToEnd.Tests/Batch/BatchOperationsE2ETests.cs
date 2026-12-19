using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.EndToEnd.Tests.Fixtures;
using Moq;
using System.Text.Json;

namespace MediaMatch.EndToEnd.Tests.Batch;

/// <summary>
/// E2E: Batch operations — queue files → process → verify results → undo → verify restored.
/// </summary>
public sealed class BatchOperationsE2ETests : IDisposable
{
    private readonly MediaMatchFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private BatchOperationService CreateBatchService(int maxConcurrency = 2)
    {
        _fixture.FileSystem.Setup(f => f.FileExists(It.IsAny<string>())).Returns(false);
        var orgService = _fixture.CreateOrganizationService();
        return new BatchOperationService(orgService, maxConcurrency: maxConcurrency);
    }

    // ── Queue and process ─────────────────────────────────────────────────

    [Fact]
    public async Task Batch_MultipleEpisodes_AllProcessed()
    {
        _fixture.SetupEpisodeProvider("Breaking Bad", 1, new List<Episode>
        {
            new("Breaking Bad", 1, 1, "Pilot"),
            new("Breaking Bad", 1, 2, "Cat's in the Bag..."),
            new("Breaking Bad", 1, 3, "...And the Bag's in the River"),
        });

        var batch = CreateBatchService();
        var files = new[]
        {
            "Breaking.Bad.S01E01.mkv",
            "Breaking.Bad.S01E02.mkv",
            "Breaking.Bad.S01E03.mkv",
        };

        var job = await batch.ExecuteAsync(files, "{n} - {s00e00} - {t}");

        job.Status.Should().Be(BatchStatus.Completed);
        job.CompletedCount.Should().Be(3);
        job.FailedCount.Should().Be(0);
        job.Files.Should().OnlyContain(f => f.Status == BatchFileStatus.Success);
    }

    [Fact]
    public async Task Batch_MixedMovieAndEpisode_ProcessesAll()
    {
        _fixture.SetupEpisodeProvider("Breaking Bad", 1, new List<Episode>
        {
            new("Breaking Bad", 1, 1, "Pilot"),
        });
        _fixture.SetupMovieProvider("Inception", 2010, 27205);

        var batch = CreateBatchService();
        var files = new[] { "Breaking.Bad.S01E01.mkv", "Inception.2010.mkv" };

        var job = await batch.ExecuteAsync(files, "{n}");

        job.Status.Should().Be(BatchStatus.Completed);
        job.Files.Should().HaveCount(2);
    }

    [Fact]
    public async Task Batch_EmptyFileList_ReturnsWithZeroFiles()
    {
        var orgServiceMock = new Mock<IFileOrganizationService>();
        var batch = new BatchOperationService(orgServiceMock.Object);

        var job = await batch.ExecuteAsync([], "{n}");

        job.CompletedCount.Should().Be(0);
        job.FailedCount.Should().Be(0);
        job.Files.Should().BeEmpty();
    }

    [Fact]
    public async Task Batch_SingleFile_ProcessesSuccessfully()
    {
        _fixture.SetupMovieProvider("Inception", 2010, 27205);
        var batch = CreateBatchService();

        var job = await batch.ExecuteAsync(["Inception.2010.mkv"], "{n} ({y})");

        job.Status.Should().Be(BatchStatus.Completed);
        job.CompletedCount.Should().Be(1);
    }

    // ── Progress reporting ────────────────────────────────────────────────

    [Fact]
    public async Task Batch_ProgressReported_ForEachFile()
    {
        _fixture.SetupEpisodeProvider("Breaking Bad", 1, new List<Episode>
        {
            new("Breaking Bad", 1, 1, "Pilot"),
            new("Breaking Bad", 1, 2, "Cat's in the Bag..."),
        });

        var progressReports = new List<BatchProgress>();
        var progress = new Progress<BatchProgress>(p => progressReports.Add(p));

        var batch = CreateBatchService();
        var files = new[] { "Breaking.Bad.S01E01.mkv", "Breaking.Bad.S01E02.mkv" };

        await batch.ExecuteAsync(files, "{n}", progress);

        progressReports.Should().NotBeEmpty();
        progressReports.Last().TotalFiles.Should().Be(2);
    }

    // ── Cancellation ──────────────────────────────────────────────────────

    [Fact]
    public async Task Batch_Cancellation_StopsMidBatch()
    {
        using var cts = new CancellationTokenSource();

        var callCount = 0;
        var orgServiceMock = new Mock<IFileOrganizationService>();
        orgServiceMock
            .Setup(s => s.OrganizeAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns<IReadOnlyList<string>, string, CancellationToken>(async (paths, pattern, ct) =>
            {
                callCount++;
                if (callCount == 1)
                {
                    cts.Cancel();
                    await Task.Delay(10, ct);  // yield so cancellation propagates
                }
                return new List<FileOrganizationResult>
                {
                    new(paths[0], paths[0] + ".renamed", 0.9f, MediaType.Movie, [], true)
                };
            });

        var batch = new BatchOperationService(orgServiceMock.Object, maxConcurrency: 1);
        var files = Enumerable.Range(1, 5).Select(i => $"file{i}.mkv").ToList();

        var job = await batch.ExecuteAsync(files, "{n}", ct: cts.Token);

        job.Status.Should().Be(BatchStatus.Cancelled);
        // Some files should be skipped
        job.Files.Should().Contain(f => f.Status == BatchFileStatus.Skipped);
    }

    [Fact]
    public async Task Batch_AllFilesFailProvider_FailedCountReflected()
    {
        _fixture.SetupEmptyProviders();
        var batch = CreateBatchService();

        var files = new[] { "unknown1.mkv", "unknown2.mkv" };
        var job = await batch.ExecuteAsync(files, "{n}");

        // Unknown files → no match → failed
        job.FailedCount.Should().BeGreaterThan(0);
    }

    // ── Job metadata ──────────────────────────────────────────────────────

    [Fact]
    public async Task Batch_JobMetadata_PopulatedCorrectly()
    {
        _fixture.SetupMovieProvider("Inception", 2010, 27205);
        var batch = CreateBatchService();

        var before = DateTimeOffset.UtcNow;
        var job = await batch.ExecuteAsync(["Inception.2010.mkv"], "{n}");
        var after = DateTimeOffset.UtcNow;

        job.Id.Should().NotBeNullOrEmpty();
        job.StartedAt.Should().BeOnOrAfter(before);
        job.CompletedAt.Should().HaveValue();
        job.CompletedAt!.Value.Should().BeOnOrBefore(after.AddSeconds(5));
    }

    // ── Undo operations ───────────────────────────────────────────────────

    [Fact]
    public async Task UndoService_RecordAndUndo_ReversesFileMove()
    {
        var fileSystemMock = new Mock<IFileSystem>();
        fileSystemMock.Setup(f => f.FileExists(It.Is<string>(
            path => path.StartsWith("renamed/", StringComparison.Ordinal)))).Returns(true);

        using var tempDir = new TempDirectoryFixture();
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");

        using var undoService = new UndoService(fileSystemMock.Object, journalPath: journalPath);

        var entries = new List<UndoEntry>
        {
            new("original/movie.mkv", "renamed/Inception (2010).mkv", DateTimeOffset.UtcNow, MediaType.Movie),
            new("original/show.mkv", "renamed/Breaking Bad - S01E01.mkv", DateTimeOffset.UtcNow, MediaType.TvSeries),
        };

        await undoService.RecordAsync(entries);

        var canUndo = await undoService.CanUndoAsync();
        canUndo.Should().BeTrue();

        var undoneCount = await undoService.UndoAsync(2);
        undoneCount.Should().Be(2);

        fileSystemMock.Verify(
            f => f.MoveFile(It.IsAny<string>(), It.IsAny<string>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task UndoService_UndoMoreThanRecorded_UndoesWhatExists()
    {
        var fileSystemMock = new Mock<IFileSystem>();
        fileSystemMock.Setup(f => f.FileExists("new.mkv")).Returns(true);

        using var tempDir = new TempDirectoryFixture();
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");

        using var undoService = new UndoService(fileSystemMock.Object, journalPath: journalPath);
        await undoService.RecordAsync(
        [
            new UndoEntry("orig.mkv", "new.mkv", DateTimeOffset.UtcNow, MediaType.Movie)
        ]);

        var count = await undoService.UndoAsync(10); // Request more than available

        count.Should().Be(1);
    }

    [Fact]
    public async Task UndoService_EmptyJournal_CanUndoFalse()
    {
        var fileSystemMock = new Mock<IFileSystem>();

        using var tempDir = new TempDirectoryFixture();
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");

        using var undoService = new UndoService(fileSystemMock.Object, journalPath: journalPath);

        var canUndo = await undoService.CanUndoAsync();
        canUndo.Should().BeFalse();
    }

    [Fact]
    public async Task UndoService_RecordsMoreThanLegacyEntryCap()
    {
        using var tempDir = new TempDirectoryFixture();
        var service = new UndoService(
            Mock.Of<IFileSystem>(),
            journalPath: Path.Combine(tempDir.RootPath, "undo.json"));
        var entries = Enumerable.Range(1, 150)
            .Select(index => new UndoEntry(
                $"original-{index}.mkv",
                $"destination-{index}.mkv",
                DateTimeOffset.UtcNow,
                MediaType.Movie))
            .ToList();

        await service.RecordAsync(entries, Guid.NewGuid());

        (await service.GetJournalAsync()).Should().HaveCount(150);
    }

    [Fact]
    public async Task UndoService_CrashAfterMutationBeforeCommit_ReconcilesAsUndoable()
    {
        using var tempDir = new TempDirectoryFixture();
        var original = Path.Combine(tempDir.RootPath, "original.mkv");
        var destination = Path.Combine(tempDir.RootPath, "destination.mkv");
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");
        await File.WriteAllTextAsync(original, "content");
        var fileSystem = new PhysicalFileSystem();
        var interrupted = new UndoService(fileSystem, journalPath: journalPath);
        var sessionId = Guid.NewGuid();

        await ((IUndoJournalService)interrupted).RecordPendingAsync(
            new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Move),
            sessionId);
        fileSystem.MoveFile(original, destination);
        interrupted.Dispose();

        using var recovered = new UndoService(fileSystem, journalPath: journalPath);
        var recoveredJournal = await recovered.GetJournalAsync();
        recoveredJournal.Should().ContainSingle();
        recoveredJournal[0].State.Should().Be(UndoEntryState.Committed);
        recoveredJournal[0].StateReason.Should().Contain("interrupted");

        var result = await recovered.UndoSessionAsync(sessionId);

        result.SucceededCount.Should().Be(1);
        File.Exists(original).Should().BeTrue();
        File.Exists(destination).Should().BeFalse();
    }

    [Fact]
    public async Task UndoService_PostBatchRecord_DeduplicatesCommittedWriteAheadEntry()
    {
        using var tempDir = new TempDirectoryFixture();
        var original = Path.Combine(tempDir.RootPath, "original.mkv");
        var destination = Path.Combine(tempDir.RootPath, "destination.mkv");
        await File.WriteAllTextAsync(destination, "content");
        using var journal = new UndoService(
            new PhysicalFileSystem(),
            journalPath: Path.Combine(tempDir.RootPath, "undo.json"));
        var sessionId = Guid.NewGuid();
        var pendingId = await ((IUndoJournalService)journal).RecordPendingAsync(
            new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Move),
            sessionId);
        var destinationInfo = new FileInfo(destination);
        await ((IUndoJournalService)journal).CommitAsync(
            pendingId,
            destinationInfo.Length,
            destinationInfo.LastWriteTimeUtc);

        await journal.RecordAsync(
            [new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Move)],
            sessionId);

        var entries = await journal.GetJournalAsync();
        entries.Should().ContainSingle();
        entries[0].EntryId.Should().Be(pendingId);
    }

    [Fact]
    public async Task UndoService_GetJournal_ReturnsInReverseChronological()
    {
        var fileSystemMock = new Mock<IFileSystem>();

        using var tempDir = new TempDirectoryFixture();
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");

        using var undoService = new UndoService(fileSystemMock.Object, journalPath: journalPath);

        var t1 = DateTimeOffset.UtcNow.AddMinutes(-5);
        var t2 = DateTimeOffset.UtcNow;

        await undoService.RecordAsync(
        [
            new UndoEntry("first.mkv", "first_new.mkv", t1, MediaType.Movie),
            new UndoEntry("second.mkv", "second_new.mkv", t2, MediaType.Movie),
        ]);

        var journal = await undoService.GetJournalAsync();

        journal.Should().HaveCount(2);
        // GetJournal reverses the list, so most recent first
        journal[0].OriginalPath.Should().Be("second.mkv");
        journal[1].OriginalPath.Should().Be("first.mkv");
    }

    [Fact]
    public async Task UndoService_FileNotFound_SkipsEntry()
    {
        var fileSystemMock = new Mock<IFileSystem>();
        fileSystemMock.Setup(f => f.FileExists(It.IsAny<string>())).Returns(false);

        using var tempDir = new TempDirectoryFixture();
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");

        using var undoService = new UndoService(fileSystemMock.Object, journalPath: journalPath);
        await undoService.RecordAsync(
        [
            new UndoEntry("orig.mkv", "missing_file.mkv", DateTimeOffset.UtcNow, MediaType.Movie)
        ]);

        var count = await undoService.UndoAsync();

        // File doesn't exist so undo is skipped; count = 0
        count.Should().Be(0);
        fileSystemMock.Verify(f => f.MoveFile(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task UndoService_SessionId_UndoesOnlySelectedSession()
    {
        var fileSystemMock = new Mock<IFileSystem>();
        fileSystemMock.Setup(f => f.FileExists("selected-new.mkv")).Returns(true);
        fileSystemMock.Setup(f => f.FileExists("other-new.mkv")).Returns(true);
        using var tempDir = new TempDirectoryFixture();
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");
        using var undoService = new UndoService(fileSystemMock.Object, journalPath: journalPath);
        var selectedSession = Guid.NewGuid();
        var otherSession = Guid.NewGuid();

        await undoService.RecordAsync(
            [new UndoEntry("selected-old.mkv", "selected-new.mkv", DateTimeOffset.UtcNow, MediaType.Movie)],
            selectedSession);
        await undoService.RecordAsync(
            [new UndoEntry("other-old.mkv", "other-new.mkv", DateTimeOffset.UtcNow, MediaType.Movie)],
            otherSession);

        var undone = await undoService.UndoAsync(selectedSession);

        undone.Should().Be(1);
        fileSystemMock.Verify(
            f => f.MoveFile("selected-new.mkv", "selected-old.mkv"),
            Times.Once);
        fileSystemMock.Verify(
            f => f.MoveFile("other-new.mkv", "other-old.mkv"),
            Times.Never);
        var journal = await undoService.GetJournalAsync();
        journal.Should().ContainSingle().Which.SessionId.Should().Be(otherSession);
    }

    [Fact]
    public async Task UndoService_ClearHistory_RemovesRecordsWithoutFileChanges()
    {
        var fileSystemMock = new Mock<IFileSystem>();
        using var tempDir = new TempDirectoryFixture();
        var undoService = new UndoService(
            fileSystemMock.Object,
            journalPath: Path.Combine(tempDir.RootPath, "undo.json"));
        await undoService.RecordAsync(
            [new UndoEntry("original.mkv", "renamed.mkv", DateTimeOffset.UtcNow, MediaType.Movie)]);

        await undoService.ClearAsync();

        (await undoService.GetJournalAsync()).Should().BeEmpty();
        fileSystemMock.Verify(
            f => f.MoveFile(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
        fileSystemMock.Verify(
            f => f.DeleteFile(It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task UndoSessionAsync_CopyDestination_RemovesDestinationAndPreservesOriginal()
    {
        using var tempDir = new TempDirectoryFixture();
        var original = Path.Combine(tempDir.RootPath, "original.mkv");
        var destination = Path.Combine(tempDir.RootPath, "copy.mkv");
        await File.WriteAllTextAsync(original, "original");
        await File.WriteAllTextAsync(destination, "original");
        using var service = new UndoService(
            new PhysicalFileSystem(),
            journalPath: Path.Combine(tempDir.RootPath, "undo.json"));
        var sessionId = Guid.NewGuid();
        await service.RecordAsync(
            [new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Copy)],
            sessionId);

        var result = await service.UndoSessionAsync(sessionId);

        result.SucceededCount.Should().Be(1);
        File.Exists(destination).Should().BeFalse();
        File.ReadAllText(original).Should().Be("original");
    }

    [Fact]
    public async Task UndoSessionAsync_ModifiedCopyDestination_SkipsSafely()
    {
        using var tempDir = new TempDirectoryFixture();
        var original = Path.Combine(tempDir.RootPath, "original.mkv");
        var destination = Path.Combine(tempDir.RootPath, "copy.mkv");
        await File.WriteAllTextAsync(original, "original");
        await File.WriteAllTextAsync(destination, "original");
        using var service = new UndoService(
            new PhysicalFileSystem(),
            journalPath: Path.Combine(tempDir.RootPath, "undo.json"));
        var sessionId = Guid.NewGuid();
        await service.RecordAsync(
            [new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Copy)],
            sessionId);
        await File.WriteAllTextAsync(destination, "modified by user");

        var result = await service.UndoSessionAsync(sessionId);

        result.SucceededCount.Should().Be(0);
        result.Entries[0].Reason.Should().Contain("changed");
        File.ReadAllText(destination).Should().Be("modified by user");
        File.ReadAllText(original).Should().Be("original");
        (await service.GetJournalAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task UndoSessionAsync_ReplacedCopyWithMatchingLengthAndWriteTime_SkipsSafely()
    {
        using var tempDir = new TempDirectoryFixture();
        var original = Path.Combine(tempDir.RootPath, "original.mkv");
        var destination = Path.Combine(tempDir.RootPath, "copy.mkv");
        var created = new FileArtifactIdentity(
            Length: 8,
            CreationTimeUtc: DateTime.UtcNow.AddMinutes(-1),
            LastWriteTimeUtc: DateTime.UtcNow.AddSeconds(-30));
        var replacement = created with
        {
            CreationTimeUtc = created.CreationTimeUtc.AddSeconds(1)
        };
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(service => service.FileExists(destination)).Returns(true);
        fileSystem
            .SetupSequence(service => service.GetFileArtifactIdentity(destination))
            .Returns(created)
            .Returns(replacement);
        using var service = new UndoService(
            fileSystem.Object,
            journalPath: Path.Combine(tempDir.RootPath, "undo.json"));
        var sessionId = Guid.NewGuid();
        await service.RecordAsync(
            [new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Copy)],
            sessionId);

        var result = await service.UndoSessionAsync(sessionId);

        result.SucceededCount.Should().Be(0);
        result.Entries[0].Reason.Should().Contain("changed");
        fileSystem.Verify(service => service.DeleteFile(destination), Times.Never);
    }

    [Fact]
    public async Task UndoSessionAsync_MoveWithOccupiedOriginalRefusesRestoration()
    {
        using var tempDir = new TempDirectoryFixture();
        var original = Path.Combine(tempDir.RootPath, "original.mkv");
        var destination = Path.Combine(tempDir.RootPath, "renamed.mkv");
        await File.WriteAllTextAsync(original, "occupied");
        await File.WriteAllTextAsync(destination, "renamed");
        using var service = new UndoService(
            new PhysicalFileSystem(),
            journalPath: Path.Combine(tempDir.RootPath, "undo.json"));
        var sessionId = Guid.NewGuid();
        await service.RecordAsync(
            [new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Move)],
            sessionId);

        var result = await service.UndoSessionAsync(sessionId);

        result.SucceededCount.Should().Be(0);
        result.Entries[0].Reason.Should().Contain("Original path");
        File.ReadAllText(original).Should().Be("occupied");
        File.ReadAllText(destination).Should().Be("renamed");
        (await service.GetJournalAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task UndoSessionAsync_SelectedSessionDoesNotTouchOtherSessionFiles()
    {
        using var tempDir = new TempDirectoryFixture();
        var sessionAOriginal = Path.Combine(tempDir.RootPath, "a-original.mkv");
        var sessionADestination = Path.Combine(tempDir.RootPath, "a-copy.mkv");
        var sessionBOriginal = Path.Combine(tempDir.RootPath, "b-original.mkv");
        var sessionBDestination = Path.Combine(tempDir.RootPath, "b-copy.mkv");
        await File.WriteAllTextAsync(sessionAOriginal, "a-original");
        await File.WriteAllTextAsync(sessionADestination, "a-original");
        await File.WriteAllTextAsync(sessionBOriginal, "b-original");
        await File.WriteAllTextAsync(sessionBDestination, "b-original");
        using var service = new UndoService(
            new PhysicalFileSystem(),
            journalPath: Path.Combine(tempDir.RootPath, "undo.json"));
        var sessionA = Guid.NewGuid();
        var sessionB = Guid.NewGuid();
        await service.RecordAsync(
            [new UndoEntry(
                sessionAOriginal,
                sessionADestination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Copy)],
            sessionA);
        await service.RecordAsync(
            [new UndoEntry(
                sessionBOriginal,
                sessionBDestination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Copy)],
            sessionB);

        var result = await service.UndoSessionAsync(sessionA);

        result.SucceededCount.Should().Be(1);
        File.Exists(sessionADestination).Should().BeFalse();
        File.ReadAllText(sessionAOriginal).Should().Be("a-original");
        File.ReadAllText(sessionBOriginal).Should().Be("b-original");
        File.ReadAllText(sessionBDestination).Should().Be("b-original");
    }

    [Fact]
    public async Task UndoSessionAsync_SelectedEntries_RevertOnlyStableCheckedIds()
    {
        using var tempDir = new TempDirectoryFixture();
        var firstOriginal = Path.Combine(tempDir.RootPath, "first-original.mkv");
        var firstDestination = Path.Combine(tempDir.RootPath, "first-copy.mkv");
        var secondOriginal = Path.Combine(tempDir.RootPath, "second-original.mkv");
        var secondDestination = Path.Combine(tempDir.RootPath, "second-copy.mkv");
        await File.WriteAllTextAsync(firstOriginal, "first");
        await File.WriteAllTextAsync(firstDestination, "first");
        await File.WriteAllTextAsync(secondOriginal, "second");
        await File.WriteAllTextAsync(secondDestination, "second");
        using var service = new UndoService(
            new PhysicalFileSystem(),
            journalPath: Path.Combine(tempDir.RootPath, "undo.json"));
        var sessionId = Guid.NewGuid();
        await service.RecordAsync(
        [
            new UndoEntry(
                firstOriginal,
                firstDestination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Copy),
            new UndoEntry(
                secondOriginal,
                secondDestination,
                DateTimeOffset.UtcNow.AddSeconds(-1),
                MediaType.Movie,
                Action: RenameAction.Copy)
        ], sessionId);
        var journal = await service.GetJournalAsync();
        var checkedEntry = journal.Single(entry => entry.NewPath == firstDestination);

        var result = await service.UndoSessionAsync(
            sessionId,
            [checkedEntry.EntryId]);

        result.SucceededCount.Should().Be(1);
        result.Entries.Should().ContainSingle().Which.EntryId.Should()
            .Be(checkedEntry.EntryId);
        File.Exists(firstDestination).Should().BeFalse();
        File.ReadAllText(firstOriginal).Should().Be("first");
        File.ReadAllText(secondDestination).Should().Be("second");
        (await service.GetJournalAsync()).Should()
            .ContainSingle(entry => entry.NewPath == secondDestination);
    }

    [Fact]
    public async Task UndoSessionAsync_SelectedChainedMoves_RevertsReverseJournalOrderAndLeavesUnchecked()
    {
        using var tempDir = new TempDirectoryFixture();
        var pathA = Path.Combine(tempDir.RootPath, "A.mkv");
        var pathB = Path.Combine(tempDir.RootPath, "B.mkv");
        var pathC = Path.Combine(tempDir.RootPath, "C.mkv");
        var uncheckedOriginal = Path.Combine(tempDir.RootPath, "unchecked-original.mkv");
        var uncheckedDestination = Path.Combine(tempDir.RootPath, "unchecked-new.mkv");
        await File.WriteAllTextAsync(pathC, "chain");
        await File.WriteAllTextAsync(uncheckedDestination, "unchecked");
        using var service = new UndoService(
            new PhysicalFileSystem(),
            journalPath: Path.Combine(tempDir.RootPath, "undo.json"));
        var sessionId = Guid.NewGuid();
        await service.RecordAsync(
        [
            new UndoEntry(
                pathA,
                pathB,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Move),
            new UndoEntry(
                pathB,
                pathC,
                DateTimeOffset.UtcNow.AddSeconds(1),
                MediaType.Movie,
                Action: RenameAction.Move),
            new UndoEntry(
                uncheckedOriginal,
                uncheckedDestination,
                DateTimeOffset.UtcNow.AddSeconds(2),
                MediaType.Movie,
                Action: RenameAction.Move)
        ], sessionId);
        var journal = await service.GetJournalAsync();
        var firstMove = journal.Single(entry => entry.OriginalPath == pathA);
        var secondMove = journal.Single(entry => entry.OriginalPath == pathB);

        var result = await service.UndoSessionAsync(
            sessionId,
            [firstMove.EntryId, secondMove.EntryId]);

        result.SucceededCount.Should().Be(2);
        result.NotUndoneCount.Should().Be(0);
        result.Entries.Select(entry => entry.EntryId).Should()
            .Equal(secondMove.EntryId, firstMove.EntryId);
        File.ReadAllText(pathA).Should().Be("chain");
        File.Exists(pathB).Should().BeFalse();
        File.Exists(pathC).Should().BeFalse();
        File.ReadAllText(uncheckedDestination).Should().Be("unchecked");
        File.Exists(uncheckedOriginal).Should().BeFalse();
        (await service.GetJournalAsync()).Should()
            .ContainSingle(entry => entry.EntryId ==
                journal.Single(item => item.OriginalPath == uncheckedOriginal).EntryId);
    }

    [Fact]
    public async Task UndoSessionAsync_FailedAndValidCheckedIds_RefusesWholeSelection()
    {
        using var tempDir = new TempDirectoryFixture();
        var failedDestination = Path.Combine(tempDir.RootPath, "failed-new.mkv");
        var validOriginal = Path.Combine(tempDir.RootPath, "valid-original.mkv");
        var validDestination = Path.Combine(tempDir.RootPath, "valid-new.mkv");
        await File.WriteAllTextAsync(failedDestination, "failed");
        await File.WriteAllTextAsync(validDestination, "valid");
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");
        using var service = new UndoService(
            new PhysicalFileSystem(),
            journalPath: journalPath);
        var sessionId = Guid.NewGuid();
        await service.RecordAsync(
        [
            new UndoEntry(
                Path.Combine(tempDir.RootPath, "failed-original.mkv"),
                failedDestination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Move),
            new UndoEntry(
                validOriginal,
                validDestination,
                DateTimeOffset.UtcNow.AddSeconds(-1),
                MediaType.Movie,
                Action: RenameAction.Move)
        ], sessionId);
        var journal = await service.GetJournalAsync();
        var failedId = journal.Single(entry => entry.NewPath == failedDestination).EntryId;
        var validId = journal.Single(entry => entry.NewPath == validDestination).EntryId;
        await ((IUndoJournalService)service).MarkFailedAsync(
            failedId,
            "same-file refusal");
        var journalBefore = await File.ReadAllTextAsync(journalPath);

        var action = () => service.UndoSessionAsync(
            sessionId,
            [failedId, validId]);

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*no longer revertible*");
        File.ReadAllText(failedDestination).Should().Be("failed");
        File.ReadAllText(validDestination).Should().Be("valid");
        File.Exists(validOriginal).Should().BeFalse();
        (await File.ReadAllTextAsync(journalPath)).Should().Be(journalBefore);
    }

    [Fact]
    public async Task UndoSessionAsync_EmptyOrStaleSelection_PerformsNoMutation()
    {
        using var tempDir = new TempDirectoryFixture();
        var original = Path.Combine(tempDir.RootPath, "original.mkv");
        var destination = Path.Combine(tempDir.RootPath, "copy.mkv");
        await File.WriteAllTextAsync(original, "original");
        await File.WriteAllTextAsync(destination, "original");
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");
        using var service = new UndoService(
            new PhysicalFileSystem(),
            journalPath: journalPath);
        var sessionId = Guid.NewGuid();
        await service.RecordAsync(
            [new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Copy)],
            sessionId);
        var journalBefore = await File.ReadAllTextAsync(journalPath);
        var recordedId = (await service.GetJournalAsync()).Single().EntryId;

        var empty = () => service.UndoSessionAsync(sessionId, []);
        var stale = () => service.UndoSessionAsync(
            sessionId,
            [Guid.NewGuid()]);
        var wrongSession = () => service.UndoSessionAsync(
            Guid.NewGuid(),
            [recordedId]);

        await empty.Should().ThrowAsync<ArgumentException>();
        await stale.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*missing or stale*");
        await wrongSession.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*different session*");
        File.ReadAllText(destination).Should().Be("original");
        (await File.ReadAllTextAsync(journalPath)).Should().Be(journalBefore);
    }

    [Fact]
    public async Task UndoSessionAsync_AmbiguousOrMixedSelection_PerformsNoMutation()
    {
        using var tempDir = new TempDirectoryFixture();
        var firstOriginal = Path.Combine(tempDir.RootPath, "first-original.mkv");
        var firstDestination = Path.Combine(tempDir.RootPath, "first-copy.mkv");
        var secondOriginal = Path.Combine(tempDir.RootPath, "second-original.mkv");
        var secondDestination = Path.Combine(tempDir.RootPath, "second-copy.mkv");
        await File.WriteAllTextAsync(firstOriginal, "first");
        await File.WriteAllTextAsync(firstDestination, "first");
        await File.WriteAllTextAsync(secondOriginal, "second");
        await File.WriteAllTextAsync(secondDestination, "second");
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");
        using var service = new UndoService(
            new PhysicalFileSystem(),
            journalPath: journalPath);
        var sessionId = Guid.NewGuid();
        var duplicateId = Guid.NewGuid();
        await service.RecordAsync(
        [
            new UndoEntry(
                firstOriginal,
                firstDestination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                EntryId: duplicateId,
                Action: RenameAction.Copy),
            new UndoEntry(
                secondOriginal,
                secondDestination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                EntryId: duplicateId,
                Action: RenameAction.Copy)
        ], sessionId);
        var journalBefore = await File.ReadAllTextAsync(journalPath);

        var ambiguous = () => service.UndoSessionAsync(
            sessionId,
            [duplicateId]);
        var mixed = () => service.UndoSessionAsync(
            sessionId,
            [duplicateId, Guid.NewGuid()]);
        var wholeSession = () => service.UndoSessionAsync(sessionId);

        await ambiguous.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*ambiguous*");
        await mixed.Should().ThrowAsync<InvalidOperationException>();
        await wholeSession.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*ambiguous*");
        File.ReadAllText(firstDestination).Should().Be("first");
        File.ReadAllText(secondDestination).Should().Be("second");
        (await File.ReadAllTextAsync(journalPath)).Should().Be(journalBefore);
    }

    [Fact]
    public async Task UndoSessionAsync_SelectedPartialFailure_PreservesUncheckedAndAllowsRetry()
    {
        using var tempDir = new TempDirectoryFixture();
        var goodOriginal = Path.Combine(tempDir.RootPath, "good-original.mkv");
        var goodDestination = Path.Combine(tempDir.RootPath, "good-new.mkv");
        var conflictOriginal = Path.Combine(tempDir.RootPath, "conflict-original.mkv");
        var conflictDestination = Path.Combine(tempDir.RootPath, "conflict-new.mkv");
        var uncheckedOriginal = Path.Combine(tempDir.RootPath, "unchecked-original.mkv");
        var uncheckedDestination = Path.Combine(tempDir.RootPath, "unchecked-new.mkv");
        await File.WriteAllTextAsync(goodDestination, "good");
        await File.WriteAllTextAsync(conflictOriginal, "unrelated occupant");
        await File.WriteAllTextAsync(conflictDestination, "conflict");
        await File.WriteAllTextAsync(uncheckedDestination, "unchecked");
        using var service = new UndoService(
            new PhysicalFileSystem(),
            journalPath: Path.Combine(tempDir.RootPath, "undo.json"));
        var sessionId = Guid.NewGuid();
        await service.RecordAsync(
        [
            new UndoEntry(
                goodOriginal,
                goodDestination,
                DateTimeOffset.UtcNow,
                MediaType.Movie),
            new UndoEntry(
                conflictOriginal,
                conflictDestination,
                DateTimeOffset.UtcNow.AddSeconds(-1),
                MediaType.Movie),
            new UndoEntry(
                uncheckedOriginal,
                uncheckedDestination,
                DateTimeOffset.UtcNow.AddSeconds(-2),
                MediaType.Movie)
        ], sessionId);
        var journal = await service.GetJournalAsync();
        var goodId = journal.Single(entry => entry.NewPath == goodDestination).EntryId;
        var conflictId = journal.Single(entry => entry.NewPath == conflictDestination).EntryId;

        var first = await service.UndoSessionAsync(
            sessionId,
            [goodId, conflictId]);

        first.SucceededCount.Should().Be(1);
        first.Entries.Single(entry => entry.EntryId == conflictId)
            .Success.Should().BeFalse();
        File.ReadAllText(goodOriginal).Should().Be("good");
        File.ReadAllText(conflictOriginal).Should().Be("unrelated occupant");
        File.ReadAllText(conflictDestination).Should().Be("conflict");
        File.ReadAllText(uncheckedDestination).Should().Be("unchecked");
        (await service.GetJournalAsync()).Should().HaveCount(2);

        File.Delete(conflictOriginal);
        var retry = await service.UndoSessionAsync(sessionId, [conflictId]);

        retry.SucceededCount.Should().Be(1);
        File.ReadAllText(conflictOriginal).Should().Be("conflict");
        File.ReadAllText(uncheckedDestination).Should().Be("unchecked");
        (await service.GetJournalAsync()).Should()
            .ContainSingle(entry => entry.NewPath == uncheckedDestination);
    }

    [Fact]
    public async Task UndoService_Interrupted150FileBatch_RecoversAndUndoesEveryEntry()
    {
        using var tempDir = new TempDirectoryFixture();
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");
        var fileSystem = new PhysicalFileSystem();
        var interrupted = new UndoService(fileSystem, journalPath: journalPath);
        var sessionId = Guid.NewGuid();
        var files = new List<(string Source, string Destination)>();

        for (var index = 0; index < 150; index++)
        {
            var source = Path.Combine(tempDir.RootPath, $"source-{index:D3}.mkv");
            var destination = Path.Combine(
                tempDir.RootPath,
                "renamed",
                $"destination-{index:D3}.mkv");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await File.WriteAllTextAsync(source, $"content-{index:D3}");
            await ((IUndoJournalService)interrupted).RecordPendingAsync(
                new UndoEntry(
                    source,
                    destination,
                    DateTimeOffset.UtcNow,
                    MediaType.Movie,
                    Action: RenameAction.Move),
                sessionId);
            fileSystem.MoveFile(source, destination);
            files.Add((source, destination));
        }
        interrupted.Dispose();

        using (var journalDocument = JsonDocument.Parse(
                   await File.ReadAllTextAsync(journalPath)))
        {
            var persisted = journalDocument.RootElement.EnumerateArray().ToArray();
            persisted.Should().HaveCount(150);
            persisted.Should().OnlyContain(entry =>
                entry.GetProperty("sessionId").GetGuid() == sessionId &&
                entry.GetProperty("action").GetInt32() == (int)RenameAction.Move &&
                entry.GetProperty("state").GetInt32() == (int)UndoEntryState.Pending);
            for (var index = 0; index < 150; index++)
            {
                var source = files[index].Source;
                var destination = files[index].Destination;
                persisted.Should().Contain(entry =>
                    entry.GetProperty("originalPath").GetString() == source &&
                    entry.GetProperty("newPath").GetString() == destination);
                (await File.ReadAllTextAsync(destination))
                    .Should().Be($"content-{index:D3}");
                File.Exists(source).Should().BeFalse();
            }
        }

        using var recovered = new UndoService(fileSystem, journalPath: journalPath);
        var recoveredJournal = await recovered.GetJournalAsync();
        recoveredJournal.Should().HaveCount(150);
        recoveredJournal.Should().OnlyContain(entry =>
            entry.State == UndoEntryState.Committed &&
            entry.StateReason!.Contains(
                "interrupted",
                StringComparison.OrdinalIgnoreCase));

        var result = await recovered.UndoSessionAsync(sessionId);

        result.SucceededCount.Should().Be(150);
        for (var index = 0; index < files.Count; index++)
        {
            File.Exists(files[index].Source).Should().BeTrue();
            File.Exists(files[index].Destination).Should().BeFalse();
            (await File.ReadAllTextAsync(files[index].Source))
                .Should().Be($"content-{index:D3}");
        }
        using (var finalJournalDocument = JsonDocument.Parse(
                   await File.ReadAllTextAsync(journalPath)))
        {
            var remaining = finalJournalDocument.RootElement.EnumerateArray().ToArray();
            remaining.Should().OnlyContain(entry =>
                entry.GetProperty("state").GetInt32() == (int)UndoEntryState.Undone);
        }
        (await recovered.GetJournalAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task UndoService_CancelledUndo_PersistsCompletedTransitionBeforeStopping()
    {
        using var tempDir = new TempDirectoryFixture();
        var journalPath = Path.Combine(tempDir.RootPath, "undo.json");
        var firstOriginal = Path.Combine(tempDir.RootPath, "first-original.mkv");
        var firstDestination = Path.Combine(tempDir.RootPath, "first-new.mkv");
        var secondOriginal = Path.Combine(tempDir.RootPath, "second-original.mkv");
        var secondDestination = Path.Combine(tempDir.RootPath, "second-new.mkv");
        var thirdOriginal = Path.Combine(tempDir.RootPath, "third-original.mkv");
        var thirdDestination = Path.Combine(tempDir.RootPath, "third-new.mkv");
        await File.WriteAllTextAsync(firstDestination, "first");
        await File.WriteAllTextAsync(secondDestination, "second");
        await File.WriteAllTextAsync(thirdDestination, "third");
        using var cancellation = new CancellationTokenSource();
        var physical = new PhysicalFileSystem();
        var fileSystem = new Mock<IFileSystem>();
        fileSystem
            .Setup(service => service.FileExists(It.IsAny<string>()))
            .Returns<string>(File.Exists);
        fileSystem
            .Setup(service => service.GetFileArtifactIdentity(It.IsAny<string>()))
            .Returns<string>(physical.GetFileArtifactIdentity);
        fileSystem
            .Setup(service => service.CreateDirectory(It.IsAny<string>()))
            .Callback<string>(physical.CreateDirectory);
        fileSystem
            .Setup(service => service.MoveFile(
                It.IsAny<string>(),
                It.IsAny<string>()))
            .Callback<string, string>((source, destination) =>
            {
                if (source == secondDestination)
                {
                    cancellation.Cancel();
                    throw new OperationCanceledException(cancellation.Token);
                }

                physical.MoveFile(source, destination);
            });
        using var session = new UndoService(fileSystem.Object, journalPath: journalPath);
        var sessionId = Guid.NewGuid();
        await session.RecordAsync(
        [
            new UndoEntry(
                firstOriginal,
                firstDestination,
                DateTimeOffset.UtcNow,
                MediaType.Movie),
            new UndoEntry(
                secondOriginal,
                secondDestination,
                DateTimeOffset.UtcNow,
                MediaType.Movie),
            new UndoEntry(
                thirdOriginal,
                thirdDestination,
                DateTimeOffset.UtcNow,
                MediaType.Movie)
        ], sessionId);

        var act = () => session.UndoSessionAsync(sessionId, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        File.Exists(firstOriginal).Should().BeFalse();
        (await File.ReadAllTextAsync(firstDestination)).Should().Be("first");
        File.Exists(secondOriginal).Should().BeFalse();
        (await File.ReadAllTextAsync(secondDestination)).Should().Be("second");
        File.Exists(thirdOriginal).Should().BeTrue();
        (await File.ReadAllTextAsync(thirdOriginal)).Should().Be("third");
        File.Exists(thirdDestination).Should().BeFalse();

        using var restarted = new UndoService(fileSystem.Object, journalPath: journalPath);
        var journal = await restarted.GetJournalAsync();
        journal.Should().HaveCount(2);
        journal.Should().ContainSingle(entry =>
            entry.OriginalPath == firstOriginal &&
            entry.NewPath == firstDestination &&
            entry.State == UndoEntryState.Committed);
        journal.Should().ContainSingle(entry =>
            entry.OriginalPath == secondOriginal &&
            entry.NewPath == secondDestination &&
            entry.State == UndoEntryState.Committed);

        using var persistedDocument = JsonDocument.Parse(
            await File.ReadAllTextAsync(journalPath));
        var persisted = persistedDocument.RootElement.EnumerateArray()
            .Where(entry => entry.GetProperty("sessionId").GetGuid() == sessionId)
            .ToArray();
        persisted.Should().ContainSingle(entry =>
            entry.GetProperty("originalPath").GetString() == firstOriginal &&
            entry.GetProperty("newPath").GetString() == firstDestination &&
            entry.GetProperty("state").GetInt32() == (int)UndoEntryState.Committed);
        persisted.Should().Contain(entry =>
            entry.GetProperty("originalPath").GetString() == secondOriginal &&
            entry.GetProperty("newPath").GetString() == secondDestination &&
            entry.GetProperty("state").GetInt32() == (int)UndoEntryState.Committed);
        persisted.Should().Contain(entry =>
            entry.GetProperty("originalPath").GetString() == thirdOriginal &&
            entry.GetProperty("newPath").GetString() == thirdDestination &&
            entry.GetProperty("state").GetInt32() == (int)UndoEntryState.Undone);
    }
}
