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

public sealed class HomeViewModelD26RegressionTests
{
    [Fact]
    public async Task ExplicitSourceSelection_AfterApply_CanMatchAndGuidanceAgree()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_d26_apply_").FullName;
        try
        {
            var (viewModel, _, _) = await CreateAppliedViewModelAsync(root);

            viewModel.CanMatchFiles.Should().BeTrue();
            viewModel.WorkflowGuidance.Should().Contain("Choose Match");
            viewModel.WorkflowGuidance.Should().NotContain("Select at least one");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExplicitSourceSelection_AfterUndo_CanMatchAndGuidanceAgree()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_d26_undo_").FullName;
        try
        {
            var (viewModel, undo, paths) = await CreateAppliedViewModelAsync(root);
            viewModel.OriginalFiles[0].IsSelected = true;
            viewModel.OriginalFiles[0].IsSelected = false;
            var sessionId = viewModel.CompletedBatchId!.Value;
            var entry = new UndoEntry(
                paths.Source,
                paths.Destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                SessionId: sessionId,
                Action: RenameAction.Move);
            undo.Setup(service => service.GetJournalAsync())
                .ReturnsAsync([entry]);
            undo.Setup(service => service.UndoSessionAsync(
                    sessionId,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UndoSessionResult(
                [
                    new UndoEntryResult(
                        entry.EntryId,
                        entry.OriginalPath,
                        entry.NewPath,
                        true,
                        "Restored original.")
                ]));
            viewModel.ConfirmUndoSessionOverride = _ => Task.FromResult(true);

            await viewModel.UndoLastCommand.ExecuteAsync(null);

            viewModel.CanMatchFiles.Should().BeTrue();
            viewModel.WorkflowGuidance.Should().Contain("Choose Match");
            viewModel.WorkflowGuidance.Should().NotContain("Select at least one");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Guidance_WithNoExplicitSourceSelection_ExplainsDisabledMatch()
    {
        var guidance = HomeWorkflowState.GetGuidance(
            fileCount: 1,
            matchedCount: 0,
            selectedReviewedFileCount: 0,
            isProcessing: false,
            hasApprovedPlan: false,
            isActionAvailable: true,
            canMatchFiles: false);

        guidance.Title.Should().Be("Step 2 of 4: Match");
        guidance.Message.Should().Contain("Select at least one source file")
            .And.Contain("choose Match");
    }

    private static async Task<(
        HomeViewModel ViewModel,
        Mock<IUndoService> Undo,
        (string Source, string Destination) Paths)>
        CreateAppliedViewModelAsync(string root)
    {
        var source = Path.Combine(root, "source.mkv");
        var destination = Path.Combine(root, "destination.mkv");
        await File.WriteAllTextAsync(source, "source");
        var plan = new FileOrganizationPlan(
            Guid.NewGuid(),
            root,
            RenameAction.Move,
            [
                new FileOrganizationResult(
                    source,
                    destination,
                    0.99f,
                    MediaType.Movie,
                    [],
                    true,
                    new MatchIdentity(
                        MediaType.Movie,
                        "Destination",
                        2026,
                        null,
                        null,
                        null,
                        "TMDB",
                        "1",
                        Confidence: 0.99f))
            ]);
        var preview = new Mock<IRenamePreviewService>();
        preview.Setup(service => service.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                root,
                RenameAction.Move,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(plan);
        var batch = new Mock<IBatchOperationService>();
        batch.Setup(service => service.ExecuteAsync(
                It.IsAny<FileOrganizationPlan>(),
                It.IsAny<IProgress<BatchProgress>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BatchJob
            {
                Status = BatchStatus.Completed,
                CompletedCount = 1,
                Files =
                [
                    new BatchFileItem
                    {
                        FilePath = source,
                        NewPath = destination,
                        Status = BatchFileStatus.Success
                    }
                ]
            });
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.RecordAsync(
                It.IsAny<IReadOnlyList<UndoEntry>>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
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
        viewModel.AddFiles([source]);
        viewModel.SetOriginalFilesSelected(true);

        await viewModel.MatchCommand.ExecuteAsync(null);
        await viewModel.RenameCommand.ExecuteAsync(null);

        return (viewModel, undo, (source, destination));
    }
}
