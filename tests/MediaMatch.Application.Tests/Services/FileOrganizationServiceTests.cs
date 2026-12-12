using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class FileOrganizationServiceTests
{
    private readonly Mock<IRenamePreviewService> _previewService = new();
    private readonly Mock<IFileSystem> _fileSystem = new();

    private FileOrganizationService CreateService() =>
        new(_previewService.Object, _fileSystem.Object);

    [Fact]
    public async Task OrganizeAsync_SuccessfulRename_MovesFiles()
    {
        var previews = new List<FileOrganizationResult>
        {
            new("original.mkv", "New Name.mkv", 0.9f, MediaType.Movie, [], true)
        };

        _previewService
            .Setup(p => p.PreviewAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(previews);
        var sut = CreateService();
        var results = await sut.OrganizeAsync(["original.mkv"], "{n}");

        results.Should().HaveCount(1);
        results[0].Success.Should().BeTrue();
        _fileSystem.Verify(f => f.MoveFile("original.mkv", "New Name.mkv"), Times.Once);
    }

    [Fact]
    public async Task OrganizeAsync_TestAction_DoesNotMoveFiles()
    {
        var previews = new List<FileOrganizationResult>
        {
            new("original.mkv", "New Name.mkv", 0.9f, MediaType.Movie, [], true)
        };

        _previewService
            .Setup(p => p.PreviewAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(previews);

        var sut = CreateService();
        var results = await sut.OrganizeAsync(["original.mkv"], "{n}", RenameAction.Test);

        results.Should().HaveCount(1);
        _fileSystem.Verify(f => f.MoveFile(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task OrganizeAsync_CopyAction_CopiesFiles()
    {
        var previews = new List<FileOrganizationResult>
        {
            new("original.mkv", "New Name.mkv", 0.9f, MediaType.Movie, [], true)
        };

        _previewService
            .Setup(p => p.PreviewAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(previews);

        var sut = CreateService();
        var results = await sut.OrganizeAsync(["original.mkv"], "{n}", RenameAction.Copy);

        _fileSystem.Verify(f => f.CopyFile("original.mkv", "New Name.mkv"), Times.Once);
    }

    [Fact]
    public async Task OrganizeAsync_RenameFailure_RollsBack()
    {
        var previews = new List<FileOrganizationResult>
        {
            new("file1.mkv", "new1.mkv", 0.9f, MediaType.Movie, [], true),
            new("file2.mkv", "new2.mkv", 0.9f, MediaType.Movie, [], true),
        };

        _previewService
            .Setup(p => p.PreviewAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(previews);

        // First move succeeds, second throws
        var moveCallCount = 0;
        _fileSystem
            .Setup(f => f.MoveFile(It.IsAny<string>(), It.IsAny<string>()))
            .Callback(() =>
            {
                moveCallCount++;
                if (moveCallCount == 2)
                    throw new IOException("Disk full");
            });
        _fileSystem.SetupSequence(f => f.FileExists("new1.mkv"))
            .Returns(false)
            .Returns(false)
            .Returns(true);

        var sut = CreateService();
        var results = await sut.OrganizeAsync(["file1.mkv", "file2.mkv"], "{n}");

        // Should have rolled back the first successful move
        _fileSystem.Verify(f => f.MoveFile("new1.mkv", "file1.mkv"), Times.Once);
        results.Should().Contain(r => r.Warnings.Any(w => w.Contains("Rename failed")));
    }

    [Fact]
    public async Task OrganizeAsync_EmptyFileList_ReturnsEmpty()
    {
        var sut = CreateService();
        var results = await sut.OrganizeAsync([], "{n}");

        results.Should().BeEmpty();
    }

    [Fact]
    public async Task OrganizeAsync_SameSourceAndDest_Skips()
    {
        var previews = new List<FileOrganizationResult>
        {
            new("same.mkv", "same.mkv", 0.9f, MediaType.Movie, [], true)
        };

        _previewService
            .Setup(p => p.PreviewAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(previews);

        var sut = CreateService();
        var results = await sut.OrganizeAsync(["same.mkv"], "{n}");

        _fileSystem.Verify(f => f.MoveFile(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        results[0].Warnings.Should().Contain(w => w.Contains("identical"));
    }

    [Fact]
    public async Task OrganizeAsync_FailedPreview_PassesThroughWithoutRename()
    {
        var previews = new List<FileOrganizationResult>
        {
            FileOrganizationResult.Failed("bad.file", "No match found")
        };

        _previewService
            .Setup(p => p.PreviewAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(previews);

        var sut = CreateService();
        var results = await sut.OrganizeAsync(["bad.file"], "{n}");

        results[0].Success.Should().BeFalse();
        _fileSystem.Verify(f => f.MoveFile(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task OrganizeAsync_CreatesDestinationDirectory()
    {
        var previews = new List<FileOrganizationResult>
        {
            new("original.mkv", Path.Combine("Movies", "New Name.mkv"), 0.9f, MediaType.Movie, [], true)
        };

        _previewService
            .Setup(p => p.PreviewAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(previews);

        var sut = CreateService();
        await sut.OrganizeAsync(["original.mkv"], "{n}");

        _fileSystem.Verify(f => f.CreateDirectory("Movies"), Times.Once);
    }

    [Fact]
    public async Task OrganizeAsync_Cancellation_PreservesCompletedMutationAndCommit()
    {
        var cts = new CancellationTokenSource();

        var previews = new List<FileOrganizationResult>
        {
            new("file1.mkv", "new1.mkv", 0.9f, MediaType.Movie, [], true),
            new("file2.mkv", "new2.mkv", 0.9f, MediaType.Movie, [], true),
        };

        _previewService
            .Setup(p => p.PreviewAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(previews);

        _fileSystem.SetupSequence(f => f.FileExists("new1.mkv"))
            .Returns(false)
            .Returns(false)
            .Returns(true);
        var journal = new Mock<IUndoJournalService>();
        var entryId = Guid.NewGuid();
        var pendingRecorded = false;
        journal
            .Setup(service => service.RecordPendingAsync(
                It.IsAny<UndoEntry>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Callback(() => pendingRecorded = true)
            .ReturnsAsync(entryId);
        _fileSystem
            .Setup(f => f.MoveFile("file1.mkv", "new1.mkv"))
            .Callback(() =>
            {
                pendingRecorded.Should().BeTrue();
                cts.Cancel();
            });

        var sut = new FileOrganizationService(
            _previewService.Object,
            _fileSystem.Object,
            undoJournal: journal.Object);
        var act = () => sut.OrganizeAsync(["file1.mkv", "file2.mkv"], "{n}", RenameAction.Move, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _fileSystem.Verify(f => f.MoveFile("new1.mkv", "file1.mkv"), Times.Never);
        journal.Verify(service => service.CommitAsync(
            entryId,
            It.IsAny<long?>(),
            It.IsAny<DateTime?>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ApplyAsync_Cancellation_LeavesCommittedOperationInJournal()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_cancel_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            var destination = Path.Combine(root, "destination.mkv");
            var skippedSource = Path.Combine(root, "skipped.mkv");
            var skippedDestination = Path.Combine(root, "skipped-new.mkv");
            var destinationExists = false;
            using var cts = new CancellationTokenSource();
            var identity = new FileArtifactIdentity(10, DateTime.UtcNow, DateTime.UtcNow);
            _fileSystem
                .Setup(service => service.FileExists(destination))
                .Returns(() => destinationExists);
            _fileSystem
                .Setup(service => service.FileExists(skippedDestination))
                .Returns(false);
            _fileSystem
                .Setup(service => service.GetFileArtifactIdentity(destination))
                .Returns(identity);
            _fileSystem
                .Setup(service => service.MoveFile(source, destination))
                .Callback(() =>
                {
                    destinationExists = true;
                    cts.Cancel();
                });

            var journalPath = Path.Combine(root, "undo.json");
            var undoService = new UndoService(_fileSystem.Object, journalPath: journalPath);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Move,
                [
                    new FileOrganizationResult(
                        source, destination, 0.9f, MediaType.Movie, [], true),
                    new FileOrganizationResult(
                        skippedSource, skippedDestination, 0.9f, MediaType.Movie, [], true)
                ]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                _fileSystem.Object,
                undoJournal: undoService);
            var batch = new BatchOperationService(sut, undoService: undoService);

            var job = await batch.ExecuteAsync(plan, ct: cts.Token);

            job.Status.Should().Be(BatchStatus.Cancelled);
            job.CompletedCount.Should().Be(1);
            job.Files[0].Status.Should().Be(BatchFileStatus.Success);
            var journal = await undoService.GetJournalAsync();
            journal.Should().ContainSingle().Which.State.Should().Be(UndoEntryState.Committed);
            journal[0].SessionId.Should().Be(plan.Id);
            _fileSystem.Verify(
                service => service.MoveFile(destination, source),
                Times.Never);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task OrganizeAsync_NullPattern_ThrowsArgumentException()
    {
        var sut = CreateService();
        var act = () => sut.OrganizeAsync(["file.mkv"], null!);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task OrganizeAsync_HardlinkAction_CreatesHardlink()
    {
        var previews = new List<FileOrganizationResult>
        {
            new("original.mkv", "link.mkv", 0.9f, MediaType.Movie, [], true)
        };

        _previewService
            .Setup(p => p.PreviewAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(previews);

        var sut = CreateService();
        await sut.OrganizeAsync(["original.mkv"], "{n}", RenameAction.Hardlink);

        _fileSystem.Verify(f => f.CreateHardLink("link.mkv", "original.mkv"), Times.Once);
    }

    [Fact]
    public async Task ApplyAsync_PreExistingDestination_PreservesFilesAndDoesNotMutate()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_organization_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            var destination = Path.Combine(root, "destination.mkv");
            await File.WriteAllTextAsync(source, "source-content");
            await File.WriteAllTextAsync(destination, "pre-existing-content");
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Copy,
                [new FileOrganizationResult(
                    source,
                    destination,
                    0.9f,
                    MediaType.Movie,
                    [],
                    true)]);

            var sut = new FileOrganizationService(
                _previewService.Object,
                new PhysicalFileSystem());
            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle().Which.Success.Should().BeFalse();
            var sourceContents = await File.ReadAllTextAsync(source);
            var destinationContents = await File.ReadAllTextAsync(destination);
            sourceContents.Should().Be("source-content");
            destinationContents.Should().Be("pre-existing-content");
            _previewService.Verify(
                service => service.PreviewAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_ApprovedPlan_UsesSelectedActionWithoutPreviewing()
    {
        var root = Path.GetFullPath("plan-root");
        var preview = new FileOrganizationResult(
            Path.Combine(root, "source.mkv"),
            Path.Combine(root, "destination.mkv"),
            0.9f,
            MediaType.Movie,
            [],
            true);
        var plan = new FileOrganizationPlan(Guid.NewGuid(), root, RenameAction.Copy, [preview]);
        _fileSystem.Setup(f => f.FileExists(preview.NewPath!)).Returns(false);

        var results = await CreateService().ApplyAsync(plan);

        results[0].Success.Should().BeTrue();
        _fileSystem.Verify(
            f => f.CopyFile(preview.OriginalPath, preview.NewPath!),
            Times.Once);
        _previewService.Verify(
            service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
