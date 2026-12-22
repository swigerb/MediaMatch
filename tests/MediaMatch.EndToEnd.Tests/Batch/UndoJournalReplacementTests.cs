using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.EndToEnd.Tests.Fixtures;
using Moq;

namespace MediaMatch.EndToEnd.Tests.Batch;

public sealed class UndoJournalReplacementTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveUndo_OccupiedOriginal_RemainsRetryableAfterConflictIsRemoved(
        bool undoLast)
    {
        using var directory = new TempDirectoryFixture();
        var original = Path.Combine(directory.RootPath, "original.mkv");
        var destination = Path.Combine(directory.RootPath, "destination.mkv");
        var journalPath = Path.Combine(directory.RootPath, "undo.json");
        var sessionId = Guid.NewGuid();
        await File.WriteAllTextAsync(destination, "owned");
        using var journal = new UndoService(new PhysicalFileSystem(), journalPath: journalPath);
        await journal.RecordAsync(
            [new UndoEntry(original, destination, DateTimeOffset.UtcNow, MediaType.Movie)],
            sessionId);

        await File.WriteAllTextAsync(original, "foreign");
        if (undoLast)
            (await journal.UndoAsync()).Should().Be(0);
        else
        {
            var conflict = await journal.UndoSessionAsync(sessionId);
            conflict.SucceededCount.Should().Be(0);
            conflict.Entries.Should().ContainSingle().Which.Reason.Should().Contain("Original path");
        }
        (await journal.GetJournalAsync()).Should().ContainSingle().Which.State
            .Should().Be(UndoEntryState.Committed);
        (await File.ReadAllTextAsync(original)).Should().Be("foreign");
        (await File.ReadAllTextAsync(destination)).Should().Be("owned");
        File.Delete(original);

        var retry = await journal.UndoSessionAsync(sessionId);

        retry.SucceededCount.Should().Be(1);
        (await File.ReadAllTextAsync(original)).Should().Be("owned");
        File.Exists(destination).Should().BeFalse();
        (await journal.GetJournalAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task MoveUndo_MissingDestinationAndOccupiedOriginal_DoesNotClaimCompletion()
    {
        using var directory = new TempDirectoryFixture();
        var original = Path.Combine(directory.RootPath, "original.mkv");
        var destination = Path.Combine(directory.RootPath, "destination.mkv");
        var journalPath = Path.Combine(directory.RootPath, "undo.json");
        var sessionId = Guid.NewGuid();
        await File.WriteAllTextAsync(destination, "owned");
        using var journal = new UndoService(new PhysicalFileSystem(), journalPath: journalPath);
        await journal.RecordAsync(
            [new UndoEntry(original, destination, DateTimeOffset.UtcNow, MediaType.Movie)],
            sessionId);
        File.Delete(destination);
        await File.WriteAllTextAsync(original, "foreign");

        var result = await journal.UndoSessionAsync(sessionId);

        result.SucceededCount.Should().Be(0);
        result.Entries.Should().ContainSingle().Which.Reason.Should().Contain("missing");
        (await File.ReadAllTextAsync(original)).Should().Be("foreign");
        var persisted = await ReadEntryAsync(journalPath);
        persisted.GetProperty("state").GetInt32().Should().Be((int)UndoEntryState.Committed);
        (await journal.CanUndoAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task MoveUndo_FailedMutationWithBothPaths_RemainsRetryable()
    {
        using var directory = new TempDirectoryFixture();
        var original = Path.Combine(directory.RootPath, "original.mkv");
        var destination = Path.Combine(directory.RootPath, "destination.mkv");
        var journalPath = Path.Combine(directory.RootPath, "undo.json");
        var sessionId = Guid.NewGuid();
        await File.WriteAllTextAsync(destination, "owned");
        var physical = new PhysicalFileSystem();
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(service => service.FileExists(It.IsAny<string>()))
            .Returns<string>(physical.FileExists);
        fileSystem.Setup(service => service.GetFileArtifactIdentity(It.IsAny<string>()))
            .Returns<string>(physical.GetFileArtifactIdentity);
        fileSystem.Setup(service => service.CreateDirectory(It.IsAny<string>()))
            .Callback<string>(physical.CreateDirectory);
        var attempts = 0;
        fileSystem.Setup(service => service.MoveFile(destination, original))
            .Callback<string, string>((source, target) =>
            {
                if (++attempts == 1)
                {
                    File.WriteAllText(target, "foreign");
                    throw new IOException("synthetic mutation failure");
                }

                physical.MoveFile(source, target);
            });
        using var journal = new UndoService(fileSystem.Object, journalPath: journalPath);
        await journal.RecordAsync(
            [new UndoEntry(original, destination, DateTimeOffset.UtcNow, MediaType.Movie)],
            sessionId);

        var failure = await journal.UndoSessionAsync(sessionId);

        failure.SucceededCount.Should().Be(0);
        failure.Entries.Should().ContainSingle().Which.Reason.Should().Contain("synthetic mutation failure");
        (await journal.GetJournalAsync()).Should().ContainSingle().Which.State
            .Should().Be(UndoEntryState.Committed);
        (await File.ReadAllTextAsync(original)).Should().Be("foreign");
        (await File.ReadAllTextAsync(destination)).Should().Be("owned");
        File.Delete(original);
        var retry = await journal.UndoSessionAsync(sessionId);
        retry.SucceededCount.Should().Be(1);
        (await File.ReadAllTextAsync(original)).Should().Be("owned");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_JournalReplacementFailsAfterMutation_SameServiceRecoversWithoutRestart(
        bool undoLast)
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var directory = new TempDirectoryFixture();
        var original = Path.Combine(directory.RootPath, "original.mkv");
        var destination = Path.Combine(directory.RootPath, "destination.mkv");
        var journalPath = Path.Combine(directory.RootPath, "undo.json");
        var sessionId = Guid.NewGuid();
        await File.WriteAllTextAsync(destination, "owned");
        var physical = new PhysicalFileSystem();
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(service => service.FileExists(It.IsAny<string>()))
            .Returns<string>(physical.FileExists);
        fileSystem.Setup(service => service.GetFileArtifactIdentity(It.IsAny<string>()))
            .Returns<string>(physical.GetFileArtifactIdentity);
        fileSystem.Setup(service => service.CreateDirectory(It.IsAny<string>()))
            .Callback<string>(physical.CreateDirectory);
        fileSystem.Setup(service => service.MoveFile(destination, original))
            .Callback<string, string>((source, target) =>
            {
                physical.MoveFile(source, target);
                File.SetAttributes(journalPath, FileAttributes.ReadOnly);
            });
        using var journal = new UndoService(fileSystem.Object, journalPath: journalPath);
        await journal.RecordAsync(
            [new UndoEntry(original, destination, DateTimeOffset.UtcNow, MediaType.Movie)],
            sessionId);

        try
        {
            var act = async () =>
            {
                if (undoLast)
                    await journal.UndoAsync();
                else
                    await journal.UndoSessionAsync(sessionId);
            };
            await act.Should().ThrowAsync<Exception>()
                .Where(error => error is IOException || error is UnauthorizedAccessException);
            (await File.ReadAllTextAsync(original)).Should().Be("owned");
            File.Exists(destination).Should().BeFalse();
            var interrupted = await ReadEntryAsync(journalPath);
            interrupted.GetProperty("state").GetInt32().Should().Be((int)UndoEntryState.Undoing);
            Directory.GetFiles(directory.RootPath, "undo.json.*.tmp").Should().BeEmpty();
        }
        finally
        {
            File.SetAttributes(journalPath, FileAttributes.Normal);
        }

        (await journal.GetJournalAsync()).Should().BeEmpty();
        (await journal.CanUndoAsync()).Should().BeFalse();
        var recovered = await ReadEntryAsync(journalPath);
        recovered.GetProperty("state").GetInt32().Should().Be((int)UndoEntryState.Undone);
        recovered.GetProperty("mutationLeaseId").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Undo_JournalReplacementFails_DoesNotReleaseAnotherLiveMutationLease()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var directory = new TempDirectoryFixture();
        var original = Path.Combine(directory.RootPath, "original.mkv");
        var destination = Path.Combine(directory.RootPath, "destination.mkv");
        var pendingOriginal = Path.Combine(directory.RootPath, "pending-original.mkv");
        var pendingDestination = Path.Combine(directory.RootPath, "pending-destination.mkv");
        var journalPath = Path.Combine(directory.RootPath, "undo.json");
        var sessionId = Guid.NewGuid();
        var pendingSession = Guid.NewGuid();
        await File.WriteAllTextAsync(destination, "owned");
        await File.WriteAllTextAsync(pendingOriginal, "pending");
        var physical = new PhysicalFileSystem();
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(service => service.FileExists(It.IsAny<string>()))
            .Returns<string>(physical.FileExists);
        fileSystem.Setup(service => service.GetFileArtifactIdentity(It.IsAny<string>()))
            .Returns<string>(physical.GetFileArtifactIdentity);
        fileSystem.Setup(service => service.CreateDirectory(It.IsAny<string>()))
            .Callback<string>(physical.CreateDirectory);
        fileSystem.Setup(service => service.MoveFile(destination, original))
            .Callback<string, string>((source, target) =>
            {
                physical.MoveFile(source, target);
                File.SetAttributes(journalPath, FileAttributes.ReadOnly);
            });
        using var journal = new UndoService(fileSystem.Object, journalPath: journalPath);
        await journal.RecordAsync(
            [new UndoEntry(original, destination, DateTimeOffset.UtcNow, MediaType.Movie)],
            sessionId);
        var pendingId = await ((IUndoJournalService)journal).RecordPendingAsync(
            new UndoEntry(pendingOriginal, pendingDestination, DateTimeOffset.UtcNow, MediaType.Movie),
            pendingSession);

        try
        {
            var act = () => journal.UndoSessionAsync(sessionId);
            await act.Should().ThrowAsync<Exception>()
                .Where(error => error is IOException || error is UnauthorizedAccessException);
        }
        finally
        {
            File.SetAttributes(journalPath, FileAttributes.Normal);
        }

        var entries = await journal.GetJournalAsync();
        entries.Should().ContainSingle().Which.EntryId.Should().Be(pendingId);
        entries[0].State.Should().Be(UndoEntryState.Pending);
        (await journal.CanUndoAsync()).Should().BeFalse();
        (await File.ReadAllTextAsync(original)).Should().Be("owned");
        (await File.ReadAllTextAsync(pendingOriginal)).Should().Be("pending");
        await ((IUndoJournalService)journal).MarkFailedAsync(pendingId, "synthetic cleanup");
    }

    [Theory]
    [InlineData(RenameAction.Move)]
    [InlineData(RenameAction.Copy)]
    public async Task ReplaceUndo_JournalReplacementFailsAfterRestoringDisplacedContent_SameServiceRecovers(
        RenameAction action)
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var directory = new TempDirectoryFixture();
        var original = Path.Combine(directory.RootPath, "original.mkv");
        var destination = Path.Combine(directory.RootPath, "destination.mkv");
        var displaced = Path.Combine(directory.RootPath, "displaced.mkv");
        var journalPath = Path.Combine(directory.RootPath, "undo.json");
        var sessionId = Guid.NewGuid();
        var owned = new byte[] { 10, 20, 30, 40 };
        var displacedBytes = new byte[] { 50, 60, 70, 80 };
        if (action == RenameAction.Copy)
            await File.WriteAllBytesAsync(original, owned);
        await File.WriteAllBytesAsync(destination, owned);
        await File.WriteAllBytesAsync(displaced, displacedBytes);
        var physical = new PhysicalFileSystem();
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(service => service.FileExists(It.IsAny<string>()))
            .Returns<string>(physical.FileExists);
        fileSystem.Setup(service => service.GetFileArtifactIdentity(It.IsAny<string>()))
            .Returns<string>(physical.GetFileArtifactIdentity);
        fileSystem.Setup(service => service.CreateDirectory(It.IsAny<string>()))
            .Callback<string>(physical.CreateDirectory);
        fileSystem.Setup(service => service.DeleteFile(It.IsAny<string>()))
            .Callback<string>(physical.DeleteFile);
        fileSystem.Setup(service => service.MoveFile(It.IsAny<string>(), It.IsAny<string>()))
            .Callback<string, string>((source, target) =>
            {
                physical.MoveFile(source, target);
                if (source == displaced)
                    File.SetAttributes(journalPath, FileAttributes.ReadOnly);
            });
        using var journal = new UndoService(fileSystem.Object, journalPath: journalPath);
        await journal.RecordAsync(
            [new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: action,
                DisplacedPath: displaced,
                DisplacedSha256: Convert.ToHexString(SHA256.HashData(displacedBytes)),
                CreatedContentSha256: Convert.ToHexString(SHA256.HashData(owned)))],
            sessionId);

        try
        {
            var act = () => journal.UndoSessionAsync(sessionId);
            await act.Should().ThrowAsync<Exception>()
                .Where(error => error is IOException || error is UnauthorizedAccessException);
            (await File.ReadAllBytesAsync(destination)).Should().Equal(displacedBytes);
            (await File.ReadAllBytesAsync(original)).Should().Equal(owned);
            File.Exists(displaced).Should().BeFalse();
            var interrupted = await ReadEntryAsync(journalPath);
            interrupted.GetProperty("state").GetInt32().Should().Be((int)UndoEntryState.Undoing);
        }
        finally
        {
            File.SetAttributes(journalPath, FileAttributes.Normal);
        }

        (await journal.GetJournalAsync()).Should().BeEmpty();
        var recovered = await ReadEntryAsync(journalPath);
        recovered.GetProperty("state").GetInt32().Should().Be((int)UndoEntryState.Undone);
        recovered.GetProperty("mutationLeaseId").ValueKind.Should().Be(JsonValueKind.Null);
        (await File.ReadAllBytesAsync(destination)).Should().Equal(displacedBytes);
    }

    [Theory]
    [InlineData(RenameAction.Move)]
    [InlineData(RenameAction.Copy)]
    public async Task Undo_ReplacedDestinationWithSameLengthAndWriteTime_PreservesReplacementAndRetry(
        RenameAction action)
    {
        using var directory = new TempDirectoryFixture();
        var original = Path.Combine(directory.RootPath, "original.mkv");
        var destination = Path.Combine(directory.RootPath, "destination.mkv");
        var journalPath = Path.Combine(directory.RootPath, "undo.json");
        var sessionId = Guid.NewGuid();
        var owned = new byte[] { 10, 20, 30, 40 };
        var replacement = new byte[] { 50, 60, 70, 80 };
        if (action == RenameAction.Copy)
            await File.WriteAllBytesAsync(original, owned);
        await File.WriteAllBytesAsync(destination, owned);
        var writeTime = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(destination, writeTime);
        var initialIdentity = new FileArtifactIdentity(
            owned.Length,
            new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            writeTime);
        var currentIdentity = initialIdentity;
        var physical = new PhysicalFileSystem();
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(service => service.FileExists(It.IsAny<string>()))
            .Returns<string>(physical.FileExists);
        fileSystem.Setup(service => service.GetFileArtifactIdentity(It.IsAny<string>()))
            .Returns(() => currentIdentity);
        fileSystem.Setup(service => service.MoveFile(It.IsAny<string>(), It.IsAny<string>()))
            .Callback<string, string>(physical.MoveFile);
        fileSystem.Setup(service => service.DeleteFile(It.IsAny<string>()))
            .Callback<string>(physical.DeleteFile);
        using var journal = new UndoService(fileSystem.Object, journalPath: journalPath);
        await journal.RecordAsync(
            [new UndoEntry(original, destination, DateTimeOffset.UtcNow, MediaType.Movie, Action: action)],
            sessionId);

        File.Delete(destination);
        await File.WriteAllBytesAsync(destination, replacement);
        File.SetLastWriteTimeUtc(destination, writeTime);
        currentIdentity = initialIdentity with
        {
            CreationTimeUtc = initialIdentity.CreationTimeUtc.AddMinutes(1)
        };
        var oldIdentity = (await journal.GetJournalAsync())[0];
        currentIdentity.Length.Should().Be(oldIdentity.DestinationLength);
        currentIdentity.LastWriteTimeUtc.Should().Be(oldIdentity.DestinationLastWriteTimeUtc);
        currentIdentity.CreationTimeUtc.Should().NotBe(oldIdentity.DestinationCreationTimeUtc);

        var result = await journal.UndoSessionAsync(sessionId);

        result.SucceededCount.Should().Be(0);
        result.Entries.Should().ContainSingle().Which.Reason.Should().Contain("changed");
        (await File.ReadAllBytesAsync(destination)).Should().Equal(replacement);
        File.Exists(original).Should().Be(action == RenameAction.Copy);
        var persisted = await ReadEntryAsync(journalPath);
        persisted.GetProperty("state").GetInt32().Should().Be((int)UndoEntryState.Committed);
        (await journal.CanUndoAsync()).Should().BeTrue();
    }

    private static async Task<JsonElement> ReadEntryAsync(string journalPath)
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(journalPath));
        return document.RootElement.EnumerateArray().Single().Clone();
    }
}
