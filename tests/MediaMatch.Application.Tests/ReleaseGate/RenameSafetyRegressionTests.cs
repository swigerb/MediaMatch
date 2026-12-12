using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class RenameSafetyRegressionTests
{
    [Fact]
    public async Task ApplyAsync_DestinationOutsideOutputRoot_IsRejected()
    {
        var tempRoot = Directory.CreateTempSubdirectory("mediamatch_gate10_").FullName;
        try
        {
            var outside = Directory.CreateDirectory(Path.Combine(tempRoot, "outside")).FullName;
            var outputRoot = Directory.CreateDirectory(Path.Combine(tempRoot, "output")).FullName;
            var source = Path.Combine(outputRoot, "source.mkv");
            await File.WriteAllTextAsync(source, "source");
            var escapedDestination = Path.Combine(outside, "escaped.mkv");

            var preview = new Mock<IRenamePreviewService>();
            var fileSystem = new Mock<IFileSystem>();
            var sut = new FileOrganizationService(preview.Object, fileSystem.Object);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                RenameAction.Move,
                [new FileOrganizationResult(
                    source, escapedDestination, 0.9f, MediaType.Movie, [], true)]);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            fileSystem.Verify(f => f.MoveFile(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            File.Exists(escapedDestination).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_PreexistingDestination_IsNotOverwritten()
    {
        var tempRoot = Directory.CreateTempSubdirectory("mediamatch_gate12_").FullName;
        try
        {
            var source = Path.Combine(tempRoot, "source.mkv");
            var destination = Path.Combine(tempRoot, "existing.mkv");
            await File.WriteAllTextAsync(source, "source");
            await File.WriteAllTextAsync(destination, "preexisting");

            var preview = new Mock<IRenamePreviewService>();
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(f => f.FileExists(destination)).Returns(true);
            var sut = new FileOrganizationService(preview.Object, fileSystem.Object);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                tempRoot,
                RenameAction.Copy,
                [new FileOrganizationResult(
                    source, destination, 0.9f, MediaType.Movie, [], true)]);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            fileSystem.Verify(f => f.CopyFile(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            (await File.ReadAllTextAsync(destination)).Should().Be("preexisting");
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
}
