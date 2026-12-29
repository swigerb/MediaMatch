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

public sealed class V5UndoReviewStateRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UndoLastCommand_StopsRunningAfterFocusTargetsHaveSettled(bool confirm)
    {
        using var fixture = await UndoFixture.CreateAsync(1);
        var vm = fixture.ViewModel;
        await vm.MatchCommand.ExecuteAsync(null);
        await vm.RenameCommand.ExecuteAsync(null);
        var entry = fixture.RecordedEntries.Single();
        fixture.Undo.Setup(service => service.GetJournalAsync()).ReturnsAsync(fixture.RecordedEntries);
        fixture.Undo.Setup(service => service.UndoSessionAsync(entry.SessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult(
                [new UndoEntryResult(entry.EntryId, entry.OriginalPath, entry.NewPath, true, "Restored.")]));

        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.ConfirmUndoSessionOverride = _ => confirmation.Task;
        var completion = new TaskCompletionSource<(bool HasStrip, bool CanUndo, bool CanMatch)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        vm.UndoLastCommand.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.UndoLastCommand.IsRunning) && !vm.UndoLastCommand.IsRunning)
                completion.TrySetResult((vm.HasCompletedBatch, vm.CanUndoLast, vm.CanMatchFiles));
        };

        vm.UndoLastCommand.Execute(null);
        completion.Task.IsCompleted.Should().BeFalse();
        confirmation.SetResult(confirm);

        var targets = await completion.Task.WaitAsync(TimeSpan.FromSeconds(60));
        targets.HasStrip.Should().Be(!confirm);
        targets.CanUndo.Should().Be(!confirm);
        targets.CanMatch.Should().BeTrue();
        fixture.Undo.Verify(service => service.UndoSessionAsync(entry.SessionId, It.IsAny<CancellationToken>()),
            confirm ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task SuccessfulUndo_ResetsRestoredReviewRowsAndKeepsApplyDisabled()
    {
        using var fixture = await UndoFixture.CreateAsync(2);

        await fixture.ViewModel.MatchCommand.ExecuteAsync(null);
        await fixture.ViewModel.RenameCommand.ExecuteAsync(null);
        fixture.ViewModel.PairedReviewRows.Should()
            .OnlyContain(row =>
                row.IsCompleted &&
                row.ReviewStatusLabel == "Copied");
        fixture.ViewModel.CompletedBatchId.Should().NotBeNull();
        var sessionId = fixture.ViewModel.CompletedBatchId!.Value;
        fixture.Undo.Setup(service => service.GetJournalAsync())
            .ReturnsAsync(fixture.RecordedEntries);
        fixture.Undo.Setup(service => service.UndoSessionAsync(
                sessionId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult(
                fixture.RecordedEntries.Select(entry => new UndoEntryResult(
                    entry.EntryId,
                    entry.OriginalPath,
                    entry.NewPath,
                    true,
                    "Restored original.")).ToList()));
        fixture.ViewModel.ConfirmUndoSessionOverride = _ => Task.FromResult(true);

        await fixture.ViewModel.UndoLastCommand.ExecuteAsync(null);

        fixture.ViewModel.PairedReviewRows.Should().HaveCount(2);
        fixture.ViewModel.PairedReviewRows.Should().OnlyContain(row =>
            !row.IsReviewMatched &&
            !row.IsReviewSelected &&
            row.ReviewStatusLabel == "Pending");
        fixture.ViewModel.HasSelectableReviewedFiles.Should().BeFalse();
        fixture.ViewModel.CanApplyRenames.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoryRevert_OnReturnHome_ClearsRevertedRowsAndOffersOnlyRemainingUndo(bool checkedSubset)
    {
        using var fixture = await UndoFixture.CreateAsync(2);
        var vm = fixture.ViewModel;
        await vm.MatchCommand.ExecuteAsync(null);
        await vm.RenameCommand.ExecuteAsync(null);
        var reverted = fixture.RecordedEntries.Take(checkedSubset ? 1 : 2).ToList();
        var remaining = fixture.RecordedEntries.Except(reverted).ToList();
        fixture.Undo.Setup(service => service.GetJournalAsync(true)).ReturnsAsync(fixture.RecordedEntries
            .Select(entry => reverted.Contains(entry) ? entry with { State = UndoEntryState.Undone } : entry)
            .ToList());
        fixture.Undo.Setup(service => service.GetJournalAsync(false)).ReturnsAsync(remaining);
        vm.CanUndoLast.Should().BeTrue();

        await vm.ReconcileCompletedBatchAsync();
        await vm.ReconcileCompletedBatchAsync();

        foreach (var entry in reverted)
        {
            var row = vm.MatchedFiles.Single(file => file.FilePath == entry.OriginalPath);
            row.IsCompleted.Should().BeFalse();
            row.AppliedPath.Should().BeEmpty();
            row.CurrentPath.Should().Be(entry.OriginalPath);
            row.ReviewStatusLabel.Should().Be("Pending");
        }
        vm.MatchedFiles.Where(file => file.IsCompleted).Select(file => file.AppliedPath)
            .Should().Equal(remaining.Select(entry => entry.NewPath));
        vm.HasCompletedBatch.Should().Be(checkedSubset);
        vm.CompletedBatchSummary.Should().Be(checkedSubset ? "Copied: 1 file" : string.Empty);
        vm.CanUndoLast.Should().Be(checkedSubset);
        vm.StatusMessage.Should().Be(checkedSubset ? "Reverted 1 file." : "Reverted 2 files.");
        if (!checkedSubset)
            return;

        HistorySessionViewModel? offered = null;
        vm.ConfirmUndoSessionOverride = session =>
        {
            offered = session;
            return Task.FromResult(false);
        };
        await vm.UndoLastCommand.ExecuteAsync(null);
        offered!.Entries.Should().Equal(remaining);
    }

    private sealed class UndoFixture : IDisposable
    {
        private UndoFixture(
            string root,
            HomeViewModel viewModel,
            Mock<IUndoService> undo)
        {
            Root = root;
            ViewModel = viewModel;
            Undo = undo;
        }

        public string Root { get; }
        public HomeViewModel ViewModel { get; }
        public Mock<IUndoService> Undo { get; }
        public List<UndoEntry> RecordedEntries { get; } = [];

        public static async Task<UndoFixture> CreateAsync(int fileCount)
        {
            var root = Directory.CreateTempSubdirectory(
                "MediaMatch_v5_undo_review_").FullName;
            try
            {
                var sourcePaths = Enumerable.Range(0, fileCount)
                    .Select(index => Path.Combine(root, $"source-{index}.mkv"))
                    .ToArray();
                foreach (var path in sourcePaths)
                    await File.WriteAllTextAsync(path, "source");
                var preview = new Mock<IRenamePreviewService>();
                preview.Setup(service => service.PreviewPlanAsync(
                        It.IsAny<IReadOnlyList<string>>(),
                        It.IsAny<string>(),
                        root,
                        RenameAction.Copy,
                        It.IsAny<CancellationToken>()))
                    .ReturnsAsync((
                        IReadOnlyList<string> paths,
                        string _,
                        string outputRoot,
                        RenameAction action,
                        CancellationToken _) =>
                        CreatePlan(paths, outputRoot, action));
                var batch = new Mock<IBatchOperationService>();
                batch.Setup(service => service.ExecuteAsync(
                        It.IsAny<FileOrganizationPlan>(),
                        It.IsAny<IProgress<BatchProgress>>(),
                        It.IsAny<CancellationToken>()))
                    .ReturnsAsync((
                        FileOrganizationPlan plan,
                        IProgress<BatchProgress> _,
                        CancellationToken _) =>
                        new BatchJob
                        {
                            Status = BatchStatus.Completed,
                            CompletedCount = plan.Items.Count,
                            Files = plan.Items.Select(item => new BatchFileItem
                            {
                                FilePath = item.OriginalPath,
                                NewPath = item.NewPath,
                                Status = BatchFileStatus.Success
                            }).ToList()
                        });
                var undo = new Mock<IUndoService>();
                var settings = new Mock<ISettingsRepository>();
                settings.Setup(repository => repository.LoadAsync())
                    .ReturnsAsync(new AppSettings
                    {
                        OutputFolders = new OutputFolderSettings
                        {
                            MoviesRoot = root,
                            SeriesRoot = root
                        }
                    });
                var viewModel = new HomeViewModel(
                    batch.Object,
                    undo.Object,
                    null,
                    NullLogger<HomeViewModel>.Instance,
                    settings.Object,
                    preview.Object);
                viewModel.SelectedRenameActionIndex = 1;
                viewModel.AddFiles(sourcePaths);
                var fixture = new UndoFixture(root, viewModel, undo);
                undo.Setup(service => service.RecordAsync(
                        It.IsAny<IReadOnlyList<UndoEntry>>(),
                        It.IsAny<Guid>(),
                        It.IsAny<CancellationToken>()))
                    .Callback<IReadOnlyList<UndoEntry>, Guid, CancellationToken>(
                        (entries, sessionId, _) => fixture.RecordedEntries.AddRange(
                            entries.Select(entry => entry with
                            {
                                EntryId = Guid.NewGuid(),
                                SessionId = sessionId
                            })))
                    .Returns(Task.CompletedTask);
                return fixture;
            }
            catch
            {
                Directory.Delete(root, recursive: true);
                throw;
            }
        }

        private static FileOrganizationPlan CreatePlan(
            IReadOnlyList<string> paths,
            string outputRoot,
            RenameAction action) =>
            new(
                Guid.NewGuid(),
                outputRoot,
                action,
                paths.Select((path, index) => new FileOrganizationResult(
                    path,
                    Path.Combine(outputRoot, $"renamed-{index}.mkv"),
                    0.99f,
                    MediaType.Movie,
                    [],
                    true,
                    new MatchIdentity(
                        MediaType.Movie,
                        Path.GetFileNameWithoutExtension(path),
                        2026,
                        null,
                        null,
                        null,
                        "TMDB",
                        (index + 1).ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                        Confidence: 0.99f))).ToList());

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
