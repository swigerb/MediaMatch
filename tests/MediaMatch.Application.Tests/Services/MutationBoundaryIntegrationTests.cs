using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Tests.Services;

public sealed class MutationBoundaryIntegrationTests
{
    [Fact]
    public async Task ApplyAndUndo_ConcurrentRequests_DoNotOverlapFileMutations()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_mutation_boundary_");
        var boundary = new MutationBoundary();
        var innerFileSystem = new PhysicalFileSystem();
        var applySource = Path.Combine(root.FullName, "apply-source.mkv");
        var applyDestination = Path.Combine(root.FullName, "apply-destination.mkv");
        var undoSource = Path.Combine(root.FullName, "undo-source.mkv");
        var undoDestination = Path.Combine(root.FullName, "undo-destination.mkv");
        await File.WriteAllTextAsync(applySource, "apply");
        await File.WriteAllTextAsync(undoDestination, "undo");

        var applyEntered = NewSignal();
        var releaseApply = NewSignal();
        var fileSystem = new BlockingMoveFileSystem(
            innerFileSystem,
            applySource,
            applyDestination,
            applyEntered,
            releaseApply);
        var journalPath = Path.Combine(root.FullName, "undo.json");
        var undo = new UndoService(
            fileSystem,
            journalPath: journalPath,
            mutationBoundary: boundary);
        var undoSessionId = Guid.NewGuid();
        await undo.RecordAsync(
            [
                new UndoEntry(
                    undoSource,
                    undoDestination,
                    DateTimeOffset.UtcNow,
                    MediaType.Movie)
            ],
            undoSessionId);
        var organization = new FileOrganizationService(
            new FailingRenamePreviewService(),
            fileSystem,
            NullLogger<FileOrganizationService>.Instance,
            undo,
            mutationBoundary: boundary);
        var plan = new FileOrganizationPlan(
            Guid.NewGuid(),
            root.FullName,
            RenameAction.Move,
            [
                new FileOrganizationResult(
                    applySource,
                    applyDestination,
                    1,
                    MediaType.Movie,
                    [],
                    true)
            ]);

        try
        {
            var applyTask = Task.Run(() => organization.ApplyAsync(plan));
            await applyEntered.Task.WaitAsync(TimeSpan.FromSeconds(60));

            var undoTask = undo.UndoSessionAsync(undoSessionId);
            await Task.Delay(50);
            undoTask.IsCompleted.Should().BeFalse();
            File.Exists(undoSource).Should().BeFalse(
                "the undo mutation must wait for the active apply mutation");

            releaseApply.TrySetResult();
            (await applyTask).Should().OnlyContain(result => result.Success);
            var undoResult = await undoTask.WaitAsync(TimeSpan.FromSeconds(60));

            undoResult.SucceededCount.Should().Be(1);
            File.Exists(applySource).Should().BeFalse();
            File.Exists(applyDestination).Should().BeTrue();
            File.Exists(undoSource).Should().BeTrue();
            File.Exists(undoDestination).Should().BeFalse();
        }
        finally
        {
            releaseApply.TrySetResult();
            undo.Dispose();
            boundary.Dispose();
            root.Delete(recursive: true);
        }
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class BlockingMoveFileSystem(
        IFileSystem inner,
        string blockedSource,
        string blockedDestination,
        TaskCompletionSource entered,
        TaskCompletionSource release) : IFileSystem
    {
        public bool FileExists(string path) => inner.FileExists(path);

        public FileArtifactIdentity? GetFileArtifactIdentity(string path) =>
            inner.GetFileArtifactIdentity(path);

        public void MoveFile(string source, string destination)
        {
            if (string.Equals(source, blockedSource, StringComparison.Ordinal) &&
                string.Equals(destination, blockedDestination, StringComparison.Ordinal))
            {
                entered.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            }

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

    private sealed class FailingRenamePreviewService : IRenamePreviewService
    {
        public Task<IReadOnlyList<FileOrganizationResult>> PreviewAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("ApplyAsync must not invoke preview.");

        public Task<FileOrganizationPlan> PreviewPlanAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            string outputRoot,
            RenameAction action = RenameAction.Test,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("ApplyAsync must not invoke preview.");
    }
}
