using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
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
    public async Task UndoLastCommand_CtrlZScope_UndoesExactlyLatestJournalEntry()
    {
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.UndoAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);
        undo.Setup(service => service.CanUndoAsync()).ReturnsAsync(true);
        var vm = new HomeViewModel(
            null,
            undo.Object,
            null,
            NullLogger<HomeViewModel>.Instance);

        await vm.UndoLastCommand.ExecuteAsync(null);

        undo.Verify(
            service => service.UndoAsync(1, It.IsAny<CancellationToken>()),
            Times.Once);
        vm.StatusMessage.Should().Contain("latest journal entry");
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
            vm.WorkflowStepTitle.Should().Be("Completed");
            vm.WorkflowGuidance.Should().Contain("applied");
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
        FileOrganizationPlan plan)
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
        var batch = new BatchOperationService(organization);
        var vm = new HomeViewModel(
            batch,
            undo.Object,
            null,
            NullLogger<HomeViewModel>.Instance,
            settings.Object,
            preview.Object);

        return (vm, preview);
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

    private static HomeViewModel CreateProductionSelectionViewModel(
        IRenamePreviewService preview,
        string outputRoot)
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
            null,
            NullLogger<HomeViewModel>.Instance,
            settings.Object,
            preview);
    }

    private static Mock<IMovieProvider> CreateAmbiguousMovieProvider()
    {
        var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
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
