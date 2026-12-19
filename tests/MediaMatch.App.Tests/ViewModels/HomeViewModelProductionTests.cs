using System.Collections.Concurrent;
using System.Security.Cryptography;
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
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HomeViewModelProductionTests
{
    [Fact]
    public void RenameActionSelection_ExposesOnlySupportedModesAndRejectsTestAsATransfer()
    {
        var vm = new HomeViewModel();

        vm.RenameActionOptions.Should().Equal(["Move", "Copy", "Symlink"]);
        vm.SelectRenameActionCommand.Execute("Copy");
        vm.IsCopyRenameAction.Should().BeTrue();
        vm.SelectedRenameActionLabel.Should().Be("Copy");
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

            await vm.PreviewEpisodesHandoffAsync(selected);

            calls.Should().ContainSingle();
            calls[0].Paths.Should().Equal(severance);
            calls[0].Options.Selection!.ProviderId.Should().Be("101");
            calls[0].Options.EpisodeSeriesContext!.Series.Id.Should().Be(101);
            vm.MatchedFiles.Should().ContainSingle();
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
            await vm.PreviewEpisodesHandoffAsync(otherSeries);

            calls.Should().HaveCount(2);
            calls[1].Paths.Should().Equal(alternate);
            calls[1].Options.Selection!.ProviderId.Should().Be("202");
            calls[1].Options.EpisodeSeriesContext!.Series.Name.Should()
                .Be("Severance UK");
            vm.MatchedFiles.Should().ContainSingle();
            vm.MatchedFiles[0].NewFileName.Should().Contain("Severance UK");
            vm.CanApplyRenames.Should().BeTrue();

            var occupied = vm.MatchedFiles[0].PreviewDestination;
            await File.WriteAllTextAsync(occupied, "existing destination");
            await vm.PreviewEpisodesHandoffAsync(otherSeries);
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
            vm.FileCountDisplay.Should().Contain("0/0 selected for Apply");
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
                OutputFolder = presetRoot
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
                }, TimeSpan.FromSeconds(10)).Should().BeTrue("the review should complete");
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
            vm.MatchedFiles.Should().OnlyContain(row => !row.IsSelected);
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

            vm.MatchedFiles.Single(row => row.FilePath == subtitle).IsSelected = true;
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

    [Fact]
    public async Task MatchByProviderId_ProviderFailure_KeepsExistingPreviewAndReportsError()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_home_provider_failure_").FullName;
        try
        {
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
                .ReturnsAsync(FileOrganizationResult.Failed(
                    source,
                    "TMDb returned no data for provider ID 999999."));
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
                .And.Contain("999999");
            vm.CanApplyRenames.Should().BeFalse();
            (await File.ReadAllTextAsync(source)).Should().Be("unchanged");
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
            firstEntered.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();

            var secondTask = vm.AddDroppedPathsAsync(
                BlockingPath(second, secondEntered, releaseSecond));
            releaseFirst.Set();
            await Task.Run(() =>
                secondEntered.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue());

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
    public async Task SourceSelection_SelectAllThenRemove_ActsOnlyOnCheckedRows()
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
            vm.RemoveSelectedCommand.Execute(null);

            vm.OriginalFiles.Should().ContainSingle()
                .Which.FilePath.Should().Be(sources[1]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
            vm.AddFiles([source]);

            await vm.MatchCommand.ExecuteAsync(null);

            vm.MatchedFiles.Should().ContainSingle();
            vm.MatchedFiles[0].IsMatched.Should().BeFalse();
            vm.MatchedFiles[0].PreviewWarning.Should().Contain("Ambiguous");
            vm.FileCountDisplay.Should().EndWith(
                " | 0 matched | 0/0 selected for Apply | 1 needs review");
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
            row.IsSelected.Should().BeFalse();
            vm.ChooseMatchCommand.CanExecute(row).Should().BeFalse();
            vm.CanApplyRenames.Should().BeFalse();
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

            await vm.MatchCommand.ExecuteAsync(null);
            await vm.MatchCommand.ExecuteAsync(null);

            selectorCalls.Should().Be(4);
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
    public async Task MatchCommand_OccupiedDestination_BlocksWholeCompanionUnitAndCountsNoMatch()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_occupied_").FullName;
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

            vm.MatchedFiles.Should().HaveCount(2);
            vm.MatchedFiles.Should().OnlyContain(row => !row.IsMatched && row.IsConflict);
            vm.MatchedCount.Should().Be(0);
            vm.NeedsReviewCount.Should().Be(2);
            vm.WorkflowSeverity.Should().Be(HomeWorkflowSeverity.Error);
            vm.CanApplyRenames.Should().BeFalse();
            (await File.ReadAllTextAsync(destination)).Should().Be("existing");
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
            vm.MatchedFiles.Single(row => row.FilePath == source).IsSelected = true;

            await vm.RenameCommand.ExecuteAsync(null);

            batch.VerifyAll();
            vm.MatchedFiles.Should().OnlyContain(row => !row.IsMatched && !row.IsSelected);
            vm.MatchedCount.Should().Be(0);
            vm.FileCountDisplay.Should().Contain("0 matched");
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
        vm.StatusMessage.Should().Be("Reverted 1 operation(s).");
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
            var (vm, _) = CreateViewModel(root, plan, undoService: undo);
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
            vm.CompletedBatchSummary.Should().Be("2 items renamed");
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
            vm.FileCountDisplay.Should().Contain("0/1 selected for Apply");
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
            vm.PairedReviewRows.Should().ContainSingle().Which.Key.Should().Be(sources[1]);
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
    public async Task RenameCommand_Symlink_MarksDestinationRenamedAndPreservesOriginal()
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
            vm.CompletedBatchSummary.Should().Be("2 items renamed");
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

    private static (HomeViewModel ViewModel, Mock<IRenamePreviewService> Preview) CreateViewModel(
        string outputRoot,
        FileOrganizationPlan plan,
        IBatchOperationService? batchService = null,
        IUndoService? undoService = null)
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
            preview.Object);

        return (vm, preview);
    }

    private static async Task<string> CreateFileAsync(
        string root,
        string name)
    {
        var path = Path.Combine(root, name);
        await File.WriteAllTextAsync(path, name);
        return path;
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
        if (!release.Wait(TimeSpan.FromSeconds(10)))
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

            vm.RemoveReviewRowCommand.CanExecute(second).Should().BeTrue();
            vm.RemoveReviewRowCommand.Execute(second);

            vm.OriginalFiles.Should().ContainSingle()
                .Which.FilePath.Should().Be(sources[0]);
            vm.MatchedFiles.Should().ContainSingle()
                .Which.FilePath.Should().Be(sources[0]);
            vm.PairedReviewRows.Should().ContainSingle()
                .Which.Key.Should().Be(sources[0]);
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
