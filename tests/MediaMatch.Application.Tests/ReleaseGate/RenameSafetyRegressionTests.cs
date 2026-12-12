using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class RenameSafetyRegressionTests
{
    [Fact(Skip = "Pending #10 fix")]
    public async Task OrganizeAsync_DestinationOutsideOutputRoot_IsRejected()
    {
        var tempRoot = Directory.CreateTempSubdirectory("mediamatch_gate10_").FullName;
        try
        {
            var outside = Directory.CreateDirectory(Path.Combine(tempRoot, "outside")).FullName;
            var source = Path.Combine(tempRoot, "source.mkv");
            await File.WriteAllTextAsync(source, "source");
            var escapedDestination = Path.Combine(outside, "escaped.mkv");

            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(p => p.PreviewAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([new FileOrganizationResult(
                    source, escapedDestination, 0.9f, MediaType.Movie, [], true)]);

            var fileSystem = new Mock<IFileSystem>();
            var sut = new FileOrganizationService(preview.Object, fileSystem.Object);

            var results = await sut.OrganizeAsync([source], "{n}", RenameAction.Move);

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

    [Fact(Skip = "Pending #12 fix")]
    public async Task OrganizeAsync_PreexistingDestination_IsNotOverwritten()
    {
        var tempRoot = Directory.CreateTempSubdirectory("mediamatch_gate12_").FullName;
        try
        {
            var source = Path.Combine(tempRoot, "source.mkv");
            var destination = Path.Combine(tempRoot, "existing.mkv");
            await File.WriteAllTextAsync(source, "source");
            await File.WriteAllTextAsync(destination, "preexisting");

            var preview = new Mock<IRenamePreviewService>();
            preview.Setup(p => p.PreviewAsync(
                    It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([new FileOrganizationResult(
                    source, destination, 0.9f, MediaType.Movie, [], true)]);

            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(f => f.FileExists(destination)).Returns(true);
            var sut = new FileOrganizationService(preview.Object, fileSystem.Object);

            var results = await sut.OrganizeAsync([source], "{n}", RenameAction.Copy);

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
