using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class SfvPanelViewModelTests
{
    [Fact]
    public void CalculatedState_UsesNeutralIconAndDescribesActualChecksum()
    {
        var item = new SfvFileItemViewModel
        {
            FileName = "episode.mkv",
            State = SfvState.Calculated,
            HashValue = "ABC123"
        };

        item.StateLabel.Should().Be("Calculated");
        item.StateIcon.Should().Be("\uE8EF");
        item.AutomationName.Should().Be("episode.mkv, Calculated, actual ABC123");
    }

    [Fact]
    public void MismatchState_DescribesActualAndExpectedChecksums()
    {
        var item = new SfvFileItemViewModel
        {
            FileName = "episode.mkv",
            State = SfvState.Mismatch,
            HashValue = "ACTUAL",
            ExpectedHash = "EXPECTED"
        };

        item.StateLabel.Should().Be("Mismatch");
        item.AutomationName.Should().Be(
            "episode.mkv, Mismatch, actual ACTUAL, expected EXPECTED");
    }

    [Theory]
    [InlineData("expected", SfvState.Match)]
    [InlineData("different", SfvState.Mismatch)]
    public async Task VerifyAll_WithExpectedChecksum_UsesHonestMatchState(
        string expected,
        SfvState state)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sfv_").FullName;
        try
        {
            var file = Path.Combine(root, "episode.mkv");
            await File.WriteAllTextAsync(file, "content");
            var checksum = new Mock<IChecksumService>();
            checksum.Setup(service => service.ComputeAsync(
                    file,
                    ChecksumAlgorithm.Crc32,
                    It.IsAny<IProgress<double>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync("expected");
            var vm = new SfvPanelViewModel(
                checksum.Object, NullLogger<SfvPanelViewModel>.Instance);
            vm.AddFiles([file]);
            vm.Files[0].ExpectedHash = expected;

            await vm.VerifyAllCommand.ExecuteAsync(null);

            vm.Files[0].State.Should().Be(state);
            vm.Files[0].HashValue.Should().Be("EXPECTED");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyAll_WithoutExpectedChecksum_UsesCalculatedState()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sfv_").FullName;
        try
        {
            var file = Path.Combine(root, "episode.mkv");
            await File.WriteAllTextAsync(file, "content");
            var checksum = new Mock<IChecksumService>();
            checksum.Setup(service => service.ComputeAsync(
                    file,
                    It.IsAny<ChecksumAlgorithm>(),
                    It.IsAny<IProgress<double>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync("abc123");
            var vm = new SfvPanelViewModel(
                checksum.Object, NullLogger<SfvPanelViewModel>.Instance);
            vm.AddFiles([file]);

            await vm.VerifyAllCommand.ExecuteAsync(null);

            vm.Files[0].State.Should().Be(SfvState.Calculated);
            vm.VerifyActionLabel.Should().Be("Calculate checksums");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyAll_CollectionClearedDuringCalculation_UsesSnapshotAndCancelsSafely()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sfv_").FullName;
        try
        {
            var paths = Enumerable.Range(1, 2)
                .Select(index => Path.Combine(root, $"episode-{index}.mkv"))
                .ToArray();
            foreach (var path in paths)
                await File.WriteAllTextAsync(path, path);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var checksum = new Mock<IChecksumService>();
            checksum.Setup(service => service.ComputeAsync(
                    paths[0],
                    It.IsAny<ChecksumAlgorithm>(),
                    It.IsAny<IProgress<double>>(),
                    It.IsAny<CancellationToken>()))
                .Returns(async (string _, ChecksumAlgorithm _, IProgress<double>? _, CancellationToken ct) =>
                {
                    started.SetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    return "unreachable";
                });
            var vm = new SfvPanelViewModel(
                checksum.Object, NullLogger<SfvPanelViewModel>.Instance);
            vm.AddFiles(paths);

            var running = vm.VerifyAllCommand.ExecuteAsync(null);
            await started.Task;
            vm.Files.Clear();
            vm.CancelCommand.Execute(null);
            var act = () => running;

            await act.Should().NotThrowAsync();
            vm.IsVerifying.Should().BeFalse();
            vm.TotalProgressText.Should().StartWith("Cancelled");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddChecksumManifest_ManifestEscapingDirectory_IsRejected()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sfv_").FullName;
        try
        {
            var manifest = Path.Combine(root, "checksums.md5");
            await File.WriteAllTextAsync(manifest, "00000000000000000000000000000000 ../outside.bin");
            var vm = new SfvPanelViewModel(
                Mock.Of<IChecksumService>(), NullLogger<SfvPanelViewModel>.Instance);

            var act = () => vm.AddChecksumManifest(manifest);

            act.Should().Throw<InvalidDataException>()
                .WithMessage("*escapes its directory*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddChecksumManifest_ParseFailure_PreservesFilesAlgorithmAndReportsStatus()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sfv_manifest_").FullName;
        try
        {
            var existingFile = Path.Combine(root, "existing.mkv");
            var manifest = Path.Combine(root, "checksums.md5");
            await File.WriteAllTextAsync(existingFile, "content");
            await File.WriteAllTextAsync(
                manifest,
                """
                00000000000000000000000000000000 existing.mkv
                malformed-line
                """);
            var vm = new SfvPanelViewModel(
                Mock.Of<IChecksumService>(), NullLogger<SfvPanelViewModel>.Instance);
            vm.AddFiles([existingFile]);
            vm.SelectedAlgorithmIndex = 4;
            var originalItem = vm.Files.Single();

            var act = () => vm.AddChecksumManifest(manifest);

            act.Should().Throw<InvalidDataException>();
            vm.SelectedAlgorithmIndex.Should().Be(4);
            vm.Files.Should().ContainSingle().Which.Should().BeSameAs(originalItem);
            vm.StatusMessage.Should().Contain("could not be loaded");
            vm.StatusMessage.Should().Contain("Invalid checksum entry");
            vm.TotalProgressText.Should().Be(vm.StatusMessage);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AddChecksumManifest_MissingFile_PreservesStateAndReportsStatus()
    {
        var vm = new SfvPanelViewModel();
        var originalPath = Path.Combine(
            Path.GetTempPath(),
            $"missing-checksum-{Guid.NewGuid():N}.md5");
        vm.AddFiles([]);
        vm.SelectedAlgorithmIndex = 3;

        var act = () => vm.AddChecksumManifest(originalPath);

        act.Should().Throw<FileNotFoundException>();
        vm.SelectedAlgorithmIndex.Should().Be(3);
        vm.Files.Should().BeEmpty();
        vm.StatusMessage.Should().Contain("Checksum manifest not found");
    }
}
