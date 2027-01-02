using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HomeViewModelProductionTests
{
    [Fact]
    public void RenameActionSelection_ExposesOnlySupportedModesAndRejectsTestAsATransfer()
    {
        var vm = new HomeViewModel();

        vm.RenameActionOptions.Should().Equal(["Move", "Copy", "Hardlink", "Symlink"]);
        vm.SelectRenameActionCommand.Execute("Copy");
        vm.IsCopyRenameAction.Should().BeTrue();
        vm.SelectedRenameActionLabel.Should().Be("Copy");
        vm.IsSelectedRenameActionAvailable.Should().BeTrue();

        vm.SelectRenameActionCommand.Execute("Hardlink");
        vm.IsHardlinkRenameAction.Should().BeTrue();
        vm.SelectedRenameActionLabel.Should().Be("Hardlink");
        vm.IsSelectedRenameActionAvailable.Should().BeTrue();

        vm.SelectRenameActionCommand.Execute("Symlink");
        vm.IsSymlinkRenameAction.Should().BeTrue();
        vm.SelectedRenameActionLabel.Should().Be("Symlink");

        vm.SelectRenameActionCommand.Execute("Test");
        vm.SelectedRenameActionLabel.Should().Be(
            "Symlink",
            "Test Plan is a command, not a transfer mode");
    }

    [Fact]
    public void RenameActionSelection_NamesTheChoiceOnTheDropDownAndInTheApplyTooltip()
    {
        var vm = new HomeViewModel();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        vm.FileActionButtonText.Should().Be("File action: Move");
        vm.SelectedRenameActionGlyph.Should().Be("\uE8DE");
        vm.ApplyButtonToolTip.Should().Be($"Apply will use the file action: Move. {vm.WorkflowGuidance}");

        vm.SelectRenameActionCommand.Execute("Symlink");

        vm.FileActionButtonText.Should().Be("File action: Symlink");
        vm.SelectedRenameActionGlyph.Should().Be("\uE8A7");
        vm.SelectedRenameActionAutomationName.Should()
            .Be("File action: Symlink. Opens a list to choose Move, Copy, Hardlink or Symlink.");
        vm.SelectedRenameActionDescription.Should().Be(vm.SymlinkActionHint);
        vm.SelectedRenameActionToolTip.Should().Be(
            $"File action: Symlink. {vm.SymlinkActionHint} Select to choose Move, Copy, Hardlink or Symlink (Alt+Down).");
        vm.ApplyButtonToolTip.Should().Be($"Apply will use the file action: Symlink. {vm.WorkflowGuidance}");
        changed.Should().Contain([
            nameof(HomeViewModel.FileActionButtonText),
            nameof(HomeViewModel.SelectedRenameActionAutomationName),
            nameof(HomeViewModel.SelectedRenameActionToolTip),
            nameof(HomeViewModel.SelectedRenameActionGlyph),
            nameof(HomeViewModel.ApplyButtonToolTip)
        ]);

        vm.MoveActionHint.Should().Contain("undo it from History");
        vm.CopyActionHint.Should().Contain("Keeps the original").And.Contain("extra disk space");
        vm.HardlinkActionHint.Should().Contain("no extra disk space").And.Contain("same NTFS drive");
        vm.SymlinkActionHint.Should().Contain("original must stay")
            .And.Contain("Developer Mode or administrator rights");
    }

    [Fact]
    public async Task EpisodeHandoff_PreviewsOnlyCompatibleFilesAndUsesSelectedSeriesIdentity()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_episode_handoff_").FullName;
        try
        {
            var severance = await CreateFileAsync(
                root,
                "Severance.S01E01.mkv");
            var wrongEpisode = await CreateFileAsync(
                root,
                "Severance.S09E09.mkv");
            var unrelated = await CreateFileAsync(
                root,
                "The.Office.S01E01.mkv");
            var alternate = await CreateFileAsync(
                root,
                "Severance.UK.S01E01.mkv");
            var preview = new Mock<IRenamePreviewService>();
            var optionPreview = preview.As<IOptionsRenamePreviewService>();
            var calls = new List<(string[] Paths, MatchingOptions Options)>();
            optionPreview
                .Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    root,
                    RenameAction.Move,
                    It.IsAny<MatchingOptions>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((
                    IReadOnlyList<string> paths,
                    string _,
                    string outputRoot,
                    RenameAction action,
                    MatchingOptions options,
                    CancellationToken _) =>
                {
                    calls.Add((paths.ToArray(), options));
                    return new FileOrganizationPlan(
                        Guid.NewGuid(),
                        outputRoot,
                        action,
                        paths.Select(path => new FileOrganizationResult(
                            path,
                            Path.Combine(
                                outputRoot,
                                $"{options.Selection!.Title}.S01E01.previewed" +
                                Path.GetExtension(path)),
                            1,
                            MediaType.TvSeries,
                            [],
                            true,
                            new MatchIdentity(
                                MediaType.TvSeries,
                                options.Selection.Title!,
                                options.Selection.Year,
                                1,
                                1,
                                "Pilot",
                                options.Selection.ProviderName,
                                options.Selection.ProviderId,
                                Confidence: 1)))
                            .ToList());
                });
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = root,
                    SeriesRoot = root
                }
            });
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            var loaded = new[] { severance, wrongEpisode, unrelated, alternate };
            vm.AddFiles(loaded);
            var selected = Handoff(
                loaded,
                "Severance",
                101,
                [new Episode("Severance", 1, 1, "Good News About Hell")]);

            var firstMatch = await vm.PreviewEpisodesHandoffAsync(selected);

            calls.Should().ContainSingle();
            calls[0].Paths.Should().Equal(severance);
            calls[0].Options.Selection!.ProviderId.Should().Be("101");
            calls[0].Options.EpisodeSeriesContext!.Series.Id.Should().Be(101);
            vm.MatchedFiles.Should().ContainSingle();
            firstMatch.Should().BeSameAs(vm.MatchedFiles[0]);
            vm.MatchedFiles[0].NewFileName.Should().Contain("Severance");
            vm.MatchedFiles[0].IsSelected.Should().BeTrue(
                "a clean high-confidence row requires no extra checkbox click");
            vm.CanApplyRenames.Should().BeTrue();
            vm.StatusMessage.Should().Contain("3 incompatible file(s)");

            var otherSeries = Handoff(
                loaded,
                "Severance UK",
                202,
                [new Episode("Severance UK", 1, 1, "A Different Pilot")]);
            var nextMatch = await vm.PreviewEpisodesHandoffAsync(otherSeries);

            calls.Should().HaveCount(2);
            calls[1].Paths.Should().Equal(alternate);
            calls[1].Options.Selection!.ProviderId.Should().Be("202");
            calls[1].Options.EpisodeSeriesContext!.Series.Name.Should()
                .Be("Severance UK");
            vm.MatchedFiles.Should().ContainSingle();
            nextMatch.Should().BeSameAs(vm.PairedReviewRows.Single(row => row.HasReview).Review);
            vm.MatchedFiles[0].NewFileName.Should().Contain("Severance UK");
            vm.CanApplyRenames.Should().BeTrue();

            var occupied = vm.MatchedFiles[0].PreviewDestination;
            await File.WriteAllTextAsync(occupied, "existing destination");
            var conflict = await vm.PreviewEpisodesHandoffAsync(otherSeries);
            conflict.Should().BeNull("a failed preview must not focus a previously staged match");
            vm.MatchedCount.Should().Be(0);
            vm.MatchedFiles.Single().IsMatched.Should().BeFalse();
            vm.CanApplyRenames.Should().BeFalse();
            (await File.ReadAllTextAsync(occupied)).Should().Be("existing destination");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task EpisodeHandoff_RepeatSendDuringPreview_StagesOneRowAndAllowsALaterSend()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_episode_repeat_").FullName;
        try
        {
            var source = await CreateFileAsync(root, "Severance.S01E01.mkv");
            var (vm, handoff, pending, plan) = CreatePendingEpisodePreview(root, source);
            var notifications = new NotificationService();
            vm.SetNotificationService(notifications);
            var sourceId = vm.OriginalFiles.Single().RowId;

            var first = vm.PreviewEpisodesHandoffAsync(handoff);
            first.IsCompleted.Should().BeFalse();
            var repeated = vm.PreviewEpisodesHandoffAsync(handoff);
            var stillBusy = vm.IsProcessing;
            pending.SetResult(plan);
            var staged = await first;
            var duplicate = await repeated;

            vm.MatchedFiles.Select(row => row.RowId).Should().Equal([sourceId],
                "each source can own only one review row; status: {0}", vm.StatusMessage);
            stillBusy.Should().BeTrue("a rejected Send cannot release the first preview");
            duplicate.Should().BeNull("only the active Send can return a focus target");
            staged.Should().NotBeNull().And.BeSameAs(vm.PairedReviewRows.Single().Review);
            vm.PairedReviewRows.Single().ReviewAutomationName.Should()
                .Contain(Path.GetFileName(source)).And.Contain("Pilot.mkv");
            vm.IsProcessing.Should().BeFalse();
            vm.CanApplyRenames.Should().BeTrue();
            vm.StatusMessage.Should().Contain("Episode preview: 1/1 valid").And.Contain("Review before applying");
            notifications.PublishedMessages.Should().Equal(vm.StatusMessage);

            var retry = await vm.PreviewEpisodesHandoffAsync(handoff);
            retry.Should().NotBeNull().And.NotBeSameAs(staged).And.BeSameAs(vm.MatchedFiles.Single());
            (await File.ReadAllTextAsync(source)).Should().Be(Path.GetFileName(source));
            File.Exists(plan.Items.Single().NewPath).Should().BeFalse("Send is preview only");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EpisodeHandoff_NewWorkflowBeforePreviewResumes_DiscardsQueuedResultOrFailure(bool fails)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_episode_stale_").FullName;
        try
        {
            var source = await CreateFileAsync(root, "Severance.S01E01.mkv");
            var (vm, handoff, pending, plan) = CreatePendingEpisodePreview(root, source);
            var notifications = new NotificationService();
            vm.SetNotificationService(notifications);
            var queue = new QueuedSynchronizationContext();
            var previous = SynchronizationContext.Current;
            Task<FileItemViewModel?> preview;
            try
            {
                SynchronizationContext.SetSynchronizationContext(queue);
                preview = vm.PreviewEpisodesHandoffAsync(handoff);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }

            if (fails)
                pending.SetException(new IOException("Superseded preview failed"));
            else
                pending.SetResult(plan);
            preview.IsCompleted.Should().BeFalse("publication is still queued on the UI context");
            vm.AddFiles([source]); // Filter/List can re-send even the same source.
            var newerStatus = vm.StatusMessage;
            queue.Drain();

            (await preview.WaitAsync(TimeSpan.FromSeconds(60))).Should().BeNull();
            vm.MatchedFiles.Should().BeEmpty();
            vm.PairedReviewRows.Single().HasReview.Should().BeFalse();
            vm.CanApplyRenames.Should().BeFalse();
            vm.IsProcessing.Should().BeFalse();
            vm.StatusMessage.Should().Be(newerStatus);
            notifications.PublishedMessages.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task EpisodeHandoff_EmptyRefreshBeforePreviewCompletes_ReleasesOwnerAndDiscardsLatePlan()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_episode_refresh_").FullName;
        try
        {
            var source = await CreateFileAsync(root, "Severance.S01E01.mkv");
            var (vm, handoff, pending, plan) = CreatePendingEpisodePreview(root, source);
            vm.SelectedFolder = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
            await vm.RefreshCommand.ExecuteAsync(null);
            vm.AddFiles([source]);
            var notifications = new NotificationService();
            vm.SetNotificationService(notifications);

            var preview = vm.PreviewEpisodesHandoffAsync(handoff);
            preview.IsCompleted.Should().BeFalse();
            vm.RefreshCommand.CanExecute(null).Should().BeTrue("F5 is available during a handoff");
            await vm.RefreshCommand.ExecuteAsync(null);
            var busyAfterRefresh = vm.IsProcessing;
            vm.IsScanning.Should().BeFalse();
            vm.OriginalFiles.Should().BeEmpty();
            pending.SetResult(plan);
            var focusTarget = await preview.WaitAsync(TimeSpan.FromSeconds(60));

            vm.CanApplyRenames.Should().BeFalse("an empty source list hides the entire review");
            vm.RenameCommand.CanExecute(null).Should().BeFalse();
            vm.TestPlanCommand.CanExecute(null).Should().BeFalse();
            focusTarget.Should().BeNull();
            vm.MatchedFiles.Should().BeEmpty();
            vm.PairedReviewRows.Should().BeEmpty();
            busyAfterRefresh.Should().BeFalse("a revoked preview cannot keep the replacement input busy");
            vm.ShellIsBusy.Should().BeFalse();
            vm.StatusMessage.Should().Be("No files loaded. Add files to begin.");
            notifications.PublishedMessages.Should().BeEmpty();
            (await File.ReadAllTextAsync(source)).Should().Be(Path.GetFileName(source));
            File.Exists(plan.Items.Single().NewPath).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task EpisodeHandoff_ActionChangedDuringPreview_DoesNotApproveMoveAsCopy()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_episode_action_").FullName;
        try
        {
            var source = await CreateFileAsync(root, "Severance.S01E01.mkv");
            var (vm, handoff, pending, plan) = CreatePendingEpisodePreview(root, source);
            var preview = vm.PreviewEpisodesHandoffAsync(handoff);
            vm.SelectRenameActionCommand.Execute("Copy");
            pending.SetResult(plan);

            (await preview).Should().BeNull();
            vm.IsCopyRenameAction.Should().BeTrue();
            vm.MatchedFiles.Should().BeEmpty();
            vm.CanApplyRenames.Should().BeFalse();
            vm.StatusMessage.Should().Contain("Send the episodes again");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReplaceReviewedUnit_CancelBatch_LeavesConflictUnchanged()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_cancel_").FullName;
        try
        {
            var source = await CreateFileAsync(root, "source.mkv");
            var destination = await CreateFileAsync(root, "destination.mkv");
            var plan = CreatePlan(root, RenameAction.Copy, [source], [destination]) with
            {
                Items =
                [
                    CreatePlan(root, RenameAction.Copy, [source], [destination]).Items[0] with
                    {
                        Success = false,
                        Warnings = ["Destination already exists."]
                    }
                ]
            };
            var checksum = new Mock<IChecksumService>();
            var hashingStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            checksum
                .Setup(service => service.ComputeAsync(
                    It.IsAny<string>(),
                    ChecksumAlgorithm.Sha256,
                    It.IsAny<IProgress<double>?>(),
                    It.IsAny<CancellationToken>()))
                .Returns(async (
                    string _,
                    ChecksumAlgorithm _,
                    IProgress<double>? _,
                    CancellationToken ct) =>
                {
                    hashingStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    return "unreachable";
                });
            var (vm, _) = CreateViewModel(
                root,
                plan,
                checksumService: checksum.Object);
            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);

            var operation = vm.ReplaceReviewedUnitCommand.ExecuteAsync(
                vm.MatchedFiles.Single());
            await hashingStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));
            vm.CancelBatchCommand.Execute(null);
            await operation;

            vm.MatchedFiles.Single().IsConflict.Should().BeTrue();
            vm.MatchedFiles.Single().ConflictResolution.Should().Be(
                ConflictResolution.Ask);
            vm.StatusMessage.Should().Contain("cancelled");
            vm.IsProcessing.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_ExplicitSubset_PreviewsCheckedSourcesAndPreselectsCleanRows()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_subset_").FullName;
        try
        {
            var files = await CreateSourcesAsync(root, 3);
            var plan = CreatePlan(root, RenameAction.Move, [files[1]], [Path.Combine(root, "Second.mkv")]);
            var (vm, preview) = CreateViewModel(root, plan);
            vm.AddFiles(files);
            vm.SelectAllCommand.Execute(null);
            vm.AreAllOriginalFilesSelected.Should().BeTrue();
            vm.SetOriginalFilesSelected(false);
            vm.MatchCommand.CanExecute(null).Should().BeFalse();
            vm.OriginalFiles[1].IsSelected = true;
            vm.AreAllOriginalFilesSelected.Should().BeNull();
            vm.MatchCommand.CanExecute(null).Should().BeTrue();

            await vm.MatchCommand.ExecuteAsync(null);

            preview.Verify(service => service.PreviewPlanAsync(
                It.Is<IReadOnlyList<string>>(paths => paths.Count == 1 && paths[0] == files[1]),
                It.IsAny<string>(), root, RenameAction.Move, It.IsAny<CancellationToken>()), Times.Once);
            vm.CanApplyRenames.Should().BeTrue();
            vm.SetReviewedFilesSelected(false);
            vm.CanApplyRenames.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FilterRoundTrip_FourLoadedFilesSendOneAndOnlyMatchesThatSource()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_filter_round_trip_").FullName;
        try
        {
            var sources = await CreateSourcesAsync(root, 4);
            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    root,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((
                    IReadOnlyList<string> paths,
                    string _,
                    string outputRoot,
                    RenameAction action,
                    CancellationToken _) =>
                    CreatePlan(
                        outputRoot,
                        action,
                        paths,
                        paths.Select(path =>
                            Path.Combine(outputRoot, $"filtered-{Path.GetFileName(path)}")).ToArray()));
            var rename = CreateProductionSelectionViewModel(preview.Object, root);
            rename.AddFiles(sources);
            await rename.MatchCommand.ExecuteAsync(null);
            rename.SelectAllReviewedCommand.Execute(null);
            rename.CanApplyRenames.Should().BeTrue();

            var filter = new FilterPanelViewModel();
            filter.UseLoadedRenameFiles(
                rename.OriginalFiles.Select(file => file.FilePath));
            filter.SearchText = "source-3";
            var filteredPaths = filter.GetFilteredFilePaths();
            filteredPaths.Should().Equal(sources[2]);

            rename.AddFiles(filteredPaths);
            var selectedPaths = filteredPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            rename.SetOriginalFilesSelected(false);
            foreach (var file in rename.OriginalFiles)
                file.IsSelected = selectedPaths.Contains(file.FilePath);

            rename.OriginalFiles.Should().HaveCount(4);
            rename.OriginalFiles.Should().ContainSingle(file => file.IsSelected)
                .Which.FilePath.Should().Be(sources[2]);
            rename.OriginalFiles.Where(file => !file.IsSelected)
                .Should().HaveCount(3);
            rename.CanApplyRenames.Should().BeFalse(
                "the Filter handoff must invalidate the previous approved preview");

            await rename.MatchCommand.ExecuteAsync(null);

            preview.Verify(service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths =>
                        paths.Count == 1 && paths[0] == sources[2]),
                    It.IsAny<string>(),
                    root,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_AllSourcesDirectMatch_DoesNotExpandCheckedSubset()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_direct_match_").FullName;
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
            vm.SelectAllCommand.Execute(null);

            await vm.MatchCommand.ExecuteAsync(null);

            preview.Verify(
                service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths =>
                        paths.Count == 3 && sources.All(path => paths.Contains(path))),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Copy,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            vm.MatchedFiles.Should().HaveCount(3);
            vm.MatchedFiles.Should().OnlyContain(file => file.IsSelected);

            vm.SetReviewedFilesSelected(false);
            vm.MatchedFiles[0].IsSelected = true;
            vm.MatchedFiles[2].IsSelected = true;
            vm.AreAllReviewedFilesSelected.Should().BeNull();
            await vm.RenameCommand.ExecuteAsync(null);

            vm.SelectAllReviewedCommand.CanExecute(null).Should().BeFalse();
            File.Exists(destinations[0]).Should().BeTrue();
            File.Exists(destinations[1]).Should().BeFalse();
            File.Exists(destinations[2]).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_RepeatCopySameDestinations_IsAlreadyOrganizedAndCannotApply()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_repeat_copy_").FullName;
        try
        {
            var paths = new[]
            {
                await CreateFileAsync(root, "Movie (1999).mkv"),
                await CreateFileAsync(root, "Show - S01E02 - Pilot.mkv")
            };
            var plan = CreatePlan(
                root,
                RenameAction.Copy,
                paths,
                paths);
            var batch = new Mock<IBatchOperationService>();
            var undo = new Mock<IUndoService>();
            undo.Setup(service => service.CanUndoAsync()).ReturnsAsync(false);
            var (vm, _) = CreateViewModel(
                root,
                plan,
                batch.Object,
                undo.Object);
            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles(paths);

            await vm.MatchCommand.ExecuteAsync(null);

            vm.MatchedCount.Should().Be(0);
            vm.NeedsReviewCount.Should().Be(0);
            vm.SelectedReviewedFileCount.Should().Be(0);
            vm.CanApplyRenames.Should().BeFalse();
            vm.MatchedFiles.Should().OnlyContain(row => !row.IsSelected);
            vm.FileCountDisplay.Should().Be("2 source files · Ready to Copy 0 files · 2 already organized");
            vm.StatusMessage.Should().ContainEquivalentOf("already organized");
            vm.StatusMessage.Should().ContainEquivalentOf("nothing to apply");
            vm.WorkflowStepTitle.Should().Be("Already organized");
            vm.WorkflowSeverity.Should().Be(HomeWorkflowSeverity.Informational);
            vm.MatchedFiles.Should().OnlyContain(row =>
                row.PreviewWarning != FileOrganizationNoOp.Message);
            batch.Verify(
                service => service.ExecuteAsync(
                    It.IsAny<FileOrganizationPlan>(),
                    It.IsAny<IProgress<BatchProgress>>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            undo.Verify(
                service => service.RecordAsync(
                    It.IsAny<IReadOnlyList<UndoEntry>>(),
                    It.IsAny<Guid>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenameCommand_Cancelled_UnprocessedRowsKeepReviewStateAndApplyAvailable()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_cancel_apply_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var sources = await CreateSourcesAsync(root, 2);
            var destinations = new[]
            {
                Path.Combine(output, "Series.S01E01.mkv"),
                Path.Combine(output, "Series.S01E02.mkv")
            };
            var plan = CreatePlan(output, RenameAction.Move, sources, destinations);
            var organization = new Mock<IFileOrganizationService>();
            organization
                .Setup(service => service.ApplyAsync(
                    It.IsAny<FileOrganizationPlan>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());
            var batch = new BatchOperationService(organization.Object);
            var (vm, _) = CreateViewModel(output, plan, batch);
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            foreach (var matched in vm.MatchedFiles)
                matched.IsSelected = true;

            await vm.RenameCommand.ExecuteAsync(null);

            vm.StatusMessage.Should().Contain("Cancelled");
            vm.MatchedFiles.Should().OnlyContain(row =>
                row.IsMatched &&
                row.IsSelected &&
                !row.IsAlreadyOrganized &&
                row.PreviewWarning ==
                    "Not applied: cancelled before this file was processed.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TestPlanCommand_Cancelled_KeepsRowsSelectedAndApplyAvailable()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_cancel_test_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var sources = await CreateSourcesAsync(root, 2);
            var destinations = new[]
            {
                Path.Combine(output, "Series.S01E01.mkv"),
                Path.Combine(output, "Series.S01E02.mkv")
            };
            var plan = CreatePlan(output, RenameAction.Move, sources, destinations);
            var organization = new Mock<IFileOrganizationService>();
            organization
                .Setup(service => service.ApplyAsync(
                    It.IsAny<FileOrganizationPlan>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());
            var batch = new BatchOperationService(organization.Object);
            var (vm, _) = CreateViewModel(output, plan, batch);
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            foreach (var matched in vm.MatchedFiles)
                matched.IsSelected = true;

            await vm.TestPlanCommand.ExecuteAsync(null);

            vm.StatusMessage.Should().Contain("Test Plan cancelled");
            vm.MatchedFiles.Should().OnlyContain(row =>
                row.IsMatched &&
                row.IsSelected &&
                !row.IsAlreadyOrganized &&
                row.PreviewWarning ==
                    "Not applied: cancelled before this file was processed.");
            vm.CanApplyRenames.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TestPlanCommand_CaseOnlyMove_KeepsRowApplicableAndApplyRenames()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_case_test_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var source = Path.Combine(output, "series.s01e01.mkv");
            await File.WriteAllTextAsync(source, "payload");
            var destination = Path.Combine(output, "Series.S01E01.mkv");
            var plan = CreatePlan(output, RenameAction.Move, [source], [destination]);
            var (vm, _) = CreateViewModel(output, plan);
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles.Should().ContainSingle().Which.IsMatched.Should().BeTrue();
            vm.MatchedFiles[0].IsSelected = true;

            await vm.TestPlanCommand.ExecuteAsync(null);

            vm.MatchedFiles[0].ReviewStatusLabel.Should().NotBe("Already organized");
            vm.MatchedFiles[0].IsSelected.Should().BeTrue();
            vm.CanApplyRenames.Should().BeTrue();

            await vm.RenameCommand.ExecuteAsync(null);

            Directory.GetFiles(output).Select(Path.GetFileName)
                .Should().Equal("Series.S01E01.mkv");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CaseOnlyMove_AlreadyNamedSubtitle_TestsAndMovesOnlyCheckedVideo(bool header)
    {
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"case-{Guid.NewGuid():N}")).FullName;
        try
        {
            var video = await CreateFileAsync(root, "series.s01e01.mkv");
            var subtitle = await CreateFileAsync(root, "Series.S01E01.en.srt");
            var destination = Path.Combine(root, "Series.S01E01.mkv");
            var (vm, _) = CreateViewModel(root, CreatePlan(root, RenameAction.Move, [video], [destination]));
            vm.AddFiles([video]);
            await vm.MatchCommand.ExecuteAsync(null);
            var companion = vm.MatchedFiles.Single(row => row.FilePath == subtitle);
            companion.UnitId.Should().Be(vm.MatchedFiles[0].UnitId).And.NotBeEmpty();
            companion.IsAlreadyOrganized.Should().BeTrue();
            vm.SetReviewedFilesSelected(false);

            if (header)
                vm.SetReviewedFilesSelected(true);
            else
                vm.PairedReviewRows[0].IsReviewSelected = true;

            vm.MatchedFiles.Single(row => row.IsSelected).FilePath.Should().Be(video);
            vm.AreAllReviewedFilesSelected.Should().BeTrue();
            companion.NewFileName = "edited.srt";
            vm.CanApplyRenames.Should().BeFalse();
            companion.NewFileName = Path.GetFileName(subtitle);
            vm.TestPlanCommand.CanExecute(null).Should().BeTrue();

            var changed = false;
            vm.BatchProgress.PropertyChanged += (_, args) =>
            {
                if (changed || args.PropertyName != nameof(BatchProgressViewModel.IsRunning) ||
                    !vm.BatchProgress.IsRunning) return;
                changed = true;
                companion.ReviewState = MatchReviewState.Conflict;
                companion.ReviewState = MatchReviewState.AlreadyOrganized;
            };
            await vm.TestPlanCommand.ExecuteAsync(null);
            changed.Should().BeTrue();
            vm.BatchProgress.TotalFiles.Should().Be(0);

            await vm.TestPlanCommand.ExecuteAsync(null);
            vm.BatchProgress.TotalFiles.Should().Be(1);
            vm.CanApplyRenames.Should().BeTrue();
            await vm.RenameCommand.ExecuteAsync(null);

            vm.BatchProgress.TotalFiles.Should().Be(1);
            Directory.GetFiles(root).Should().BeEquivalentTo([destination, subtitle]);
            (await File.ReadAllTextAsync(subtitle)).Should().Be("Series.S01E01.en.srt");
            companion.IsAlreadyOrganized.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenameCommand_SkippedNoOp_MarksRowAlreadyOrganizedWithoutWarning()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_post_batch_noop_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var source = Path.Combine(root, "movie.mkv");
            await File.WriteAllTextAsync(source, "payload");
            var destination = Path.Combine(output, "Movie.mkv");
            var plan = CreatePlan(output, RenameAction.Copy, [source], [destination]);
            var batch = new Mock<IBatchOperationService>();
            batch.Setup(service => service.ExecuteAsync(
                    It.IsAny<FileOrganizationPlan>(),
                    It.IsAny<IProgress<BatchProgress>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new BatchJob
                {
                    Status = BatchStatus.Completed,
                    Files =
                    [
                        new BatchFileItem
                        {
                            FilePath = source,
                            Status = BatchFileStatus.Skipped,
                            Error = FileOrganizationNoOp.Message
                        }
                    ]
                });
            var (vm, _) = CreateViewModel(output, plan, batch.Object);
            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles[0].IsSelected = true;

            await vm.RenameCommand.ExecuteAsync(null);

            vm.MatchedFiles[0].IsAlreadyOrganized.Should().BeTrue();
            vm.MatchedFiles[0].PreviewWarning.Should().BeEmpty();
            vm.OriginalFiles[0].SourceAutomationName.Should().EndWith(
                "already organized");
            vm.StatusMessage.Should().Be(FileOrganizationNoOp.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_SelectedPresetAndCopyAction_RespectExplicitDestinationAndReviewedPlan()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_explicit_destination_").FullName;
        try
        {
            var source = Path.Combine(root, "Barry.S04E01.mkv");
            var settingsRoot = Directory.CreateDirectory(Path.Combine(root, "settings-root")).FullName;
            var presetRoot = Directory.CreateDirectory(Path.Combine(root, "preset-root")).FullName;
            var destination = Path.Combine(presetRoot, "Barry - S04E01.mkv");
            await File.WriteAllTextAsync(source, "payload");

            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                presetRoot,
                RenameAction.Copy,
                [
                    new FileOrganizationResult(
                        source,
                        destination,
                        1,
                        MediaType.TvSeries,
                        [],
                        true,
                        new MatchIdentity(
                            MediaType.TvSeries,
                            "Barry",
                            null,
                            4,
                            1,
                            "Good",
                            "fixture",
                            "episode-1"))
                ]);
            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths =>
                        paths.SequenceEqual(new[] { source })),
                    "{n} - {s00e00}",
                    presetRoot,
                    RenameAction.Copy,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(plan);
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                RenamePatterns = new RenameSettings
                {
                    SeriesPattern = "{n} - {s00e00}"
                },
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = settingsRoot,
                    SeriesRoot = settingsRoot
                }
            });
            var organization = new FileOrganizationService(
                preview.Object,
                new PhysicalFileSystem());
            var batch = new BatchOperationService(organization);
            var undo = new Mock<IUndoService>();
            undo.Setup(service => service.CanUndoAsync()).ReturnsAsync(false);
            var vm = new HomeViewModel(
                batch,
                undo.Object,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            vm.SelectedPreset = new PresetDefinitionSettings
            {
                Name = "Barry preset",
                RenamePattern = "{n} - {s00e00}",
                OutputFolder = presetRoot,
                InPlace = true
            };
            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles([source]);

            await vm.MatchCommand.ExecuteAsync(null);

            preview.VerifyAll();
            vm.MatchedFiles.Should().ContainSingle();
            vm.MatchedFiles[0].NewFolder.Should().Be(presetRoot);
            vm.MatchedFiles[0].IsSelected = true;
            await vm.RenameCommand.ExecuteAsync(null);

            File.Exists(source).Should().BeTrue();
            File.Exists(destination).Should().BeTrue();
            (await File.ReadAllTextAsync(destination)).Should().Be("payload");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Match_ServiceNotResponding_NamesItOnlyWhileItIsSkipped()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_skipped_service_").FullName;
        try
        {
            var source = await CreateFileAsync(root, "Movie.2024.mkv");
            var diagnostics = new ProviderFailureDiagnostics();
            var isDown = true;
            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<RenameAction>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    if (isDown)
                        diagnostics.RecordSkipped("Wikidata");
                    return new FileOrganizationPlan(
                        Guid.NewGuid(),
                        root,
                        RenameAction.Move,
                        [
                            new FileOrganizationResult(
                                source,
                                Path.Combine(root, "Movie (2024).mkv"),
                                1,
                                MediaType.Movie,
                                [],
                                true,
                                new MatchIdentity(
                                    MediaType.Movie, "Movie", 2024, null, null, null, "TMDB", "1"))
                        ]);
                });
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings { MoviesRoot = root, SeriesRoot = root }
            });
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object,
                failureDiagnostics: diagnostics);
            vm.AddFiles([source]);

            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles.Should().ContainSingle();
            vm.StatusMessage.Should().Contain("Skipped because not responding: Wikidata.");

            isDown = false;
            await vm.MatchCommand.ExecuteAsync(null);
            vm.StatusMessage.Should().NotContain("Wikidata");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task LoadPresetsAsync_ClearsActivePresetWithoutAutoApplyingReloadedPreset()
    {
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(candidate => candidate.LoadAsync())
            .ReturnsAsync(new AppSettings
            {
                Presets =
                [
                    new PresetDefinitionSettings
                    {
                        Name = "Reloaded",
                        Datasource = "tmdb_tv",
                        MatchMode = "strict",
                        RenameActionType = RenameAction.Copy
                    }
                ]
            });
        var vm = new HomeViewModel(
            null,
            null,
            null,
            NullLogger<HomeViewModel>.Instance,
            repository.Object);
        vm.SelectedPreset = new PresetDefinitionSettings
        {
            Name = "Deleted",
            Datasource = "tmdb",
            MatchMode = "strict",
            RenameActionType = RenameAction.Copy,
            OutputFolder = @"C:\stale"
        };
        vm.PresetDatasourceWarning = "stale warning";

        await vm.LoadPresetsAsync();

        vm.SelectedPreset.Should().BeNull();
        vm.HasActivePreset.Should().BeFalse();
        vm.Presets.Should().ContainSingle().Which.Name.Should().Be("Reloaded");
        vm.ActiveDatasource.Should().Be("auto");
        vm.SelectedModeIndex.Should().Be(0);
        vm.SelectedRenameActionIndex.Should().Be(0);
        vm.PresetDatasourceWarning.Should().BeEmpty();
    }

    [Fact]
    public async Task MatchCommand_DefaultInPlacePreview_KeepsMultipleParentsAndSidecarsInPlace()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_in_place_").FullName;
        try
        {
            var season03 = Directory.CreateDirectory(Path.Combine(root, "Barry", "Season 03")).FullName;
            var season04 = Directory.CreateDirectory(Path.Combine(root, "Barry", "Season 04")).FullName;
            var first = Path.Combine(season04, "Barry.S04E01.mkv");
            var second = Path.Combine(season03, "Barry.S03E01.mkv");
            var sidecar = Path.Combine(season04, "Barry.S04E01.en.srt");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(second, "second");
            await File.WriteAllTextAsync(sidecar, "subtitle");

            var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
            episodeProvider.SetupGet(provider => provider.Name).Returns("fixture-tv");
            episodeProvider.As<IProviderIdentity>()
                .SetupGet(provider => provider.ProviderId)
                .Returns("fixture-tv");
            episodeProvider.Setup(provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([new SearchResult("Barry", 42)]);
            episodeProvider.Setup(provider => provider.GetEpisodesAsync(
                    It.IsAny<SearchResult>(),
                    It.IsAny<SortOrder>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new Episode("Barry", 3, 1, "Pilot"),
                    new Episode("Barry", 4, 1, "Good")
                ]);
            episodeProvider.Setup(provider => provider.GetSeriesInfoAsync(
                    It.IsAny<SearchResult>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SeriesInfo(
                    "Barry",
                    "42",
                    null,
                    null,
                    null,
                    null,
                    null,
                    []));
            var pipeline = new MatchingPipeline([episodeProvider.Object], []);
            var preview = new RenamePreviewService(
                pipeline,
                new ScribanExpressionEngine());
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings());
            var organization = new FileOrganizationService(preview, new PhysicalFileSystem());
            var vm = new HomeViewModel(
                new BatchOperationService(organization),
                null,
                pipeline,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview);

            vm.AddFiles([first, sidecar, second]);
            vm.SelectAllCommand.Execute(null);
            await vm.MatchCommand.ExecuteAsync(null);

            vm.MatchedFiles.Should().ContainSingle(file => file.FilePath == first);
            vm.MatchedFiles.Should().ContainSingle(file => file.FilePath == second);
            vm.MatchedFiles.Should().ContainSingle(file => file.FilePath == sidecar);

            var firstReviewed = vm.MatchedFiles.Single(file => file.FilePath == first);
            var secondReviewed = vm.MatchedFiles.Single(file => file.FilePath == second);
            var sidecarReviewed = vm.MatchedFiles.Single(file => file.FilePath == sidecar);

            firstReviewed.NewFolder.Should().Be(season04);
            secondReviewed.NewFolder.Should().Be(season03);
            sidecarReviewed.NewFolder.Should().Be(season04);

            firstReviewed.IsSelected = true;
            secondReviewed.IsSelected = true;
            await vm.RenameCommand.ExecuteAsync(null);

            Directory.GetFiles(root, "*", SearchOption.AllDirectories).Should().BeEquivalentTo(
                Path.Combine(season04, "Barry - S04E01 - Good.mkv"),
                Path.Combine(season04, "Barry - S04E01 - Good.en.srt"),
                Path.Combine(season03, "Barry - S03E01 - Pilot.mkv"));
            Directory.GetDirectories(season04).Should().BeEmpty();
            Directory.GetDirectories(season03).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task MatchCommand_SimpleInPlaceName_UsesOnlyExplicitUserDestinationPolicy(
        bool useSingleLibraryRoot,
        bool seededInPlace)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_simple_in_place_").FullName;
        try
        {
            var movieFolder = Directory.CreateDirectory(Path.Combine(root, "incoming", "movies")).FullName;
            var episodeFolder = Directory.CreateDirectory(Path.Combine(root, "incoming", "episodes")).FullName;
            var movieOutput = Directory.CreateDirectory(Path.Combine(root, "library", "movies")).FullName;
            var seriesOutput = useSingleLibraryRoot
                ? movieOutput
                : Directory.CreateDirectory(Path.Combine(root, "library", "series")).FullName;
            var movie = Path.Combine(movieFolder, "Dune.2021.avi");
            var episode = Path.Combine(episodeFolder, "Barry.S01E01.avi");
            await File.WriteAllTextAsync(movie, "movie");
            await File.WriteAllTextAsync(episode, "episode");

            var movieProvider = new Mock<IMovieProvider>(MockBehavior.Strict);
            movieProvider.SetupGet(provider => provider.Name).Returns("fixture-movie");
            movieProvider.Setup(provider => provider.SearchAsync(
                    "Dune",
                    2021,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([new Movie("Dune", 2021, TmdbId: 1)]);
            movieProvider.Setup(provider => provider.GetMovieInfoAsync(
                    It.IsAny<Movie>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(MovieInfo("Dune", 2021, 1));

            var episodeProvider = new Mock<IEpisodeProvider>(MockBehavior.Strict);
            episodeProvider.SetupGet(provider => provider.Name).Returns("fixture-tv");
            episodeProvider.Setup(provider => provider.SearchAsync(
                    "Barry",
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([new SearchResult("Barry", 42)]);
            episodeProvider.Setup(provider => provider.GetEpisodesAsync(
                    It.IsAny<SearchResult>(),
                    It.IsAny<SortOrder>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([new Episode("Barry", 1, 1, "Pilot")]);
            episodeProvider.Setup(provider => provider.GetSeriesInfoAsync(
                    It.IsAny<SearchResult>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SeriesInfo(
                    "Barry",
                    "42",
                    null,
                    null,
                    null,
                    null,
                    null,
                    []));

            var pipeline = new MatchingPipeline(
                [episodeProvider.Object],
                [movieProvider.Object]);
            var preview = new RenamePreviewService(
                pipeline,
                new ScribanExpressionEngine());
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = movieOutput,
                    SeriesRoot = seriesOutput
                }
            });
            var batch = new Mock<IBatchOperationService>(MockBehavior.Strict);
            var viewModel = new HomeViewModel(
                batch.Object,
                null,
                pipeline,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview)
            {
                SelectedPreset = seededInPlace
                    ? PresetStarterCatalog.Create()
                        .Single(candidate => candidate.Name == "Simple In-Place")
                    : new PresetDefinitionSettings
                    {
                        Name = "Simple In-Place",
                        RenamePattern = string.Empty,
                        InPlace = false,
                        IncludeFilter = "*.avi"
                    }
            };
            viewModel.AddFiles([movie, episode]);

            await viewModel.MatchCommand.ExecuteAsync(null);

            var movieRow = viewModel.MatchedFiles.Single(row => row.FilePath == movie);
            var episodeRow = viewModel.MatchedFiles.Single(row => row.FilePath == episode);
            movieRow.NewFileName.Should().Be("Dune (2021).avi");
            episodeRow.NewFileName.Should().Be("Barry - S01E01 - Pilot.avi");
            if (seededInPlace)
            {
                movieRow.NewFolder.Should().Be(movieFolder);
                episodeRow.NewFolder.Should().Be(episodeFolder);
            }
            else
            {
                movieRow.NewFolder.Should().StartWith(
                    movieOutput + Path.DirectorySeparatorChar);
                episodeRow.NewFolder.Should().StartWith(
                    seriesOutput + Path.DirectorySeparatorChar);
            }
            (await File.ReadAllTextAsync(movie)).Should().Be("movie");
            (await File.ReadAllTextAsync(episode)).Should().Be("episode");
            Directory.GetFiles(movieFolder).Should().Equal(movie);
            Directory.GetFiles(episodeFolder).Should().Equal(episode);
            batch.VerifyNoOtherCalls();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MatchCommand_MultipleAsyncReviews_KeepsDialogCallbacksOnUiContext(
        bool asynchronousSelection)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_review_context_").FullName;
        try
        {
            var sources = await CreateSourcesAsync(root, 2);
            var output = Path.Combine(root, "output");
            var plan = CreatePlan(
                output,
                RenameAction.Move,
                sources,
                sources.Select(source => Path.Combine(output, Path.GetFileName(source))).ToArray());
            var resolvedItems = plan.Items;
            var candidates = resolvedItems.Select(item => item.Identity!).ToArray();
            plan = plan with
            {
                Items = resolvedItems
                    .Select(item => item with
                    {
                        NewPath = null,
                        Success = false,
                        Candidates = candidates
                    })
                    .ToArray()
            };
            var selection = MatchSelection.FromIdentity(candidates[0]);
            var firstSelection = new TaskCompletionSource<MatchSelection?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var firstPreview = new TaskCompletionSource<FileOrganizationResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(plan);
            preview.As<IMatchSelectionPreviewService>()
                .Setup(service => service.PreviewSelectedAsync(
                    It.IsAny<string>(),
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()))
                .Returns((string path, MatchSelection _, string _, string _, CancellationToken _) =>
                    path == sources[0] && !asynchronousSelection
                        ? firstPreview.Task
                        : Task.FromResult(
                            resolvedItems.Single(item => item.OriginalPath == path)));
            var vm = CreateProductionSelectionViewModel(preview.Object, output);
            var dialogContexts = new List<SynchronizationContext?>();
            var statusContexts = new List<SynchronizationContext?>();
            vm.MatchSelectionSelector = (_, _, _) =>
            {
                dialogContexts.Add(SynchronizationContext.Current);
                return dialogContexts.Count == 1 && asynchronousSelection
                    ? firstSelection.Task
                    : Task.FromResult<MatchSelection?>(selection);
            };
            vm.AddFiles(sources);

            var uiContext = new QueuedSynchronizationContext();
            var previousContext = SynchronizationContext.Current;
            Task command;
            try
            {
                SynchronizationContext.SetSynchronizationContext(uiContext);
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(vm.StatusMessage))
                        statusContexts.Add(SynchronizationContext.Current);
                };
                command = vm.MatchCommand.ExecuteAsync(null);
                firstSelection.SetResult(selection);
                firstPreview.SetResult(resolvedItems[0]);
                SpinWait.SpinUntil(() =>
                {
                    uiContext.Drain();
                    return command.IsCompleted;
                }, TimeSpan.FromSeconds(60)).Should().BeTrue("the review should complete");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }

            await command;
            dialogContexts.Should().Equal(uiContext, uiContext);
            statusContexts.Should().NotBeEmpty().And.OnlyContain(context => context == uiContext,
                "restoring the status after a dialog updates the WinUI status bar");
            vm.MatchedFiles.Should().HaveCount(2);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_ApplySeriesChoice_PropagatesOnlyToMatchingSeriesCandidates()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_series_propagation_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var first = Path.Combine(root, "Doctor.Who.2005.S01E01.mkv");
            var second = Path.Combine(root, "Doctor.Who.2005.S01E02.mkv");
            var classic = Path.Combine(root, "Doctor.Who.1963.S01E01.mkv");
            var resolved = Path.Combine(root, "Doctor.Who.2005.S01E03.mkv");
            var skipped = Path.Combine(root, "Doctor.Who.2005.S01E04.mkv");
            var companion = Path.Combine(root, "Doctor.Who.2005.S01E02.en.srt");
            var unrelated = Path.Combine(root, "Severance.S01E01.mkv");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(second, "second");
            await File.WriteAllTextAsync(classic, "classic");
            await File.WriteAllTextAsync(resolved, "resolved");
            await File.WriteAllTextAsync(skipped, "skipped");
            await File.WriteAllTextAsync(companion, "companion");
            await File.WriteAllTextAsync(unrelated, "unrelated");
            var companionUnit = Guid.NewGuid();
            var firstChoice = new MatchIdentity(
                MediaType.TvSeries,
                "Doctor Who",
                2005,
                1,
                1,
                "Pilot",
                "TVmaze",
                "210",
                ProviderKey: "tvmaze");
            var secondChoice = firstChoice with
            {
                EpisodeNumber = 2,
                EpisodeTitle = "Diversity Day"
            };
            var unrelatedChoice = new MatchIdentity(
                MediaType.TvSeries,
                "Severance",
                2022,
                1,
                1,
                "Good News About Hell",
                "TVmaze",
                "210",
                ProviderKey: "tvmaze");
            var classicChoice = firstChoice with
            {
                Year = 1963,
                ProviderId = "766",
                EpisodeTitle = "An Unearthly Child",
                PremiereYear = 1963
            };
            var resolvedChoice = firstChoice with
            {
                EpisodeNumber = 3,
                EpisodeTitle = "Health Care"
            };
            var skippedChoice = firstChoice with
            {
                EpisodeNumber = 4,
                EpisodeTitle = "The Alliance"
            };
            FileOrganizationResult Ambiguous(
                string path,
                MatchIdentity choice,
                IReadOnlyList<string>? warnings = null,
                Guid unitId = default,
                IReadOnlyList<MatchIdentity>? candidates = null) =>
                new(
                    path,
                    null,
                    0,
                    MediaType.TvSeries,
                    warnings ?? ["Ambiguous match requires explicit manual selection"],
                    false,
                    null,
                    candidates ??
                    [
                        choice,
                        choice with { Title = "Different Series", ProviderId = "999" }
                    ],
                    unitId);

            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                output,
                RenameAction.Move,
                [
                    Ambiguous(first, firstChoice),
                    Ambiguous(second, secondChoice, unitId: companionUnit),
                    Ambiguous(companion, secondChoice, unitId: companionUnit),
                    Ambiguous(
                        classic,
                        classicChoice,
                        candidates:
                        [
                            classicChoice,
                            firstChoice
                        ]),
                    new FileOrganizationResult(
                        resolved,
                        Path.Combine(output, Path.GetFileName(resolved)),
                        1,
                        MediaType.TvSeries,
                        [],
                        true,
                        resolvedChoice,
                        [
                            resolvedChoice,
                            resolvedChoice with
                            {
                                Title = "Different Series",
                                ProviderId = "999"
                            }
                        ]),
                    Ambiguous(
                        skipped,
                        skippedChoice,
                        ["Skipped by user", "Ambiguous match requires explicit manual selection"]),
                    Ambiguous(unrelated, unrelatedChoice)
                ]);
            var preview = new Mock<IRenamePreviewService>();
            preview
                .Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(plan);
            preview.As<IMatchSelectionPreviewService>()
                .Setup(service => service.PreviewSelectedAsync(
                    It.IsAny<string>(),
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()))
                .Returns((string path, MatchSelection selection, string _, string _, CancellationToken _) =>
                    Task.FromResult(new FileOrganizationResult(
                        path,
                        Path.Combine(output, Path.GetFileName(path)),
                        1,
                        MediaType.TvSeries,
                        [],
                        true,
                        path == first
                            ? firstChoice
                            : path == second
                                ? secondChoice
                                : unrelatedChoice,
                        Candidates: [
                            path == first
                                ? firstChoice
                                : path == second
                                    ? secondChoice
                                    : unrelatedChoice
                        ])));
            var vm = CreateProductionSelectionViewModel(preview.Object, output);
            var reviews = 0;
            vm.MatchReviewSelector = (path, _, _) =>
            {
                reviews++;
                return Task.FromResult(
                    path == unrelated || path == classic
                        ? (Selection: (MatchSelection?)null, ApplySeriesChoice: false)
                        : (Selection: (MatchSelection?)MatchSelection.FromIdentity(firstChoice),
                            ApplySeriesChoice: true));
            };
            vm.AddFiles([first, second, classic, companion, resolved, skipped, unrelated]);

            await vm.MatchCommand.ExecuteAsync(null);

            reviews.Should().Be(
                3,
                "the differently year-disambiguated series and unrelated series must still be reviewed");
            preview.As<IMatchSelectionPreviewService>().Verify(
                service => service.PreviewSelectedAsync(
                    second,
                    It.Is<MatchSelection>(selection =>
                        selection.ProviderId == "210" &&
                        selection.ProviderName == "tvmaze"),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            vm.MatchedFiles.Single(row => row.FilePath == second)
                .ProviderId.Should().Be("210");
            preview.As<IMatchSelectionPreviewService>().Verify(
                service => service.PreviewSelectedAsync(
                    classic,
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()),
                Times.Never,
                "an explicitly different series year must not receive the selected series ID");
            vm.MatchedFiles.Single(row => row.FilePath == classic)
                .IsMatched.Should().BeFalse();
            preview.As<IMatchSelectionPreviewService>().Verify(
                service => service.PreviewSelectedAsync(
                    resolved,
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()),
                Times.Never,
                "a successful/manual row must not be overwritten");
            vm.MatchedFiles.Single(row => row.FilePath == resolved)
                .ProviderId.Should().Be("210");
            preview.As<IMatchSelectionPreviewService>().Verify(
                service => service.PreviewSelectedAsync(
                    skipped,
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()),
                Times.Never,
                "an explicit skip must not be reintroduced by batch propagation");
            vm.MatchedFiles.Single(row => row.FilePath == skipped)
                .IsSkipped.Should().BeTrue();
            preview.As<IMatchSelectionPreviewService>().Verify(
                service => service.PreviewSelectedAsync(
                    companion,
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()),
                Times.Never,
                "companions belong to the primary unit and are not standalone targets");
            vm.MatchedFiles.Single(row => row.FilePath == unrelated)
                .IsMatched.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task EditMatch_ApplySeriesChoice_UsesSameSourceSeriesGuard()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_series_recovery_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var first = Path.Combine(root, "Doctor.Who.2005.S01E01.mkv");
            var second = Path.Combine(root, "Doctor.Who.2005.S01E02.mkv");
            var classic = Path.Combine(root, "Doctor.Who.1963.S01E01.mkv");
            var unrelated = Path.Combine(root, "Severance.S01E01.mkv");
            var skipped = Path.Combine(root, "Doctor.Who.2005.S01E03.mkv");
            foreach (var path in new[] { first, second, classic, unrelated, skipped })
                await File.WriteAllTextAsync(path, Path.GetFileName(path));

            MatchIdentity Identity(
                string title,
                int year,
                string providerId,
                int episode) =>
                new(
                    MediaType.TvSeries,
                    title,
                    year,
                    1,
                    episode,
                    $"Episode {episode}",
                    "TVmaze",
                    providerId,
                    ProviderKey: "tvmaze");
            FileOrganizationResult Ambiguous(
                string path,
                MatchIdentity identity,
                bool isSkipped = false,
                IReadOnlyList<MatchIdentity>? candidates = null) =>
                new(
                    path,
                    null,
                    0,
                    MediaType.TvSeries,
                    isSkipped
                        ? ["Skipped by user", "Ambiguous match requires explicit manual selection"]
                        : ["Ambiguous match requires explicit manual selection"],
                    false,
                    null,
                    candidates ??
                    [identity, identity with { Title = "Alternative", ProviderId = "999" }]);

            var firstIdentity = Identity("Doctor Who", 2005, "210", 1);
            var secondIdentity = Identity("Doctor Who", 2005, "210", 2);
            var classicIdentity = Identity("Doctor Who", 1963, "766", 1);
            var unrelatedIdentity = Identity("Severance", 2022, "210", 1);
            var skippedIdentity = Identity("Doctor Who", 2005, "210", 3);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                output,
                RenameAction.Move,
                [
                    Ambiguous(first, firstIdentity),
                    Ambiguous(second, secondIdentity),
                    Ambiguous(
                        classic,
                        classicIdentity,
                        candidates: [classicIdentity, firstIdentity]),
                    Ambiguous(unrelated, unrelatedIdentity),
                    Ambiguous(skipped, skippedIdentity, isSkipped: true)
                ]);
            var preview = new Mock<IRenamePreviewService>();
            preview
                .Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(plan);
            preview.As<IMatchSelectionPreviewService>()
                .Setup(service => service.PreviewSelectedAsync(
                    It.IsAny<string>(),
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()))
                .Returns((string path, MatchSelection _, string _, string _, CancellationToken _) =>
                    Task.FromResult(new FileOrganizationResult(
                        path,
                        Path.Combine(output, Path.GetFileName(path)),
                        1,
                        MediaType.TvSeries,
                        [],
                        true,
                        path == first ? firstIdentity :
                        path == second ? secondIdentity :
                        unrelatedIdentity)));

            var vm = CreateProductionSelectionViewModel(preview.Object, output);
            vm.MatchReviewSelector = (_, _, _) =>
                Task.FromResult((Selection: (MatchSelection?)null, ApplySeriesChoice: false));
            vm.AddFiles([first, second, classic, unrelated, skipped]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchReviewSelector = (_, _, _) =>
                Task.FromResult((
                    Selection: (MatchSelection?)MatchSelection.FromIdentity(firstIdentity),
                    ApplySeriesChoice: true));

            var firstRow = vm.MatchedFiles.Single(row => row.FilePath == first);
            await vm.EditMatchCommand.ExecuteAsync(firstRow);

            preview.As<IMatchSelectionPreviewService>().Verify(
                service => service.PreviewSelectedAsync(
                    second,
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            preview.As<IMatchSelectionPreviewService>().Verify(
                service => service.PreviewSelectedAsync(
                    classic,
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()),
                Times.Never,
                "recovery must preserve a different explicit series year");
            preview.As<IMatchSelectionPreviewService>().Verify(
                service => service.PreviewSelectedAsync(
                    unrelated,
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()),
                Times.Never);
            preview.As<IMatchSelectionPreviewService>().Verify(
                service => service.PreviewSelectedAsync(
                    skipped,
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()),
                Times.Never);
            vm.MatchedFiles.Single(row => row.FilePath == classic)
                .IsMatched.Should().BeFalse();
            vm.MatchedFiles.Single(row => row.FilePath == unrelated)
                .IsMatched.Should().BeFalse();
            vm.MatchedFiles.Single(row => row.FilePath == skipped)
                .IsSkipped.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("filename-year")]
    [InlineData("season-folder-year")]
    [InlineData("series-folder-year")]
    [InlineData("filename-source-folder-targets")]
    [InlineData("distinct-season-library-folders")]
    [InlineData("conflicting-file-and-folder-year")]
    public async Task MatchCommand_ApplySeriesChoice_HonorsSeriesFolderIdentity(string layout)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_series_layout_").FullName;
        try
        {
            var fixture = await SeriesLayoutFixture.CreateAsync(root, layout);
            var vm = CreateProductionSelectionViewModel(fixture.Preview.Object, fixture.Output);
            vm.MatchReviewSelector = (path, _, _) =>
                Task.FromResult(path == fixture.Source
                    ? (Selection: (MatchSelection?)MatchSelection.FromIdentity(fixture.Chosen),
                        ApplySeriesChoice: true)
                    : (Selection: (MatchSelection?)null, ApplySeriesChoice: false));
            vm.AddFiles([fixture.Source, fixture.SameSeries, fixture.OtherSeries]);

            await vm.MatchCommand.ExecuteAsync(null);

            fixture.AssertPropagatedOnlyToSameSeries(vm);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("filename-year")]
    [InlineData("season-folder-year")]
    [InlineData("series-folder-year")]
    [InlineData("filename-source-folder-targets")]
    [InlineData("distinct-season-library-folders")]
    [InlineData("conflicting-file-and-folder-year")]
    public async Task EditMatch_ApplySeriesChoice_HonorsSeriesFolderIdentity(string layout)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_series_layout_edit_").FullName;
        try
        {
            var fixture = await SeriesLayoutFixture.CreateAsync(root, layout);
            var vm = CreateProductionSelectionViewModel(fixture.Preview.Object, fixture.Output);
            vm.MatchReviewSelector = (_, _, _) =>
                Task.FromResult((Selection: (MatchSelection?)null, ApplySeriesChoice: false));
            vm.AddFiles([fixture.Source, fixture.SameSeries, fixture.OtherSeries]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchReviewSelector = (_, _, _) =>
                Task.FromResult((
                    Selection: (MatchSelection?)MatchSelection.FromIdentity(fixture.Chosen),
                    ApplySeriesChoice: true));

            await vm.EditMatchCommand.ExecuteAsync(
                vm.MatchedFiles.Single(row => row.FilePath == fixture.Source));

            fixture.AssertPropagatedOnlyToSameSeries(vm);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed record SeriesLayoutFixture(
        string Output,
        string Source,
        string SameSeries,
        string OtherSeries,
        MatchIdentity Chosen,
        Mock<IRenamePreviewService> Preview)
    {
        public static async Task<SeriesLayoutFixture> CreateAsync(string root, string layout)
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            string Season(string series, string file) =>
                Path.Combine(root, series, "Season 01", file);
            var (source, sameSeries, otherSeries) = layout switch
            {
                "filename-year" => (
                    Path.Combine(root, "Doctor.Who.2005.S01E01.mkv"),
                    Path.Combine(root, "Doctor.Who.2005.S01E03.mkv"),
                    Path.Combine(root, "Doctor.Who.1963.S01E02.mkv")),
                "season-folder-year" => (
                    Season("Doctor Who (2005)", "Doctor Who - S01E01.mkv"),
                    Season("Doctor Who (2005)", "Doctor Who - S01E03.mkv"),
                    Season("Doctor Who (1963)", "Doctor Who - S01E02.mkv")),
                "series-folder-year" => (
                    Path.Combine(root, "Doctor Who (2005)", "Doctor Who - S01E01.mkv"),
                    Path.Combine(root, "Doctor Who (2005)", "Doctor Who - S01E03.mkv"),
                    Path.Combine(root, "Doctor Who (1963)", "Doctor Who - S01E02.mkv")),
                "filename-source-folder-targets" => (
                    Path.Combine(root, "Doctor.Who.2005.S01E01.mkv"),
                    Season("Doctor Who (2005)", "Doctor Who - S01E03.mkv"),
                    Season("Doctor Who (1963)", "Doctor Who - S01E02.mkv")),
                "distinct-season-library-folders" => (
                    Season("Doctor Who", "Doctor Who - S01E01.mkv"),
                    Season("Doctor Who", "Doctor Who - S01E03.mkv"),
                    Season("Doctor Who Classic", "Doctor Who - S01E02.mkv")),
                "conflicting-file-and-folder-year" => (
                    Path.Combine(root, "Doctor.Who.2005.S01E01.mkv"),
                    Path.Combine(root, "Doctor.Who.2005.S01E03.mkv"),
                    Path.Combine(root, "Doctor Who (1963)", "Doctor.Who.2005.S01E02.mkv")),
                _ => throw new ArgumentOutOfRangeException(nameof(layout))
            };
            foreach (var path in new[] { source, sameSeries, otherSeries })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, Path.GetFileName(path));
            }

            MatchIdentity Identity(int year, string providerId, int episode) =>
                new(
                    MediaType.TvSeries,
                    "Doctor Who",
                    year,
                    1,
                    episode,
                    $"Episode {episode}",
                    "TVmaze",
                    providerId,
                    PremiereYear: year,
                    ProviderKey: "tvmaze");
            var resolved = new Dictionary<string, MatchIdentity>(StringComparer.OrdinalIgnoreCase)
            {
                [source] = Identity(2005, "210", 1),
                [sameSeries] = Identity(2005, "210", 3),
                [otherSeries] = Identity(2005, "210", 2)
            };
            FileOrganizationResult Ambiguous(string path, int episode) =>
                new(
                    path,
                    null,
                    0,
                    MediaType.TvSeries,
                    ["Ambiguous match requires explicit manual selection"],
                    false,
                    null,
                    [Identity(1963, "766", episode), Identity(2005, "210", episode)]);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                output,
                RenameAction.Move,
                [Ambiguous(source, 1), Ambiguous(sameSeries, 3), Ambiguous(otherSeries, 2)]);
            var preview = new Mock<IRenamePreviewService>();
            preview
                .Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(plan);
            preview.As<IMatchSelectionPreviewService>()
                .Setup(service => service.PreviewSelectedAsync(
                    It.IsAny<string>(),
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()))
                .Returns((string path, MatchSelection _, string _, string _, CancellationToken _) =>
                    Task.FromResult(new FileOrganizationResult(
                        path,
                        Path.Combine(output, Path.GetFileName(path)),
                        1,
                        MediaType.TvSeries,
                        [],
                        true,
                        resolved[path])));
            return new SeriesLayoutFixture(
                output,
                source,
                sameSeries,
                otherSeries,
                resolved[source],
                preview);
        }

        public void AssertPropagatedOnlyToSameSeries(HomeViewModel vm)
        {
            var selection = Preview.As<IMatchSelectionPreviewService>();
            selection.Verify(
                service => service.PreviewSelectedAsync(
                    SameSeries,
                    It.Is<MatchSelection>(choice =>
                        choice.ProviderId == "210" &&
                        choice.ProviderName == "tvmaze"),
                    It.IsAny<string>(),
                    Output,
                    It.IsAny<CancellationToken>()),
                Times.Once,
                "the same series must still receive the propagated choice");
            vm.MatchedFiles.Single(row => row.FilePath == SameSeries)
                .ProviderId.Should().Be("210");
            selection.Verify(
                service => service.PreviewSelectedAsync(
                    OtherSeries,
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    Output,
                    It.IsAny<CancellationToken>()),
                Times.Never,
                "a file from a distinct series folder must not receive the selected series ID");
            vm.MatchedFiles.Single(row => row.FilePath == OtherSeries)
                .IsMatched.Should().BeFalse();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MatchCommand_FailedOrAmbiguousPreview_ExposesProviderIdRecovery(
        int candidateCount)
    {
        var root = Directory.CreateTempSubdirectory(
            $"mediamatch_home_provider_reachability_{candidateCount}_").FullName;
        try
        {
            var source = Path.Combine(root, "Dune.2021.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(source, "unchanged");
            var identities = Enumerable.Range(1, candidateCount)
                .Select(index => new MatchIdentity(
                    MediaType.Movie,
                    $"Dune {index}",
                    2021,
                    null,
                    null,
                    null,
                    "TMDb",
                    index.ToString()))
                .ToArray();
            var preview = new Mock<IRenamePreviewService>();
            preview
                .Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FileOrganizationPlan(
                    Guid.NewGuid(),
                    output,
                    RenameAction.Move,
                    [
                        new FileOrganizationResult(
                            source,
                            null,
                            0,
                            candidateCount == 0 ? MediaType.Unknown : MediaType.Movie,
                            candidateCount > 1
                                ? ["Ambiguous match requires explicit manual selection"]
                                : ["No apply-ready match"],
                            false,
                            candidateCount == 1 ? identities[0] : null,
                            identities)
                    ]));
            var provider = CreateExactMovieProvider();
            var pipeline = new MatchingPipeline([], [provider.Object]);
            var vm = CreateProductionSelectionViewModel(
                preview.Object,
                output,
                pipeline);
            vm.MatchSelectionSelector = (_, _, _) => Task.FromResult<MatchSelection?>(null);
            vm.AddFiles([source]);

            await vm.MatchCommand.ExecuteAsync(null);

            vm.MatchedFiles.Should().ContainSingle();
            vm.MatchedFiles[0].IsMatched.Should().BeFalse();
            vm.MatchedFiles[0].CanMatchByProviderId.Should().BeTrue();
            vm.MatchByProviderIdCommand
                .CanExecute(vm.MatchedFiles[0])
                .Should().BeTrue();
            vm.CanApplyRenames.Should().BeFalse();
            (await File.ReadAllTextAsync(source)).Should().Be("unchanged");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchByProviderId_FromSubtitle_RecoversAndAppliesWholePrimaryUnit()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_home_provider_unit_").FullName;
        try
        {
            var video = Path.Combine(root, "Dune.2021.mkv");
            var subtitle = Path.Combine(root, "Dune.2021.en.forced.srt");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(video, "video");
            await File.WriteAllTextAsync(subtitle, "subtitle");
            var provider = CreateExactMovieProvider();
            var pipeline = new MatchingPipeline([], [provider.Object]);
            var exactPreview = new RenamePreviewService(
                pipeline,
                new ScribanExpressionEngine());
            var initialPlan = new FileOrganizationPlan(
                Guid.NewGuid(),
                output,
                RenameAction.Copy,
                [
                    new FileOrganizationResult(
                        video,
                        null,
                        0,
                        MediaType.Movie,
                        ["No match found from any provider"],
                        false,
                        Candidates: []),
                    new FileOrganizationResult(
                        subtitle,
                        null,
                        0,
                        MediaType.Unknown,
                        ["Companion waits for primary match"],
                        false,
                        Candidates: [])
                ]);
            var preview = CreateInitialThenExactPreview(initialPlan, exactPreview);
            var vm = CreateProductionSelectionViewModel(
                preview.Object,
                output,
                pipeline);
            vm.MatchSelectionSelector = (filePath, candidates, mediaType) =>
            {
                filePath.Should().Be(video);
                candidates.Should().BeEmpty();
                mediaType.Should().Be(MediaType.Movie);
                return Task.FromResult<MatchSelection?>(
                    new("TMDb", "42", mediaType: MediaType.Movie));
            };
            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles([video, subtitle]);
            await vm.MatchCommand.ExecuteAsync(null);
            var subtitleRow = vm.MatchedFiles.Single(row => row.FilePath == subtitle);

            await vm.MatchByProviderIdCommand.ExecuteAsync(subtitleRow);

            vm.MatchedFiles.Select(row => row.FilePath)
                .Should().BeEquivalentTo([video, subtitle]);
            vm.MatchedFiles.Should().OnlyContain(row =>
                row.IsMatched &&
                row.ProviderId == "42" &&
                row.NewFileName.StartsWith(
                    "Dune (2021)",
                    StringComparison.Ordinal));
            vm.MatchedFiles.Should().OnlyContain(row => row.IsSelected,
                "a clean unit fixed by hand is ready to apply");
            preview.As<IMatchSelectionPreviewService>().Verify(
                service => service.PreviewSelectedAsync(
                    video,
                    It.Is<MatchSelection>(selection =>
                        selection.ProviderName == "TMDb" &&
                        selection.ProviderId == "42"),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()),
                Times.Once);

            vm.CanApplyRenames.Should().BeTrue();
            await vm.RenameCommand.ExecuteAsync(null);

            File.Exists(Path.Combine(output, "Dune (2021).mkv")).Should().BeTrue();
            File.Exists(Path.Combine(output, "Dune (2021).en.forced.srt")).Should().BeTrue();
            (await File.ReadAllTextAsync(
                Path.Combine(output, "Dune (2021).mkv"))).Should().Be("video");
            (await File.ReadAllTextAsync(
                Path.Combine(output, "Dune (2021).en.forced.srt"))).Should().Be("subtitle");
            provider.Verify(
                candidate => candidate.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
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
    public async Task MatchByProviderId_ProviderFailure_KeepsExistingPreviewAndReportsError(bool afterSafeNamingNote)
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_home_provider_failure_").FullName;
        try
        {
            const string note =
                "Movie title was adjusted for safe file naming: 'Dune/Part One' became 'Dune-Part One'";
            var source = Path.Combine(root, "Dune.2021.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(source, "unchanged");
            var existing = new FileOrganizationResult(
                source,
                null,
                0,
                MediaType.Movie,
                ["No match found from any provider"],
                false,
                Candidates: []);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                output,
                RenameAction.Move,
                [existing]);
            var failed = FileOrganizationResult.Failed(
                source,
                "TMDb returned no data for provider ID 999999.");
            if (afterSafeNamingNote)
                failed = failed with { Warnings = [note, .. failed.Warnings] };
            var preview = new Mock<IRenamePreviewService>();
            preview
                .Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(plan);
            preview.As<IMatchSelectionPreviewService>()
                .Setup(service => service.PreviewSelectedAsync(
                    source,
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(failed);
            var pipeline = new MatchingPipeline([], [CreateExactMovieProvider().Object]);
            var vm = CreateProductionSelectionViewModel(
                preview.Object,
                output,
                pipeline);
            vm.MatchSelectionSelector = (_, _, _) =>
                Task.FromResult<MatchSelection?>(
                    new("TMDb", "999999", mediaType: MediaType.Movie));
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);
            var row = vm.MatchedFiles.Single();
            var originalWarning = row.PreviewWarning;

            await vm.MatchByProviderIdCommand.ExecuteAsync(row);

            vm.MatchedFiles.Should().ContainSingle()
                .Which.Should().BeSameAs(row);
            row.IsMatched.Should().BeFalse();
            row.ProviderId.Should().BeEmpty();
            row.PreviewWarning.Should().Be(originalWarning);
            row.NewFileName.Should().Be(Path.GetFileName(source));
            vm.StatusMessage.Should().Contain("Provider ID preview failed")
                .And.Contain("999999")
                .And.NotContain("adjusted for safe file naming");
            vm.CanApplyRenames.Should().BeFalse();
            (await File.ReadAllTextAsync(source)).Should().Be("unchanged");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_SafeNamingNoteOnly_IsCheckedAndABlockingWarningIsNot()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_note_selection_").FullName;
        try
        {
            // The report's TVmaze case: the trailing dots of "All Good Things..." are removed.
            const string note =
                "Episode title was adjusted for safe file naming: 'All Good Things...' became 'All Good Things'";
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var sources = new[]
                {
                    "FROM.S01E06.Book.74.2160p.MGMP.WEB-DL.DDP5.1.H.265-XEBEC.mkv",
                    "FROM.S01E07.All.Good.Things.2160p.MGMP.WEB-DL.DDP5.1.H.265-XEBEC.mkv",
                    "FROM.S01E08.Broken.Windows.Open.Doors.2160p.MGMP.WEB-DL.DDP5.1.H.265-XEBEC.mkv"
                }
                .Select(name => Path.Combine(root, name))
                .ToArray();
            foreach (var source in sources)
                await File.WriteAllTextAsync(source, "unchanged");
            var plan = CreatePlan(output, RenameAction.Move, sources,
            [
                Path.Combine(output, "FROM - S01E06 - Book 74.mkv"),
                Path.Combine(output, "FROM - S01E07 - All Good Things.mkv"),
                Path.Combine(output, "FROM - S01E08 - Broken Windows, Open Doors.mkv")
            ]);
            plan = plan with
            {
                Items =
                [
                    plan.Items[0] with { MatchConfidence = 0.95f },
                    plan.Items[1] with { MatchConfidence = 0.95f, Warnings = [note] },
                    plan.Items[2] with
                    {
                        MatchConfidence = 0.95f,
                        Warnings = [note, "Episode number could not be confirmed"]
                    }
                ]
            };
            var (vm, _) = CreateViewModel(output, plan);
            vm.AddFiles(sources);

            await vm.MatchCommand.ExecuteAsync(null);

            var rows = sources.Select(source => vm.MatchedFiles.Single(row => row.FilePath == source)).ToArray();
            rows.Should().OnlyContain(row => row.IsReadyPreview);
            rows[0].IsSelected.Should().BeTrue();
            rows[1].IsSelected.Should().BeTrue("a safe file naming note never blocks Apply");
            rows[1].DisplayPreviewNote.Should().Be(note);
            rows[2].IsSelected.Should().BeFalse("a blocking warning still needs the user's review");
            vm.ApplyButtonLabel.Should().Be("Apply (2)");
            vm.FileCountDisplay.Should().Be("3 source files · Ready to Move 2 files · 1 valid unchecked");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchByProviderId_SafeNamingNoteOnly_ChecksTheFixedRowAndKeepsAManualUncheck()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_fix_note_").FullName;
        try
        {
            const string note =
                "Movie title was adjusted for safe file naming: 'Dune/Part One' became 'Dune-Part One'";
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var clean = Path.Combine(root, "Arrival.2016.mkv");
            var unmatched = Path.Combine(root, "Dune.Part.One.2024.mkv");
            await File.WriteAllTextAsync(clean, "unchanged");
            await File.WriteAllTextAsync(unmatched, "unchanged");
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                output,
                RenameAction.Move,
                [
                    new FileOrganizationResult(
                        clean,
                        Path.Combine(output, "Arrival (2016).mkv"),
                        1,
                        MediaType.Movie,
                        [],
                        true,
                        new MatchIdentity(MediaType.Movie, "Arrival", 2016, null, null, null, "TMDb", "329865", ProviderKey: "tmdb")),
                    new FileOrganizationResult(
                        unmatched,
                        null,
                        0,
                        MediaType.Movie,
                        ["No match found from any provider"],
                        false,
                        Candidates: [])
                ]);
            var fixedPreview = new FileOrganizationResult(
                unmatched,
                Path.Combine(output, "Dune-Part One (2024).mkv"),
                1,
                MediaType.Movie,
                [note],
                true,
                new MatchIdentity(MediaType.Movie, "Dune/Part One", 2024, null, null, null, "TMDb", "693134", ProviderKey: "tmdb"));
            var preview = new Mock<IRenamePreviewService>();
            preview
                .Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((IReadOnlyList<string> paths, string _, string _, RenameAction _, CancellationToken _) =>
                    plan with { Items = plan.Items.Where(item => paths.Contains(item.OriginalPath)).ToList() });
            preview.As<IMatchSelectionPreviewService>()
                .Setup(service => service.PreviewSelectedAsync(
                    unmatched,
                    It.IsAny<MatchSelection>(),
                    It.IsAny<string>(),
                    output,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(fixedPreview);
            var pipeline = new MatchingPipeline([], [CreateExactMovieProvider().Object]);
            var vm = CreateProductionSelectionViewModel(preview.Object, output, pipeline);
            vm.MatchSelectionSelector = (_, _, _) =>
                Task.FromResult<MatchSelection?>(new("TMDb", "693134", mediaType: MediaType.Movie));
            vm.AddFiles([clean, unmatched]);
            await vm.MatchCommand.ExecuteAsync(null);
            var cleanRow = vm.MatchedFiles.Single(row => row.FilePath == clean);
            var fixedRow = vm.MatchedFiles.Single(row => row.FilePath == unmatched);
            cleanRow.IsSelected.Should().BeTrue();
            fixedRow.IsSelected.Should().BeFalse();
            cleanRow.IsSelected = false;

            await vm.MatchByProviderIdCommand.ExecuteAsync(fixedRow);

            fixedRow.IsMatched.Should().BeTrue();
            fixedRow.DisplayPreviewNote.Should().Be(note);
            fixedRow.IsSelected.Should().BeTrue("a fixed match with only a safe naming note is ready to apply");
            cleanRow.IsSelected.Should().BeFalse("a refresh never overrides the user's own uncheck");
            vm.ApplyButtonLabel.Should().Be("Apply (1)");
            (await File.ReadAllTextAsync(unmatched)).Should().Be("unchanged");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_SelectedPresetPropagatesDatasourceToPreview()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_preset_datasource_").FullName;
        try
        {
            var source = Path.Combine(root, "Show.S01E01.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(source, "unchanged");
            var preview = new Mock<IRenamePreviewService>();
            var datasourcePreview = preview.As<IDatasourceRenamePreviewService>();
            datasourcePreview
                .Setup(service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { source })),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    "tmdb_tv",
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FileOrganizationPlan(
                    Guid.NewGuid(),
                    output,
                    RenameAction.Move,
                    [FileOrganizationResult.Failed(source, "reviewed")]));
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = output,
                    SeriesRoot = output
                }
            });
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            vm.SelectedPreset = new PresetDefinitionSettings
            {
                Datasource = "tmdb_tv",
                RenamePattern = "{n} - {s00e00}"
            };
            vm.AddFiles([source]);

            await vm.MatchCommand.ExecuteAsync(null);

            datasourcePreview.VerifyAll();
            preview.Verify(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<RenameAction>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
            vm.ActiveMatchMode.Should().Be("episode");
            vm.ActiveDatasourceLabel.Should().Be("TMDB - TV");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchWithDatasourceCommand_SelectsAutoWithoutRunningPreview()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_explicit_auto_").FullName;
        try
        {
            var source = Path.Combine(root, "Show.S01E01.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(source, "unchanged");
            var preview = new Mock<IRenamePreviewService>();
            preview
                .Setup(service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { source })),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FileOrganizationPlan(
                    Guid.NewGuid(),
                    output,
                    RenameAction.Move,
                    [FileOrganizationResult.Failed(source, "reviewed")]));
            var datasourcePreview = preview.As<IDatasourceRenamePreviewService>();
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = output,
                    SeriesRoot = output
                }
            });
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            vm.SelectedPreset = new PresetDefinitionSettings
            {
                Datasource = "tmdb_tv",
                RenamePattern = "{n} - {s00e00}"
            };
            vm.AddFiles([source]);

            await vm.MatchWithDatasourceCommand.ExecuteAsync("auto");

            preview.VerifyNoOtherCalls();
            vm.MatchedFiles.Should().BeEmpty();
            vm.CanApplyRenames.Should().BeFalse();
            vm.ActiveMatchMode.Should().Be("smart");
            vm.ActiveDatasourceLabel.Should().Be("Auto");

            await vm.MatchCommand.ExecuteAsync(null);

            preview.VerifyAll();
            datasourcePreview.Verify(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<RenameAction>(),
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
    [InlineData("tmdb", ProviderAuthMode.ApiKey, "tmdb", "(Configure key in Settings)")]
    [InlineData("imdb-local", ProviderAuthMode.LocalIndex, "imdb-local", "(Download index in Settings)")]
    public async Task MatchWithDatasourceCommand_UnconfiguredProvider_NavigatesToSettings(
        string providerId,
        ProviderAuthMode authMode,
        string settingsSection,
        string recoveryText)
    {
        var provider = new Mock<IMediaMetadataProvider>();
        provider.SetupGet(candidate => candidate.Id).Returns(providerId);
        provider.SetupGet(candidate => candidate.DisplayName).Returns(
            providerId == "tmdb" ? "TMDb" : "Local IMDb");
        provider.SetupGet(candidate => candidate.SupportedKinds).Returns(MediaKinds.Movie);
        provider.SetupGet(candidate => candidate.AuthMode).Returns(authMode);
        provider.SetupGet(candidate => candidate.IsConfigured).Returns(false);
        var navigation = new Mock<INavigationService>();
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var vm = new HomeViewModel(
            null,
            null,
            null,
            null,
            previewService: preview.Object,
            providerRegistry: new MediaProviderRegistry([provider.Object]),
            navigationService: navigation.Object);

        await vm.MatchWithDatasourceCommand.ExecuteAsync(providerId);

        vm.ActiveDatasource.Should().Be("auto");
        vm.StatusMessage.Should().Contain(recoveryText);
        navigation.Verify(
            service => service.NavigateTo("settings", settingsSection),
            Times.Once);
        preview.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MatchWithDatasourceCommand_AfterReview_RemovesStalePlanWithoutMatching()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_datasource_invalidate_").FullName;
        try
        {
            var source = Path.Combine(root, "Show.S01E01.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var destination = Path.Combine(output, "Show - S01E01.mkv");
            await File.WriteAllTextAsync(source, "source");
            var plan = CreatePlan(output, RenameAction.Move, [source], [destination]);
            var (vm, preview) = CreateViewModel(output, plan);
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles[0].IsSelected = true;
            vm.CanApplyRenames.Should().BeTrue();

            await vm.MatchWithDatasourceCommand.ExecuteAsync("tvmaze");

            preview.Verify(
                service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            vm.MatchedFiles.Should().BeEmpty();
            vm.ActiveDatasource.Should().Be("tvmaze");
            vm.CanApplyRenames.Should().BeFalse();
            vm.WorkflowSeverity.Should().NotBe(HomeWorkflowSeverity.Success);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("auto", "Auto")]
    [InlineData("tvmaze", "TVmaze")]
    [InlineData("tvdb", "TheTVDB")]
    [InlineData("tmdb_tv", "TMDB - TV")]
    [InlineData("tmdb", "TMDB - Movies")]
    [InlineData("wikidata", "Wikidata")]
    public async Task MatchWithDatasourceCommand_EverySupportedValueOnlyUpdatesSelector(
        string datasource,
        string label)
    {
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var vm = new HomeViewModel(
            null,
            null,
            null,
            null,
            previewService: preview.Object);

        await vm.MatchWithDatasourceCommand.ExecuteAsync(datasource);

        vm.ActiveDatasource.Should().Be(datasource);
        vm.ActiveDatasourceLabel.Should().Be(label);
        vm.DatasourceButtonLabel.Should().Be($"Datasource: {label}");
        vm.MatchedFiles.Should().BeEmpty();
        vm.CanApplyRenames.Should().BeFalse();
        preview.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MatchWithDatasourceCommand_AutoMatchOptIn_RunsOnlyForEffectiveSwitch()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_auto_datasource_").FullName;
        try
        {
            var source = Path.Combine(root, "Show.S01E01.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(source, "source");
            var preview = new Mock<IRenamePreviewService>();
            preview.As<IDatasourceRenamePreviewService>()
                .Setup(service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { source })),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    "tvmaze",
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FileOrganizationPlan(
                    Guid.NewGuid(),
                    output,
                    RenameAction.Move,
                    [FileOrganizationResult.Failed(source, "reviewed")]));
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = output,
                    SeriesRoot = output
                }
            });
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            vm.AutoMatchOnDatasourceSwitch = true;
            vm.AddFiles([source]);

            await vm.MatchWithDatasourceCommand.ExecuteAsync("tvmaze");
            await vm.MatchWithDatasourceCommand.ExecuteAsync("tvmaze");

            preview.As<IDatasourceRenamePreviewService>().Verify(
                service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    "tvmaze",
                    It.IsAny<CancellationToken>()),
                Times.Once);
            vm.ActiveDatasource.Should().Be("tvmaze");
            vm.ActiveDatasourceLabel.Should().Be("TVmaze");
            vm.MatchedFiles.Should().ContainSingle();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddDroppedPathsAsync_AutoMatchOptIn_RunsOncePerSuccessfulNewFile()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_auto_drop_").FullName;
        try
        {
            var source = Path.Combine(root, "Show.S01E01.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(source, "source");
            var preview = new Mock<IRenamePreviewService>();
            preview
                .Setup(service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { source })),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FileOrganizationPlan(
                    Guid.NewGuid(),
                    output,
                    RenameAction.Move,
                    [FileOrganizationResult.Failed(source, "reviewed")]));
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = output,
                    SeriesRoot = output
                }
            });
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            vm.AutoMatchOnDrop = true;

            await vm.AddDroppedPathsAsync([source]);
            await vm.AddDroppedPathsAsync([source]);

            preview.Verify(
                service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            vm.MatchedFiles.Should().ContainSingle();
            vm.CanApplyRenames.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_FileAddedDuringPreview_DiscardsStaleResult()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_stale_preview_").FullName;
        try
        {
            var first = Path.Combine(root, "First.S01E01.mkv");
            var second = Path.Combine(root, "Second.S01E02.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(second, "second");
            var planReady = new TaskCompletionSource<FileOrganizationPlan>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var preview = new Mock<IRenamePreviewService>();
            preview
                .Setup(service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { first })),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .Returns(planReady.Task);
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = output,
                    SeriesRoot = output
                }
            });
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            vm.AddFiles([first]);

            var matching = vm.MatchCommand.ExecuteAsync(null);
            vm.AddFiles([second]);
            planReady.SetResult(new FileOrganizationPlan(
                Guid.NewGuid(),
                output,
                RenameAction.Move,
                [FileOrganizationResult.Failed(first, "stale")]));
            await matching;

            vm.MatchedFiles.Should().BeEmpty();
            vm.CanApplyRenames.Should().BeFalse();
            vm.StatusMessage.Should().Contain("Files changed while matching");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_LegacyPresetDatasource_RecoversToAutomatic()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_legacy_datasource_").FullName;
        try
        {
            var source = Path.Combine(root, "Legacy.Show.S01E01.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(source, "unchanged");
            var preview = new Mock<IRenamePreviewService>();
            preview
                .Setup(service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { source })),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FileOrganizationPlan(
                    Guid.NewGuid(),
                    output,
                    RenameAction.Move,
                    [FileOrganizationResult.Failed(source, "reviewed")]));
            var datasourcePreview = preview.As<IDatasourceRenamePreviewService>();
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = output,
                    SeriesRoot = output
                }
            });
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            var legacyPreset = new PresetDefinitionSettings
            {
                Name = "Legacy preset",
                Datasource = "anidb",
                RenamePattern = "{n} - {s00e00}"
            };

            vm.SelectedPreset = legacyPreset;
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);

            legacyPreset.Datasource.Should().Be("anidb");
            vm.PresetDatasourceWarning.Should()
                .Contain("anidb")
                .And.Contain("no longer available")
                .And.Contain("Auto");
            vm.ActiveMatchMode.Should().Be("smart");
            vm.ActiveDatasourceLabel.Should().Be("Auto");
            preview.VerifyAll();
            datasourcePreview.Verify(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<RenameAction>(),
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
    public async Task AddExplorerSelectionAsync_MixedSelection_LoadsOnceWithoutAutoMatchOrChanges()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch explorer ");
        try
        {
            var folder = root.CreateSubdirectory("Film & TV");
            var video = Path.Combine(folder.FullName, "Film (2026).mkv");
            var audio = Path.Combine(root.FullName, "--yes.flac");
            await File.WriteAllTextAsync(video, "film");
            await File.WriteAllTextAsync(audio, "audio");
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "notes.txt"), "ignored");
            var preview = new Mock<IRenamePreviewService>();
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings { MoviesRoot = root.FullName, SeriesRoot = root.FullName }
            });
            var vm = new HomeViewModel(null, null, null, NullLogger<HomeViewModel>.Instance, settings.Object, preview.Object)
            {
                AutoMatchOnDrop = true
            };

            (await vm.AddExplorerSelectionAsync([folder.FullName, video, audio])).Should().BeTrue();

            vm.OriginalFiles.Select(row => row.FilePath).Should().BeEquivalentTo([video, audio]);
            vm.MatchedFiles.Should().BeEmpty();
            vm.CanApplyRenames.Should().BeFalse();
            vm.CanMatchFiles.Should().BeTrue();
            preview.VerifyNoOtherCalls();
            File.ReadAllText(video).Should().Be("film");
            File.ReadAllText(audio).Should().Be("audio");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AddExplorerSelectionAsync_MissingFile_ReportsNoSupportedFiles()
    {
        var vm = new HomeViewModel();
        var missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mkv");

        (await vm.AddExplorerSelectionAsync([missing])).Should().BeFalse();

        vm.StatusMessage.Should().Contain("No new supported media files").And.Contain("File Explorer");
        vm.OriginalFiles.Should().BeEmpty();
        vm.IsScanning.Should().BeFalse();
    }

    [Fact]
    public async Task AddExplorerSelectionAsync_UnexpectedSwitch_RejectsEntireSelection()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch explorer ");
        try
        {
            var video = Path.Combine(root.FullName, "Film.mkv");
            await File.WriteAllTextAsync(video, "film");
            var vm = new HomeViewModel(null, null, null, NullLogger<HomeViewModel>.Instance);

            (await vm.AddExplorerSelectionAsync([video, "--confirm"])).Should().BeFalse();

            vm.OriginalFiles.Should().BeEmpty();
            vm.StatusMessage.Should().Contain("No files were added");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AddDroppedPathsAsync_MixedRoots_FiltersUnsupportedFilesAndDeduplicates()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_drop_").FullName;
        try
        {
            var mediaFolder = Directory.CreateDirectory(Path.Combine(root, "media")).FullName;
            var nestedFolder = Directory.CreateDirectory(Path.Combine(mediaFolder, "nested")).FullName;
            var insideMovie = Path.Combine(mediaFolder, "Movie.2025.mkv");
            var nestedEpisode = Path.Combine(nestedFolder, "Show.S01E01.mp4");
            var outsideAudio = Path.Combine(root, "Theme.opus");
            var unsupported = Path.Combine(root, "notes.txt");
            await File.WriteAllTextAsync(insideMovie, "movie");
            await File.WriteAllTextAsync(nestedEpisode, "episode");
            await File.WriteAllTextAsync(outsideAudio, "audio");
            await File.WriteAllTextAsync(unsupported, "notes");
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance);

            await vm.AddDroppedPathsAsync(
            [
                mediaFolder,
                insideMovie,
                outsideAudio,
                unsupported,
                mediaFolder,
                Path.Combine(root, "missing.mkv")
            ]);

            vm.OriginalFiles.Select(file => file.FilePath)
                .Should().BeEquivalentTo([insideMovie, nestedEpisode, outsideAudio]);
            vm.OriginalFiles.Select(file => file.FilePath)
                .Should().OnlyHaveUniqueItems();
            vm.SelectedFolder.Should().Be(mediaFolder);
            vm.IsProcessing.Should().BeFalse();
            vm.IsScanning.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddDroppedPathsAsync_AlreadyLoadedFile_DoesNotAddDuplicate()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_drop_duplicate_").FullName;
        try
        {
            var media = Path.Combine(root, "Movie.mkv");
            await File.WriteAllTextAsync(media, "movie");
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance);
            vm.AddFiles([media]);

            await vm.AddDroppedPathsAsync([root, media, root]);

            vm.OriginalFiles.Should().ContainSingle()
                .Which.FilePath.Should().Be(media);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddDroppedPathsAsync_UnsupportedOnly_ReportsZeroMediaStatus()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_drop_unsupported_").FullName;
        try
        {
            var unsupported = Path.Combine(root, "notes.txt");
            await File.WriteAllTextAsync(unsupported, "notes");
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance);
            var terminalStatus = "No new supported media files were found in the dropped items.";
            var events = new List<string>();
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(HomeViewModel.StatusMessage) &&
                    vm.StatusMessage == terminalStatus)
                {
                    events.Add("terminal");
                }
                else if (args.PropertyName == nameof(HomeViewModel.IsProcessing) &&
                    !vm.IsProcessing)
                {
                    events.Add("idle");
                }
            };

            await vm.AddDroppedPathsAsync([unsupported]);

            vm.OriginalFiles.Should().BeEmpty();
            vm.StatusMessage.Should()
                .Be(terminalStatus);
            vm.IsProcessing.Should().BeFalse();
            vm.IsScanning.Should().BeFalse();
            events.Should().ContainInOrder("terminal", "idle");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefreshAsync_UpdatesTerminalStatusBeforeClearingBusy()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_refresh_").FullName;
        try
        {
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance)
            {
                SelectedFolder = root
            };
            var events = new List<string>();
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(HomeViewModel.StatusMessage) &&
                    vm.StatusMessage == "No files loaded. Add files to begin.")
                {
                    events.Add("terminal");
                }
                else if (args.PropertyName == nameof(HomeViewModel.IsProcessing) &&
                    !vm.IsProcessing)
                {
                    events.Add("idle");
                }
            };

            await vm.RefreshCommand.ExecuteAsync(null);

            vm.StatusMessage.Should().Be("No files loaded. Add files to begin.");
            vm.IsProcessing.Should().BeFalse();
            vm.IsScanning.Should().BeFalse();
            events.Should().ContainInOrder("terminal", "idle");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefreshAsync_OverlappingDrop_KeepsScanningUntilBothScansFinish()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_refresh_drop_").FullName;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            var vm = new HomeViewModel
            {
                SelectedFolder = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName
            };
            var source = await CreateFileAsync(root, "Dropped.mkv");
            var drop = Task.Run(() => vm.AddDroppedPathsAsync(BlockingPath(source, entered, release)));
            try
            {
                entered.Wait(TimeSpan.FromSeconds(60)).Should().BeTrue();
                await vm.RefreshCommand.ExecuteAsync(null);

                vm.IsProcessing.Should().BeTrue();
                vm.IsScanning.Should().BeTrue();
                vm.ShowEmptyState.Should().BeFalse();
            }
            finally
            {
                release.Set();
                await drop.WaitAsync(TimeSpan.FromSeconds(60));
            }

            vm.OriginalFiles.Single().FilePath.Should().Be(source);
            vm.ShellIsBusy.Should().BeFalse();
            vm.CanMatchFiles.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddDroppedPathsAsync_InvalidPath_ReportsErrorStatusWithoutEscaping()
    {
        var vm = new HomeViewModel(
            null,
            null,
            null,
            NullLogger<HomeViewModel>.Instance);

        var action = () => vm.AddDroppedPathsAsync(["invalid\0path"]);

        await action.Should().NotThrowAsync();
        vm.OriginalFiles.Should().BeEmpty();
        vm.StatusMessage.Should()
            .Be("Could not add the dropped items. Check Logs & Diagnostics for details.");
        vm.IsProcessing.Should().BeFalse();
        vm.IsScanning.Should().BeFalse();
    }

    [Fact]
    public async Task AddDroppedPathsAsync_OverlappingBatches_SerializesAndKeepsBusyState()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_drop_overlap_").FullName;
        using var firstEntered = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        using var secondEntered = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        try
        {
            var first = Path.Combine(root, "First.mkv");
            var second = Path.Combine(root, "Second.mp4");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(second, "second");
            var vm = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance);

            var firstTask = Task.Run(() =>
                vm.AddDroppedPathsAsync(
                    BlockingPath(first, firstEntered, releaseFirst)));
            firstEntered.Wait(TimeSpan.FromSeconds(60)).Should().BeTrue();

            var secondTask = vm.AddDroppedPathsAsync(
                BlockingPath(second, secondEntered, releaseSecond));
            releaseFirst.Set();
            await Task.Run(() =>
                secondEntered.Wait(TimeSpan.FromSeconds(60)).Should().BeTrue());

            vm.IsProcessing.Should().BeTrue();
            vm.IsScanning.Should().BeTrue();

            releaseSecond.Set();
            await Task.WhenAll(firstTask, secondTask);

            vm.OriginalFiles.Select(file => file.FilePath)
                .Should().BeEquivalentTo([first, second]);
            vm.IsProcessing.Should().BeFalse();
            vm.IsScanning.Should().BeFalse();
        }
        finally
        {
            releaseFirst.Set();
            releaseSecond.Set();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SourceRemoval_ExplicitKeyIgnoresCheckedSelection()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_checkbox_selection_").FullName;
        try
        {
            var sources = new List<string>();
            for (var index = 1; index <= 3; index++)
            {
                var path = Path.Combine(root, $"source-{index}.mkv");
                await File.WriteAllTextAsync(path, $"payload-{index}");
                sources.Add(path);
            }

            var undo = new Mock<IUndoService>();
            undo.Setup(service => service.CanUndoAsync()).ReturnsAsync(false);
            var vm = new HomeViewModel(
                null,
                undo.Object,
                null,
                NullLogger<HomeViewModel>.Instance);
            vm.AddFiles(sources);

            vm.SelectAllCommand.Execute(null);
            vm.OriginalFiles.Should().OnlyContain(file => file.IsSelected);

            vm.OriginalFiles[1].IsSelected = false;
            vm.RemoveSelectedCommand.Execute(vm.OriginalFiles[0].RowKey);

            vm.OriginalFiles.Select(row => row.FilePath)
                .Should().Equal(sources[1], sources[2]);
            vm.OriginalFiles[0].IsSelected.Should().BeFalse();
            vm.OriginalFiles[1].IsSelected.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ClearFiles_RemovesEveryRowAndLeavesFilesOnDisk()
    {
        // Native review: with 500 rows, Ctrl+A then Delete removed only the focused row and
        // there was no command to empty the list. Delete stays row-scoped; Clear list empties it.
        var root = Directory.CreateTempSubdirectory("mediamatch_home_clear_list_").FullName;
        try
        {
            var sources = new List<string>();
            for (var index = 1; index <= 3; index++)
            {
                var path = Path.Combine(root, $"source-{index}.mkv");
                await File.WriteAllTextAsync(path, $"payload-{index}");
                sources.Add(path);
            }

            var undo = new Mock<IUndoService>();
            undo.Setup(service => service.CanUndoAsync()).ReturnsAsync(false);
            var vm = new HomeViewModel(
                null,
                undo.Object,
                null,
                NullLogger<HomeViewModel>.Instance);
            vm.ClearFilesCommand.CanExecute(null).Should().BeFalse();
            vm.AddFiles(sources);
            vm.ClearFilesCommand.CanExecute(null).Should().BeTrue();

            vm.ClearFilesCommand.Execute(null);

            vm.OriginalFiles.Should().BeEmpty();
            vm.PairedReviewRows.Should().BeEmpty();
            vm.HasFiles.Should().BeFalse();
            vm.ClearFilesCommand.CanExecute(null).Should().BeFalse();
            sources.Should().OnlyContain(path => File.Exists(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemoveCheckedFiles_CheckedRows_RemovesOnlyThoseRowsAndLeavesFilesOnDisk()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_remove_checked_").FullName;
        try
        {
            var vm = CreateHomeViewModel();
            var prompts = 0;
            vm.RemoveFromListPrompt = (_, _) =>
            {
                prompts++;
                return Task.FromResult(new HomeViewModel.RemoveFromListAnswer(Remove: false, DontAskAgain: false));
            };
            vm.CanRemoveFiles.Should().BeFalse();
            vm.RemoveCheckedFilesCommand.CanExecute(null).Should().BeFalse();

            var sources = await AddListFilesAsync(vm, root, 4);
            vm.CanRemoveFiles.Should().BeTrue();
            vm.CheckedFileCount.Should().Be(4, "added files start checked");
            vm.RemoveCheckedFilesLabel.Should().Be("Remove checked files (4)");
            foreach (var row in vm.PairedReviewRows)
                row.IsIncluded = false;
            vm.CheckedFileCount.Should().Be(0);
            vm.RemoveCheckedFilesCommand.CanExecute(null).Should().BeFalse("nothing is checked");

            var changed = new List<string?>();
            vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
            var canExecuteChanged = 0;
            vm.RemoveCheckedFilesCommand.CanExecuteChanged += (_, _) => canExecuteChanged++;
            foreach (var index in new[] { 0, 1, 3 })
                vm.PairedReviewRows[index].IsIncluded = true;

            vm.CheckedFileCount.Should().Be(3);
            vm.RemoveCheckedFilesLabel.Should().Be("Remove checked files (3)");
            changed.Should().Contain([nameof(HomeViewModel.CheckedFileCount), nameof(HomeViewModel.RemoveCheckedFilesLabel)]);
            canExecuteChanged.Should().BePositive();
            vm.RemoveCheckedFilesCommand.CanExecute(null).Should().BeTrue();

            await vm.RemoveCheckedFilesCommand.ExecuteAsync(null);

            prompts.Should().Be(0, "three files or fewer leave the list without a question");
            vm.OriginalFiles.Select(file => file.FilePath).Should().Equal(sources[2]);
            vm.StatusMessage.Should().Be("Removed 3 files from the list. Nothing was deleted from disk.");
            vm.CheckedFileCount.Should().Be(0);
            vm.RemoveCheckedFilesCommand.CanExecute(null).Should().BeFalse();
            vm.FileCountDisplay.Should().Be("1 source file");

            vm.PairedReviewRows.Single().IsIncluded = true;
            await vm.RemoveCheckedFilesCommand.ExecuteAsync(null);

            vm.StatusMessage.Should().Be("Removed 1 file from the list. Nothing was deleted from disk.");
            vm.HasFiles.Should().BeFalse();
            vm.ShowEmptyState.Should().BeTrue();
            vm.CanRemoveFiles.Should().BeFalse();
            vm.ClearFilesCommand.CanExecute(null).Should().BeFalse();
            vm.RemoveCheckedFilesCommand.CanExecute(null).Should().BeFalse();
            sources.Should().OnlyContain(path => File.Exists(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemoveCheckedFiles_MoreThanThreeUnappliedFiles_AsksAndCanSkipTheQuestionForTheSession()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_remove_confirm_").FullName;
        try
        {
            var vm = CreateHomeViewModel();
            var prompts = new List<(int Pending, bool ClearList)>();
            var answers = new Queue<HomeViewModel.RemoveFromListAnswer>(
            [
                new(Remove: false, DontAskAgain: true),
                new(Remove: true, DontAskAgain: true)
            ]);
            vm.RemoveFromListPrompt = (pending, clearList) =>
            {
                prompts.Add((pending, clearList));
                return Task.FromResult(answers.Dequeue());
            };
            await AddListFilesAsync(vm, root, 5);
            vm.SelectAllCommand.Execute(null);
            var status = vm.StatusMessage;

            await vm.RemoveCheckedFilesCommand.ExecuteAsync(null);

            prompts.Should().Equal((5, false));
            vm.OriginalFiles.Should().HaveCount(5, "declining keeps every row");
            vm.StatusMessage.Should().Be(status);

            await vm.RemoveCheckedFilesCommand.ExecuteAsync(null);

            prompts.Should().Equal((5, false), (5, false));
            vm.HasFiles.Should().BeFalse();
            vm.StatusMessage.Should().Be("Removed 5 files from the list. Nothing was deleted from disk.");

            await AddListFilesAsync(vm, Directory.CreateDirectory(Path.Combine(root, "again")).FullName, 5);
            await vm.ClearFilesCommand.ExecuteAsync(null);

            prompts.Should().HaveCount(2, "Don't ask again lasts until Media Match closes");
            vm.HasFiles.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemoveCheckedFiles_ListChangesWhileAsking_RemovesOnlyTheConfirmedRowsStillListed()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_remove_changed_").FullName;
        try
        {
            var vm = CreateHomeViewModel();
            var sources = await AddListFilesAsync(vm, root, 4);
            var later = Path.Combine(root, "later.mkv");
            await File.WriteAllTextAsync(later, "later");
            vm.SelectAllCommand.Execute(null);
            vm.RemoveFromListPrompt = (_, _) =>
            {
                vm.RemoveSelectedCommand.Execute(vm.PairedReviewRows[1].Key);
                vm.AddFiles([later]);
                return Task.FromResult(new HomeViewModel.RemoveFromListAnswer(Remove: true, DontAskAgain: false));
            };

            await vm.RemoveCheckedFilesCommand.ExecuteAsync(null);

            vm.OriginalFiles.Select(file => file.FilePath).Should().Equal(later);
            vm.StatusMessage.Should().Be("Removed 3 files from the list. Nothing was deleted from disk.");
            sources.Should().OnlyContain(path => File.Exists(path));

            var emptied = CreateHomeViewModel();
            await AddListFilesAsync(emptied, Directory.CreateDirectory(Path.Combine(root, "emptied")).FullName, 4);
            emptied.SelectAllCommand.Execute(null);
            emptied.RemoveFromListPrompt = (_, _) =>
            {
                foreach (var key in emptied.PairedReviewRows.Select(row => row.Key).ToArray())
                    emptied.RemoveSelectedCommand.Execute(key);
                return Task.FromResult(new HomeViewModel.RemoveFromListAnswer(Remove: true, DontAskAgain: false));
            };

            await emptied.RemoveCheckedFilesCommand.ExecuteAsync(null);

            emptied.StatusMessage.Should().Be(
                "The list changed while you were deciding, so nothing was removed. Check the files and try again.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ClearFiles_UnappliedWork_AsksFirstThenEmptiesTheListFilterAndNotifications()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_clear_confirm_").FullName;
        try
        {
            var vm = CreateHomeViewModel();
            var notifications = new NotificationService();
            vm.SetNotificationService(notifications);
            var prompts = new List<(int Pending, bool ClearList)>();
            var remove = false;
            vm.RemoveFromListPrompt = (pending, clearList) =>
            {
                prompts.Add((pending, clearList));
                return Task.FromResult(new HomeViewModel.RemoveFromListAnswer(remove, DontAskAgain: false));
            };
            var sources = await AddListFilesAsync(vm, root, 4);

            await vm.ClearFilesCommand.ExecuteAsync(null);

            prompts.Should().Equal((4, true));
            vm.OriginalFiles.Should().HaveCount(4, "declining keeps the list");

            remove = true;
            var clears = notifications.ClearCount;
            await vm.ClearFilesCommand.ExecuteAsync(null);

            prompts.Should().Equal((4, true), (4, true));
            vm.HasFiles.Should().BeFalse();
            vm.ShowEmptyState.Should().BeTrue();
            vm.IsAllReviewFilter.Should().BeTrue();
            vm.FileCountDisplay.Should().Be("0 source files");
            vm.StatusMessage.Should().Be("List cleared. Nothing was deleted from disk. Add files to begin.");
            notifications.ClearCount.Should().BeGreaterThan(clears);
            vm.RenameCommand.CanExecute(null).Should().BeFalse();
            vm.TestPlanCommand.CanExecute(null).Should().BeFalse();
            sources.Should().OnlyContain(path => File.Exists(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static HomeViewModel CreateHomeViewModel()
    {
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.CanUndoAsync()).ReturnsAsync(false);
        return new HomeViewModel(null, undo.Object, null, NullLogger<HomeViewModel>.Instance);
    }

    private static async Task<List<string>> AddListFilesAsync(HomeViewModel vm, string folder, int count)
    {
        var sources = new List<string>();
        for (var index = 1; index <= count; index++)
        {
            var path = Path.Combine(folder, $"source-{index}.mkv");
            await File.WriteAllTextAsync(path, $"payload-{index}");
            sources.Add(path);
        }
        vm.AddFiles(sources);
        return sources;
    }

    [Fact]
    public async Task SourceRows_MirrorMatchedNamesStateForScreenReaders()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_source_status_").FullName;
        try
        {
            var first = Path.Combine(root, "first.mkv");
            var second = Path.Combine(root, "second.mkv");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(second, "second");
            var undo = new Mock<IUndoService>();
            undo.Setup(service => service.CanUndoAsync()).ReturnsAsync(false);
            var vm = new HomeViewModel(null, undo.Object, null, NullLogger<HomeViewModel>.Instance);
            vm.AddFiles([first, second]);
            vm.OriginalFiles.Should().OnlyContain(file => file.SourceStatus == SourceMatchStatus.Pending);

            var matched = new FileItemViewModel
            {
                OriginalFileName = "first.mkv",
                NewFileName = "First (2020).mkv",
                FilePath = first.ToUpperInvariant(),
                MediaType = "Video",
                MatchConfidence = 0.95,
                IsMatched = true
            };
            var unmatched = new FileItemViewModel
            {
                OriginalFileName = "second.mkv",
                NewFileName = "second.mkv",
                FilePath = second,
                MediaType = "Video"
            };
            vm.MatchedFiles.Add(matched);
            vm.MatchedFiles.Add(unmatched);

            vm.OriginalFiles[0].SourceAutomationName.Should().Be(
                $"first.mkv, Video, matched, {0.95:P0} confidence");
            vm.OriginalFiles[1].SourceAutomationName.Should().Be("second.mkv, Video, no match");

            matched.IsMatched = false;
            vm.OriginalFiles[0].SourceStatus.Should().Be(SourceMatchStatus.NoMatch);

            vm.MatchedFiles.Clear();
            vm.OriginalFiles.Should().OnlyContain(file => file.SourceStatus == SourceMatchStatus.Pending);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_CandidateTwo_ReviewsAndAppliesExactCandidateWithoutResearching()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_selection_").FullName;
        try
        {
            var source = Path.Combine(root, "Dune.2021.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(source, "selected-payload");
            var first = new Movie("Dune", 2021, TmdbId: 438631);
            var second = new Movie("Dune", 2021, TmdbId: 2);
            var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
            provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
            provider.As<IProviderIdentity>()
                .SetupGet(candidate => candidate.ProviderId)
                .Returns("tmdb");
            provider
                .Setup(candidate => candidate.SearchAsync(
                    "Dune",
                    2021,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([first, second]);
            provider
                .Setup(candidate => candidate.GetMovieInfoAsync(
                    It.IsAny<Movie>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((Movie movie, CancellationToken _) => movie.TmdbId == 2
                    ? MovieInfo("Exact candidate two", 2021, 2)
                    : MovieInfo(movie.Name, movie.Year, movie.TmdbId!.Value));
            var pipeline = new MatchingPipeline([], [provider.Object]);
            var preview = new RenamePreviewService(pipeline, new ScribanExpressionEngine());
            var vm = CreateProductionSelectionViewModel(preview, output);
            vm.MatchCandidateSelector = (_, candidates) =>
                Task.FromResult<MatchIdentity?>(candidates[1]);
            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles([source]);

            await vm.MatchCommand.ExecuteAsync(null);

            vm.MatchedFiles.Should().ContainSingle();
            vm.MatchedFiles[0].ProviderId.Should().Be("2");
            vm.MatchedFiles[0].NewFileName.Should().Be("Exact candidate two (2021).mkv");
            vm.MatchedFiles[0].IsMatched.Should().BeTrue();
            provider.Verify(
                candidate => candidate.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);

            vm.MatchedFiles[0].IsSelected = true;
            await vm.RenameCommand.ExecuteAsync(null);

            var applied = Path.Combine(output, "Exact candidate two (2021).mkv");
            File.Exists(applied).Should().BeTrue();
            (await File.ReadAllTextAsync(applied)).Should().Be("selected-payload");
            File.Exists(source).Should().BeTrue();
            provider.Verify(
                candidate => candidate.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
            provider.Verify(
                candidate => candidate.GetMovieInfoAsync(
                    It.Is<Movie>(movie => movie.TmdbId == 2),
                    It.IsAny<CancellationToken>()),
                Times.AtLeastOnce);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_UnattendedAmbiguity_RemainsUnappliedWithoutSelection()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_ambiguous_").FullName;
        try
        {
            var source = Path.Combine(root, "Dune.2021.mkv");
            await File.WriteAllTextAsync(source, "unchanged");
            var provider = CreateAmbiguousMovieProvider();
            var pipeline = new MatchingPipeline([], [provider.Object]);
            var preview = new RenamePreviewService(pipeline, new ScribanExpressionEngine());
            var vm = CreateProductionSelectionViewModel(preview, root);
            var notifications = new NotificationService();
            vm.SetNotificationService(notifications);
            vm.AddFiles([source]);

            await vm.MatchCommand.ExecuteAsync(null);

            vm.MatchedFiles.Should().ContainSingle();
            vm.MatchedFiles[0].IsMatched.Should().BeFalse();
            vm.MatchedFiles[0].PreviewWarning.Should().Be(RenamePreviewService.AmbiguousSelectionWarning)
                .And.Contain("Ambiguous");
            vm.FileCountDisplay.Should().Be("1 source file · Ready to Move 0 files · 1 file needs review");
            vm.WorkflowStepTitle.Should().Be("1 file needs a match");
            vm.WorkflowGuidance.Should().Be("Use Choose match on each flagged row to preview its new name.");
            vm.WorkflowSeverity.Should().Be(HomeWorkflowSeverity.Warning);
            notifications.PublishedMessages.Should().BeEmpty("the persistent workflow bar already explains the next action");
            vm.StatusMessage.Should().Be("No files changed.");
            var pair = vm.PairedReviewRows.Single();
            pair.DisplayDestinationFileName.Should().Be("No proposed name yet");
            pair.PreviewDestination.Should().BeEmpty("the original path isn't a proposal");
            pair.DestinationAutomationName.Should().Be("Dune.2021.mkv: no proposed name yet");
            pair.ReviewAutomationName.Should().Contain("Dune.2021.mkv").And.Contain("2 possible matches")
                .And.NotContain(RenamePreviewService.AmbiguousSelectionWarning);
            pair.HasPreviewWarning.Should().BeFalse();
            pair.HasOperation.Should().BeFalse();
            pair.ReviewTone.Should().Be(ProviderStatusTone.Caution);
            vm.ChooseMatchCommand.CanExecute(pair.Review).Should().BeTrue();
            var changes = new List<string?>();
            vm.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
            var candidates = pair.Review!.RetainedCandidates;
            pair.Review.RetainedCandidates = [];
            pair.HasPreviewWarning.Should().BeTrue("a choice without candidates is not actionable");
            changes.Should().Contain(nameof(HomeViewModel.WorkflowSeverity));
            vm.WorkflowSeverity.Should().Be(HomeWorkflowSeverity.Error);
            pair.Review.RetainedCandidates = candidates;
            vm.WorkflowSeverity.Should().Be(HomeWorkflowSeverity.Warning);
            changes.Clear();
            pair.Review.PreviewWarning += "\nA different warning";
            pair.HasPreviewWarning.Should().BeTrue();
            pair.PreviewWarning.Should().EndWith("A different warning");
            pair.ReviewAutomationName.Should().Contain("A different warning");
            changes.Should().Contain(nameof(HomeViewModel.WorkflowSeverity));
            vm.WorkflowSeverity.Should().Be(HomeWorkflowSeverity.Error);
            vm.WorkflowStepTitle.Should().Be("No valid matches");
            vm.StatusMessage.Should().NotContain("select all for Apply");
            vm.CanApplyRenames.Should().BeFalse();
            (await File.ReadAllTextAsync(source)).Should().Be("unchanged");
            provider.Verify(
                candidate => candidate.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(true, "Review required", HomeWorkflowSeverity.Warning)]
    [InlineData(false, "No valid matches", HomeWorkflowSeverity.Error)]
    public async Task MatchCommand_AmbiguityAlongsideAnotherResult_PreservesMixedPlanFeedback(
        bool hasValidMatch, string title, HomeWorkflowSeverity severity)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_mixed_review_").FullName;
        try
        {
            var sources = await CreateSourcesAsync(root, 2);
            var plan = CreatePlan(root, RenameAction.Move, sources,
                [Path.Combine(root, "First.mkv"), Path.Combine(root, "Second.mkv")]);
            var ambiguous = plan.Items[0] with
            {
                Success = false,
                NewPath = null,
                Identity = null,
                Candidates = [plan.Items[0].Identity!, plan.Items[1].Identity!],
                Warnings = [RenamePreviewService.AmbiguousSelectionWarning]
            };
            var other = hasValidMatch ? plan.Items[1] : plan.Items[1] with
            {
                Success = false,
                NewPath = null,
                Identity = null,
                Warnings = ["Invalid pattern: missing title"]
            };
            var preview = CreateInitialThenExactPreview(plan with { Items = [ambiguous, other] },
                new RenamePreviewService(new MatchingPipeline([], []), new ScribanExpressionEngine()));
            var vm = CreateProductionSelectionViewModel(preview.Object, root);
            var notifications = new NotificationService();
            vm.SetNotificationService(notifications);
            vm.AddFiles(sources);

            await vm.MatchCommand.ExecuteAsync(null);

            vm.WorkflowStepTitle.Should().Be(title);
            vm.WorkflowSeverity.Should().Be(severity);
            vm.StatusMessage.Should().Be(hasValidMatch
                ? "1 valid; 1 need review. Only valid rows can be applied."
                : "No valid matches. Resolve or skip the review rows.");
            notifications.PublishedMessages.Should().Equal(vm.StatusMessage);
            var choice = vm.PairedReviewRows[0];
            choice.DisplayDestinationFileName.Should().Be("No proposed name yet");
            choice.DestinationSecondaryDisplay.Should().Be("2 possible matches");
            choice.CanChangeInclusion.Should().BeFalse();
            vm.ChooseMatchCommand.CanExecute(choice.Review).Should().BeTrue();
            var second = vm.PairedReviewRows[1];
            second.HasPreviewWarning.Should().Be(!hasValidMatch);
            if (!hasValidMatch)
                second.PreviewWarning.Should().Contain("Invalid pattern: missing title");
            (await File.ReadAllTextAsync(sources[0])).Should().Be("payload-1");
            (await File.ReadAllTextAsync(sources[1])).Should().Be("payload-2");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ChooseMatchCommand_CancelledAmbiguity_ReopensRetainedCandidatesWithoutApplying()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_choose_again_").FullName;
        try
        {
            var source = Path.Combine(root, "Dune.2021.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(source, "unchanged");
            var provider = CreateAmbiguousMovieProvider();
            var pipeline = new MatchingPipeline([], [provider.Object]);
            var preview = new RenamePreviewService(pipeline, new ScribanExpressionEngine());
            var vm = CreateProductionSelectionViewModel(preview, output, pipeline);
            var selectorCalls = 0;
            var observedStatuses = new List<string>();
            vm.MatchSelectionSelector = (_, candidates, _) =>
            {
                observedStatuses.Add(vm.StatusMessage);
                return Task.FromResult(selectorCalls++ < 2
                    ? null
                    : MatchSelection.FromIdentity(candidates[1]));
            };
            vm.AddFiles([source]);

            await vm.MatchCommand.ExecuteAsync(null);

            var row = vm.MatchedFiles.Should().ContainSingle().Subject;
            row.IsMatched.Should().BeFalse();
            row.RetainedCandidates.Should().HaveCount(2);
            vm.ChooseMatchCommand.CanExecute(row).Should().BeTrue();

            var statusBeforeCancellation = vm.StatusMessage;
            await vm.ChooseMatchCommand.ExecuteAsync(row);

            vm.StatusMessage.Should().Be(statusBeforeCancellation);
            row.RetainedCandidates.Should().HaveCount(2);

            await vm.ChooseMatchCommand.ExecuteAsync(row);

            observedStatuses.Should().OnlyContain(status =>
                status.StartsWith("Waiting for match selection for ", StringComparison.Ordinal));
            row.IsMatched.Should().BeTrue();
            row.ProviderId.Should().Be("2");
            row.IsSelected.Should().BeTrue("the chosen match is clean and ready to apply");
            var pair = vm.PairedReviewRows.Single();
            pair.DisplayDestinationFileName.Should().Be("Dune (2021).mkv");
            pair.PreviewDestination.Should().Be(Path.Combine(output, "Dune (2021).mkv"));
            pair.DestinationSecondaryDisplay.Should().NotContain("possible matches");
            vm.ChooseMatchCommand.CanExecute(row).Should().BeFalse();
            vm.CanApplyRenames.Should().BeTrue();
            (await File.ReadAllTextAsync(source)).Should().Be("unchanged");
            File.Exists(Path.Combine(output, "Dune (2021).mkv")).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_RepeatedAutomaticCancellations_PreserveAllAmbiguousRows()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_cancel_batch_").FullName;
        try
        {
            var firstFolder = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
            var secondFolder = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
            var sources = new[]
            {
                Path.Combine(firstFolder, "Dune.2021.mkv"),
                Path.Combine(secondFolder, "Dune.2021.mkv")
            };
            foreach (var source in sources)
                await File.WriteAllTextAsync(source, source);

            var provider = CreateAmbiguousMovieProvider();
            var pipeline = new MatchingPipeline([], [provider.Object]);
            var preview = new RenamePreviewService(pipeline, new ScribanExpressionEngine());
            var vm = CreateProductionSelectionViewModel(preview, root);
            var selectorCalls = 0;
            vm.MatchSelectionSelector = (_, _, _) =>
            {
                selectorCalls++;
                return Task.FromResult<MatchSelection?>(null);
            };
            vm.AddFiles(sources);
            var firstSource = vm.PairedReviewRows[0];
            var shortcut = new ReviewShortcutOrigin(firstSource, "PairedInclusionCheckBox");

            await vm.MatchCommand.ExecuteAsync(null);
            await vm.MatchCommand.ExecuteAsync(null);

            selectorCalls.Should().Be(4);
            vm.WorkflowStepTitle.Should().Be("2 files need a match");
            vm.StatusMessage.Should().Be("No files changed.");
            vm.PairedReviewRows.Should().OnlyContain(row => row.DestinationSecondaryDisplay == "2 possible matches");
            vm.LastCancelledMatchPath.Should().Be(sources[1],
                "fallback must identify the last cancelled file, not just its non-unique basename");
            vm.PairedReviewRows.Should().OnlyContain(pair => pair.CanChooseMatch && !pair.CanChangeInclusion);
            shortcut.ResolveRow(vm.PairedReviewRows).Should().BeSameAs(firstSource,
                "Ctrl+M must return to the original row even when its checkbox is disabled");
            ReviewShortcutOrigin.FindByCurrentPath(
                    vm.PairedReviewRows.Where(pair => pair.CanChooseMatch), vm.LastCancelledMatchPath!)
                .Should().BeSameAs(vm.PairedReviewRows[1], "button activation recovers the last cancelled row");
            vm.MatchedFiles.Should().HaveCount(2);
            vm.MatchedFiles.Should().OnlyContain(row =>
                row.NeedsReview &&
                row.RetainedCandidates.Count == 2 &&
                !row.IsSelected);
            vm.CanApplyRenames.Should().BeFalse();
            foreach (var source in sources)
                (await File.ReadAllTextAsync(source)).Should().Be(source);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ChooseMatchCommand_DuplicateBasenames_DistinguishesSourcesOnReviewAndReopen()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_duplicate_choice_").FullName;
        try
        {
            const string fileName = "Dune.2021.mkv";
            var first = Directory.CreateDirectory(Path.Combine(root, "first", "Movies")).FullName;
            var second = Directory.CreateDirectory(Path.Combine(root, "second", "Movies")).FullName;
            var sources = new[] { await CreateFileAsync(first, fileName), await CreateFileAsync(second, fileName) };
            var provider = CreateAmbiguousMovieProvider();
            var pipeline = new MatchingPipeline([], [provider.Object]);
            var preview = new RenamePreviewService(pipeline, new ScribanExpressionEngine());
            var vm = CreateProductionSelectionViewModel(preview, root, pipeline);
            var prompts = new List<string>();
            var chooserLabels = new List<string>();
            vm.MatchDialogPresenter = dialog =>
            {
                vm.IsAwaitingMatchSelection.Should().BeTrue();
                vm.WorkflowStepTitle.Should().Be("Waiting for your match selection…",
                    "every prompt, including the second one of a batch, must replace Working");
                prompts.Add(vm.StatusMessage);
                chooserLabels.Add(dialog.FileName);
                return Task.FromResult<MatchSelection?>(null);
            };
            vm.AddFiles(sources);

            await vm.MatchCommand.ExecuteAsync(null);

            vm.PairedReviewRows.Should().HaveCount(2);
            foreach (var source in sources.Reverse())
            {
                var pair = vm.PairedReviewRows.Single(item => item.CurrentPath == source);
                var folder = Path.GetDirectoryName(source)!;
                pair.SourceStatusDisplay.Should().Contain(folder);
                pair.SourceAutomationName.Should().Contain(folder).And.Contain(fileName);
                pair.ReviewAutomationName.Should().Contain(folder).And.Contain("2 possible matches");
                pair.ChooseMatchAutomationName.Should().Contain(folder).And.Contain(fileName);
                pair.PreviewDestination.Should().BeEmpty();
                pair.DestinationAutomationName.Should().Be($"{fileName}: no proposed name yet");
                pair.DestinationSecondaryDisplay.Should().Be("2 possible matches");
                pair.HasPreviewWarning.Should().BeFalse();
                vm.ChooseMatchCommand.CanExecute(pair.Review).Should().BeTrue();
                await vm.ChooseMatchCommand.ExecuteAsync(pair.Review);
            }

            prompts.Should().Equal(sources.Concat(sources.Reverse())
                .Select(path => $"Waiting for match selection for {path}..."));
            chooserLabels.Should().Equal(sources.Concat(sources.Reverse()),
                "the dialog's visible Matches for label must identify the source on both automatic and manual review");
            vm.CanApplyRenames.Should().BeFalse();
            vm.WorkflowStepTitle.Should().Be("2 files need a match");
            vm.MatchDialogPresenter = _ => throw new InvalidOperationException("The dialog could not open.");
            await vm.ChooseMatchCommand.ExecuteAsync(vm.PairedReviewRows[0].Review);
            vm.IsAwaitingMatchSelection.Should().BeFalse("a failed dialog must not leave the page waiting");
            vm.WorkflowStepTitle.Should().Be("2 files need a match");
            vm.StatusMessage.Should().Contain("The dialog could not open.");
            vm.MatchDialogPresenter = dialog =>
            {
                chooserLabels.Add(dialog.FileName);
                return Task.FromResult<MatchSelection?>(null);
            };
            vm.RemoveSelectedCommand.Execute(vm.PairedReviewRows[1].Key);
            var remaining = vm.PairedReviewRows.Single();
            remaining.SourceAutomationName.Should().NotContain(first);
            remaining.ChooseMatchAutomationName.Should().Be($"Choose match for {fileName}");
            await vm.MatchCommand.ExecuteAsync(null);
            chooserLabels.Should().HaveCount(5).And.EndWith(fileName);
            foreach (var source in sources)
                (await File.ReadAllTextAsync(source)).Should().Be(fileName);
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
    public async Task InitialPreview_OccupiedDestination_PopulatesBothComparisonSummaries(bool fromEpisodes, bool metadataDenied)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_initial_comparison_").FullName;
        try
        {
            var source = Path.Combine(root, "Severance.S01E01.mkv");
            var destination = Path.Combine(root, "Pilot.mkv");
            await File.WriteAllTextAsync(source, "incoming");
            await File.WriteAllTextAsync(destination, "disk");
            var plan = CreatePlan(root, RenameAction.Move, [source], [destination]);
            var preview = new Mock<IRenamePreviewService>();
            preview.As<IOptionsRenamePreviewService>()
                .Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), root,
                    RenameAction.Move, It.IsAny<MatchingOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(plan);
            var releaseMetadata = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var info = new Mock<IMediaInfoService>();
            info.Setup(service => service.GetMediaInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(async (string path, CancellationToken ct) =>
                {
                    await releaseMetadata.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
                    if (metadataDenied && path == destination)
                        throw new UnauthorizedAccessException("Cannot inspect the existing video.");
                    return new MediaInfoResult
                    {
                        FilePath = path,
                        VideoStreams = [new Dictionary<string, string>
                        {
                            ["Width"] = path == source ? "1920" : "1280",
                            ["Height"] = path == source ? "1080" : "720"
                        }]
                    };
                });
            var vm = new HomeViewModel(null, null, null, null,
                previewService: preview.Object, mediaInfoService: info.Object);
            vm.AddFiles([source]);

            if (fromEpisodes)
            {
                var handoff = Handoff([source], "Severance", 101, [new Episode("Severance", 1, 1, "Pilot")]);
                (await vm.PreviewEpisodesHandoffAsync(handoff)).Should().BeNull();
            }
            else
            {
                await vm.MatchCommand.ExecuteAsync(null);
            }
            var comparisons = vm.WaitForConflictComparisonsAsync();
            var pending = !comparisons.IsCompleted;
            releaseMetadata.SetResult();
            await comparisons.WaitAsync(TimeSpan.FromSeconds(60));

            var pair = vm.PairedReviewRows.Single();
            pending.Should().BeTrue("the initial preview must track its background comparison, not an empty task list");
            pair.CanResolveConflict.Should().BeTrue();
            pair.IncomingFileSummary.Should().Be("8 B · 1920 × 1080");
            pair.ExistingFileSummary.Should().Be(metadataDenied ? "4 B" : "4 B · 1280 × 720");
            info.Verify(service => service.GetMediaInfoAsync(source, It.IsAny<CancellationToken>()), Times.Once);
            info.Verify(service => service.GetMediaInfoAsync(destination, It.IsAny<CancellationToken>()), Times.Once);
            vm.CanApplyRenames.Should().BeFalse();
            (await File.ReadAllTextAsync(destination)).Should().Be("disk");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WaitForConflictComparisonsAsync_ReadCompletesInline_AppliesResultOnlyWhenPumped()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_comparison_dispatch_").FullName;
        try
        {
            var source = Path.Combine(root, "Severance.S01E01.mkv");
            var destination = Path.Combine(root, "Pilot.mkv");
            await File.WriteAllTextAsync(source, "incoming");
            await File.WriteAllTextAsync(destination, "disk");
            var plan = CreatePlan(root, RenameAction.Move, [source], [destination]);
            var preview = new Mock<IRenamePreviewService>();
            preview.As<IOptionsRenamePreviewService>()
                .Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), root,
                    RenameAction.Move, It.IsAny<MatchingOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(plan);
            // Synchronous continuations: completing this read resumes the comparison inline.
            var existingRead = new TaskCompletionSource<MediaInfoResult?>();
            var existingReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var info = new Mock<IMediaInfoService>();
            info.Setup(service => service.GetMediaInfoAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MediaInfoResult { FilePath = source });
            info.Setup(service => service.GetMediaInfoAsync(destination, It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    existingReadStarted.TrySetResult();
                    return existingRead.Task;
                });

            // Without a synchronization context, the read resumes on whichever thread completes it.
            await Task.Run(async () =>
            {
                var vm = new HomeViewModel(null, null, null, null,
                    previewService: preview.Object, mediaInfoService: info.Object);
                vm.AddFiles([source]);
                await vm.MatchCommand.ExecuteAsync(null);
                var row = vm.MatchedFiles.Single();
                await existingReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));
                var loading = row.ExistingFileSummary;

                existingRead.SetResult(new MediaInfoResult { FilePath = destination });

                row.ExistingFileSummary.Should().Be(loading,
                    "the comparison result belongs to the UI thread, not the thread that finished the read");
                await vm.WaitForConflictComparisonsAsync().WaitAsync(TimeSpan.FromSeconds(60));
                row.IncomingFileSummary.Should().Be("8 B");
                row.ExistingFileSummary.Should().Be("4 B");
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task MatchCommand_CompanionDestinations_OnlyReportOwnCollisionAndBlockWholeUnit(
        bool videoExists, bool subtitleExists)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_occupied_").FullName;
        try
        {
            var source = Path.Combine(root, "Barry.S01E01.mkv");
            var subtitle = Path.Combine(root, "Barry.S01E01.en.srt");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var destination = Path.Combine(output, "Barry - S01E01.mkv");
            var subtitleDestination = Path.Combine(output, "Barry - S01E01.en.srt");
            await File.WriteAllTextAsync(source, "source");
            await File.WriteAllTextAsync(subtitle, "subtitle");
            if (videoExists)
                await File.WriteAllTextAsync(destination, "existing");
            if (subtitleExists)
                await File.WriteAllTextAsync(subtitleDestination, "existing subtitle");
            var plan = CreatePlan(output, RenameAction.Move, [source, subtitle], [destination, destination]);
            var (vm, _) = CreateViewModel(output, plan);
            vm.AddFiles([source, subtitle]);
            var origin = vm.PairedReviewRows.Single(pair => pair.CurrentPath == source);
            var shortcut = new ReviewShortcutOrigin(origin, "PairedInclusionCheckBox");

            await vm.MatchCommand.ExecuteAsync(null);

            vm.MatchedFiles.Should().HaveCount(2);
            var videoRow = vm.MatchedFiles.Single(row => row.FilePath == source);
            var subtitleRow = vm.MatchedFiles.Single(row => row.FilePath == subtitle);
            subtitleRow.NewFileName.Should().Be(Path.GetFileName(subtitleDestination));
            subtitleRow.UnitId.Should().NotBeEmpty().And.Be(videoRow.UnitId);
            var blocked = videoExists || subtitleExists;
            var unitWarning = blocked ? "The reviewed unit has a destination conflict." : string.Empty;
            videoRow.DisplayPreviewWarning.Should().Be(videoExists
                ? $"Destination already exists: {destination}" : unitWarning);
            subtitleRow.DisplayPreviewWarning.Should().Be(subtitleExists
                ? $"Destination already exists: {subtitleDestination}" : unitWarning);
            await vm.WaitForConflictComparisonsAsync();
            videoRow.CanReplaceConflict.Should().Be(videoExists);
            subtitleRow.CanReplaceConflict.Should().Be(subtitleExists);
            vm.DestinationConflictCount.Should().Be(blocked ? 1 : 0);
            if (!blocked)
            {
                vm.MatchedFiles.Should().OnlyContain(row => row.IsMatched && !row.IsConflict);
                vm.CanApplyRenames.Should().BeTrue();
                return;
            }

            vm.MatchedFiles.Should().OnlyContain(row => !row.IsMatched && row.IsConflict);
            var affectedRow = shortcut.ResolveRow(vm.PairedReviewRows);
            affectedRow.Should().BeSameAs(origin);
            origin.CanChangeInclusion.Should().BeFalse();
            origin.ShowMatchActions.Should().BeFalse();
            vm.EditDestinationFileNameCommand.CanExecute(origin.Review).Should().BeTrue();
            FocusReturnPolicy.IsReviewFallback(affectedRow, "EditConflictFileNameButton").Should().BeTrue(
                "Ctrl+M must be able to return to this file after its inclusion checkbox is disabled");
            vm.MatchedCount.Should().Be(0);
            vm.NeedsReviewCount.Should().Be(2);
            vm.WorkflowSeverity.Should().Be(HomeWorkflowSeverity.Error);
            vm.CanApplyRenames.Should().BeFalse();
            if (videoExists)
                (await File.ReadAllTextAsync(destination)).Should().Be("existing");
            if (subtitleExists)
                (await File.ReadAllTextAsync(subtitleDestination)).Should().Be("existing subtitle");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_DuplicateSubtitleDestination_BlocksBothUnitsWithoutBlamingVideos()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_duplicate_").FullName;
        try
        {
            var first = await CreateFileAsync(root, "Barry.S01E01.mkv");
            var second = await CreateFileAsync(root, "Barry.S01E02.mp4");
            var firstSubtitle = await CreateFileAsync(root, "Barry.S01E01.en.srt");
            var secondSubtitle = await CreateFileAsync(root, "Barry.S01E02.en.srt");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var plan = CreatePlan(output, RenameAction.Move, [first, second],
                [Path.Combine(output, "Barry.mkv"), Path.Combine(output, "Barry.mp4")]);
            var (vm, _) = CreateViewModel(output, plan);
            vm.AddFiles([first, firstSubtitle, second, secondSubtitle]);

            await vm.MatchCommand.ExecuteAsync(null);
            await vm.WaitForConflictComparisonsAsync();

            var conflict = $"Destination conflicts with another reviewed row: {Path.Combine(output, "Barry.en.srt")}";
            vm.MatchedFiles.Should().HaveCount(4).And.OnlyContain(row =>
                row.IsConflict && !row.IsMatched && !row.CanReplaceConflict);
            foreach (var row in vm.MatchedFiles)
                row.DisplayPreviewWarning.Should().Be(row.FilePath == firstSubtitle || row.FilePath == secondSubtitle
                    ? conflict : "The reviewed unit has a destination conflict.");
            vm.CanApplyRenames.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenameCommand_LateOccupiedDestination_BlocksApplyWithoutCallingBatch()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_late_occupied_").FullName;
        try
        {
            var source = Path.Combine(root, "Dune.2021.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var destination = Path.Combine(output, "Dune (2021).mkv");
            await File.WriteAllTextAsync(source, "source");
            var plan = CreatePlan(output, RenameAction.Move, [source], [destination]);
            var batch = new Mock<IBatchOperationService>(MockBehavior.Strict);
            var (vm, _) = CreateViewModel(output, plan, batch.Object);
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles[0].IsSelected = true;
            await File.WriteAllTextAsync(destination, "late target");

            await vm.RenameCommand.ExecuteAsync(null);

            batch.VerifyNoOtherCalls();
            vm.MatchedFiles[0].IsMatched.Should().BeFalse();
            vm.MatchedFiles[0].ReviewState.Should().Be(MatchReviewState.Conflict);
            vm.MatchedFiles[0].ShowMatchActions.Should().BeFalse();
            vm.MatchedFiles[0].CanResolveConflict.Should().BeTrue();
            vm.WorkflowSeverity.Should().Be(HomeWorkflowSeverity.Error);
            vm.StatusMessage.Should().Contain("no files were changed");
            (await File.ReadAllTextAsync(source)).Should().Be("source");
            (await File.ReadAllTextAsync(destination)).Should().Be("late target");

            var conflict = vm.MatchedFiles[0];
            vm.SkipReviewedUnitCommand.Execute(conflict);
            conflict.IsSkipped.Should().BeTrue();
            conflict.PreviewWarning.Should().BeEmpty();
            conflict.MatchSelectionAutomationName.Should().Contain("Skipped").And.NotContain("Select match");
            vm.NeedsReviewCount.Should().Be(0);
            vm.WorkflowSeverity.Should().Be(HomeWorkflowSeverity.Informational);
            vm.WorkflowStepTitle.Should().NotBe("No valid matches");
            vm.CanApplyRenames.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UpdateReviewedDestination_ConflictEdit_RevalidatesAndResetsWholeUnit()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_edit_conflict_").FullName;
        try
        {
            var source = Path.Combine(root, "Barry.S01E01.mkv");
            var subtitle = Path.Combine(root, "Barry.S01E01.en.srt");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var destination = Path.Combine(output, "Barry - S01E01.mkv");
            await File.WriteAllTextAsync(source, "source");
            await File.WriteAllTextAsync(subtitle, "subtitle");
            await File.WriteAllTextAsync(destination, "existing");
            var plan = CreatePlan(output, RenameAction.Move, [source], [destination]);
            var (vm, _) = CreateViewModel(output, plan);
            vm.AddFiles([source, subtitle]);
            await vm.MatchCommand.ExecuteAsync(null);

            var primary = vm.MatchedFiles.Single(row => row.FilePath == source);
            primary.ShowMatchActions.Should().BeFalse();
            vm.UpdateReviewedDestination(primary, Path.GetFileName(destination), output).Should().BeFalse();
            vm.MatchedFiles.Single(row => row.FilePath == subtitle)
                .DisplayPreviewWarning.Should().NotContain(".mkv");
            vm.UpdateReviewedDestination(primary, Path.Combine("nested", "invalid.mkv"), output).Should().BeFalse();
            primary.CanResolveConflict.Should().BeTrue();
            vm.UpdateReviewedDestination(
                primary,
                "Barry - S01E01 (new).mkv",
                output).Should().BeTrue();

            primary.ShowMatchActions.Should().BeTrue();
            primary.CanResolveConflict.Should().BeFalse();
            vm.MatchedFiles.Should().HaveCount(2).And.OnlyContain(row => row.IsMatched);
            vm.MatchedFiles.Should().OnlyContain(row => !row.IsSelected);
            vm.MatchedFiles.Single(row => row.FilePath == subtitle)
                .NewFileName.Should().Be("Barry - S01E01 (new).en.srt");
            vm.CanApplyRenames.Should().BeFalse();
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
    public async Task ChooseDestinationFolderCommand_FromSubtitleRow_ValidatesEachFileAtItsOwnDestination(
        bool videoOccupied, bool subtitleOccupied)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_subtitle_folder_").FullName;
        try
        {
            var source = await CreateFileAsync(root, "Barry.S01E01.mkv");
            var subtitle = await CreateFileAsync(root, "Barry.S01E01.en.srt");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var destination = Path.Combine(output, "Barry - S01E01.mkv");
            var subtitleDestination = Path.Combine(output, "Barry - S01E01.en.srt");
            await File.WriteAllTextAsync(subtitleDestination, "existing subtitle");
            var folder = Directory.CreateDirectory(Path.Combine(output, "Season 01")).FullName;
            var videoTarget = Path.Combine(folder, "Barry - S01E01.mkv");
            var subtitleTarget = Path.Combine(folder, "Barry - S01E01.en.srt");
            if (videoOccupied)
                await File.WriteAllTextAsync(videoTarget, "existing video");
            if (subtitleOccupied)
                await File.WriteAllTextAsync(subtitleTarget, "existing subtitle");
            var plan = CreatePlan(output, RenameAction.Move, [source], [destination]);
            var (vm, _) = CreateViewModel(output, plan);
            vm.AddFiles([source, subtitle]);
            await vm.MatchCommand.ExecuteAsync(null);
            var videoRow = vm.MatchedFiles.Single(row => row.FilePath == source);
            var subtitleRow = vm.MatchedFiles.Single(row => row.FilePath == subtitle);
            subtitleRow.DisplayPreviewWarning.Should().Be($"Destination already exists: {subtitleDestination}");
            FileItemViewModel? pickerRow = null;
            vm.DestinationFolderSelector = row =>
            {
                pickerRow = row;
                return Task.FromResult<string?>(folder);
            };

            await vm.ChooseDestinationFolderCommand.ExecuteAsync(subtitleRow);

            pickerRow.Should().BeSameAs(subtitleRow);
            videoRow.NewFileName.Should().Be("Barry - S01E01.mkv");
            videoRow.DisplayPreviewWarning.Should().NotContain(".en.srt");
            subtitleRow.DisplayPreviewWarning.Should().NotContain(".mkv");
            if (videoOccupied)
            {
                videoRow.DisplayPreviewWarning.Should().Contain("This filename already exists: Barry - S01E01.mkv");
                vm.StatusMessage.Should().Be("This filename already exists: Barry - S01E01.mkv");
                videoRow.PreviewDestination.Should().Be(destination);
                subtitleRow.PreviewDestination.Should().Be(subtitleDestination);
                vm.MatchedFiles.Should().OnlyContain(row => !row.IsMatched && row.IsConflict);
                (await File.ReadAllTextAsync(videoTarget)).Should().Be("existing video");
            }
            else if (subtitleOccupied)
            {
                videoRow.PreviewDestination.Should().Be(videoTarget);
                subtitleRow.PreviewDestination.Should().Be(subtitleTarget);
                subtitleRow.DisplayPreviewWarning.Should().Be($"Destination already exists: {subtitleTarget}");
                videoRow.DisplayPreviewWarning.Should().Be("The reviewed unit has a destination conflict.");
                vm.MatchedFiles.Should().OnlyContain(row => !row.IsMatched && row.IsConflict);
                vm.StatusMessage.Should().Be(
                    $"Destination needs review: Destination already exists: {subtitleTarget}");
                (await File.ReadAllTextAsync(subtitleTarget)).Should().Be("existing subtitle");
            }
            else
            {
                videoRow.PreviewDestination.Should().Be(videoTarget);
                subtitleRow.PreviewDestination.Should().Be(subtitleTarget);
                vm.MatchedFiles.Should().OnlyContain(row =>
                    row.IsMatched && !row.IsConflict && string.IsNullOrEmpty(row.PreviewWarning));
            }

            vm.CanApplyRenames.Should().BeFalse();
            File.Exists(source).Should().BeTrue();
            File.Exists(subtitle).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task EditDestinationFileNameCommand_FromSubtitleRow_EditsPrimaryNameAndRevalidatesSubtitle()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_subtitle_name_").FullName;
        try
        {
            var source = await CreateFileAsync(root, "Barry.S01E01.mkv");
            var subtitle = await CreateFileAsync(root, "Barry.S01E01.en.srt");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var destination = Path.Combine(output, "Barry - S01E01.mkv");
            await File.WriteAllTextAsync(Path.Combine(output, "Barry - S01E01.en.srt"), "existing subtitle");
            var occupiedRename = Path.Combine(output, "Barry - S01E01 (taken).en.srt");
            await File.WriteAllTextAsync(occupiedRename, "existing subtitle");
            var plan = CreatePlan(output, RenameAction.Move, [source], [destination]);
            var (vm, _) = CreateViewModel(output, plan);
            vm.AddFiles([source, subtitle]);
            await vm.MatchCommand.ExecuteAsync(null);
            var videoRow = vm.MatchedFiles.Single(row => row.FilePath == source);
            var subtitleRow = vm.MatchedFiles.Single(row => row.FilePath == subtitle);
            vm.GetDestinationFileNameValidationError(subtitleRow, subtitleRow.PreviewDestinationFileName)
                .Should().Be("This reviewed destination is no longer available.");
            vm.UpdateReviewedDestination(subtitleRow, subtitleRow.PreviewDestinationFileName, output)
                .Should().BeFalse();
            videoRow.NewFileName.Should().Be("Barry - S01E01.mkv");
            var editedRows = new List<FileItemViewModel>();
            var suffix = " (taken)";
            vm.DestinationFileNameEditor = row =>
            {
                editedRows.Add(row);
                vm.GetDestinationFileNameValidationError(row, row.PreviewDestinationFileName)
                    .Should().BeEmpty();
                return Task.FromResult<string?>(
                    Path.GetFileNameWithoutExtension(row.PreviewDestinationFileName) + suffix +
                    Path.GetExtension(row.PreviewDestinationFileName));
            };

            await vm.EditDestinationFileNameCommand.ExecuteAsync(subtitleRow);

            editedRows.Should().Equal(videoRow);
            videoRow.PreviewDestination.Should().Be(Path.Combine(output, "Barry - S01E01 (taken).mkv"));
            subtitleRow.PreviewDestination.Should().Be(occupiedRename);
            subtitleRow.DisplayPreviewWarning.Should().Be($"Destination already exists: {occupiedRename}");
            videoRow.DisplayPreviewWarning.Should().Be("The reviewed unit has a destination conflict.");

            // Only the subtitle collides, yet the shared name must clear the whole unit.
            vm.SuggestAvailableDestinationFileName(videoRow, "Barry - S01E01.mkv").Should().Be("Barry - S01E01 (1).mkv");
            vm.SuggestAvailableDestinationFileName(videoRow, "Barry - S01E01 (free).mkv").Should().BeNull();
            vm.SuggestAvailableDestinationFileName(videoRow, "Barry: S01E01?.mkv/").Should().BeNull();
            videoRow.NewFileName.Should().Be("Barry - S01E01 (taken).mkv", "a suggestion must not apply itself");

            suffix = " (new)";
            await vm.EditDestinationFileNameCommand.ExecuteAsync(subtitleRow);

            editedRows.Should().Equal(videoRow, videoRow);
            videoRow.NewFileName.Should().Be("Barry - S01E01 (taken) (new).mkv");
            subtitleRow.NewFileName.Should().Be("Barry - S01E01 (taken) (new).en.srt");
            vm.MatchedFiles.Should().OnlyContain(row => row.IsMatched && string.IsNullOrEmpty(row.PreviewWarning));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenameCommand_MissingUnitSource_BlocksSiblingWithoutDestinationConflict(bool videoMissing)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_missing_source_").FullName;
        try
        {
            var source = await CreateFileAsync(root, "Barry.S01E01.mkv");
            var subtitle = await CreateFileAsync(root, "Barry.S01E01.en.srt");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var destination = Path.Combine(output, "Barry - S01E01.mkv");
            var plan = CreatePlan(output, RenameAction.Move, [source], [destination]);
            var batch = new Mock<IBatchOperationService>(MockBehavior.Strict);
            var (vm, _) = CreateViewModel(output, plan, batch.Object);
            vm.AddFiles([source, subtitle]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles.Should().HaveCount(2).And.OnlyContain(row => row.IsMatched);
            vm.MatchedFiles.Single(row => row.FilePath == source).IsSelected = true;
            var missing = videoMissing ? source : subtitle;
            var sibling = videoMissing ? subtitle : source;
            File.Delete(missing);

            await vm.RenameCommand.ExecuteAsync(null);

            var missingRow = vm.MatchedFiles.Single(row => row.FilePath == missing);
            var siblingRow = vm.MatchedFiles.Single(row => row.FilePath == sibling);
            missingRow.DisplayPreviewWarning.Should().Be($"Reviewed source is missing: {missing}");
            siblingRow.DisplayPreviewWarning.Should().Be("The reviewed unit could not be validated.");
            vm.MatchedFiles.Should().OnlyContain(row =>
                !row.IsMatched && !row.IsConflict && !row.CanResolveConflict);
            vm.DestinationConflictCount.Should().Be(0);
            vm.HasDestinationConflicts.Should().BeFalse();
            vm.CanApplyRenames.Should().BeFalse();
            File.Exists(sibling).Should().BeTrue();
            Directory.EnumerateFileSystemEntries(output).Should().BeEmpty();
            if (videoMissing)
                return;

            vm.UpdateReviewedDestination(siblingRow, "Barry - S01E01 (new).mkv", output).Should().BeTrue();
            siblingRow.IsMatched.Should().BeTrue();
            siblingRow.PreviewWarning.Should().BeEmpty();
            vm.MatchedFiles.Should().NotContain(row => row.FilePath == missing);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UpdateReviewedDestination_SafeNamingNoteThenMissingSource_ReportsTheActualError()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_edit_note_").FullName;
        try
        {
            const string note =
                "Episode title was adjusted for safe file naming: 'Cat's in the Bag...' became 'Cat's in the Bag'";
            var source = Path.Combine(root, "Breaking.Bad.S01E02.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            await File.WriteAllTextAsync(source, "source");
            var plan = CreatePlan(output, RenameAction.Move, [source],
                [Path.Combine(output, "Breaking Bad - S01E02 - Cat's in the Bag.mkv")]);
            plan = plan with { Items = [plan.Items[0] with { Warnings = [note] }] };
            var (vm, _) = CreateViewModel(output, plan);
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);
            var pair = vm.PairedReviewRows.Single();
            pair.HasPreviewNote.Should().BeTrue();
            pair.HasPreviewWarning.Should().BeFalse();
            File.Delete(source);

            vm.UpdateReviewedDestination(pair.Review!, "Renamed.mkv", output).Should().BeFalse();

            vm.StatusMessage.Should().Be($"Destination needs review: Reviewed source is missing: {source}");
            pair.PreviewWarning.Should().Be($"Reviewed source is missing: {source}");
            pair.PreviewNote.Should().Be(note);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenameCommand_SafeNamingNoteThenDestinationTakenBeforeApply_ShowsTheActualErrorAndKeepsTheNote()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_apply_note_").FullName;
        try
        {
            const string note =
                "Episode title was adjusted for safe file naming: 'Cat's in the Bag...' became 'Cat's in the Bag'";
            var source = Path.Combine(root, "Breaking.Bad.S01E02.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var destination = Path.Combine(output, "Breaking Bad - S01E02 - Cat's in the Bag.mkv");
            await File.WriteAllTextAsync(source, "source");
            var plan = CreatePlan(output, RenameAction.Move, [source], [destination]);
            plan = plan with { Items = [plan.Items[0] with { Warnings = [note] }] };
            var organization = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem());
            var racingOrganization = new Mock<IFileOrganizationService>(MockBehavior.Strict);
            racingOrganization
                .Setup(service => service.ApplyAsync(
                    It.IsAny<FileOrganizationPlan>(),
                    It.IsAny<CancellationToken>()))
                .Returns(async (FileOrganizationPlan approved, CancellationToken ct) =>
                {
                    // Another process takes the destination after review but before the apply preflight.
                    await File.WriteAllTextAsync(destination, "competitor", ct);
                    return await organization.ApplyAsync(approved, ct);
                });
            var (vm, _) = CreateViewModel(
                output,
                plan,
                new BatchOperationService(racingOrganization.Object));
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles.Single().IsSelected = true;

            await vm.RenameCommand.ExecuteAsync(null);

            racingOrganization.VerifyAll();
            var error = $"Destination already exists: {destination}";
            var pair = vm.PairedReviewRows.Single();
            pair.HasPreviewWarning.Should().BeTrue();
            pair.PreviewWarning.Should().Be(error);
            pair.HasPreviewNote.Should().BeTrue();
            pair.PreviewNote.Should().Be(note);
            pair.Review!.AutomationName.Should()
                .Contain(", warning: " + error)
                .And.EndWith(", note: " + note);
            (await File.ReadAllTextAsync(source)).Should().Be("source");
            (await File.ReadAllTextAsync(destination)).Should().Be("competitor");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenameCommand_CompanionOnlyFailure_DemotesEntireUnitAndClearsGreenState()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_companion_failure_").FullName;
        try
        {
            var source = Path.Combine(root, "Barry.S01E01.mkv");
            var subtitle = Path.Combine(root, "Barry.S01E01.en.srt");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var destination = Path.Combine(output, "Barry - S01E01.mkv");
            await File.WriteAllTextAsync(source, "source");
            await File.WriteAllTextAsync(subtitle, "subtitle");
            var plan = CreatePlan(output, RenameAction.Move, [source], [destination]);
            var batch = new Mock<IBatchOperationService>(MockBehavior.Strict);
            batch.Setup(service => service.ExecuteAsync(
                    It.Is<FileOrganizationPlan>(candidate =>
                        candidate.Items.Count == 2),
                    It.IsAny<IProgress<BatchProgress>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new BatchJob
                {
                    Status = BatchStatus.Failed,
                    CompletedCount = 1,
                    FailedCount = 1,
                    Files =
                    [
                        new BatchFileItem
                        {
                            FilePath = source,
                            NewPath = destination,
                            Status = BatchFileStatus.Success
                        },
                        new BatchFileItem
                        {
                            FilePath = subtitle,
                            Status = BatchFileStatus.Failed,
                            Error = "Companion destination is occupied."
                        }
                    ]
                });
            var (vm, _) = CreateViewModel(output, plan, batch.Object);
            vm.AddFiles([source, subtitle]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.PairedReviewRows.Should().HaveCount(2);
            vm.PairedReviewRows.Should().OnlyContain(pair =>
                pair.Source != null &&
                pair.Review != null &&
                pair.Source.RowId == pair.Review.RowId &&
                pair.Key == pair.Source.RowKey);
            vm.PairedReviewRows.Select(pair => pair.Source!.FilePath)
                .Should().BeEquivalentTo(source, subtitle);
            vm.MatchedFiles.Single(row => row.FilePath == source).IsSelected = true;

            await vm.RenameCommand.ExecuteAsync(null);

            batch.VerifyAll();
            vm.MatchedFiles.Should().OnlyContain(row => !row.IsMatched && !row.IsSelected);
            vm.MatchedFiles.Single(row => row.FilePath == source)
                .PreviewWarning.Should().Be("The reviewed unit could not be applied.");
            vm.MatchedFiles.Single(row => row.FilePath == subtitle)
                .PreviewWarning.Should().Be("Companion destination is occupied.");
            var videoRow = vm.MatchedFiles.Single(row => row.FilePath == source);
            videoRow.NeedsReview.Should().BeTrue();
            videoRow.IsConflict.Should().BeFalse("the video's own destination was free; only its companion failed");
            var subtitleRow = vm.MatchedFiles.Single(row => row.FilePath == subtitle);
            subtitleRow.NeedsReview.Should().BeTrue();
            subtitleRow.IsConflict.Should().BeTrue();
            vm.MatchedCount.Should().Be(0);
            vm.ApplyScope.Should().Be(new HomeApplyScope(
                Checked: 0,
                ValidUnchecked: 0,
                Conflicts: 1,
                OtherNeedsReview: 1,
                Skipped: 0,
                AlreadyOrganized: 0,
                Completed: 0));
            vm.FileCountDisplay.Should().Be(
                "2 source files · Ready to Move 0 files · 1 conflict needs review · 1 file needs review");
            vm.StatusMessage.Should().Be("Batch operation failed.");
            vm.WorkflowStepTitle.Should().Be("Apply failed");
            vm.WorkflowSeverity.Should().Be(HomeWorkflowSeverity.Error);
            vm.HasCompletedBatch.Should().BeFalse();
            vm.MatchedFiles.Should().OnlyContain(row => !row.IsCompleted);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UndoLastCommand_Confirm_RevertsOnlyExactCompletedBatch()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_exact_undo_").FullName;
        try
        {
            var source = Path.Combine(root, "source-b.mkv");
            var destination = Path.Combine(root, "output-b.mkv");
            await File.WriteAllTextAsync(source, "source");
            var plan = CreatePlan(root, RenameAction.Copy, [source], [destination]);
        var olderSession = Guid.NewGuid();
        var older = new UndoEntry(
            @"C:\source-a.mkv",
            @"C:\output\a.mkv",
            DateTimeOffset.UtcNow.AddMinutes(-2),
            MediaType.Movie,
            SessionId: olderSession,
            Action: RenameAction.Copy);
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.RecordAsync(
                It.IsAny<IReadOnlyList<UndoEntry>>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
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
        HistorySessionViewModel? confirmed = null;
        var (vm, _) = CreateViewModel(root, plan, batch.Object, undo.Object);
        vm.ConfirmUndoSessionOverride = session =>
            {
                confirmed = session;
                return Task.FromResult(true);
            };
        vm.SelectedRenameActionIndex = 1;
        vm.AddFiles([source]);
        await vm.MatchCommand.ExecuteAsync(null);
        vm.MatchedFiles[0].IsSelected = true;
        await vm.RenameCommand.ExecuteAsync(null);
        vm.CompletedBatchId.Should().NotBeNull();
        var completedBatchId = vm.CompletedBatchId!.Value;
        var completed = new UndoEntry(
            source,
            destination,
            DateTimeOffset.UtcNow,
            MediaType.Movie,
            SessionId: completedBatchId,
            Action: RenameAction.Copy);
        undo.Setup(service => service.GetJournalAsync()).ReturnsAsync([older, completed]);
        undo.Setup(service => service.UndoSessionAsync(completedBatchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult(
            [
                new UndoEntryResult(
                    completed.EntryId,
                    completed.OriginalPath,
                    completed.NewPath,
                    true,
                    "Copy destination removed.")
            ]));

        await vm.UndoLastCommand.ExecuteAsync(null);

        confirmed.Should().NotBeNull();
        confirmed!.SessionId.Should().Be(completedBatchId);
        HistoryViewModel.FormatRevertEffects(confirmed.DisplayEntries).Should()
            .Contain("Deletes the copied files").And.Contain("originals unchanged");
        undo.Verify(
            service => service.UndoSessionAsync(completedBatchId, It.IsAny<CancellationToken>()),
            Times.Once);
        undo.Verify(
            service => service.UndoSessionAsync(olderSession, It.IsAny<CancellationToken>()),
            Times.Never);
        undo.Verify(
            service => service.UndoAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
        vm.LastUndoResults.Should().ContainSingle().Which.Should().Contain("Reverted");
        vm.StatusMessage.Should().Be("Reverted 1 file.");
        vm.HasCompletedBatch.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UndoLastCommand_OlderJournalOnly_DoesNotGuessLatestSession()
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
        var vm = new HomeViewModel(null, undo.Object, null, NullLogger<HomeViewModel>.Instance);

        await vm.UndoLastCommand.ExecuteAsync(null);

        undo.Verify(
            service => service.UndoSessionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
        undo.Verify(service => service.GetJournalAsync(), Times.Never);
        vm.CanUndoLast.Should().BeFalse();
    }

    [Fact]
    public async Task UndoLastCommand_Copy_RevertsExactDestinationAndPreservesSources()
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
            var sourceHash = Convert.ToHexString(
                SHA256.HashData(await File.ReadAllBytesAsync(sourceB)));
            var sessionA = Guid.NewGuid();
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
            var plan = CreatePlan(root, RenameAction.Copy, [sourceB], [destinationB]);
            var audit = new RenameAuditLog(root);
            var (vm, _) = CreateViewModel(root, plan, undoService: undo, auditLog: audit);
            var confirmedSession = Guid.Empty;
            vm.ConfirmUndoSessionOverride = session =>
            {
                confirmedSession = session.SessionId;
                return Task.FromResult(true);
            };
            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles([sourceA, sourceB]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles.Single(row => row.FilePath == sourceB).IsSelected = true;
            await vm.TestPlanCommand.ExecuteAsync(null);
            File.Exists(audit.FilePath).Should().BeFalse();
            await vm.RenameCommand.ExecuteAsync(null);
            vm.CompletedBatchId.Should().NotBeNull();
            var completedBatchId = vm.CompletedBatchId!.Value;

            await vm.UndoLastCommand.ExecuteAsync(null);

            File.Exists(destinationA).Should().BeTrue();
            File.Exists(destinationB).Should().BeFalse();
            File.Exists(sourceA).Should().BeTrue();
            File.Exists(sourceB).Should().BeTrue();
            Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(sourceB)))
                .Should().Be(sourceHash);
            (await undo.GetJournalAsync()).Should()
                .ContainSingle(entry => entry.SessionId == sessionA);
            confirmedSession.Should().NotBeEmpty();
            confirmedSession.Should().Be(completedBatchId);
            vm.StatusMessage.Should().Be("Reverted 1 file.");
            var records = (await File.ReadAllLinesAsync(audit.FilePath))
                .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            records.Select(record => record.GetProperty("event").GetString()).Should().Equal("apply", "undo");
            records.Select(record => record.GetProperty("items")[0].GetProperty("result").GetString())
                .Should().Equal("applied", "undone");
            records.Select(record => record.GetProperty("items")[0].GetProperty("from").GetString())
                .Should().Equal("source-b.mkv", "destination-b.mkv");
            foreach (var record in records)
            {
                record.GetProperty("host").GetString().Should().Be("gui");
                record.GetProperty("batchId").GetGuid().Should().Be(completedBatchId);
                record.GetProperty("exitCode").GetInt32().Should().Be(0);
                record.GetProperty("items").GetArrayLength().Should().Be(1);
                record.GetProperty("items")[0].GetProperty("action").GetString().Should().Be("copy");
            }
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
            vm.SetReviewedFilesSelected(false);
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
            vm.WorkflowStepTitle.Should().Be("Completed");
            vm.WorkflowGuidance.Should().Contain("applied");
            vm.CompletedBatchId.Should().NotBeNull();
            vm.HasCompletedBatch.Should().BeTrue();
            vm.CanUndoLast.Should().BeTrue();
            vm.CompletedBatchSummary.Should().Be("Copied: 2 files");
            vm.MatchedFiles[0].IsCompleted.Should().BeTrue();
            vm.MatchedFiles[1].IsCompleted.Should().BeFalse();
            vm.MatchedFiles[2].IsCompleted.Should().BeTrue();
            vm.OriginalFiles.Select(file => file.FilePath).Should().Equal(sources);

            await vm.MatchCommand.ExecuteAsync(null);
            vm.HasCompletedBatch.Should().BeFalse();
            vm.CanUndoLast.Should().BeFalse();
            vm.CompletedBatchId.Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenameCommand_ReaddRematchAfterTwoMoves_PreservesIndependentRowIdentity()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_row_identity_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var destinations = new[]
            {
                Path.Combine(output, "matched-1.mkv"),
                Path.Combine(output, "matched-2.mkv"),
                Path.Combine(output, "matched-3.mkv")
            };
            await File.WriteAllTextAsync(source, "first");
            var previewNumber = 0;
            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((
                    IReadOnlyList<string> paths,
                    string _,
                    string outputRoot,
                    RenameAction action,
                    CancellationToken _) =>
                {
                    var destination = destinations[previewNumber++];
                    return CreatePlan(outputRoot, action, paths, [destination]);
                });
            var undo = new Mock<IUndoService>();
            undo.Setup(service => service.CanUndoAsync()).ReturnsAsync(false);
            undo.Setup(service => service.RecordAsync(
                    It.IsAny<IReadOnlyList<UndoEntry>>(),
                    It.IsAny<Guid>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = output,
                    SeriesRoot = output
                }
            });
            var batch = new BatchOperationService(
                new FileOrganizationService(
                    preview.Object,
                    new PhysicalFileSystem()));
            var vm = new HomeViewModel(
                batch,
                undo.Object,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);

            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);
            var firstSource = vm.OriginalFiles.Single();
            var firstKey = firstSource.RowKey;
            vm.PairedReviewRows.Single().Review!.RowId.Should().Be(firstSource.RowId);
            await vm.RenameCommand.ExecuteAsync(null);
            firstSource.FilePath.Should().Be(destinations[0]);
            File.Exists(source).Should().BeFalse();

            await File.WriteAllTextAsync(source, "second");
            vm.AddFiles([source, source]);
            vm.OriginalFiles.Should().HaveCount(2);
            var secondSource = vm.OriginalFiles.Single(row =>
                row.FilePath == source);
            var secondKey = secondSource.RowKey;
            firstSource.IsSelected.Should().BeFalse();
            secondSource.IsSelected.Should().BeTrue();
            vm.PairedReviewRows.Select(pair => pair.Key)
                .Should().OnlyHaveUniqueItems();

            await vm.MatchCommand.ExecuteAsync(null);
            vm.PairedReviewRows.Single(pair => pair.Source == secondSource)
                .Review!.RowId.Should().Be(secondSource.RowId);
            await vm.RenameCommand.ExecuteAsync(null);
            secondSource.FilePath.Should().Be(destinations[1]);
            File.Exists(source).Should().BeFalse();

            await File.WriteAllTextAsync(source, "third");
            vm.AddFiles([source, source]);
            vm.OriginalFiles.Should().HaveCount(3);
            var thirdSource = vm.OriginalFiles.Single(row =>
                row.FilePath == source);
            var thirdKey = thirdSource.RowKey;
            new[] { firstKey, secondKey, thirdKey }.Should().OnlyHaveUniqueItems();
            firstSource.IsSelected.Should().BeFalse();
            secondSource.IsSelected.Should().BeFalse();
            thirdSource.IsSelected.Should().BeTrue();
            vm.OriginalFiles.Single(row => row.RowId == firstSource.RowId)
                .CurrentPath.Should().Be(destinations[0]);
            vm.OriginalFiles.Single(row => row.RowId == secondSource.RowId)
                .CurrentPath.Should().Be(destinations[1]);

            vm.RemoveSelectedCommand.Execute(thirdKey);
            vm.OriginalFiles.Select(row => row.RowId)
                .Should().BeEquivalentTo([firstSource.RowId, secondSource.RowId]);
            firstSource.IsSelected.Should().BeFalse();
            secondSource.IsSelected.Should().BeFalse();
            File.Exists(destinations[0]).Should().BeTrue();
            File.Exists(destinations[1]).Should().BeTrue();

            await File.WriteAllTextAsync(source, "fourth");
            vm.AddFiles([source]);
            var fourthSource = vm.OriginalFiles.Single(row =>
                row.FilePath == source);
            await vm.MatchCommand.ExecuteAsync(null);
            var fourthPair = vm.PairedReviewRows.Single(pair =>
                pair.Source == fourthSource);
            fourthPair.Review.Should().NotBeNull();
            fourthPair.Key.Should().Be(fourthSource.RowKey);
            fourthPair.Review!.RowId.Should().Be(fourthSource.RowId);
            fourthPair.CurrentPath.Should().Be(source);
            fourthPair.PreviewDestination.Should().Be(destinations[2]);
            vm.PairedReviewRows.Select(pair => pair.Key)
                .Should().OnlyHaveUniqueItems();
            File.ReadAllText(destinations[0]).Should().Be("first");
            File.ReadAllText(destinations[1]).Should().Be("second");
            File.ReadAllText(source).Should().Be("fourth");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenameCommand_MoveAcrossFolders_TracksCurrentPathsAndClearsOnlyCompleted()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_move_completed_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var sources = await CreateSourcesAsync(root, 3);
            var destinations = new[]
            {
                Path.Combine(output, "Movies", "One.mkv"),
                Path.Combine(output, "Movies", "Two.mkv"),
                Path.Combine(output, "Series", "Three.mkv")
            };
            var plan = CreatePlan(output, RenameAction.Move, sources, destinations);
            var (vm, _) = CreateViewModel(output, plan);
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles.Should().OnlyContain(row => row.IsSelected);
            vm.PairedReviewRows[1].IsReviewSelected = false;

            await vm.RenameCommand.ExecuteAsync(null);

            vm.MatchedFiles[0].IsCompleted.Should().BeTrue();
            vm.MatchedFiles[1].IsPendingPreview.Should().BeTrue();
            vm.MatchedFiles[2].IsCompleted.Should().BeTrue();
            vm.MatchedFiles[0].DisplayDestination.Should().Be(destinations[0]);
            vm.MatchedFiles[2].DisplayDestination.Should().Be(destinations[2]);
            vm.PairedReviewRows.Should().HaveCount(3);
            vm.PairedReviewRows[0].CurrentFileName.Should().Be("One.mkv");
            vm.PairedReviewRows[0].DestinationSecondaryDisplay.Should().Be(destinations[0]);
            vm.PairedReviewRows[0].ShowMatchActions.Should().BeFalse();
            vm.PairedReviewRows[0].IsReviewMatched.Should().BeFalse();
            vm.FileCountDisplay.Should().Be(
                "3 source files · Ready to Move 0 files · 1 valid unchecked · 2 completed");
            vm.OriginalFiles.Select(row => row.FilePath).Should().Equal(
                destinations[0],
                sources[1],
                destinations[2]);
            File.Exists(sources[0]).Should().BeFalse();
            File.Exists(sources[1]).Should().BeTrue();
            File.Exists(sources[2]).Should().BeFalse();

            string? opened = null;
            vm.FolderOpener = folder =>
            {
                opened = folder;
                return Task.FromResult(true);
            };
            await vm.OpenCompletedFolderCommand.ExecuteAsync(null);
            opened.Should().Be(output);

            vm.ClearCompletedCommand.Execute(null);

            vm.HasCompletedBatch.Should().BeFalse();
            vm.PairedReviewRows.Should().ContainSingle()
                .Which.Key.Should().Be(vm.OriginalFiles[0].RowKey);
            vm.MatchedFiles.Should().ContainSingle()
                .Which.FilePath.Should().Be(sources[1]);
            vm.OriginalFiles.Should().ContainSingle()
                .Which.FilePath.Should().Be(sources[1]);
            vm.WorkflowStepTitle.Should().Be("New preview required");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TestPlanCommand_PreservesTransferSelectionReviewedPlanAndFiles()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_test_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var sources = await CreateSourcesAsync(root, 3);
            var destinations = Enumerable.Range(1, 3)
                .Select(index => Path.Combine(output, $"Series.S01E0{index}.mkv"))
                .ToArray();
            var plan = CreatePlan(output, RenameAction.Move, sources, destinations);
            var (vm, preview) = CreateViewModel(output, plan);

            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            foreach (var matched in vm.MatchedFiles)
                matched.IsSelected = true;

            await vm.TestPlanCommand.ExecuteAsync(null);

            vm.MatchedFiles.Select(file => file.NewFileName)
                .Should().OnlyHaveUniqueItems();
            destinations.Should().OnlyContain(path => !File.Exists(path));
            sources.Should().OnlyContain(path => File.Exists(path));
            preview.Verify(
                service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            vm.SelectedRenameActionLabel.Should().Be("Move");
            vm.StatusMessage.Should().Contain("no files changed");
            vm.HasCompletedBatch.Should().BeFalse();
            vm.MatchedFiles.Should().OnlyContain(row =>
                row.IsPendingPreview && row.IsSelected);
            vm.CanApplyRenames.Should().BeTrue();

            await vm.RenameCommand.ExecuteAsync(null);

            sources.Should().OnlyContain(path => !File.Exists(path));
            destinations.Should().OnlyContain(path => File.Exists(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenameCommand_Symlink_MarksDestinationSymlinkedAndPreservesOriginal()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_link_completed_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            var destination = Path.Combine(root, "output", "linked.mkv");
            await File.WriteAllTextAsync(source, "source");
            var plan = CreatePlan(root, RenameAction.Symlink, [source], [destination]);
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
            var (vm, _) = CreateViewModel(root, plan, batch.Object);
            vm.SelectedRenameActionIndex = 3;
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles[0].IsSelected = true;

            await vm.RenameCommand.ExecuteAsync(null);

            vm.MatchedFiles[0].IsCompleted.Should().BeTrue();
            vm.MatchedFiles[0].CurrentPath.Should().Be(destination);
            vm.PairedReviewRows.Single().ReviewStatusLabel.Should().Be("Symlinked");
            vm.CompletedBatchSummary.Should().Be("Symlinked: 1 file");
            vm.OriginalFiles[0].FilePath.Should().Be(source);
            vm.OriginalFiles[0].IsCompleted.Should().BeFalse();
            vm.HasCompletedBatch.Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, BatchStatus.Completed, "Test Plan complete")]
    [InlineData(false, BatchStatus.Cancelled, "Test Plan cancelled")]
    [InlineData(true, BatchStatus.Failed, "Test Plan failed")]
    public async Task TestPlanCommand_LateProgress_PreservesTerminalStatus(bool fails, BatchStatus status, string expected)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_progress_").FullName;
        try
        {
            var sources = await CreateSourcesAsync(root, 1);
            var destination = Path.Combine(root, "output", "preview.mkv");
            var plan = CreatePlan(Path.GetDirectoryName(destination)!, RenameAction.Move, sources, [destination]);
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
                        Status = status,
                        CompletedCount = 1,
                        Files = [new BatchFileItem { FilePath = sources[0], NewPath = destination, Status = BatchFileStatus.Success }]
                    }));
            var (vm, _) = CreateViewModel(plan.OutputRoot, plan, batch.Object);
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles[0].IsSelected = true;

            var queued = new QueuedSynchronizationContext();
            var previousContext = SynchronizationContext.Current;
            Task testPlan;
            try
            {
                SynchronizationContext.SetSynchronizationContext(queued);
                testPlan = vm.TestPlanCommand.ExecuteAsync(null);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
            await testPlan;
            var terminalStatus = vm.StatusMessage;
            terminalStatus.Should().StartWith(expected).And.Contain("no files changed");
            if (fails)
                terminalStatus.Should().Contain("synthetic batch failure");
            vm.WorkflowStepTitle.Should().Be(fails ? "Test Plan failed" : "Step 4 of 4: Apply");
            if (fails)
                vm.WorkflowGuidance.Should().Contain("Choose Match");
            else
                vm.WorkflowGuidance.Should().Contain("Apply will use the exact reviewed plan");
            vm.CanApplyRenames.Should().Be(!fails);
            vm.MatchedFiles[0].IsSelected.Should().Be(!fails);
            if (fails)
                vm.MatchedFiles[0].IsMatched.Should().BeFalse();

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

    [Fact]
    public async Task MatchCommand_MixedBatchUsesPerMediaPatterns()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_mixed_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var movie = Path.Combine(root, "Movie.2020.mkv");
            var episode = Path.Combine(root, "Series.S01E01.mkv");
            await File.WriteAllTextAsync(movie, string.Empty);
            await File.WriteAllTextAsync(episode, string.Empty);
            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((
                    IReadOnlyList<string> paths,
                    string _,
                    string rootPath,
                    RenameAction action,
                    CancellationToken _) =>
                    new FileOrganizationPlan(
                        Guid.NewGuid(),
                        rootPath,
                        action,
                        paths.Select(path =>
                            FileOrganizationResult.Failed(path, "reviewed")).ToList()));
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                RenamePatterns = new RenameSettings
                {
                    MoviePattern = "movie-{n}",
                    SeriesPattern = "series-{s00e00}"
                },
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = output,
                    SeriesRoot = output
                }
            });
            var viewModel = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            viewModel.AddFiles([movie, episode]);

            await viewModel.MatchCommand.ExecuteAsync(null);

            preview.Verify(service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths =>
                        paths.SequenceEqual(new[] { movie })),
                    "movie-{n}",
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            preview.Verify(service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths =>
                        paths.SequenceEqual(new[] { episode })),
                    "series-{s00e00}",
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MatchCommand_CompanionUsesOwningPrimaryPatternAndOutput()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_companion_pattern_").FullName;
        try
        {
            var movieOutput = Directory.CreateDirectory(
                Path.Combine(root, "movies")).FullName;
            var seriesOutput = Directory.CreateDirectory(
                Path.Combine(root, "series")).FullName;
            var movie = Path.Combine(root, "Movie.2026.mkv");
            var subtitle = Path.Combine(root, "Movie.2026.en.srt");
            await File.WriteAllTextAsync(movie, string.Empty);
            await File.WriteAllTextAsync(subtitle, string.Empty);
            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    "movie-{n}",
                    movieOutput,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((
                    IReadOnlyList<string> paths,
                    string _,
                    string outputRoot,
                    RenameAction action,
                    CancellationToken _) =>
                    new FileOrganizationPlan(
                        Guid.NewGuid(),
                        outputRoot,
                        action,
                        paths.Select(path =>
                            FileOrganizationResult.Failed(path, "reviewed")).ToList()));
            var settings = new Mock<ISettingsRepository>();
            settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
            {
                RenamePatterns = new RenameSettings
                {
                    MoviePattern = "movie-{n}",
                    SeriesPattern = "series-{s00e00}"
                },
                OutputFolders = new OutputFolderSettings
                {
                    MoviesRoot = movieOutput,
                    SeriesRoot = seriesOutput
                }
            });
            var viewModel = new HomeViewModel(
                null,
                null,
                null,
                NullLogger<HomeViewModel>.Instance,
                settings.Object,
                preview.Object);
            viewModel.AddFiles([movie, subtitle]);

            await viewModel.MatchCommand.ExecuteAsync(null);

            preview.Verify(service => service.PreviewPlanAsync(
                    It.Is<IReadOnlyList<string>>(paths =>
                        paths.SequenceEqual(new[] { movie, subtitle })),
                    "movie-{n}",
                    movieOutput,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RenameCommand_SelectedCompanionMember_AppliesWholeUnit(
        int selectedIndex)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_unit_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var video = Path.Combine(root, "Movie.2026.mkv");
            var subtitle = Path.Combine(root, "Movie.2026.en.forced.srt");
            await File.WriteAllTextAsync(video, "video");
            await File.WriteAllTextAsync(subtitle, "subtitle");
            var unitId = Guid.NewGuid();
            var identity = new MatchIdentity(
                MediaType.Movie,
                "Movie",
                2026,
                null,
                null,
                null,
                "fixture",
                "34");
            var destinations = new[]
            {
                Path.Combine(output, "Movie (2026).mkv"),
                Path.Combine(output, "Movie (2026).en.forced.srt")
            };
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                output,
                RenameAction.Copy,
                [
                    new FileOrganizationResult(
                        video,
                        destinations[0],
                        1,
                        MediaType.Movie,
                        [],
                        true,
                        identity,
                        UnitId: unitId),
                    new FileOrganizationResult(
                        subtitle,
                        destinations[1],
                        1,
                        MediaType.Movie,
                        [],
                        true,
                        identity,
                        UnitId: unitId)
                ]);
            var (vm, preview) = CreateViewModel(output, plan);

            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles([video, subtitle]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles[selectedIndex].IsSelected = true;

            await vm.RenameCommand.ExecuteAsync(null);

            destinations.Should().OnlyContain(path => File.Exists(path));
            (await File.ReadAllTextAsync(destinations[0])).Should().Be("video");
            (await File.ReadAllTextAsync(destinations[1])).Should().Be("subtitle");
            vm.MatchedFiles.Should().OnlyContain(row => row.IsCompleted);
            vm.CompletedBatchSummary.Should().Be("Copied: 2 files");
            vm.OriginalFiles.Select(row => row.FilePath)
                .Should().Equal(video, subtitle);
            preview.Verify(
                service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Copy,
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public async Task RenameCommand_SavedFiles_RunOnlyWhenChosenAndNeverFailTheRename(
        bool chosen,
        bool succeeds,
        bool showsWarning)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_saved_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            var destination = Path.Combine(root, "destination.mkv");
            await File.WriteAllTextAsync(source, "video");
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: Path.Combine(root, "undo.json"));
            var action = new Mock<IPostProcessAction>();
            action.Setup(item => item.Name).Returns("nfo");
            action.Setup(item => item.IsAvailable).Returns(true);
            var saved = new List<string?>();
            action.Setup(item => item.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()))
                .Returns<FileOrganizationResult, CancellationToken>(async (result, _) =>
                {
                    saved.Add(result.NewPath);
                    (await undo.GetJournalAsync()).Should().ContainSingle(entry => entry.NewPath == destination);
                    if (!succeeds)
                        throw new IOException("disk full");
                });
            var (vm, _) = CreateViewModel(
                root,
                CreatePlan(root, RenameAction.Move, [source], [destination]),
                undoService: undo,
                savedFiles: new SavedFileSettings { Nfo = chosen },
                postAction: action.Object);
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);

            await vm.RenameCommand.ExecuteAsync(null);

            File.Exists(destination).Should().BeTrue();
            vm.CompletedBatchId.Should().NotBeNull();
            saved.Should().Equal(chosen ? [destination] : []);
            vm.StatusMessage.Contains("could not be saved").Should().Be(showsWarning);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static (HomeViewModel ViewModel, Mock<IRenamePreviewService> Preview) CreateViewModel(
        string outputRoot,
        FileOrganizationPlan plan,
        IBatchOperationService? batchService = null,
        IUndoService? undoService = null,
        IChecksumService? checksumService = null,
        IRenameAuditLog? auditLog = null,
        SavedFileSettings? savedFiles = null,
        IPostProcessAction? postAction = null)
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
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new AppSettings
        {
            OutputFolders = new OutputFolderSettings
            {
                MoviesRoot = outputRoot,
                SeriesRoot = outputRoot
            },
            SavedFiles = savedFiles ?? new SavedFileSettings()
        });
        if (undoService is null)
        {
            var undo = new Mock<IUndoService>();
            undo.Setup(service => service.CanUndoAsync()).ReturnsAsync(false);
            undo.Setup(service => service.RecordAsync(
                    It.IsAny<IReadOnlyList<UndoEntry>>(),
                    It.IsAny<Guid>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            undoService = undo.Object;
        }

        var organization = new FileOrganizationService(
            preview.Object,
            new PhysicalFileSystem());
        var batch = batchService ?? new BatchOperationService(organization);
        var vm = new HomeViewModel(
            batch,
            undoService,
            null,
            NullLogger<HomeViewModel>.Instance,
            settings.Object,
            preview.Object,
            checksumService: checksumService,
            auditLog: auditLog,
            postProcessPipeline: postAction is null ? null : new PostProcessPipeline([postAction]));

        return (vm, preview);
    }

    [Theory]
    [InlineData(RenameAction.Copy, true, "Copy in place")]
    [InlineData(RenameAction.Copy, false, "Copy to output folder")]
    [InlineData(RenameAction.Hardlink, true, "Hardlink in place")]
    [InlineData(RenameAction.Hardlink, false, "Hardlink to output folder")]
    [InlineData(RenameAction.Symlink, true, "Symlink in place")]
    [InlineData(RenameAction.Symlink, false, "Symlink to output folder")]
    [InlineData(RenameAction.Move, true, "In-place move")]
    [InlineData(RenameAction.Move, false, "Move to output folder")]
    public void PairedReview_DestinationLabel_ReflectsActionAndLocation(
        RenameAction action,
        bool isInPlace,
        string expectedDescription)
    {
        var root = Path.Combine(Path.GetTempPath(), $"mediamatch_label_{Guid.NewGuid():N}");
        var sourcePath = Path.Combine(root, "source.mkv");
        var destinationPath = Path.Combine(
            isInPlace ? root : Path.Combine(root, "output"),
            "destination.mkv");
        var preview = new FileOrganizationResult(
            sourcePath,
            destinationPath,
            1,
            MediaType.Movie,
            [],
            true,
            new MatchIdentity(
                MediaType.Movie,
                "Movie",
                2026,
                null,
                null,
                null,
                "fixture",
                "movie-1",
                ProviderKey: "fixture"));
        var source = FileItemViewModel.FromPreview(
            preview with { NewPath = sourcePath },
            action: action);
        var review = FileItemViewModel.FromPreview(preview, action: action);

        var pair = new PairedReviewItemViewModel(source, review);

        pair.DestinationSecondaryDisplay.Should().Be(
            $"fixture #movie-1 · {Path.GetDirectoryName(destinationPath)}",
            "the provider must precede the potentially long folder in the single-line caption");
        pair.HasOperation.Should().BeTrue();
        pair.OperationDescription.Should().Be(expectedDescription);
        pair.OperationLabel.Should().Be(action.ToString());
        pair.PreviewDestination.Should().Be(destinationPath);
        pair.DestinationAutomationName.Should().Be($"Proposed destination: {destinationPath}");
    }

    [Fact]
    public async Task BatchConflictPolicy_SelectThenApply_LeavesPlanUnchangedUntilExplicitApply()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_batch_policy_").FullName;
        try
        {
            var source = await CreateFileAsync(root, "source.mkv");
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var destination = await CreateFileAsync(output, "destination.mkv");
            var plan = CreatePlan(output, RenameAction.Copy, [source], [destination]) with
            {
                Items =
                [
                    CreatePlan(output, RenameAction.Copy, [source], [destination]).Items[0] with
                    {
                        Success = false,
                        Warnings = ["Destination already exists."]
                    }
                ]
            };
            var (vm, _) = CreateViewModel(output, plan);
            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles([source]);
            await vm.MatchCommand.ExecuteAsync(null);
            File.Exists(destination).Should().BeTrue();
            vm.MatchedFiles.Single().IsConflict.Should().BeTrue();
            await vm.WaitForConflictComparisonsAsync();
            vm.MatchedFiles.Single().PreviewDestination.Should().Be(destination);
            vm.MatchedFiles.Single().DestinationFileExists.Should().BeTrue();
            var row = vm.MatchedFiles.Single();
            row.IsConflict.Should().BeTrue();

            await vm.SelectBatchConflictPolicyCommand.ExecuteAsync("Auto-number");

            row.IsConflict.Should().BeTrue("selecting a policy must not mutate the plan");
            row.ConflictResolution.Should().Be(ConflictResolution.Ask);
            vm.DestinationConflictCount.Should().Be(1);
            vm.CanApplyBatchConflictPolicy.Should().BeTrue();

            await vm.ApplyBatchConflictPolicyCommand.ExecuteAsync(null);

            vm.MatchedFiles.Single().ConflictResolution.Should().Be(
                ConflictResolution.AutoNumber);
            vm.MatchedFiles.Single().IsReadyPreview.Should().BeTrue();
            vm.SelectRenameActionCommand.Execute("Move");
            vm.SelectedConflictPolicyIndex.Should().Be(0);
            vm.CanApplyBatchConflictPolicy.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Auto-number", ConflictResolution.AutoNumber)]
    [InlineData("Replace", ConflictResolution.Replace)]
    public async Task BatchConflictPolicy_MultipleUnits_ResolvesEveryOccupiedDestination(
        string policy,
        ConflictResolution expected)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_batch_multiple_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var sources = new[]
            {
                await CreateFileAsync(root, "source-one.mkv"),
                await CreateFileAsync(root, "source-two.mkv")
            };
            var destinations = new[]
            {
                await CreateFileAsync(output, "movie-one.mkv"),
                await CreateFileAsync(output, "movie-two.mkv")
            };
            var basePlan = CreatePlan(output, RenameAction.Copy, sources, destinations);
            var plan = basePlan with
            {
                Items = basePlan.Items.Select(item =>
                    item with
                    {
                        Success = false,
                        Warnings = ["Destination already exists."]
                    }).ToList()
            };
            var (vm, _) = CreateViewModel(output, plan);
            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            await vm.WaitForConflictComparisonsAsync();
            vm.DestinationConflictCount.Should().Be(2);

            await vm.SelectBatchConflictPolicyCommand.ExecuteAsync(policy);
            await vm.ApplyBatchConflictPolicyCommand.ExecuteAsync(null);

            vm.MatchedFiles.Should().OnlyContain(row =>
                row.IsReadyPreview &&
                row.ConflictResolution == expected);
            vm.DestinationConflictCount.Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplaceReviewedUnit_ChangedPlanDuringFinalConfirmation_DoesNotApply(bool clearPreview)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_confirm_").FullName;
        try
        {
            var source = await CreateFileAsync(root, "source.mkv");
            var destination = await CreateFileAsync(root, "existing.mkv");
            var other = await CreateFileAsync(root, "other.mkv");
            var plan = CreatePlan(root, RenameAction.Move, [source, other], [destination, Path.Combine(root, "new.mkv")]);
            var batch = new Mock<IBatchOperationService>(MockBehavior.Strict);
            var (vm, _) = CreateViewModel(root, plan, batch.Object);
            vm.AddFiles([source, other]);
            await vm.MatchCommand.ExecuteAsync(null);
            await vm.WaitForConflictComparisonsAsync();
            var replacement = vm.PairedReviewRows.Single(pair => pair.CurrentPath == source);
            var otherPair = vm.PairedReviewRows.Single(pair => pair.CurrentPath == other);
            await vm.ReplaceReviewedUnitCommand.ExecuteAsync(replacement.Review);
            otherPair.IsIncluded = false;
            replacement.IsIncluded = true;
            vm.SelectedReviewedFileCount.Should().Be(1);
            vm.CanApplyRenames.Should().BeTrue();
            var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.ConfirmReplaceOverride = _ => confirmation.Task;

            var applying = vm.RenameCommand.ExecuteAsync(null);
            applying.IsCompleted.Should().BeFalse();
            if (clearPreview)
                vm.ClearMatchesCommand.Execute(null);
            else
            {
                replacement.IsIncluded = false;
                otherPair.IsIncluded = true;
            }
            confirmation.SetResult(true);
            await applying.WaitAsync(TimeSpan.FromSeconds(60));

            batch.VerifyNoOtherCalls();
            vm.ShellIsBusy.Should().BeFalse();
            vm.BatchProgress.IsRunning.Should().BeFalse();
            vm.CanApplyRenames.Should().Be(!clearPreview, "only a fresh Apply can commit a changed selection");
            vm.SelectedReviewedFileCount.Should().Be(clearPreview ? 0 : 1);
            (await File.ReadAllTextAsync(source)).Should().Be("source.mkv");
            (await File.ReadAllTextAsync(destination)).Should().Be("existing.mkv");
            (await File.ReadAllTextAsync(other)).Should().Be("other.mkv");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReplaceReview_UnchangedSelectionAfterConfirmation_SubmitsOnlyTheCheckedReplacement()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_apply_").FullName;
        try
        {
            var sources = await CreateSourcesAsync(root, 2);
            var destinations = new[] { await CreateFileAsync(root, "one.mkv"), await CreateFileAsync(root, "two.mkv") };
            var plan = CreatePlan(root, RenameAction.Move, sources, destinations);
            var batch = new Mock<IBatchOperationService>(MockBehavior.Strict);
            batch.Setup(service => service.ExecuteAsync(
                    It.IsAny<FileOrganizationPlan>(), It.IsAny<IProgress<BatchProgress>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new BatchJob { Status = BatchStatus.Cancelled });
            var (vm, _) = CreateViewModel(root, plan, batch.Object);
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            await vm.WaitForConflictComparisonsAsync();
            await vm.SelectBatchConflictPolicyCommand.ExecuteAsync("Replace");
            await vm.ApplyBatchConflictPolicyCommand.ExecuteAsync(null);
            vm.CanApplyRenames.Should().BeFalse("reviewing replacements must not auto-select them");
            vm.PairedReviewRows.Single(pair => pair.CurrentPath == sources[1]).IsIncluded = true;
            var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.ConfirmReplaceOverride = count =>
            {
                count.Should().Be(1);
                return confirmation.Task;
            };

            var applying = vm.RenameCommand.ExecuteAsync(null);
            applying.IsCompleted.Should().BeFalse();
            batch.VerifyNoOtherCalls();
            confirmation.SetResult(true);
            await applying.WaitAsync(TimeSpan.FromSeconds(60));

            batch.Verify(service => service.ExecuteAsync(
                It.Is<FileOrganizationPlan>(submitted =>
                    submitted.Action == RenameAction.Move && submitted.Items.Count == 1 &&
                    submitted.Items[0].OriginalPath == sources[1] && submitted.Items[0].NewPath == destinations[1] &&
                    submitted.Items[0].ConflictResolution == ConflictResolution.Replace &&
                    !string.IsNullOrEmpty(submitted.Items[0].ExistingDestinationSha256) &&
                    !string.IsNullOrEmpty(submitted.Items[0].ReviewedSourceSha256)),
                It.IsAny<IProgress<BatchProgress>>(), It.IsAny<CancellationToken>()), Times.Once);
            batch.VerifyNoOtherCalls();
            vm.ShellIsBusy.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public async Task ReplaceReview_SupersededDuringHashing_DiscardsEvidenceAndFeedback(
        bool batch, bool clearPreview, bool checksumFails)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_stale_").FullName;
        try
        {
            var sources = await CreateSourcesAsync(root, 2);
            var destinations = new[] { await CreateFileAsync(root, "one.mkv"), await CreateFileAsync(root, "two.mkv") };
            var plan = CreatePlan(root, RenameAction.Move, sources, destinations);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pausedPath = clearPreview ? sources[0] : destinations[0];
            var hashed = new List<string>();
            var checksum = new Mock<IChecksumService>();
            checksum.Setup(service => service.ComputeAsync(
                    It.IsAny<string>(), ChecksumAlgorithm.Sha256,
                    It.IsAny<IProgress<double>?>(), It.IsAny<CancellationToken>()))
                .Returns((string path, ChecksumAlgorithm _, IProgress<double>? _, CancellationToken _) =>
                {
                    hashed.Add(path);
                    if (path != pausedPath)
                        return Task.FromResult(new string('a', 64));
                    started.TrySetResult();
                    return pending.Task;
                });
            var (vm, _) = CreateViewModel(root, plan, checksumService: checksum.Object);
            var notifications = new NotificationService();
            vm.SetNotificationService(notifications);
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            await vm.WaitForConflictComparisonsAsync();
            vm.DestinationConflictCount.Should().Be(2);
            var row = vm.MatchedFiles[0];
            if (batch)
            {
                await vm.SelectBatchConflictPolicyCommand.ExecuteAsync("Replace");
                vm.ApplyBatchConflictPolicyCommand.CanExecute(null).Should().BeTrue();
            }
            else
            {
                vm.ReplaceReviewedUnitCommand.CanExecute(row).Should().BeTrue();
            }

            var review = batch
                ? vm.ApplyBatchConflictPolicyCommand.ExecuteAsync(null)
                : vm.ReplaceReviewedUnitCommand.ExecuteAsync(row);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(60));
            vm.BatchProgress.IsRunning.Should().BeTrue();
            if (clearPreview)
                vm.ClearMatchesCommand.Execute(null);
            else
                vm.SelectRenameActionCommand.Execute("Copy");
            var status = vm.StatusMessage;
            var messages = notifications.PublishedMessages.ToArray();
            if (checksumFails)
                pending.SetException(new IOException("Outdated comparison failed"));
            else
                pending.SetResult(new string('b', 64));
            await review.WaitAsync(TimeSpan.FromSeconds(60));

            vm.StatusMessage.Should().Be(status);
            notifications.PublishedMessages.Should().Equal(messages);
            vm.IsCopyRenameAction.Should().Be(!clearPreview);
            vm.IsAskConflictPolicy.Should().BeTrue();
            vm.MatchedFiles.Should().BeEmpty();
            vm.PairedReviewRows.Should().OnlyContain(pair => !pair.HasReview);
            row.ConflictResolution.Should().Be(ConflictResolution.Ask);
            row.ExistingDestinationSha256.Should().BeNull();
            vm.CanApplyBatchConflictPolicy.Should().BeFalse();
            vm.CanApplyRenames.Should().BeFalse();
            vm.BatchProgress.CompletedFiles.Should().Be(0);
            vm.BatchProgress.IsRunning.Should().BeFalse();
            vm.ShellIsBusy.Should().BeFalse();
            hashed.Should().Equal(clearPreview ? [destinations[0], sources[0]] : [destinations[0]]);
            (await File.ReadAllTextAsync(sources[0])).Should().Be("payload-1");
            (await File.ReadAllTextAsync(destinations[0])).Should().Be("one.mkv");
            (await File.ReadAllTextAsync(destinations[1])).Should().Be("two.mkv");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReplaceReviewedUnit_WithNonCollidingCompanion_PreservesAskAndReadyState()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_replace_companion_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var video = await CreateFileAsync(root, "video.mkv");
            var subtitle = await CreateFileAsync(root, "video.srt");
            var existingVideo = await CreateFileAsync(output, "movie.mkv");
            var newSubtitle = Path.Combine(output, "movie.srt");
            var unitId = Guid.NewGuid();
            var seed = CreatePlan(
                output,
                RenameAction.Copy,
                [video, subtitle],
                [existingVideo, newSubtitle]);
            var plan = seed with
            {
                Items =
                [
                    seed.Items[0] with
                    {
                        UnitId = unitId,
                        Success = false,
                        Warnings = ["Destination already exists."]
                    },
                    seed.Items[1] with
                    {
                        UnitId = unitId,
                        Success = true,
                        Warnings = []
                    }
                ]
            };
            var (vm, _) = CreateViewModel(output, plan);
            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles([video, subtitle]);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.MatchedFiles.Single(row => row.FilePath == video)
                .IsConflict.Should().BeTrue();
            await vm.WaitForConflictComparisonsAsync();

            await vm.ReplaceReviewedUnitCommand.ExecuteAsync(
                vm.MatchedFiles.Single(row => row.FilePath == video));

            vm.DestinationConflictCount.Should().Be(0);
            vm.MatchedFiles.Should().OnlyContain(row => row.IsReadyPreview);
            vm.MatchedFiles.Single(row => row.FilePath == video)
                .ConflictResolution.Should().Be(ConflictResolution.Replace);
            vm.MatchedFiles.Single(row => row.FilePath == subtitle)
                .ConflictResolution.Should().Be(ConflictResolution.Ask);
            vm.StatusMessage.Should().Contain("Replacement reviewed");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(60);
        while (!condition())
        {
            if (DateTime.UtcNow >= timeout)
                throw new TimeoutException("Timed out waiting for asynchronous review state.");
            await Task.Delay(10);
        }
    }

    private static async Task<string> CreateFileAsync(
        string root,
        string name)
    {
        var path = Path.Combine(root, name);
        await File.WriteAllTextAsync(path, name);
        return path;
    }

    private static (
        HomeViewModel ViewModel,
        EpisodesRenameHandoffEventArgs Handoff,
        TaskCompletionSource<FileOrganizationPlan> Pending,
        FileOrganizationPlan Plan) CreatePendingEpisodePreview(string root, string source)
    {
        var preview = new Mock<IRenamePreviewService>();
        var pending = new TaskCompletionSource<FileOrganizationPlan>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var plan = CreatePlan(root, RenameAction.Move, [source], [Path.Combine(root, "Pilot.mkv")]);
        preview.As<IOptionsRenamePreviewService>()
            .SetupSequence(service => service.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), root,
                RenameAction.Move, It.IsAny<MatchingOptions>(), It.IsAny<CancellationToken>()))
            .Returns(pending.Task)
            .ReturnsAsync(plan);
        var vm = CreateProductionSelectionViewModel(preview.Object, root);
        vm.AddFiles([source]);
        var handoff = Handoff([source], "Severance", 101, [new Episode("Severance", 1, 1, "Pilot")]);
        return (vm, handoff, pending, plan);
    }

    private static EpisodesRenameHandoffEventArgs Handoff(
        IReadOnlyList<string> loadedFiles,
        string name,
        int id,
        IReadOnlyList<Episode> episodes)
    {
        var series = new SearchResult(name, id);
        return new EpisodesRenameHandoffEventArgs(
            loadedFiles,
            "TVMaze",
            series,
            new SeriesInfo(
                name,
                id.ToString(),
                null,
                null,
                null,
                null,
                null,
                []),
            episodes);
    }

    private static IEnumerable<string> BlockingPath(
        string path,
        ManualResetEventSlim entered,
        ManualResetEventSlim release)
    {
        entered.Set();
        if (!release.Wait(TimeSpan.FromSeconds(60)))
            throw new TimeoutException("Timed out waiting for the drop test barrier.");

        yield return path;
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

    [Fact]
    public async Task RowCommands_MoveAndRemoveOnlyTheTargetedReviewUnit()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_row_commands_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var sources = new[]
            {
                Path.Combine(root, "Series.S01E01.mkv"),
                Path.Combine(root, "Series.S01E02.mkv")
            };
            foreach (var source in sources)
                await File.WriteAllTextAsync(source, Path.GetFileName(source));
            var plan = CreatePlan(
                output,
                RenameAction.Move,
                sources,
                sources.Select(source => Path.Combine(output, Path.GetFileName(source))).ToArray());
            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(service => service.PreviewPlanAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    output,
                    RenameAction.Move,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(plan);
            var vm = CreateProductionSelectionViewModel(preview.Object, output);
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            var first = vm.MatchedFiles.Single(row => row.FilePath == sources[0]);
            var second = vm.MatchedFiles.Single(row => row.FilePath == sources[1]);

            vm.MoveReviewRowDownCommand.CanExecute(first).Should().BeTrue();
            vm.MoveReviewRowDownCommand.Execute(first);
            vm.OriginalFiles.Select(row => row.FilePath)
                .Should().Equal(sources[1], sources[0]);

            vm.MatchedFiles.Select(row => row.FilePath)
                .Should().Equal(sources[1], sources[0]);
            vm.PairedReviewRows.Select(pair => pair.Review!.FilePath)
                .Should().Equal(sources[1], sources[0]);
            vm.RenameCommand.CanExecute(null).Should().BeTrue(
                "reordering keeps the reviewed plan and its safety checks");

            var secondPair = vm.PairedReviewRows.Single(pair => ReferenceEquals(pair.Review, second));
            vm.RemoveSelectedCommand.CanExecute(secondPair.Key).Should().BeTrue();
            vm.RemoveSelectedCommand.Execute(secondPair.Key);

            vm.OriginalFiles.Should().ContainSingle()
                .Which.FilePath.Should().Be(sources[0]);
            vm.PairedReviewRows.Should().ContainSingle()
                .Which.Source!.FilePath.Should().Be(sources[0]);
            vm.RenameCommand.CanExecute(null).Should().BeFalse(
                "removing a row revokes the review until it is matched again");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReviewFilters_TriageEditsAndSkipsWithoutChangingSelectionOrApplyScope()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_review_filters_").FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var sources = await CreateSourcesAsync(root, 4);
            var destinations = sources
                .Select((_, index) => Path.Combine(output, $"Episode {index + 1}.mkv"))
                .ToArray();
            await File.WriteAllTextAsync(destinations[2], "existing");
            await File.WriteAllTextAsync(destinations[3], "existing");
            var plan = CreatePlan(output, RenameAction.Copy, sources, destinations);
            var (vm, _) = CreateViewModel(output, plan);
            vm.SelectedRenameActionIndex = 1;
            vm.AddFiles(sources);
            await vm.MatchCommand.ExecuteAsync(null);
            vm.PairedReviewRows[1].IsReviewSelected = false;

            AssertCounts(
                "Ready to Copy 1 file · 1 valid unchecked · 2 conflicts need review",
                ready: 2,
                needsReview: 2);
            vm.ApplyButtonLabel.Should().Be("Apply (1)");
            vm.WorkflowGuidance.Should().StartWith(
                "Ready to Copy 1 file · 1 valid unchecked · 2 conflicts need review. ");
            vm.VisiblePairedReviewRows.Should().Equal(vm.PairedReviewRows);
            var selection = vm.MatchedFiles.Select(row => row.IsSelected).ToArray();
            var canApply = vm.CanApplyRenames;

            vm.SetReviewRowFilter(ReviewRowFilter.Ready);
            VisibleSources().Should().Equal(sources[0], sources[1]);
            vm.SetReviewRowFilter(ReviewRowFilter.NeedsReview);
            VisibleSources().Should().Equal(sources[2], sources[3]);
            vm.MatchedFiles.Select(row => row.IsSelected).Should().Equal(selection);
            vm.SelectedReviewedFileCount.Should().Be(1);
            vm.CanApplyRenames.Should().Be(canApply);
            vm.MoveReviewRowUpCommand.CanExecute(vm.OriginalFiles[3]).Should().BeFalse(
                "a filtered list hides the neighbour a row would move past");

            // A second click on the active chip must re-assert its pressed state.
            var changes = new List<string?>();
            vm.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
            vm.SetReviewRowFilter(ReviewRowFilter.NeedsReview);
            changes.Should().Contain(nameof(HomeViewModel.IsNeedsReviewFilter));

            vm.UpdateReviewedDestination(vm.MatchedFiles[2], "Episode 3 (new).mkv", output).Should().BeTrue();
            VisibleSources().Should().Equal(sources[3]);
            AssertCounts(
                "Ready to Copy 1 file · 2 valid unchecked · 1 conflict needs review",
                ready: 3,
                needsReview: 1);

            vm.SkipReviewedUnitCommand.Execute(vm.MatchedFiles[3]);
            vm.VisiblePairedReviewRows.Should().BeEmpty();
            vm.ShowEmptyReviewFilter.Should().BeTrue();
            vm.ReviewFilterEmptyMessage.Should().Be("No rows need review.");
            AssertCounts("Ready to Copy 1 file · 2 valid unchecked · 1 skipped", ready: 3, needsReview: 0);

            await vm.RenameCommand.ExecuteAsync(null);

            (await File.ReadAllTextAsync(destinations[0])).Should().Be("payload-1",
                "Apply uses the checked row even though the active filter hides it");
            File.Exists(destinations[1]).Should().BeFalse();
            File.Exists(Path.Combine(output, "Episode 3 (new).mkv")).Should().BeFalse();
            (await File.ReadAllTextAsync(destinations[3])).Should().Be("existing");
            vm.IsNeedsReviewFilter.Should().BeTrue();
            AssertCounts(
                "Ready to Copy 0 files · 2 valid unchecked · 1 skipped · 1 completed",
                ready: 2,
                needsReview: 0);

            vm.ClearMatchesCommand.Execute(null);

            vm.IsAllReviewFilter.Should().BeTrue("Clear matches starts the list over");
            vm.VisiblePairedReviewRows.Should().Equal(vm.PairedReviewRows);
            vm.ShowEmptyReviewFilter.Should().BeFalse();

            vm.SetReviewRowFilter(ReviewRowFilter.Ready);
            await vm.MatchCommand.ExecuteAsync(null);

            vm.IsAllReviewFilter.Should().BeTrue("a new preview starts the list over");
            vm.VisiblePairedReviewRows.Should().Equal(vm.PairedReviewRows);
            vm.ApplyButtonLabel.Should().Be($"Apply ({vm.ApplyScope.Checked})");
            vm.FileCountDisplay.Should().Be($"4 source files · {vm.ApplyScopeSummary}");
            vm.ReadyReviewFilterLabel.Should().Be($"Ready ({vm.ApplyScope.Ready})");

            vm.ClearFilesCommand.Execute(null);

            vm.HasReviewRows.Should().BeFalse();
            vm.VisiblePairedReviewRows.Should().BeEmpty();
            vm.FileCountDisplay.Should().Be("0 source files");
            vm.ShellCompactStatusMetrics.Should().Be("0 source files");
            vm.SetReviewRowFilter(ReviewRowFilter.Ready);
            vm.IsAllReviewFilter.Should().BeTrue("there is no reviewed plan to filter");
            vm.ShowEmptyReviewFilter.Should().BeFalse();

            void AssertCounts(string summary, int ready, int needsReview)
            {
                vm.ApplyScopeSummary.Should().Be(summary);
                vm.FileCountDisplay.Should().Be($"4 source files · {summary}");
                vm.ShellCompactStatusMetrics.Should().Be(summary);
                vm.AllReviewFilterLabel.Should().Be("All (4)");
                vm.ReadyReviewFilterLabel.Should().Be($"Ready ({ready})");
                vm.NeedsReviewFilterLabel.Should().Be($"Needs review ({needsReview})");
                vm.ApplyScope.Checked.Should().Be(vm.SelectedReviewedFileCount);
            }

            IEnumerable<string?> VisibleSources() =>
                vm.VisiblePairedReviewRows.Select(pair => pair.Source?.FilePath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
                    $"episode-{index + 1}",
                    ProviderKey: "fixture"))).ToList());

    private static HomeViewModel CreateProductionSelectionViewModel(
        IRenamePreviewService preview,
        string outputRoot,
        IMatchingPipeline? matchingPipeline = null)
    {
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync()).ReturnsAsync(new AppSettings
        {
            RenamePatterns = new RenameSettings
            {
                MoviePattern = "{n} ({y})"
            },
            OutputFolders = new OutputFolderSettings
            {
                MoviesRoot = outputRoot,
                SeriesRoot = outputRoot
            }
        });
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.CanUndoAsync()).ReturnsAsync(false);
        var organization = new FileOrganizationService(
            preview,
            new PhysicalFileSystem());
        var batch = new BatchOperationService(organization);
        return new HomeViewModel(
            batch,
            undo.Object,
            matchingPipeline,
            NullLogger<HomeViewModel>.Instance,
            settings.Object,
            preview);
    }

    private static Mock<IMovieProvider> CreateExactMovieProvider()
    {
        var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        provider.As<IProviderIdentity>()
            .SetupGet(candidate => candidate.ProviderId)
            .Returns("tmdb");
        provider.As<IExactIdMetadataProvider>();
        provider
            .Setup(candidate => candidate.GetMovieInfoAsync(
                It.IsAny<Movie>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Movie movie, CancellationToken _) =>
                MovieInfo(
                    movie.Name,
                    movie.Year,
                    movie.TmdbId ?? throw new InvalidOperationException(
                        "Exact ID is required.")));
        return provider;
    }

    private static Mock<IRenamePreviewService> CreateInitialThenExactPreview(
        FileOrganizationPlan initialPlan,
        RenamePreviewService exactPreview)
    {
        var preview = new Mock<IRenamePreviewService>();
        preview
            .Setup(service => service.PreviewPlanAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                initialPlan.OutputRoot,
                initialPlan.Action,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(initialPlan);
        preview.As<IMatchSelectionPreviewService>()
            .Setup(service => service.PreviewSelectedAsync(
                It.IsAny<string>(),
                It.IsAny<MatchSelection>(),
                It.IsAny<string>(),
                initialPlan.OutputRoot,
                It.IsAny<CancellationToken>()))
            .Returns((
                string path,
                MatchSelection selection,
                string pattern,
                string outputRoot,
                CancellationToken cancellationToken) =>
                exactPreview.PreviewSelectedAsync(
                    path,
                    selection,
                    pattern,
                    outputRoot,
                    cancellationToken));
        return preview;
    }

    private static Mock<IMovieProvider> CreateAmbiguousMovieProvider()
    {
        var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        provider.As<IProviderIdentity>()
            .SetupGet(candidate => candidate.ProviderId)
            .Returns("tmdb");
        provider
            .Setup(candidate => candidate.SearchAsync(
                "Dune",
                2021,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new Movie("Dune", 2021, TmdbId: 1),
                new Movie("Dune", 2021, TmdbId: 2)
            ]);
        provider
            .Setup(candidate => candidate.GetMovieInfoAsync(
                It.IsAny<Movie>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Movie movie, CancellationToken _) =>
                MovieInfo(movie.Name, movie.Year, movie.TmdbId!.Value));
        return provider;
    }

    private static MovieInfo MovieInfo(string title, int year, int providerId) =>
        new(
            title,
            year,
            providerId,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            [],
            [],
            []);
}
