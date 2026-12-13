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
}
