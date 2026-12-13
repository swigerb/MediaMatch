using System.Collections.Concurrent;
using System.Security.Cryptography;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HomeViewModelProductionTests
{
    [Fact]
    public async Task UndoLastCommand_Confirm_RevertsOnlyLatestSession()
    {
        var olderSession = Guid.NewGuid();
        var latestSession = Guid.NewGuid();
        var older = new UndoEntry(
            @"C:\source-a.mkv",
            @"C:\output\a.mkv",
            DateTimeOffset.UtcNow.AddMinutes(-2),
            MediaType.Movie,
            SessionId: olderSession);
        var latest = new UndoEntry(
            @"C:\source-b.mkv",
            @"C:\output\b.mkv",
            DateTimeOffset.UtcNow,
            MediaType.Movie,
            SessionId: latestSession);
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.GetJournalAsync()).ReturnsAsync([older, latest]);
        undo.Setup(service => service.UndoSessionAsync(latestSession, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult(
            [
                new UndoEntryResult(
                    latest.EntryId,
                    latest.OriginalPath,
                    latest.NewPath,
                    true,
                    "Copy destination removed.")
            ]));
        HistorySessionViewModel? confirmed = null;
        var vm = new HomeViewModel(
            null,
            undo.Object,
            null,
            NullLogger<HomeViewModel>.Instance,
            confirmUndoSession: session =>
            {
                confirmed = session;
                return Task.FromResult(true);
            });

        await vm.UndoLastCommand.ExecuteAsync(null);

        confirmed.Should().NotBeNull();
        confirmed!.SessionId.Should().Be(latestSession);
        undo.Verify(
            service => service.UndoSessionAsync(latestSession, It.IsAny<CancellationToken>()),
            Times.Once);
        undo.Verify(
            service => service.UndoSessionAsync(olderSession, It.IsAny<CancellationToken>()),
            Times.Never);
        undo.Verify(
            service => service.UndoAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
        vm.LastUndoResults.Should().ContainSingle().Which.Should().Contain("Reverted");
        vm.StatusMessage.Should().Be("Reverted 1 operation(s).");
    }

    [Fact]
    public async Task UndoLastCommand_Cancel_DoesNotMutateJournal()
    {
        var sessionId = Guid.NewGuid();
        var entry = new UndoEntry(
            @"C:\source.mkv",
            @"C:\output\copy.mkv",
            DateTimeOffset.UtcNow,
            MediaType.Movie,
            SessionId: sessionId,
            Action: RenameAction.Copy);
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.GetJournalAsync()).ReturnsAsync([entry]);
        var vm = new HomeViewModel(
            null,
            undo.Object,
            null,
            NullLogger<HomeViewModel>.Instance,
            confirmUndoSession: _ => Task.FromResult(false));

        await vm.UndoLastCommand.ExecuteAsync(null);

        undo.Verify(
            service => service.UndoSessionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task UndoLastCommand_Copy_RevertsLatestDestinationAndPreservesSources()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_undo_").FullName;
        try
        {
            var sourceA = Path.Combine(root, "source-a.mkv");
            var sourceB = Path.Combine(root, "source-b.mkv");
            var destinationA = Path.Combine(root, "destination-a.mkv");
            var destinationB = Path.Combine(root, "destination-b.mkv");
            await File.WriteAllTextAsync(sourceA, "source-a");
            await File.WriteAllTextAsync(sourceB, "source-b");
            await File.WriteAllTextAsync(destinationA, "source-a");
            await File.WriteAllTextAsync(destinationB, "source-b");
            var sourceHash = Convert.ToHexString(
                SHA256.HashData(await File.ReadAllBytesAsync(sourceB)));
            var sessionA = Guid.NewGuid();
            var sessionB = Guid.NewGuid();
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: Path.Combine(root, "undo.json"));
            await undo.RecordAsync(
                [new UndoEntry(
                    sourceA,
                    destinationA,
                    DateTimeOffset.UtcNow.AddMinutes(-2),
                    MediaType.Movie,
                    Action: RenameAction.Copy)],
                sessionA);
            await undo.RecordAsync(
                [new UndoEntry(
                    sourceB,
                    destinationB,
                    DateTimeOffset.UtcNow,
                    MediaType.Movie,
                    Action: RenameAction.Copy)],
                sessionB);
            var vm = new HomeViewModel(
                null,
                undo,
                null,
                NullLogger<HomeViewModel>.Instance,
                confirmUndoSession: session =>
                {
                    session.SessionId.Should().Be(sessionB);
                    return Task.FromResult(true);
                });

            await vm.UndoLastCommand.ExecuteAsync(null);

            File.Exists(destinationA).Should().BeTrue();
            File.Exists(destinationB).Should().BeFalse();
            File.Exists(sourceA).Should().BeTrue();
            File.Exists(sourceB).Should().BeTrue();
            Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(sourceB)))
                .Should().Be(sourceHash);
            (await undo.GetJournalAsync()).Should()
                .ContainSingle(entry => entry.SessionId == sessionA);
            vm.StatusMessage.Should().Be("Reverted 1 operation(s).");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenameCommand_SelectedRows_UsesExactPreviewDestinationsWithoutRematching()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_apply_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var sources = await CreateSourcesAsync(root, 3);
            var destinations = Enumerable.Range(1, 3)
                .Select(index => Path.Combine(output, $"Series.S01E0{index}.mkv"))
                .ToArray();
            var plan = CreatePlan(output, RenameAction.Copy, sources, destinations);
            var (vm, preview) = CreateViewModel(output, plan);

            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles[0].IsSelected = true;
            vm.MatchedFiles[2].IsSelected = true;

            await vm.RenameCommand.ExecuteAsync(null);

            preview.Verify(
                service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Copy,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            File.Exists(destinations[0]).Should().BeTrue();
            File.Exists(destinations[1]).Should().BeFalse();
            File.Exists(destinations[2]).Should().BeTrue();
            (await File.ReadAllTextAsync(destinations[0])).Should().Be("payload-1");
            (await File.ReadAllTextAsync(destinations[2])).Should().Be("payload-3");
            (await Task.WhenAll(sources.Select(path => File.ReadAllTextAsync(path))))
                .Should().Equal("payload-1", "payload-2", "payload-3");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenameCommand_TestAction_KeepsThreeDistinctPreviewNamesWithoutChangingFiles()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_test_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var sources = await CreateSourcesAsync(root, 3);
            var destinations = Enumerable.Range(1, 3)
                .Select(index => Path.Combine(output, $"Series.S01E0{index}.mkv"))
                .ToArray();
            var plan = CreatePlan(output, RenameAction.Test, sources, destinations);
            var (vm, preview) = CreateViewModel(output, plan);

            vm.SelectedRenameActionIndex = 6;
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            foreach (var matched in vm.MatchedFiles)
                matched.IsSelected = true;

            await vm.RenameCommand.ExecuteAsync(null);

            vm.MatchedFiles.Select(file => file.NewFileName)
                .Should().OnlyHaveUniqueItems();
            destinations.Should().OnlyContain(path => !File.Exists(path));
            sources.Should().OnlyContain(path => File.Exists(path));
            preview.Verify(
                service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Test,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            vm.StatusMessage.Should().Contain("no files changed");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenameCommand_LateProgress_PreservesTerminalStatus(bool fails)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_progress_").FullName;
        try
        {
            var sources = await CreateSourcesAsync(root, 1);
            var destination = Path.Combine(root, "output", "preview.mkv");
            var plan = CreatePlan(Path.GetDirectoryName(destination)!, RenameAction.Test, sources, [destination]);
            IProgress<BatchProgress>? capturedProgress = null;
            var batch = new Mock<IBatchOperationService>();
            batch.Setup(service => service.ExecuteAsync(
                    It.IsAny<FileOrganizationPlan>(),
                    It.IsAny<IProgress<BatchProgress>>(),
                    It.IsAny<CancellationToken>()))
                .Callback<FileOrganizationPlan, IProgress<BatchProgress>, CancellationToken>(
                    (_, progress, _) => capturedProgress = progress)
                .Returns(() => fails
                    ? Task.FromException<BatchJob>(new IOException("synthetic batch failure"))
                    : Task.FromResult(new BatchJob
                    {
                        Status = BatchStatus.Completed,
                        CompletedCount = 1,
                        Files = [new BatchFileItem { FilePath = sources[0], NewPath = destination, Status = BatchFileStatus.Success }]
                    }));
            var (vm, _) = CreateViewModel(plan.OutputRoot, plan, batch.Object);
            vm.SelectedRenameActionIndex = 6;
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles[0].IsSelected = true;

            var queued = new QueuedSynchronizationContext();
            var previousContext = SynchronizationContext.Current;
            Task rename;
            try
            {
                SynchronizationContext.SetSynchronizationContext(queued);
                rename = vm.RenameCommand.ExecuteAsync(null);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
            await rename;
            var terminalStatus = vm.StatusMessage;
            terminalStatus.Should().Contain(fails ? "synthetic batch failure" : "no files changed");

            capturedProgress.Should().NotBeNull();
            capturedProgress!.Report(new BatchProgress(1, 0, 0, "late-progress.mkv"));
            queued.Drain();

            vm.StatusMessage.Should().Be(terminalStatus);
            vm.BatchProgress.IsRunning.Should().BeFalse();
            vm.BatchProgress.CompletedFiles.Should().Be(fails ? 0 : 1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static (HomeViewModel ViewModel, Mock<IRenamePreviewService> Preview) CreateViewModel(
        string outputRoot,
        FileOrganizationPlan plan,
        IBatchOperationService? batchService = null)
    {
        var preview = new Mock<IRenamePreviewService>();
        preview
            .Setup(service => service.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                outputRoot,
                plan.Action,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(plan);
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
        {
            OutputFolders = new OutputFolderSettings
            {
                MoviesRoot = outputRoot,
                SeriesRoot = outputRoot
            }
        });
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.CanUndoAsync()).ReturnsAsync(false);
        undo.Setup(service => service.RecordAsync(
                It.IsAny<IReadOnlyList<UndoEntry>>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var organization = new FileOrganizationService(
            preview.Object,
            new PhysicalFileSystem());
        var batch = batchService ?? new BatchOperationService(organization);
        var vm = new HomeViewModel(
            batch,
            undo.Object,
            null,
            NullLogger<HomeViewModel>.Instance,
            settings.Object,
            preview.Object);

        return (vm, preview);
    }

    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _callbacks = new();

        public override void Post(SendOrPostCallback callback, object? state) =>
            _callbacks.Enqueue((callback, state));

        public void Drain()
        {
            while (_callbacks.TryDequeue(out var work))
                work.Callback(work.State);
        }
    }

    private static async Task<IReadOnlyList<string>> CreateSourcesAsync(string root, int count)
    {
        var paths = new List<string>(count);
        for (var index = 1; index <= count; index++)
        {
            var path = Path.Combine(root, $"source-{index}.mkv");
            await File.WriteAllTextAsync(path, $"payload-{index}");
            paths.Add(path);
        }
        return paths;
    }

    private static FileOrganizationPlan CreatePlan(
        string outputRoot,
        RenameAction action,
        IReadOnlyList<string> sources,
        IReadOnlyList<string> destinations) =>
        new(
            Guid.NewGuid(),
            outputRoot,
            action,
            sources.Select((path, index) => new FileOrganizationResult(
                path,
                destinations[index],
                1,
                MediaType.TvSeries,
                [],
                true,
                new MatchIdentity(
                    MediaType.TvSeries,
                    "Series",
                    null,
                    1,
                    index + 1,
                    $"Episode {index + 1}",
                    "fixture",
                    $"episode-{index + 1}"))).ToList());
}
