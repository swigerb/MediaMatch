using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class FileItemViewModelTests
{
    [Fact]
    public void PreviewDestination_WithoutNewFolder_UsesSourceFolder()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFileName = "Episode 01.mkv"
        };

        item.PreviewDestination.Should().Be(@"C:\Media\Incoming\Episode 01.mkv");
    }

    [Fact]
    public void PreviewDestination_WithNewFolder_UsesReviewedFolder()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFolder = @"D:\Library\Series\Season 01",
            NewFileName = "Episode 01.mkv"
        };

        item.PreviewDestination.Should().Be(@"D:\Library\Series\Season 01\Episode 01.mkv");
        item.PreviewDestinationFileName.Should().Be("Episode 01.mkv");
        item.PreviewDestinationFolder.Should().Be(@"D:\Library\Series\Season 01");
        item.DestinationAutomationName.Should()
            .Be(@"Proposed destination: D:\Library\Series\Season 01\Episode 01.mkv");
    }

    [Fact]
    public void FromPreview_UsesIdentityThatProducedReviewedDestination()
    {
        var identity = new MatchIdentity(
            MediaType.Movie,
            "Bound Movie",
            2024,
            null,
            null,
            null,
            "TMDb",
            "42");
        var preview = new FileOrganizationResult(
            @"C:\Incoming\source.mkv",
            @"D:\Library\Bound Movie (2024)\Bound Movie (2024).mkv",
            0.97f,
            MediaType.Movie,
            [],
            true,
            identity);

        var row = FileItemViewModel.FromPreview(preview);

        row.NewFileName.Should().Be("Bound Movie (2024).mkv");
        row.NewFolder.Should().Be(@"D:\Library\Bound Movie (2024)");
        row.MatchIdentity.Should().Be("Bound Movie (2024)");
        row.ProviderSource.Should().Be("TMDb");
        row.ProviderId.Should().Be("42");
        row.IsMatched.Should().BeTrue();
    }
}
