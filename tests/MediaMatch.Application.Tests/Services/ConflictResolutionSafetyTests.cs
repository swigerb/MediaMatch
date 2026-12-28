using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class ConflictResolutionSafetyTests
{
    [Theory]
    [InlineData(RenameAction.Copy, false)]
    [InlineData(RenameAction.Move, false)]
    [InlineData(RenameAction.Copy, true)]
    [InlineData(RenameAction.Move, true)]
    public async Task ApplyAsync_PostMutationFailure_RestartUndoRestoresOriginalPaths(
        RenameAction action,
        bool wrongHash)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_post_mutation_").FullName;
        try
        {
            var source = Path.Combine(root, "incoming.mkv");
            var destination = Path.Combine(root, "existing.mkv");
            var incoming = new byte[] { 1, 2, 3, 4, 5 };
            var existing = new byte[] { 9, 9, 9 };
            await File.WriteAllBytesAsync(source, incoming);
            await File.WriteAllBytesAsync(destination, existing);

            var checksum = new ChecksumService();
            var existingHash = await checksum.ComputeAsync(
                destination,
                ChecksumAlgorithm.Sha256);
            var journalPath = Path.Combine(root, "undo.json");
            using var cts = new CancellationTokenSource();
            var postMutationChecksum = new PostMutationChecksum(
                destination,
                root,
                cts.Cancel,
                wrongHash);
            var plan = ReplacePlan(
                root,
                source,
                destination,
                existingHash,
                action);

            Exception? thrown = null;
            IReadOnlyList<FileOrganizationResult>? results = null;
            using (var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath))
            {
                var sut = new FileOrganizationService(
                    Mock.Of<IRenamePreviewService>(),
                    new PhysicalFileSystem(),
                    undoJournal: undo,
                    fileIdentityProvider: DifferentIdentity(),
                    checksumService: postMutationChecksum);
                try
                {
                    results = await sut.ApplyAsync(plan, cts.Token);
                }
                catch (Exception exception)
                {
                    thrown = exception;
                }
            }

            postMutationChecksum.Hits.Should().BeGreaterThan(0);
            if (wrongHash)
            {
                thrown.Should().BeNull();
                results.Should().ContainSingle().Which.Success.Should().BeFalse();
            }
            else
            {
                thrown.Should().BeOfType<OperationCanceledException>();
            }

            using var restarted = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var journal = await restarted.GetJournalAsync();
            var restoredBeforeRestart =
                (await File.ReadAllBytesAsync(destination)).SequenceEqual(existing) &&
                (await File.ReadAllBytesAsync(source)).SequenceEqual(incoming);
            if (restoredBeforeRestart)
            {
                journal.Should().BeEmpty(
                    "a successful atomic rollback leaves no recoverable entry");
            }
            else
            {
                journal.Should().ContainSingle();
                journal.Single().State.Should().BeOneOf(
                    UndoEntryState.Committed,
                    UndoEntryState.Pending,
                    UndoEntryState.RollbackFailed);
            }

            var undoCount = await restarted.UndoAsync(plan.Id);

            (await File.ReadAllBytesAsync(destination)).Should().Equal(existing);
            (await File.ReadAllBytesAsync(source)).Should().Equal(incoming);
            undoCount.Should().Be(restoredBeforeRestart ? 0 : 1);
            Directory.EnumerateFiles(root, ".mediamatch-replace-*")
                .Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(RenameAction.Copy)]
    [InlineData(RenameAction.Move)]
    public async Task UndoSessionAsync_EqualLengthChangedTargetAndRestoredMtime_PreservesChangedTarget(
        RenameAction action)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_equal_length_drift_").FullName;
        try
        {
            var source = Path.Combine(root, "incoming.mkv");
            var destination = Path.Combine(root, "existing.mkv");
            var incoming = new byte[] { 0x10, 0x20, 0x30, 0x40 };
            var existing = new byte[] { 0xA1, 0xB2, 0xC3, 0xD4 };
            var changed = new byte[] { 0x55, 0x66, 0x77, 0x88 };
            await File.WriteAllBytesAsync(source, incoming);
            await File.WriteAllBytesAsync(destination, existing);
            var checksum = new ChecksumService();
            var existingHash = await checksum.ComputeAsync(
                destination,
                ChecksumAlgorithm.Sha256);
            var journalPath = Path.Combine(root, "undo.json");

            var plan = ReplacePlan(
                root,
                source,
                destination,
                existingHash,
                action);
            using (var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath))
            {
                var sut = new FileOrganizationService(
                    Mock.Of<IRenamePreviewService>(),
                    new PhysicalFileSystem(),
                    undoJournal: undo,
                    fileIdentityProvider: DifferentIdentity(),
                    checksumService: checksum);
                (await sut.ApplyAsync(plan)).Should().ContainSingle()
                    .Which.Success.Should().BeTrue();
            }

            using var restarted = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var entry = (await restarted.GetJournalAsync()).Should()
                .ContainSingle().Which;
            var restoredMtime = File.GetLastWriteTimeUtc(entry.NewPath);
            await File.WriteAllBytesAsync(entry.NewPath, changed);
            File.SetLastWriteTimeUtc(entry.NewPath, restoredMtime);

            var result = await restarted.UndoSessionAsync(plan.Id);

            result.SucceededCount.Should().Be(0);
            result.NotUndoneCount.Should().Be(1);
            (await File.ReadAllBytesAsync(entry.NewPath)).Should().Equal(changed);
            File.GetLastWriteTimeUtc(entry.NewPath).Should().Be(restoredMtime);
            if (action == RenameAction.Copy)
                (await File.ReadAllBytesAsync(source)).Should().Equal(incoming);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FindAutoNumberedPath_UsesDiskAndPlan_ChoosesFirstAvailable()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_autonumber_").FullName;
        try
        {
            var destination = Path.Combine(root, "Movie.mkv");
            var one = Path.Combine(root, "Movie (1).mkv");
            var two = Path.Combine(root, "Movie (2).mkv");
            File.WriteAllText(one, "disk");
            var item = new FileOrganizationResult(
                Path.Combine(root, "incoming.mkv"),
                destination,
                1,
                MediaType.Movie,
                ["Destination already exists."],
                false);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Copy,
                [
                    item,
                    item with
                    {
                        OriginalPath = Path.Combine(root, "other.mkv"),
                        NewPath = two
                    }
                ]);

            ConflictResolutionService.FindAutoNumberedPath(plan, item)
                .Should().Be(Path.Combine(root, "Movie (3).mkv"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_ReviewedReplace_UndoRestoresExactExistingBytes()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_undo_").FullName;
        try
        {
            var source = Path.Combine(root, "incoming.mkv");
            var destination = Path.Combine(root, "existing.mkv");
            var incoming = new byte[] { 0x10, 0x20, 0x30, 0x40 };
            var existing = new byte[] { 0xA1, 0xB2, 0xC3 };
            await File.WriteAllBytesAsync(source, incoming);
            await File.WriteAllBytesAsync(destination, existing);
            var checksum = new ChecksumService();
            var hash = await checksum.ComputeAsync(
                destination,
                ChecksumAlgorithm.Sha256);
            var journalPath = Path.Combine(root, "undo.json");
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var plan = ReplacePlan(
                root,
                source,
                destination,
                hash,
                RenameAction.Copy);
            var sut = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem(),
                undoJournal: undo,
                fileIdentityProvider: DifferentIdentity(),
                checksumService: checksum);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle().Which.Success.Should().BeTrue();
            (await File.ReadAllBytesAsync(source)).Should().Equal(incoming);
            (await File.ReadAllBytesAsync(destination)).Should().Equal(incoming);
            var entry = (await undo.GetJournalAsync()).Should()
                .ContainSingle().Which;
            entry.State.Should().Be(UndoEntryState.Committed);
            entry.DisplacedPath.Should().NotBeNullOrWhiteSpace();
            File.Exists(entry.DisplacedPath).Should().BeTrue();
            entry.DisplacedSha256.Should().Be(hash);

            (await undo.UndoAsync(plan.Id)).Should().Be(1);

            (await File.ReadAllBytesAsync(destination)).Should().Equal(existing);
            (await File.ReadAllBytesAsync(source)).Should().Equal(incoming);
            File.Exists(entry.DisplacedPath).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, RenameAction.Copy)]
    [InlineData(true, RenameAction.Copy)]
    [InlineData(true, RenameAction.Move)]
    public async Task ApplyAsync_ReplaceFileChangedAfterReview_PreservesChangedBytes(
        bool changeSource,
        RenameAction action)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_race_").FullName;
        try
        {
            var source = Path.Combine(root, "incoming.mkv");
            var destination = Path.Combine(root, "existing.mkv");
            var incoming = new byte[] { 0x10, 0x20, 0x30 };
            var reviewed = new byte[] { 0xA1, 0xB2 };
            var raced = new byte[] { 0xEF, 0xCD, 0xAB };
            await File.WriteAllBytesAsync(source, incoming);
            await File.WriteAllBytesAsync(destination, reviewed);
            var checksum = new ChecksumService();
            var reviewedHash = await checksum.ComputeAsync(
                destination,
                ChecksumAlgorithm.Sha256);
            var plan = ReplacePlan(root, source, destination, reviewedHash, action);
            await File.WriteAllBytesAsync(changeSource ? source : destination, raced);
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: Path.Combine(root, "undo.json"));
            var sut = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem(),
                undoJournal: undo,
                fileIdentityProvider: DifferentIdentity(),
                checksumService: checksum);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle().Which.Success.Should().BeFalse();
            results[0].Warnings.Should().Contain(warning =>
                warning.Contains("changed after review", StringComparison.OrdinalIgnoreCase));
            (await File.ReadAllBytesAsync(source)).Should().Equal(changeSource ? raced : incoming);
            (await File.ReadAllBytesAsync(destination)).Should().Equal(changeSource ? reviewed : raced);
            (await undo.GetJournalAsync()).Should().BeEmpty();
            Directory.EnumerateFiles(root, ".mediamatch-replace-*.bak")
                .Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ApplyAsync_ReplaceDestinationRemovedAfterPreflight_RefusesAndRollsBack(
        bool duringReplacement, bool cancel)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_missing_").FullName;
        try
        {
            var first = Path.Combine(root, "first.mkv");
            var renamed = Path.Combine(root, "renamed.mkv");
            var source = Path.Combine(root, "incoming.mkv");
            var destination = Path.Combine(root, "existing.mkv");
            var moved = Path.Combine(root, "moved.mkv");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(source, "incoming");
            await File.WriteAllTextAsync(destination, "existing");
            var checksum = new ChecksumService();
            var hash = await checksum.ComputeAsync(destination, ChecksumAlgorithm.Sha256);
            var plan = ReplacePlan(root, source, destination, hash, RenameAction.Move);
            plan = plan with
            {
                Items = [new FileOrganizationResult(first, renamed, 1, MediaType.Movie, [], true), .. plan.Items]
            };
            using var cts = new CancellationTokenSource();
            var journal = new Mock<IUndoJournalService>();
            journal.Setup(service => service.RecordPendingAsync(
                    It.IsAny<UndoEntry>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((UndoEntry entry, Guid _, CancellationToken _) =>
                {
                    if (entry.OriginalPath == (duringReplacement ? source : first))
                    {
                        File.Move(destination, moved);
                        if (cancel)
                            cts.Cancel();
                    }
                    return Task.FromResult(entry.EntryId);
                });
            var sut = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem(),
                undoJournal: journal.Object,
                fileIdentityProvider: DifferentIdentity(),
                checksumService: checksum);

            if (cancel)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.ApplyAsync(plan, cts.Token));
            }
            else
            {
                var results = await sut.ApplyAsync(plan, cts.Token);
                results.Should().HaveCount(2).And.OnlyContain(item => !item.Success);
                results[1].Warnings.Should().Contain(warning =>
                    warning.Contains("destination is now missing", StringComparison.OrdinalIgnoreCase));
            }
            (await File.ReadAllTextAsync(first)).Should().Be("first");
            File.Exists(renamed).Should().BeFalse();
            (await File.ReadAllTextAsync(source)).Should().Be("incoming");
            (await File.ReadAllTextAsync(moved)).Should().Be("existing");
            File.Exists(destination).Should().BeFalse();
            journal.Verify(service => service.MarkRolledBackAsync(
                It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
            journal.Verify(service => service.MarkFailedAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
                duringReplacement ? Times.Once() : Times.Never());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_MoveReportedMissingAfterDisplacement_RestoresOrRetainsBackup(
        bool obstructRestore)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_displaced_").FullName;
        try
        {
            var source = Path.Combine(root, "incoming.mkv");
            var destination = Path.Combine(root, "existing.mkv");
            await File.WriteAllTextAsync(source, "incoming");
            await File.WriteAllTextAsync(destination, "existing");
            var checksum = new ChecksumService();
            var hash = await checksum.ComputeAsync(destination, ChecksumAlgorithm.Sha256);
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(fs => fs.FileExists(It.IsAny<string>()))
                .Returns((string path) => File.Exists(path));
            fileSystem.Setup(fs => fs.DirectoryExists(It.IsAny<string>()))
                .Returns((string path) => Directory.Exists(path));
            fileSystem.Setup(fs => fs.MoveFile(It.IsAny<string>(), It.IsAny<string>()))
                .Callback((string from, string to) =>
                {
                    File.Move(from, to);
                    if (from != destination)
                        return;
                    if (obstructRestore)
                        File.WriteAllText(destination, "unrelated");
                    throw new FileNotFoundException("Move reported a missing path after displacement.", from);
                });
            var journalPath = Path.Combine(root, "undo.json");
            using var undo = new UndoService(fileSystem.Object, journalPath: journalPath);
            var sut = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(), fileSystem.Object, undoJournal: undo,
                fileIdentityProvider: DifferentIdentity(), checksumService: checksum);

            var results = await sut.ApplyAsync(ReplacePlan(root, source, destination, hash, RenameAction.Move));

            results.Should().ContainSingle().Which.Success.Should().BeFalse();
            fileSystem.Verify(fs => fs.MoveFile(destination, It.IsAny<string>()), Times.Once);
            (await File.ReadAllTextAsync(source)).Should().Be("incoming");
            var entries = await undo.GetJournalAsync();
            if (obstructRestore)
            {
                (await File.ReadAllTextAsync(destination)).Should().Be("unrelated");
                var entry = entries.Should().ContainSingle().Subject;
                entry.State.Should().Be(UndoEntryState.RollbackFailed);
                (await File.ReadAllTextAsync(entry.DisplacedPath!)).Should().Be("existing");
            }
            else
            {
                (await File.ReadAllTextAsync(destination)).Should().Be("existing");
                entries.Should().BeEmpty();
                Directory.EnumerateFiles(root, ".mediamatch-replace-*").Should().BeEmpty();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ApplyAsync_ReplaceDestinationRemovedAtDisplacement_UndoStillReachesLastMove(
        bool beforeFinalHash, bool cancel)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_displace_").FullName;
        try
        {
            var first = Path.Combine(root, "first.mkv");
            var renamed = Path.Combine(root, "renamed.mkv");
            var source = Path.Combine(root, "incoming.mkv");
            var destination = Path.Combine(root, "existing.mkv");
            var moved = Path.Combine(root, "moved.mkv");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(source, "incoming");
            await File.WriteAllTextAsync(destination, "existing");
            var checksum = new ChecksumService();
            var hash = await checksum.ComputeAsync(destination, ChecksumAlgorithm.Sha256);
            var race = new Mock<IChecksumService>();
            using var cts = new CancellationTokenSource();
            var destinationReads = 0;
            race.Setup(service => service.ComputeAsync(
                    It.IsAny<string>(), ChecksumAlgorithm.Sha256,
                    It.IsAny<IProgress<double>?>(), It.IsAny<CancellationToken>()))
                .Returns(async (
                    string path, ChecksumAlgorithm algorithm, IProgress<double>? progress, CancellationToken ct) =>
                {
                    var finalRead = path == destination && ++destinationReads == 2;
                    if (finalRead && beforeFinalHash)
                        File.Move(destination, moved);
                    var result = await checksum.ComputeAsync(path, algorithm, progress, ct);
                    if (finalRead && !beforeFinalHash)
                    {
                        File.Move(destination, moved);
                        if (cancel)
                            cts.Cancel();
                    }
                    return result;
                });
            var fileSystem = new PhysicalFileSystem();
            var journalPath = Path.Combine(root, "undo.json");
            using var undo = new UndoService(fileSystem, journalPath: journalPath);
            var sut = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(), fileSystem, undoJournal: undo,
                fileIdentityProvider: DifferentIdentity(), checksumService: race.Object);
            var earlier = new FileOrganizationPlan(Guid.NewGuid(), root, RenameAction.Move,
                [new FileOrganizationResult(first, renamed, 1, MediaType.Movie, [], true)]);
            (await sut.ApplyAsync(earlier)).Should().ContainSingle().Which.Success.Should().BeTrue();

            var plan = ReplacePlan(root, source, destination, hash, RenameAction.Move);
            if (cancel)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.ApplyAsync(plan, cts.Token));
            }
            else
            {
                var results = await sut.ApplyAsync(plan, cts.Token);
                results.Should().ContainSingle().Which.Success.Should().BeFalse();
            }

            using var reopened = new UndoService(fileSystem, journalPath: journalPath);
            (await reopened.GetJournalAsync()).Should().ContainSingle(entry =>
                entry.SessionId == plan.Id && entry.State == UndoEntryState.Failed);
            (await reopened.UndoAsync(1)).Should().Be(1);
            (await File.ReadAllTextAsync(first)).Should().Be("first");
            File.Exists(renamed).Should().BeFalse();
            (await File.ReadAllTextAsync(source)).Should().Be("incoming");
            (await File.ReadAllTextAsync(moved)).Should().Be("existing");
            File.Exists(destination).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_ReplacePartialFailure_RollsBackExactExistingBytes()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_rollback_").FullName;
        try
        {
            var sourceOne = Path.Combine(root, "incoming-one.mkv");
            var sourceTwo = Path.Combine(root, "missing-two.mkv");
            var destinationOne = Path.Combine(root, "existing-one.mkv");
            var destinationTwo = Path.Combine(root, "new-two.mkv");
            var existing = new byte[] { 0x01, 0x02, 0x03, 0x04 };
            await File.WriteAllBytesAsync(sourceOne, [0xA0, 0xA1]);
            await File.WriteAllBytesAsync(destinationOne, existing);
            var checksum = new ChecksumService();
            var hash = await checksum.ComputeAsync(
                destinationOne,
                ChecksumAlgorithm.Sha256);
            var plan = ReplacePlan(
                root,
                sourceOne,
                destinationOne,
                hash,
                RenameAction.Copy);
            plan = plan with
            {
                Items =
                [
                    plan.Items[0],
                    new FileOrganizationResult(
                        sourceTwo,
                        destinationTwo,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]
            };
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: Path.Combine(root, "undo.json"));
            var sut = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem(),
                undoJournal: undo,
                fileIdentityProvider: DifferentIdentity(),
                checksumService: checksum);

            var results = await sut.ApplyAsync(plan);

            results.Should().OnlyContain(result => !result.Success);
            (await File.ReadAllBytesAsync(destinationOne)).Should().Equal(existing);
            File.Exists(sourceOne).Should().BeTrue();
            Directory.EnumerateFiles(root, ".mediamatch-replace-*.bak")
                .Should().BeEmpty();
            var journal = await undo.GetJournalAsync();
            journal.Should().NotContain(entry => entry.NewPath == destinationOne);
            journal.Should().Contain(entry =>
                entry.NewPath == destinationTwo &&
                entry.State == UndoEntryState.Failed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_ReplaceWithoutDurableJournal_IsBlocked()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_guard_").FullName;
        try
        {
            var source = Path.Combine(root, "incoming.mkv");
            var destination = Path.Combine(root, "existing.mkv");
            await File.WriteAllBytesAsync(source, [1, 2]);
            await File.WriteAllBytesAsync(destination, [3, 4]);
            var checksum = new ChecksumService();
            var sut = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem(),
                fileIdentityProvider: DifferentIdentity(),
                checksumService: checksum);

            var results = await sut.ApplyAsync(
                ReplacePlan(
                    root,
                    source,
                    destination,
                    await checksum.ComputeAsync(destination, ChecksumAlgorithm.Sha256),
                    RenameAction.Copy));

            results.Should().ContainSingle().Which.Success.Should().BeFalse();
            (await File.ReadAllBytesAsync(destination)).Should().Equal(3, 4);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_HardlinkCrossVolume_FailsClosedBeforeMutation()
    {
        var fileSystem = new Mock<IFileSystem>();
        var sut = new FileOrganizationService(
            Mock.Of<IRenamePreviewService>(),
            fileSystem.Object);
        var plan = new FileOrganizationPlan(
            Guid.NewGuid(),
            @"D:\Library",
            RenameAction.Hardlink,
            [
                new FileOrganizationResult(
                    @"C:\Incoming\Movie.mkv",
                    @"D:\Library\Movie.mkv",
                    1,
                    MediaType.Movie,
                    [],
                    true)
            ]);

        var results = await sut.ApplyAsync(plan);

        results.Should().ContainSingle().Which.Success.Should().BeFalse();
        results[0].Warnings.Should().Contain(warning =>
            warning.Contains("same volume", StringComparison.OrdinalIgnoreCase));
        fileSystem.Verify(
            fs => fs.CreateHardLink(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task ApplyAsync_HardlinkAlias_IsSkippedWithoutCreatingAnotherLink()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_hardlink_alias_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            var alias = Path.Combine(root, "alias.mkv");
            await File.WriteAllTextAsync(source, "bytes");
            await File.WriteAllTextAsync(alias, "bytes");
            var identity = new Mock<IFileIdentityProvider>();
            identity.Setup(provider => provider.AreSameFile(source, alias)).Returns(true);
            var sut = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem(),
                fileIdentityProvider: identity.Object);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Hardlink,
                [
                    new FileOrganizationResult(
                        source,
                        alias,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Warnings.Should().Contain(warning =>
                warning.Contains("identical", StringComparison.OrdinalIgnoreCase));
            (await File.ReadAllTextAsync(alias)).Should().Be("bytes");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_HardlinkUnavailable_FailsWithoutFallbackCopy()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_hardlink_unavailable_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            var destination = Path.Combine(root, "destination.mkv");
            var bytes = new byte[] { 2, 4, 6, 8 };
            await File.WriteAllBytesAsync(source, bytes);
            var sut = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem());
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Hardlink,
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

            results.Should().ContainSingle().Which.Success.Should().BeFalse();
            (await File.ReadAllBytesAsync(source)).Should().Equal(bytes);
            File.Exists(destination).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_ReplaceSameFileAlias_IsBlocked()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_alias_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            var alias = Path.Combine(root, "alias.mkv");
            var bytes = new byte[] { 1, 3, 5, 7 };
            await File.WriteAllBytesAsync(source, bytes);
            await File.WriteAllBytesAsync(alias, bytes);
            var checksum = new ChecksumService();
            var identity = new Mock<IFileIdentityProvider>();
            identity.Setup(provider => provider.AreSameFile(source, alias)).Returns(true);
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: Path.Combine(root, "undo.json"));
            var sut = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem(),
                undoJournal: undo,
                fileIdentityProvider: identity.Object,
                checksumService: checksum);

            var results = await sut.ApplyAsync(
                ReplacePlan(
                    root,
                    source,
                    alias,
                    await checksum.ComputeAsync(alias, ChecksumAlgorithm.Sha256),
                    RenameAction.Copy));

            results.Should().ContainSingle();
            results[0].Warnings.Should().Contain(warning =>
                warning.Contains("identical", StringComparison.OrdinalIgnoreCase));
            (await File.ReadAllBytesAsync(alias)).Should().Equal(bytes);
            Directory.EnumerateFiles(root, ".mediamatch-replace-*.bak")
                .Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Restart_ReplacementPendingAfterMutation_CommitsRecoverablyAndUndoes()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_restart_").FullName;
        try
        {
            var source = Path.Combine(root, "incoming.mkv");
            var destination = Path.Combine(root, "existing.mkv");
            var displaced = Path.Combine(root, ".mediamatch-replace-restart.bak");
            var incoming = new byte[] { 9, 8, 7 };
            var existing = new byte[] { 1, 2, 3, 4 };
            var journalPath = Path.Combine(root, "undo.json");
            await File.WriteAllBytesAsync(source, incoming);
            await File.WriteAllBytesAsync(destination, existing);
            var hash = await new ChecksumService().ComputeAsync(
                destination,
                ChecksumAlgorithm.Sha256);
            var sessionId = Guid.NewGuid();

            using (var interrupted = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath))
            {
                await interrupted.RecordPendingAsync(
                    new UndoEntry(
                        source,
                        destination,
                        DateTimeOffset.UtcNow,
                        MediaType.Movie,
                        SessionId: sessionId,
                        Action: RenameAction.Copy,
                        DisplacedPath: displaced,
                        DisplacedSha256: hash,
                        CreatedContentSha256: Convert.ToHexString(
                            System.Security.Cryptography.SHA256.HashData(
                                await File.ReadAllBytesAsync(source)))),
                    sessionId);
                File.Move(destination, displaced, overwrite: false);
                File.Copy(source, destination, overwrite: false);
            }

            using var restarted = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var journal = await restarted.GetJournalAsync();
            journal.Should().ContainSingle().Which.State
                .Should().Be(UndoEntryState.Committed);

            (await restarted.UndoAsync(sessionId)).Should().Be(1);

            (await File.ReadAllBytesAsync(destination)).Should().Equal(existing);
            File.Exists(displaced).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("CON.mkv")]
    [InlineData("movie?.mkv")]
    [InlineData("movie.mkv.")]
    public void DestinationFileNameValidator_IllegalOrTrailingName_IsRejected(string fileName)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_filename_").FullName;
        try
        {
            var item = new FileOrganizationResult(
                Path.Combine(root, "source.mkv"),
                Path.Combine(root, "destination.mkv"),
                1,
                MediaType.Movie,
                [],
                false);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Move,
                [item]);

            var error = DestinationFileNameValidator.Validate(
                plan,
                item,
                fileName,
                root);

            error.Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DestinationFileNameValidator_DiskAndPlannedCollision_IsRejected()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_filename_collision_").FullName;
        try
        {
            var diskCollision = Path.Combine(root, "existing.mkv");
            File.WriteAllText(diskCollision, "existing");
            var item = new FileOrganizationResult(
                Path.Combine(root, "source.mkv"),
                Path.Combine(root, "destination.mkv"),
                1,
                MediaType.Movie,
                [],
                false);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Move,
                [item]);

            DestinationFileNameValidator
                .Validate(plan, item, Path.GetFileName(diskCollision), root)
                .Should().Contain("already exists");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Movie.mkv", "Movie (4).mkv")]
    [InlineData("Movie", "Movie (4).mkv")]
    [InlineData("Movie.mp4", "Movie (4).mkv")]
    [InlineData("Vol. 2.mkv", "Vol. 2 (1).mkv")]
    [InlineData("Free.mkv", null)]
    [InlineData("Free", null)]
    [InlineData("", null)]
    [InlineData("../Movie.mkv", null)]
    public void SuggestAvailableFileName_AvoidsDiskAndPlan_AndKeepsTheExtension(string typed, string? expected)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_suggest_name_").FullName;
        try
        {
            foreach (var taken in new[] { "Movie.mkv", "Movie.mp4", "Movie (1).mkv", "Movie (3).mkv", "Vol. 2.mkv" })
                File.WriteAllText(Path.Combine(root, taken), taken);
            var item = Result("incoming.mkv", "Movie.mkv");
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(), root, RenameAction.Move, [item, Result("other.mkv", "Movie (2).mkv")]);

            ConflictResolutionService.SuggestAvailableFileName(plan, item, typed, root).Should().Be(expected);

            if (expected is null)
                return;
            // The suggestion is only a snapshot: a file that appears later must be caught again.
            DestinationFileNameValidator.Validate(plan, item, expected, root).Should().BeEmpty();
            File.WriteAllText(Path.Combine(root, expected), "raced");
            DestinationFileNameValidator.Validate(plan, item, expected, root).Should().Contain("already exists");
            ConflictResolutionService.SuggestAvailableFileName(plan, item, expected, root)
                .Should().NotBe(expected).And.EndWith(".mkv");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        FileOrganizationResult Result(string source, string destination) => new(
            Path.Combine(root, source), Path.Combine(root, destination), 1, MediaType.Movie, [], true);
    }

    [Theory]
    [InlineData(RenameAction.Copy, "intact")]
    [InlineData(RenameAction.Move, "intact")]
    [InlineData(RenameAction.Copy, "missing-backup")]
    [InlineData(RenameAction.Move, "missing-backup")]
    [InlineData(RenameAction.Copy, "changed-backup")]
    [InlineData(RenameAction.Move, "changed-backup")]
    public async Task UndoSessionAsync_ReplacementBackupDrift_RefusesUnsafeMutation(
        RenameAction action,
        string scenario)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_backup_drift_").FullName;
        try
        {
            var source = Path.Combine(root, "incoming.mkv");
            var destination = Path.Combine(root, "existing.mkv");
            var incoming = new byte[] { 0x10, 0x20, 0x30, 0x40 };
            var existing = new byte[] { 0xA1, 0xB2, 0xC3, 0xD4 };
            await File.WriteAllBytesAsync(source, incoming);
            await File.WriteAllBytesAsync(destination, existing);
            var checksum = new ChecksumService();
            var existingHash = await checksum.ComputeAsync(
                destination,
                ChecksumAlgorithm.Sha256);
            var plan = ReplacePlan(
                root,
                source,
                destination,
                existingHash,
                action);
            var journalPath = Path.Combine(root, "undo.json");

            using (var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath))
            {
                var sut = new FileOrganizationService(
                    Mock.Of<IRenamePreviewService>(),
                    new PhysicalFileSystem(),
                    undoJournal: undo,
                    fileIdentityProvider: DifferentIdentity(),
                    checksumService: checksum);
                (await sut.ApplyAsync(plan)).Should().ContainSingle()
                    .Which.Success.Should().BeTrue();
            }

            using var restarted = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var entry = (await restarted.GetJournalAsync()).Should()
                .ContainSingle().Which;
            entry.DisplacedPath.Should().NotBeNullOrWhiteSpace();

            if (scenario == "missing-backup")
                File.Delete(entry.DisplacedPath!);
            if (scenario == "changed-backup")
                await File.WriteAllBytesAsync(entry.DisplacedPath!, [0xFF, 0xEE]);

            var result = await restarted.UndoSessionAsync(plan.Id);

            if (scenario == "intact")
            {
                result.SucceededCount.Should().Be(1);
                (await File.ReadAllBytesAsync(destination)).Should().Equal(existing);
                (await File.ReadAllBytesAsync(source)).Should().Equal(incoming);
                File.Exists(entry.DisplacedPath).Should().BeFalse();
                return;
            }

            result.SucceededCount.Should().Be(0);
            result.NotUndoneCount.Should().Be(1);
            File.Exists(destination).Should().BeTrue(
                "unsafe recovery must not remove the current destination");
            (await File.ReadAllBytesAsync(destination)).Should().Equal(incoming);
            if (action == RenameAction.Copy)
                (await File.ReadAllBytesAsync(source)).Should().Equal(incoming);
            if (scenario == "changed-backup")
                (await File.ReadAllBytesAsync(entry.DisplacedPath!)).Should().Equal([0xFF, 0xEE]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class PostMutationChecksum(
        string destination,
        string folder,
        Action onPostMutation,
        bool returnWrongHash) : IChecksumService
    {
        private readonly ChecksumService _inner = new();

        public int Hits { get; private set; }

        public async Task<string> ComputeAsync(
            string filePath,
            ChecksumAlgorithm algorithm,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            if (string.Equals(filePath, destination, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(destination) &&
                Directory.GetFiles(folder, ".mediamatch-replace-*").Length > 0)
            {
                Hits++;
                if (returnWrongHash)
                    return "00";
                onPostMutation();
                ct.ThrowIfCancellationRequested();
            }

            return await _inner.ComputeAsync(
                filePath,
                algorithm,
                progress,
                ct);
        }

        public Task<bool> VerifyAsync(
            string filePath,
            string expectedHash,
            ChecksumAlgorithm algorithm,
            CancellationToken ct = default) =>
            _inner.VerifyAsync(
                filePath,
                expectedHash,
                algorithm,
                ct);
    }

    private static FileOrganizationPlan ReplacePlan(
        string root,
        string source,
        string destination,
        string hash,
        RenameAction action) =>
        new(
            Guid.NewGuid(),
            root,
            action,
            [
                new FileOrganizationResult(
                    source,
                    destination,
                    1,
                    MediaType.Movie,
                    [],
                    true,
                    ConflictResolution: ConflictResolution.Replace,
                    ExistingDestinationSha256: hash,
                    ReviewedSourceSha256: Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(
                            File.ReadAllBytes(source))))
            ]);

    private static IFileIdentityProvider DifferentIdentity()
    {
        var mock = new Mock<IFileIdentityProvider>();
        mock.Setup(provider => provider.AreSameFile(
                It.IsAny<string>(),
                It.IsAny<string>()))
            .Returns(false);
        return mock.Object;
    }
}
