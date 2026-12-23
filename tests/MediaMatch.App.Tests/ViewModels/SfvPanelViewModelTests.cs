using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.Services;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class SfvPanelViewModelTests
{
    [Fact]
    public async Task RowActions_TargetOnlyTheSelectedFileAndNeverCopyErrorText()
    {
        var vm = new SfvPanelViewModel();
        var row = new SfvFileItemViewModel
        {
            FileName = "two.mkv", FilePath = Path.GetFullPath("two.mkv"),
            State = SfvState.Mismatch, ExpectedHash = "AAAAAAAA", HashValue = "BB000003"
        };
        vm.Files.Add(new() { FileName = "one.mkv" });
        vm.Files.Add(row);
        var copied = new List<string>();
        var opened = new List<string>();
        Task<bool> Reveal(string path)
        {
            opened.Add(path);
            return Task.FromResult(true);
        }

        vm.CopyHash(row, copied.Add);
        vm.StatusMessage.Should().Be("Copied hash for two.mkv.");
        await vm.RevealFileAsync(row, Reveal);
        row.State = SfvState.Failed;
        row.HashValue = "ERROR";
        vm.CopyHash(row, copied.Add);
        vm.RemoveFile(row);
        await vm.RevealFileAsync(row, Reveal);

        copied.Should().Equal("BB000003");
        opened.Should().Equal(row.FilePath);
    }

    [Fact]
    public async Task RowActions_ClipboardAndExplorerFailures_ReportRecoverableStatus()
    {
        var vm = new SfvPanelViewModel();
        var row = new SfvFileItemViewModel { FileName = "two.mkv", State = SfvState.Match, HashValue = "BB000003" };
        vm.Files.Add(row);

        vm.CopyHash(row, _ => throw new System.Runtime.InteropServices.COMException());
        vm.StatusMessage.Should().Contain("Check the clipboard");
        await vm.RevealFileAsync(row, _ => Task.FromResult(false));
        vm.StatusMessage.Should().Contain("Could not open");
        await vm.RevealFileAsync(row, _ => throw new FileNotFoundException());
        vm.StatusMessage.Should().Contain("Cannot reveal two.mkv");
    }

    [Fact]
    public async Task VerifyAll_EmbeddedChecksums_VerifiesOnlyValidCrc32AndResetsOnAlgorithmChange()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var names = new[] { "[Group] Show [cbf43926] [1080p]", "Mismatch [CBF43927]", "Bad [CBF4392G]", "Absent [FansubHD]" };
            var paths = names.Select(name => Path.Combine(directory.FullName, name + ".mkv")).ToArray();
            foreach (var path in paths)
                await File.WriteAllTextAsync(path, "123456789");

            var vm = new SfvPanelViewModel(new ChecksumService(), null);
            vm.AddFiles(paths);
            vm.VerifyActionLabel.Should().Be("Verify checksums");
            await vm.VerifyAllCommand.ExecuteAsync(null);
            vm.Files.Select(file => file.State).Should().Equal(
                SfvState.Match, SfvState.Mismatch, SfvState.Calculated, SfvState.Calculated);
            vm.Files[1].AutomationName.Should().Contain("actual CBF43926").And.Contain("expected CBF43927");
            vm.Files[2].StateLabel.Should().Contain("invalid filename CRC32");
            vm.Files[3].StateLabel.Should().Be("Calculated");
            vm.Files.Should().OnlyContain(file => file.CanCopyHash && file.HashValue == "CBF43926");

            vm.RemoveFile(vm.Files[1]);
            vm.Files.Select(file => file.FilePath).Should().Equal(paths[0], paths[2], paths[3]);
            (await File.ReadAllTextAsync(paths[1])).Should().Be("123456789");
            vm.SelectedAlgorithmIndex = 3;
            vm.Files.Should().OnlyContain(file => !file.CanCopyHash && file.ExpectedHash == "");
            await vm.VerifyAllCommand.ExecuteAsync(null);
            vm.Files.Should().OnlyContain(file => file.State == SfvState.Calculated && file.HashValue.Length == 64);
            vm.SelectedAlgorithmIndex = 0;
            vm.Files[0].ExpectedHash.Should().Be("CBF43926");
            vm.CanExportSfv.Should().BeFalse();

            var manifest = Path.Combine(directory.FullName, "test.sfv");
            await File.WriteAllTextAsync(manifest, $"{Path.GetFileName(paths[0])} 00000000");
            vm.AddChecksumManifest(manifest);
            vm.CanChangeAlgorithm.Should().BeFalse();
            await vm.VerifyAllCommand.ExecuteAsync(null);
            vm.Files.Should().ContainSingle().Which.State.Should().Be(SfvState.Mismatch);
            vm.Files[0].ExpectedHash.Should().Be("00000000");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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

    [Theory]
    [InlineData(0, ChecksumAlgorithm.Crc32)]
    [InlineData(1, ChecksumAlgorithm.Md5)]
    [InlineData(2, ChecksumAlgorithm.Sha1)]
    [InlineData(3, ChecksumAlgorithm.Sha256)]
    [InlineData(4, ChecksumAlgorithm.Sha512)]
    [InlineData(5, ChecksumAlgorithm.Sha3)]
    public async Task VerifyAll_SelectedAlgorithm_MapsToChecksumService(
        int algorithmIndex,
        ChecksumAlgorithm expectedAlgorithm)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sfv_algorithm_").FullName;
        try
        {
            var file = Path.Combine(root, "episode.mkv");
            await File.WriteAllTextAsync(file, "content");
            var checksum = new Mock<IChecksumService>();
            checksum.Setup(service => service.ComputeAsync(
                    file,
                    expectedAlgorithm,
                    It.IsAny<IProgress<double>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync("abc123");
            var vm = new SfvPanelViewModel(
                checksum.Object, NullLogger<SfvPanelViewModel>.Instance)
            {
                SelectedAlgorithmIndex = algorithmIndex
            };
            vm.AddFiles([file]);

            await vm.VerifyAllCommand.ExecuteAsync(null);

            if (algorithmIndex == 5 && !vm.IsSha3Supported)
            {
                checksum.Verify(
                    service => service.ComputeAsync(
                        It.IsAny<string>(),
                        It.IsAny<ChecksumAlgorithm>(),
                        It.IsAny<IProgress<double>>(),
                        It.IsAny<CancellationToken>()),
                    Times.Never);
                vm.Files[0].State.Should().Be(SfvState.Pending);
                return;
            }

            checksum.Verify(
                service => service.ComputeAsync(
                    file,
                    expectedAlgorithm,
                    It.IsAny<IProgress<double>>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
            vm.StatusMessage.Should().Be(
                "Checksum operation complete — 1 calculated.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyAll_FailedFile_ReportsAggregateFailure()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sfv_failure_").FullName;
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
                .ThrowsAsync(new IOException("synthetic checksum failure"));
            var vm = new SfvPanelViewModel(
                checksum.Object, NullLogger<SfvPanelViewModel>.Instance);
            vm.AddFiles([file]);

            await vm.VerifyAllCommand.ExecuteAsync(null);

            vm.Files[0].State.Should().Be(SfvState.Failed);
            vm.StatusMessage.Should().Be(
                "Checksum operation complete — 1 failed.");
            vm.TotalProgressText.Should().Be(vm.StatusMessage);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyAll_ValidCrc32_EnablesAndFormatsSfvExport()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sfv_export_").FullName;
        try
        {
            var paths = new[]
            {
                Path.Combine(root, "episode 01.mkv"),
                Path.Combine(root, "episode-02.mkv")
            };
            foreach (var path in paths)
                await File.WriteAllTextAsync(path, "content");
            var checksum = new Mock<IChecksumService>();
            checksum.SetupSequence(service => service.ComputeAsync(
                    It.IsAny<string>(),
                    ChecksumAlgorithm.Crc32,
                    It.IsAny<IProgress<double>>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync("deadbeef")
                .ReturnsAsync("abcdef01");
            var vm = new SfvPanelViewModel(
                checksum.Object,
                NullLogger<SfvPanelViewModel>.Instance);
            vm.AddFiles(paths);

            await vm.VerifyAllCommand.ExecuteAsync(null);

            vm.CanExportSfv.Should().BeTrue();
            vm.ExportSfvCommand.CanExecute(null).Should().BeTrue();
            vm.BuildSfvManifest().Should().Be(
                $"episode 01.mkv DEADBEEF{Environment.NewLine}episode-02.mkv ABCDEF01");

            vm.SelectedAlgorithmIndex = 1;

            vm.CanExportSfv.Should().BeFalse();
            vm.ExportSfvCommand.CanExecute(null).Should().BeFalse();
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
            vm.ClearCommand.CanExecute(null).Should().BeFalse();
            vm.LoadFilesCommand.CanExecute(null).Should().BeFalse();
            vm.LoadChecksumFileCommand.CanExecute(null).Should().BeFalse();
            vm.Files.Clear();
            vm.CancelCommand.Execute(null);
            var act = () => running;

            await act.Should().NotThrowAsync();
            vm.IsVerifying.Should().BeFalse();
            vm.TotalProgressText.Should().StartWith("Cancelled");
            vm.StatusMessage.Should().Be(vm.TotalProgressText);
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

    [Theory]
    [InlineData(".sfv", "checksum", "this is not a valid")]
    [InlineData(".sfv", "ABC", "episode.mkv")]
    [InlineData(".md5", "DEADBEEF", "episode.mkv")]
    [InlineData(".sha1", "0123456789abcdef0123456789abcdef01234567xz", "episode.mkv")]
    [InlineData(".sha256", "DEADBEEF", "episode.mkv")]
    [InlineData(".sha512", "DEADBEEF", "episode.mkv")]
    [InlineData(".md5", "d41d8cd98f00b204e9800998ecf8427e", "")]
    public async Task AddChecksumManifest_InvalidDigestOrFileName_PreservesLoadedEntries(
        string extension, string digest, string fileName)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sfv_manifest_").FullName;
        try
        {
            var existingFile = Path.Combine(root, "existing.mkv");
            var manifest = Path.Combine(root, $"checksums{extension}");
            await File.WriteAllTextAsync(existingFile, "content");
            await File.WriteAllTextAsync(
                manifest,
                extension == ".sfv" ? $"{fileName} {digest}" : $"{digest} *{fileName}");
            var vm = new SfvPanelViewModel(
                Mock.Of<IChecksumService>(), NullLogger<SfvPanelViewModel>.Instance);
            vm.AddFiles([existingFile]);
            vm.SelectedAlgorithmIndex = 4;
            var originalItem = vm.Files.Single();

            var act = () => vm.AddChecksumManifest(manifest);

            act.Should().Throw<InvalidDataException>().WithMessage("*Invalid checksum entry*");
            vm.Files.Should().ContainSingle().Which.Should().BeSameAs(originalItem);
            vm.SelectedAlgorithmIndex.Should().Be(4);
            vm.TotalProgressText.Should().Contain("could not be loaded");
            (await File.ReadAllTextAsync(existingFile)).Should().Be("content");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(".sfv", 8)]
    [InlineData(".md5", 32)]
    [InlineData(".sha1", 40)]
    [InlineData(".sha256", 64)]
    [InlineData(".sha512", 128)]
    public async Task AddChecksumManifest_ValidDigestAndSpacedFileName_LoadsEntry(
        string extension, int digestLength)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sfv_manifest_").FullName;
        try
        {
            const string fileName = "episode with spaces.mkv";
            var file = Path.Combine(root, fileName);
            var digest = new string('a', digestLength);
            var manifest = Path.Combine(root, $"checksums{extension}");
            await File.WriteAllTextAsync(file, "content");
            await File.WriteAllTextAsync(
                manifest,
                extension == ".sfv" ? $"{fileName} {digest}" : $"{digest} *{fileName}");
            var vm = new SfvPanelViewModel();

            vm.AddChecksumManifest(manifest);

            var item = vm.Files.Should().ContainSingle().Which;
            item.FilePath.Should().Be(file);
            item.ExpectedHash.Should().Be(digest);
            item.State.Should().Be(SfvState.Pending);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
