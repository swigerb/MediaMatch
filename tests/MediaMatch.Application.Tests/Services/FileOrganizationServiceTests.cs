using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;
using System.Text.Json;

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
    public async Task OrganizeAsync_CompanionUnit_MovesExactPlannedFilesTogether()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_organize_companions_").FullName;
        try
        {
            var source = Path.Combine(root, "Movie.2026.mkv");
            var subtitle = Path.Combine(root, "Movie.2026.en.forced.ass");
            var nfo = Path.Combine(root, "Movie.2026.nfo");
            var output = Path.Combine(root, "library");
            await File.WriteAllTextAsync(source, "video");
            await File.WriteAllTextAsync(subtitle, "subtitle");
            await File.WriteAllTextAsync(nfo, "nfo");
            _previewService
                .Setup(service => service.PreviewAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(
                [
                    new FileOrganizationResult(
                        source,
                        Path.Combine(output, "Movie (2026).mkv"),
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                new PhysicalFileSystem());

            var results = await sut.OrganizeAsync([source], "{n} ({y})");

            results.Should().HaveCount(3).And.OnlyContain(result => result.Success);
            File.Exists(source).Should().BeFalse();
            File.Exists(subtitle).Should().BeFalse();
            File.Exists(nfo).Should().BeFalse();
            (await File.ReadAllTextAsync(
                Path.Combine(output, "Movie (2026).mkv"))).Should().Be("video");
            (await File.ReadAllTextAsync(
                Path.Combine(output, "Movie (2026).en.forced.ass"))).Should().Be("subtitle");
            (await File.ReadAllTextAsync(
                Path.Combine(output, "Movie (2026).nfo"))).Should().Be("nfo");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
        _fileSystem.Setup(f => f.GetFileArtifactIdentity("new1.mkv"))
            .Returns(new FileArtifactIdentity(10, DateTime.UtcNow, DateTime.UtcNow));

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
            It.IsAny<CancellationToken>(),
            It.IsAny<DateTime?>(),
            It.IsAny<IReadOnlyList<string>?>()), Times.Once);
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
            using var undoService = new UndoService(_fileSystem.Object, journalPath: journalPath);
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
    public async Task ApplyAsync_CancellationCleansOwnedDirectoriesWhenMarkFailedThrows()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_cancel_cleanup_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            var destinationDirectory = Path.Combine(root, "created");
            var destination = Path.Combine(destinationDirectory, "destination.mkv");
            using var cancellation = new CancellationTokenSource();
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(service => service.FileExists(destination)).Returns(false);
            fileSystem.Setup(service => service.DirectoryExists(destinationDirectory)).Returns(
                () => Directory.Exists(destinationDirectory));
            fileSystem.Setup(service => service.CreateDirectory(destinationDirectory)).Callback(
                () => Directory.CreateDirectory(destinationDirectory));
            fileSystem.Setup(service => service.CopyFile(source, destination)).Callback(() =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            });
            fileSystem.Setup(service => service.DeleteDirectoryIfEmpty(destinationDirectory)).Callback(
                () =>
                {
                    if (Directory.Exists(destinationDirectory))
                        Directory.Delete(destinationDirectory);
                });
            var journal = new Mock<IUndoJournalService>();
            journal.Setup(service => service.RecordPendingAsync(
                    It.IsAny<UndoEntry>(),
                    It.IsAny<Guid>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(Guid.NewGuid());
            journal.Setup(service => service.MarkFailedAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new IOException("journal is locked"));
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
            var service = new FileOrganizationService(
                _previewService.Object,
                fileSystem.Object,
                undoJournal: journal.Object);

            var act = () => service.ApplyAsync(plan, cancellation.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
            Directory.Exists(destinationDirectory).Should().BeFalse();
            fileSystem.Verify(
                service => service.DeleteDirectoryIfEmpty(destinationDirectory),
                Times.Once);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchExecuteAsync_SafeNamingNoteThenPreExistingDestination_ReportsTheActualError(
        bool legacyPath)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_batch_note_").FullName;
        try
        {
            const string note =
                "Episode title was adjusted for safe file naming: 'Cat's in the Bag...' became 'Cat's in the Bag'";
            var source = Path.Combine(root, "Breaking.Bad.S01E02.mkv");
            var destination = Path.Combine(root, "Breaking Bad - S01E02 - Cat's in the Bag.mkv");
            await File.WriteAllTextAsync(source, "source-content");
            await File.WriteAllTextAsync(destination, "pre-existing-content");
            var item = new FileOrganizationResult(
                source,
                destination,
                0.9f,
                MediaType.TvSeries,
                [note],
                true);
            _previewService
                .Setup(service => service.PreviewAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([item]);
            var batch = new BatchOperationService(
                new FileOrganizationService(_previewService.Object, new PhysicalFileSystem()));

            var job = legacyPath
                ? await batch.ExecuteAsync([source], "{n} - {s00e00} - {t}")
                : await batch.ExecuteAsync(
                    new FileOrganizationPlan(Guid.NewGuid(), root, RenameAction.Move, [item]));

            var file = job.Files.Should().ContainSingle().Subject;
            file.Status.Should().Be(BatchFileStatus.Failed);
            file.Error.Should().Be(
                $"Destination already exists: {destination}",
                "a safe naming note must never stand in for the failure reason");
            (await File.ReadAllTextAsync(source)).Should().Be("source-content");
            (await File.ReadAllTextAsync(destination)).Should().Be("pre-existing-content");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(RenameAction.Move)]
    [InlineData(RenameAction.Copy)]
    [InlineData(RenameAction.Hardlink)]
    [InlineData(RenameAction.Reflink)]
    [InlineData(RenameAction.Clone)]
    public async Task ApplyAsync_AbsentOutputRoot_CreatesOwnedRootAndUndoRemovesIt(
        RenameAction action)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_absent_output_").FullName;
        try
        {
            var source = Path.Combine(root, "input", "The.Matrix.1999.mkv");
            var outputRoot = Path.Combine(root, "movie-output");
            var destination = Path.Combine(outputRoot, "The Matrix (1999).mkv");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            var bytes = "matrix bytes"u8.ToArray();
            await File.WriteAllBytesAsync(source, bytes);
            var hardLinkHandler = new Mock<IHardLinkHandler>();
            hardLinkHandler
                .Setup(handler => handler.TryCreateHardLink(
                    It.IsAny<string>(),
                    It.IsAny<string>()))
                .Returns<string, string>((linkPath, targetPath) =>
                {
                    File.Copy(targetPath, linkPath);
                    return true;
                });
            var fileSystem = new PhysicalFileSystem(hardLinkHandler.Object);
            var journalPath = Path.Combine(root, "undo.json");
            using var undo = new UndoService(fileSystem, journalPath: journalPath);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                action,
                [
                    new FileOrganizationResult(
                        source,
                        destination,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                fileSystem,
                undoJournal: undo);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle().Which.Success.Should().BeTrue();
            File.Exists(destination).Should().BeTrue();
            (await File.ReadAllBytesAsync(destination)).Should().Equal(bytes);
            Directory.Exists(outputRoot).Should().BeTrue();
            File.Exists(source).Should().Be(action != RenameAction.Move);
            var journal = await undo.GetJournalAsync();
            journal.Should().ContainSingle().Which.CreatedDirectories
                .Should().Contain(outputRoot);

            var undone = await undo.UndoSessionAsync(plan.Id);

            undone.SucceededCount.Should().Be(1);
            File.Exists(destination).Should().BeFalse();
            (await File.ReadAllBytesAsync(source)).Should().Equal(bytes);
            Directory.Exists(outputRoot).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_AbsentNestedOutputFolders_UndoPreservesPreExistingRoot()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_nested_output_").FullName;
        try
        {
            var source = Path.Combine(root, "input", "Movie.mkv");
            var outputRoot = Directory.CreateDirectory(
                Path.Combine(root, "movie-output")).FullName;
            var nested = Path.Combine(outputRoot, "The Matrix (1999)");
            var destination = Path.Combine(nested, "The Matrix (1999).mkv");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            await File.WriteAllTextAsync(source, "movie");
            var fileSystem = new PhysicalFileSystem();
            using var undo = new UndoService(
                fileSystem,
                journalPath: Path.Combine(root, "undo.json"));
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                RenameAction.Move,
                [new FileOrganizationResult(
                    source,
                    destination,
                    1,
                    MediaType.Movie,
                    [],
                    true)]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                fileSystem,
                undoJournal: undo);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle().Which.Success.Should().BeTrue();
            (await undo.GetJournalAsync()).Should().ContainSingle()
                .Which.CreatedDirectories.Should().Contain(nested)
                .And.NotContain(outputRoot);

            (await undo.UndoSessionAsync(plan.Id)).SucceededCount.Should().Be(1);
            File.Exists(source).Should().BeTrue();
            Directory.Exists(nested).Should().BeFalse();
            Directory.Exists(outputRoot).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_MidPlanFailure_RollsBackAndRemovesOperationOwnedOutputRoot()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_rollback_output_").FullName;
        try
        {
            var source1 = Path.Combine(root, "input", "first.mkv");
            var source2 = Path.Combine(root, "input", "second.mkv");
            var outputRoot = Path.Combine(root, "movie-output");
            var destination1 = Path.Combine(outputRoot, "First.mkv");
            var destination2 = Path.Combine(outputRoot, "Second.mkv");
            Directory.CreateDirectory(Path.GetDirectoryName(source1)!);
            await File.WriteAllTextAsync(source1, "first");
            await File.WriteAllTextAsync(source2, "second");
            var physical = new PhysicalFileSystem();
            var fileSystem = CreatePhysicalFileSystemMock(physical);
            fileSystem
                .Setup(service => service.MoveFile(source2, destination2))
                .Throws(new IOException("Injected mid-plan failure."));
            using var undo = new UndoService(
                fileSystem.Object,
                journalPath: Path.Combine(root, "undo.json"));
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                RenameAction.Move,
                [
                    new FileOrganizationResult(
                        source1,
                        destination1,
                        1,
                        MediaType.Movie,
                        [],
                        true),
                    new FileOrganizationResult(
                        source2,
                        destination2,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                fileSystem.Object,
                undoJournal: undo);

            var results = await sut.ApplyAsync(plan);

            results.Should().OnlyContain(result => !result.Success);
            results[0].Warnings.Should().Contain(warning =>
                warning.Contains("rolled back", StringComparison.OrdinalIgnoreCase));
            (await File.ReadAllTextAsync(source1)).Should().Be("first");
            (await File.ReadAllTextAsync(source2)).Should().Be("second");
            File.Exists(destination1).Should().BeFalse();
            Directory.Exists(outputRoot).Should().BeFalse();
            (await undo.GetJournalAsync()).Should().ContainSingle(entry =>
                entry.State == UndoEntryState.Failed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_DuplicateSource_RejectsWholePlanBeforeMutation()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_duplicate_source_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            var firstDestination = Path.Combine(root, "first.mkv");
            var secondDestination = Path.Combine(root, "second.mkv");
            await File.WriteAllTextAsync(source, "source-content");
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Move,
                [
                    new FileOrganizationResult(
                        source, firstDestination, 1, MediaType.Movie, [], true),
                    new FileOrganizationResult(
                        source, secondDestination, 1, MediaType.Movie, [], true)
                ]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                new PhysicalFileSystem());

            var results = await sut.ApplyAsync(plan);

            results.Should().OnlyContain(result => !result.Success);
            (await File.ReadAllTextAsync(source)).Should().Be("source-content");
            File.Exists(firstDestination).Should().BeFalse();
            File.Exists(secondDestination).Should().BeFalse();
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

    [Fact]
    public async Task ApplyAsync_DestinationRace_PreservesCompetitorAndRollsBackOwnedArtifact()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_destination_race_").FullName;
        try
        {
            var source1 = Path.Combine(root, "source1.mkv");
            var source2 = Path.Combine(root, "source2.mkv");
            var destination1 = Path.Combine(root, "created", "destination1.mkv");
            var destination2 = Path.Combine(root, "destination2.mkv");
            await File.WriteAllTextAsync(source1, "source-1");
            await File.WriteAllTextAsync(source2, "source-2");
            var physical = new PhysicalFileSystem();
            var fileSystem = CreatePhysicalFileSystemMock(physical);
            fileSystem
                .Setup(service => service.CopyFile(
                    source2,
                    destination2))
                .Callback(() =>
                {
                    File.WriteAllText(destination2, "competitor");
                    throw new IOException("Destination creation lost a race.");
                });
            var journalPath = Path.Combine(root, "undo.json");
            using var undo = new UndoService(fileSystem.Object, journalPath: journalPath);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Copy,
                [
                    new FileOrganizationResult(
                        source1,
                        destination1,
                        1,
                        MediaType.Movie,
                        [],
                        true),
                    new FileOrganizationResult(
                        source2,
                        destination2,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                fileSystem.Object,
                undoJournal: undo);

            var results = await sut.ApplyAsync(plan);

            results.Should().OnlyContain(result => !result.Success);
            results[0].Warnings.Should().Contain(warning =>
                warning.Contains("rolled back", StringComparison.OrdinalIgnoreCase));
            results[1].Warnings.Should().Contain(warning =>
                warning.Contains("Rename failed", StringComparison.Ordinal));
            (await File.ReadAllTextAsync(source1)).Should().Be("source-1");
            (await File.ReadAllTextAsync(source2)).Should().Be("source-2");
            File.Exists(destination1).Should().BeFalse();
            (await File.ReadAllTextAsync(destination2)).Should().Be("competitor");
            Directory.Exists(Path.GetDirectoryName(destination1)!).Should().BeFalse();
            Directory.Exists(root).Should().BeTrue();

            var journal = await undo.GetJournalAsync();
            journal.Should().ContainSingle().Which.State.Should().Be(UndoEntryState.Failed);
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(journalPath));
            document.RootElement
                .EnumerateArray()
                .Select(entry => (UndoEntryState)entry.GetProperty("state").GetInt32())
                .Should()
                .BeEquivalentTo(
                    [UndoEntryState.RolledBack, UndoEntryState.Failed]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_RollbackFailure_ReportsDiskTruthAndRemainsUndoable()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_rollback_failure_").FullName;
        try
        {
            var source1 = Path.Combine(root, "source1.mkv");
            var source2 = Path.Combine(root, "source2.mkv");
            var destination1 = Path.Combine(root, "destination1.mkv");
            var destination2 = Path.Combine(root, "destination2.mkv");
            await File.WriteAllTextAsync(source1, "source-1");
            await File.WriteAllTextAsync(source2, "source-2");
            var physical = new PhysicalFileSystem();
            var fileSystem = CreatePhysicalFileSystemMock(physical);
            var failRollback = true;
            fileSystem
                .Setup(service => service.MoveFile(
                    It.IsAny<string>(),
                    It.IsAny<string>()))
                .Callback<string, string>((source, destination) =>
                {
                    if (source == destination1 && destination == source1 && failRollback)
                        throw new IOException("Injected rollback failure.");
                    if (source == source2)
                        throw new IOException("Injected mutation failure.");

                    physical.MoveFile(source, destination);
                });
            var journalPath = Path.Combine(root, "undo.json");
            using var undo = new UndoService(fileSystem.Object, journalPath: journalPath);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Move,
                [
                    new FileOrganizationResult(
                        source1,
                        destination1,
                        1,
                        MediaType.Movie,
                        [],
                        true),
                    new FileOrganizationResult(
                        source2,
                        destination2,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                fileSystem.Object,
                undoJournal: undo);

            var results = await sut.ApplyAsync(plan);

            results.Should().OnlyContain(result => !result.Success);
            results[0].Warnings.Should().Contain(warning =>
                warning.Contains("Rollback failed", StringComparison.Ordinal));
            results[1].Warnings.Should().Contain(warning =>
                warning.Contains("Rename failed", StringComparison.Ordinal));
            results[1].Warnings.Should().Contain(warning =>
                warning.Contains("Injected mutation failure", StringComparison.Ordinal));
            File.Exists(source1).Should().BeFalse();
            (await File.ReadAllTextAsync(destination1)).Should().Be("source-1");
            (await File.ReadAllTextAsync(source2)).Should().Be("source-2");
            File.Exists(destination2).Should().BeFalse();
            var recoverable = await undo.GetJournalAsync();
            recoverable.Should().ContainSingle(entry =>
                entry.State == UndoEntryState.RollbackFailed);

            failRollback = false;
            var recovered = await undo.UndoSessionAsync(plan.Id);

            recovered.SucceededCount.Should().Be(1);
            (await File.ReadAllTextAsync(source1)).Should().Be("source-1");
            File.Exists(destination1).Should().BeFalse();
            (await undo.GetJournalAsync()).Should().NotContain(entry =>
                entry.State == UndoEntryState.RollbackFailed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_NtfsCaseOnlyMove_RenamesWithoutCollisionOrDataLoss()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var root = Directory.CreateTempSubdirectory("mediamatch_case_only_move_").FullName;
        var journalPath = root + ".undo.json";
        try
        {
            if (!string.Equals(
                    new DriveInfo(root).DriveFormat,
                    "NTFS",
                    StringComparison.OrdinalIgnoreCase))
                return;

            var source = Path.Combine(root, "movie.mkv");
            var destination = Path.Combine(root, "Movie.mkv");
            var payload = new byte[] { 0x4d, 0x45, 0x44, 0x49, 0x41, 0x00 };
            await File.WriteAllBytesAsync(source, payload);

            var planId = Guid.NewGuid();
            var plan = new FileOrganizationPlan(
                planId,
                root,
                RenameAction.Move,
                [
                    new FileOrganizationResult(
                        source,
                        destination,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var sut = new FileOrganizationService(
                _previewService.Object,
                new PhysicalFileSystem(),
                undoJournal: undo);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeTrue();
            results[0].Warnings.Should().NotContain(warning =>
                warning.Contains("identical", StringComparison.OrdinalIgnoreCase));
            var renamedEntries = Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .ToArray();
            renamedEntries.Should().ContainSingle();
            string.Equals(
                renamedEntries[0].Name,
                "Movie.mkv",
                StringComparison.Ordinal).Should().BeTrue();
            (await File.ReadAllBytesAsync(renamedEntries[0].FullName)).Should().Equal(payload);
            Directory.EnumerateFileSystemEntries(
                    root,
                    "*mediamatch-case-rename*",
                    SearchOption.TopDirectoryOnly)
                .Should().BeEmpty();

            var undone = await undo.UndoSessionAsync(planId);

            undone.SucceededCount.Should().Be(1);
            var restoredEntries = Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .ToArray();
            restoredEntries.Should().ContainSingle();
            string.Equals(
                restoredEntries[0].Name,
                "movie.mkv",
                StringComparison.Ordinal).Should().BeTrue();
            (await File.ReadAllBytesAsync(restoredEntries[0].FullName)).Should().Equal(payload);
            Directory.EnumerateFileSystemEntries(
                    root,
                    "*mediamatch-case-rename*",
                    SearchOption.TopDirectoryOnly)
                .Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            File.Delete(journalPath);
        }
    }

    [Fact]
    public async Task ApplyAsync_NtfsCaseOnlySecondMoveStepFailure_RestoresOriginalAndReportsFailure()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var root = Directory.CreateTempSubdirectory("mediamatch_case_step2_failure_").FullName;
        try
        {
            if (!string.Equals(
                    new DriveInfo(root).DriveFormat,
                    "NTFS",
                    StringComparison.OrdinalIgnoreCase))
                return;

            var source = Path.Combine(root, "movie.mkv");
            var destination = Path.Combine(root, "Movie.mkv");
            var payload = new byte[] { 1, 2, 3, 4, 5 };
            await File.WriteAllBytesAsync(source, payload);
            var physical = new PhysicalFileSystem();
            var fileSystem = CreatePhysicalFileSystemMock(physical);
            var entryId = Guid.NewGuid();
            var temporaryPath = Path.Combine(
                root,
                $".mediamatch-case-rename-{entryId:N}.tmp");
            fileSystem
                .Setup(service => service.MoveFile(
                    temporaryPath,
                    destination))
                .Throws(new IOException("Injected case-only step 2 failure."));
            var journal = new Mock<IUndoJournalService>();
            var planId = Guid.NewGuid();
            journal
                .Setup(service => service.RecordPendingAsync(
                    It.IsAny<UndoEntry>(),
                    planId,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(entryId);
            var sut = new FileOrganizationService(
                _previewService.Object,
                fileSystem.Object,
                undoJournal: journal.Object);
            var plan = new FileOrganizationPlan(
                planId,
                root,
                RenameAction.Move,
                [
                    new FileOrganizationResult(
                        source,
                        destination,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            results[0].Warnings.Should().Contain(warning =>
                warning.Contains("restored", StringComparison.OrdinalIgnoreCase));
            var entries = Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .ToArray();
            entries.Should().ContainSingle();
            string.Equals(
                entries[0].Name,
                "movie.mkv",
                StringComparison.Ordinal).Should().BeTrue();
            (await File.ReadAllBytesAsync(entries[0].FullName)).Should().Equal(payload);
            journal.Verify(
                service => service.MarkFailedAsync(
                    entryId,
                    It.Is<string>(reason => reason.Contains("Case-only rename failed")),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_NtfsCaseOnlyCopy_SkipsWithoutSecondFile()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var root = Directory.CreateTempSubdirectory("mediamatch_case_copy_").FullName;
        try
        {
            if (!string.Equals(
                    new DriveInfo(root).DriveFormat,
                    "NTFS",
                    StringComparison.OrdinalIgnoreCase))
                return;

            var source = Path.Combine(root, "movie.mkv");
            var destination = Path.Combine(root, "Movie.mkv");
            var payload = new byte[] { 9, 8, 7, 6 };
            await File.WriteAllBytesAsync(source, payload);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Copy,
                [
                    new FileOrganizationResult(
                        source,
                        destination,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                new PhysicalFileSystem());

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Warnings.Should().Contain(warning =>
                warning.Contains("cannot create a second entry", StringComparison.OrdinalIgnoreCase));
            var entries = Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .ToArray();
            entries.Should().ContainSingle();
            string.Equals(
                entries[0].Name,
                "movie.mkv",
                StringComparison.Ordinal).Should().BeTrue();
            (await File.ReadAllBytesAsync(entries[0].FullName)).Should().Equal(payload);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_OccupiedCaseRenameTempPath_RejectsBeforeMutation()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var root = Directory.CreateTempSubdirectory("mediamatch_case_occupied_temp_").FullName;
        try
        {
            if (!string.Equals(
                    new DriveInfo(root).DriveFormat,
                    "NTFS",
                    StringComparison.OrdinalIgnoreCase))
                return;

            var source = Path.Combine(root, "movie.mkv");
            var destination = Path.Combine(root, "Movie.mkv");
            await File.WriteAllTextAsync(source, "source");
            var physical = new PhysicalFileSystem();
            var fileSystem = CreatePhysicalFileSystemMock(physical);
            var entryId = Guid.NewGuid();
            var temporaryPath = Path.Combine(
                root,
                $".mediamatch-case-rename-{entryId:N}.tmp");
            await File.WriteAllTextAsync(temporaryPath, "occupied");
            var journal = new Mock<IUndoJournalService>();
            var planId = Guid.NewGuid();
            journal
                .Setup(service => service.RecordPendingAsync(
                    It.IsAny<UndoEntry>(),
                    planId,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(entryId);
            var sut = new FileOrganizationService(
                _previewService.Object,
                fileSystem.Object,
                undoJournal: journal.Object);
            var plan = new FileOrganizationPlan(
                planId,
                root,
                RenameAction.Move,
                [
                    new FileOrganizationResult(
                        source,
                        destination,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            results[0].Warnings.Should().Contain(warning =>
                warning.Contains("temporary path", StringComparison.OrdinalIgnoreCase));
            (await File.ReadAllTextAsync(source)).Should().Be("source");
            (await File.ReadAllTextAsync(temporaryPath)).Should().Be("occupied");
            Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path).Name)
                .Should().BeEquivalentTo(["movie.mkv", ".mediamatch-case-rename-" + entryId.ToString("N") + ".tmp"]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_LinuxCaseSensitivePair_PreservesBothFilesAsCollision()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var root = Directory.CreateTempSubdirectory("mediamatch_case_sensitive_").FullName;
        try
        {
            var lower = Path.Combine(root, "a.mkv");
            var upper = Path.Combine(root, "A.mkv");
            await File.WriteAllTextAsync(lower, "lower");
            await File.WriteAllTextAsync(upper, "upper");
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Move,
                [
                    new FileOrganizationResult(
                        lower,
                        upper,
                        1,
                        MediaType.Movie,
                        [],
                        true),
                    new FileOrganizationResult(
                        upper,
                        lower,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                new PhysicalFileSystem());

            var results = await sut.ApplyAsync(plan);

            results.Should().HaveCount(2).And.OnlyContain(result => !result.Success);
            (await File.ReadAllTextAsync(lower)).Should().Be("lower");
            (await File.ReadAllTextAsync(upper)).Should().Be("upper");
            Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path).Name)
                .Should().BeEquivalentTo(["a.mkv", "A.mkv"]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_RollbackWithoutArtifactIdentity_RefusesDestinationDeletion()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_rollback_no_identity_").FullName;
        try
        {
            var source1 = Path.Combine(root, "source1.mkv");
            var source2 = Path.Combine(root, "source2.mkv");
            var destination1 = Path.Combine(root, "destination1.mkv");
            var destination2 = Path.Combine(root, "destination2.mkv");
            await File.WriteAllTextAsync(source1, "source-1");
            await File.WriteAllTextAsync(source2, "source-2");
            var physical = new PhysicalFileSystem();
            var fileSystem = CreatePhysicalFileSystemMock(physical);
            fileSystem
                .Setup(service => service.GetFileArtifactIdentity(
                    It.IsAny<string>()))
                .Returns((FileArtifactIdentity?)null);
            fileSystem
                .Setup(service => service.CopyFile(source2, destination2))
                .Throws(new IOException("Injected mutation failure."));
            using var undo = new UndoService(
                fileSystem.Object,
                journalPath: Path.Combine(root, "undo.json"));
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Copy,
                [
                    new FileOrganizationResult(
                        source1, destination1, 1, MediaType.Movie, [], true),
                    new FileOrganizationResult(
                        source2, destination2, 1, MediaType.Movie, [], true)
                ]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                fileSystem.Object,
                undoJournal: undo);

            var results = await sut.ApplyAsync(plan);

            results.Should().OnlyContain(result => !result.Success);
            results[0].Warnings.Should().Contain(warning =>
                warning.Contains("ownership", StringComparison.OrdinalIgnoreCase));
            (await File.ReadAllTextAsync(destination1)).Should().Be("source-1");
            (await File.ReadAllTextAsync(source1)).Should().Be("source-1");
            (await File.ReadAllTextAsync(source2)).Should().Be("source-2");
            (await undo.GetJournalAsync()).Should().ContainSingle(entry =>
                entry.State == UndoEntryState.RollbackFailed);
            fileSystem.Verify(
                service => service.DeleteFile(destination1),
                Times.Never);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task OrganizeAsync_MultipleSourceDirectories_RequiresExplicitOutputRoot()
    {
        var first = Path.Combine("first", "source.mkv");
        var second = Path.Combine("second", "source.mkv");
        _previewService
            .Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FileOrganizationResult(
                    first,
                    Path.Combine("first", "renamed.mkv"),
                    1,
                    MediaType.Movie,
                    [],
                    true),
                new FileOrganizationResult(
                    second,
                    Path.Combine("second", "renamed.mkv"),
                    1,
                    MediaType.Movie,
                    [],
                    true)
            ]);

        var results = await CreateService().OrganizeAsync(
            [first, second],
            "{n}",
            RenameAction.Move);

        results.Should().OnlyContain(result => !result.Success);
        results.Should().OnlyContain(result =>
            result.Warnings.Any(warning =>
                warning.Contains("explicit output root", StringComparison.OrdinalIgnoreCase)));
        _fileSystem.Verify(
            service => service.MoveFile(
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task ApplyAsync_CaseOnlyDestination_UsesVolumeLookupSemantics()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_case_identity_").FullName;
        try
        {
            var source = Path.Combine(root, "MixedCase.mkv");
            var destination = Path.Combine(root, "mixedcase.mkv");
            await File.WriteAllTextAsync(source, "source");
            var destinationAliasesSource = File.Exists(destination);
            var physical = new PhysicalFileSystem();
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Copy,
                [
                    new FileOrganizationResult(
                        source,
                        destination,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);
            var sut = new FileOrganizationService(
                _previewService.Object,
                physical);

            var results = await sut.ApplyAsync(plan);

            if (destinationAliasesSource)
            {
                results.Should().ContainSingle().Which.Warnings.Should()
                    .Contain("Source and destination are identical - skipped");
                (await File.ReadAllTextAsync(source)).Should().Be("source");
            }
            else
            {
                results.Should().ContainSingle().Which.Success.Should().BeTrue();
                (await File.ReadAllTextAsync(destination)).Should().Be("source");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static Mock<IFileSystem> CreatePhysicalFileSystemMock(
        PhysicalFileSystem physical)
    {
        var fileSystem = new Mock<IFileSystem>();
        fileSystem
            .Setup(service => service.FileExists(It.IsAny<string>()))
            .Returns<string>(physical.FileExists);
        fileSystem
            .Setup(service => service.GetFileArtifactIdentity(It.IsAny<string>()))
            .Returns<string>(physical.GetFileArtifactIdentity);
        fileSystem
            .Setup(service => service.DirectoryExists(It.IsAny<string>()))
            .Returns<string>(physical.DirectoryExists);
        fileSystem
            .Setup(service => service.CreateDirectory(It.IsAny<string>()))
            .Callback<string>(physical.CreateDirectory);
        fileSystem
            .Setup(service => service.DeleteDirectoryIfEmpty(It.IsAny<string>()))
            .Callback<string>(physical.DeleteDirectoryIfEmpty);
        fileSystem
            .Setup(service => service.MoveFile(
                It.IsAny<string>(),
                It.IsAny<string>()))
            .Callback<string, string>(physical.MoveFile);
        fileSystem
            .Setup(service => service.CopyFile(
                It.IsAny<string>(),
                It.IsAny<string>()))
            .Callback<string, string>(physical.CopyFile);
        fileSystem
            .Setup(service => service.DeleteFile(It.IsAny<string>()))
            .Callback<string>(physical.DeleteFile);
        return fileSystem;
    }
}
