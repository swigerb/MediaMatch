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
    public async Task ExplicitSourceSelection_AfterCopyApply_MatchesOnlyVisibleSelection()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_d26_copy_").FullName;
        try
        {
            var state = await CreateAppliedViewModelAsync(root, RenameAction.Copy);

            state.ViewModel.CanMatchFiles.Should().BeTrue();
            state.ViewModel.WorkflowStepTitle.Should().Be("Completed");
            state.ViewModel.WorkflowGuidance.Should().Contain("Choose Match")
                .And.NotContain("Select at least one");

            await state.ViewModel.MatchCommand.ExecuteAsync(null);

            state.PreviewScopes.Should().HaveCount(2);
            state.PreviewScopes[1].Should().Equal(state.SelectedPaths);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExplicitSourceSelection_AfterMoveApply_DisablesMatchWithoutWidening()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_d26_move_").FullName;
        try
        {
            var state = await CreateAppliedViewModelAsync(root, RenameAction.Move);

            state.ViewModel.CanMatchFiles.Should().BeFalse();
            state.ViewModel.MatchCommand.CanExecute(null).Should().BeFalse();
            state.ViewModel.WorkflowStepTitle.Should().Be("Select source files");
            state.ViewModel.WorkflowGuidance.Should()
                .Contain("Select at least one source file")
                .And.Contain("choose Match");
            state.PreviewScopes.Should().ContainSingle()
                .Which.Should().Equal(state.SelectedPaths);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExplicitSourceSelection_AfterHomeUndo_MatchesOnlyVisibleSelection()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_d26_home_undo_").FullName;
        try
        {
            var state = await CreateAppliedViewModelAsync(root, RenameAction.Copy);
            var sessionId = state.ViewModel.CompletedBatchId!.Value;
            var entries = state.UndoEntries();
            state.Undo.Setup(service => service.GetJournalAsync())
                .ReturnsAsync(entries);
            state.Undo.Setup(service => service.UndoSessionAsync(
                    sessionId,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UndoSessionResult(
                    entries.Select(entry => new UndoEntryResult(
                            entry.EntryId,
                            entry.OriginalPath,
                            entry.NewPath,
                            true,
                            "Restored original."))
                        .ToList()));
            state.ViewModel.ConfirmUndoSessionOverride = _ => Task.FromResult(true);

            await state.ViewModel.UndoLastCommand.ExecuteAsync(null);

            state.ViewModel.CanMatchFiles.Should().BeTrue();
            state.ViewModel.WorkflowGuidance.Should().Contain("Choose Match")
                .And.NotContain("Select at least one");
            await state.ViewModel.MatchCommand.ExecuteAsync(null);
            state.PreviewScopes.Should().HaveCount(2);
            state.PreviewScopes[1].Should().Equal(state.SelectedPaths);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExplicitSourceSelection_AfterHistoryStaleUndo_DoesNotWidenHomeScope()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_d26_history_undo_").FullName;
        try
        {
            var state = await CreateAppliedViewModelAsync(root, RenameAction.Copy);
            var sessionId = state.ViewModel.CompletedBatchId!.Value;
            var entries = state.UndoEntries();
            state.Undo.Setup(service => service.GetJournalAsync(includeUndone: true))
                .ReturnsAsync(entries);
            state.Undo.Setup(service => service.UndoSessionAsync(
                    sessionId,
                    It.IsAny<IReadOnlyCollection<Guid>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UndoSessionResult(
                    entries.Select(entry => new UndoEntryResult(
                            entry.EntryId,
                            entry.OriginalPath,
                            entry.NewPath,
                            false,
                            "Destination changed after copy."))
                        .ToList()));
            var history = new HistoryViewModel(
                state.Undo.Object,
                confirmRevertSession: (_, _) => Task.FromResult(true));
            await history.LoadHistoryCommand.ExecuteAsync(null);
            history.SelectedSession = history.Sessions.Single();

            await history.RevertSelectedCommand.ExecuteAsync(null);

            history.LastUndoSummary.Should().Be("Reverted 0 files; 2 not undone.");
            state.ViewModel.CanMatchFiles.Should().BeTrue();
            state.ViewModel.WorkflowGuidance.Should().Contain("Choose Match")
                .And.NotContain("Select at least one");
            await state.ViewModel.MatchCommand.ExecuteAsync(null);
            state.PreviewScopes.Should().HaveCount(2);
            state.PreviewScopes[1].Should().Equal(state.SelectedPaths);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ViewModelGuidance_WithNoSelectedSourceFiles_ExplainsDisabledMatch()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_d26_guidance_").FullName;
        try
        {
            var file = Path.Combine(root, "source.mkv");
            File.WriteAllText(file, string.Empty);
            var viewModel = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance);
            viewModel.AddFiles([file]);
            viewModel.SetOriginalFilesSelected(false);

            viewModel.CanMatchFiles.Should().BeFalse();
            viewModel.WorkflowStepTitle.Should().Be("Select source files");
            viewModel.WorkflowGuidance.Should()
                .Contain("Select at least one source file")
                .And.Contain("choose Match")
                .And.Contain("generate a new preview");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<AppliedState> CreateAppliedViewModelAsync(
        string root,
        RenameAction action)
    {
        var sourcePaths = Enumerable.Range(0, 3)
            .Select(index => Path.Combine(root, $"{(char)('a' + index)}.mkv"))
            .ToArray();
        foreach (var path in sourcePaths)
            await File.WriteAllTextAsync(path, "source");
        var selectedPaths = sourcePaths[..2];
        var previewScopes = new List<string[]>();
        var preview = new Mock<IRenamePreviewService>();
        preview.Setup(service => service.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                root,
                action,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                IReadOnlyList<string> paths,
                string _,
                string outputRoot,
                RenameAction selectedAction,
                CancellationToken _) =>
            {
                previewScopes.Add(paths.ToArray());
                return CreatePlan(paths, outputRoot, selectedAction);
            });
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
        var recordedEntries = new List<UndoEntry>();
        undo.Setup(service => service.RecordAsync(
                It.IsAny<IReadOnlyList<UndoEntry>>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<UndoEntry>, Guid, CancellationToken>(
                (entries, sessionId, _) => recordedEntries.AddRange(
                    entries.Select(entry => entry with
                    {
                        EntryId = Guid.NewGuid(),
                        SessionId = sessionId
                    })))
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
        viewModel.SelectedRenameActionIndex = action == RenameAction.Copy ? 1 : 0;
        viewModel.AddFiles(sourcePaths);
        viewModel.SetOriginalFilesSelected(false);
        viewModel.OriginalFiles[0].IsSelected = true;
        viewModel.OriginalFiles[1].IsSelected = true;

        await viewModel.MatchCommand.ExecuteAsync(null);
        await viewModel.RenameCommand.ExecuteAsync(null);

        previewScopes.Should().ContainSingle()
            .Which.Should().Equal(selectedPaths);
        return new AppliedState(
            viewModel,
            undo,
            previewScopes,
            selectedPaths,
            () => recordedEntries);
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
                    Path.Combine(outputRoot, $"{Path.GetFileNameWithoutExtension(path)}-{index}.mkv"),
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
                        (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        Confidence: 0.99f)))
                .ToList());

    private sealed record AppliedState(
        HomeViewModel ViewModel,
        Mock<IUndoService> Undo,
        List<string[]> PreviewScopes,
        string[] SelectedPaths,
        Func<List<UndoEntry>> UndoEntries);
}
