using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class FileItemViewModelTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PreviewDestination_InvalidDestinationName_ReturnsSafeEmptyState(
        string? newFileName)
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFolder = @"D:\Library",
            NewFileName = newFileName!
        };

        item.PreviewDestination.Should().BeEmpty();
        item.PreviewDestinationFileName.Should().BeEmpty();
        item.PreviewDestinationFolder.Should().BeEmpty();
        item.DestinationAutomationName.Should().Be("No proposed destination");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PreviewDestination_WithoutDestinationFolder_FallsBackToSourceFolder(string? newFolder)
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFolder = newFolder!,
            NewFileName = "Episode 01.mkv"
        };

        item.PreviewDestination.Should().Be(@"C:\Media\Incoming\Episode 01.mkv");
        item.PreviewDestinationFolder.Should().Be(@"C:\Media\Incoming");
        item.PreviewDestinationFileName.Should().Be("Episode 01.mkv");
    }

    [Fact]
    public void PreviewDestination_UncSource_UsesSourceFolder()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"\\server\media\incoming\episode.mkv",
            NewFileName = "Episode 01.mkv"
        };

        item.PreviewDestination.Should().Be(@"\\server\media\incoming\Episode 01.mkv");
        item.PreviewDestinationFolder.Should().Be(@"\\server\media\incoming");
    }

    [Fact]
    public void PreviewDestination_RelativeSource_UsesRelativeFolder()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"incoming\episode.mkv",
            NewFolder = @"reviewed",
            NewFileName = "Episode 01.mkv"
        };

        item.PreviewDestination.Should().Be(
            Path.Combine("reviewed", "Episode 01.mkv"));
    }

    [Fact]
    public void DestinationProperties_ChangingNewFolder_RaiseNotifications()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFileName = "Episode 01.mkv"
        };
        var changedProperties = new HashSet<string>();
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
                changedProperties.Add(args.PropertyName);
        };

        item.NewFolder = @"D:\Library";

        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestination));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFileName));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFolder));
        changedProperties.Should().Contain(nameof(FileItemViewModel.DestinationAutomationName));
        item.PreviewDestination.Should().Be(@"D:\Library\Episode 01.mkv");
    }

    [Fact]
    public void DestinationProperties_ChangingDestinationName_RaiseNotifications()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFolder = @"D:\Library",
            NewFileName = "old.mkv"
        };
        var changedProperties = new HashSet<string>();
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
                changedProperties.Add(args.PropertyName);
        };

        item.NewFileName = "new.mkv";

        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestination));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFileName));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFolder));
        changedProperties.Should().Contain(nameof(FileItemViewModel.DestinationAutomationName));
        item.PreviewDestination.Should().Be(@"D:\Library\new.mkv");
    }

    [Fact]
    public void DestinationProperties_ChangingSourcePath_RaiseNotifications()
    {
        var item = new FileItemViewModel
        {
            FilePath = @"C:\Media\Incoming\episode.mkv",
            NewFileName = "Episode 01.mkv"
        };
        var changedProperties = new HashSet<string>();
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
                changedProperties.Add(args.PropertyName);
        };

        item.FilePath = @"C:\Media\Other\episode.mkv";

        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestination));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFileName));
        changedProperties.Should().Contain(nameof(FileItemViewModel.PreviewDestinationFolder));
        changedProperties.Should().Contain(nameof(FileItemViewModel.DestinationAutomationName));
        item.PreviewDestination.Should().Be(@"C:\Media\Other\Episode 01.mkv");
    }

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
