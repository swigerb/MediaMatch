using FluentAssertions;
using MediaMatch.App.ViewModels;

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
    }
}
