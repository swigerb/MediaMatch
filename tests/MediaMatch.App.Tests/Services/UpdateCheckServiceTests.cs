using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.Services;

public sealed class UpdateCheckServiceTests
{
    [Theory]
    [InlineData("1.0.1", UpdateCheckStatus.UpdateAvailable)]
    [InlineData("1.0.0", UpdateCheckStatus.UpToDate)]
    [InlineData("0.9.0", UpdateCheckStatus.UpToDate)]
    public async Task CheckForUpdatesAsync_StableRelease_IgnoresBuildMetadata(string latest, UpdateCheckStatus status)
    {
        var feed = new Mock<IReleaseFeed>();
        feed.Setup(f => f.GetLatestAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublishedRelease(latest, $"v{latest}", null, null));
        var service = new UpdateCheckService(feed.Object, "1.0.0+abc123");
        feed.VerifyNoOtherCalls();

        var result = await service.CheckForUpdatesAsync();

        result.Status.Should().Be(status);
        result.LatestVersion.Should().Be(latest);
        service.IsUpdateAvailable.Should().Be(status == UpdateCheckStatus.UpdateAvailable);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_MissingRelease_ClearsPreviousResultWithoutFalseSuccess()
    {
        var feed = new Mock<IReleaseFeed>();
        feed.SetupSequence(f => f.GetLatestAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublishedRelease("1.1.0", "v1.1.0", null, null))
            .ReturnsAsync((PublishedRelease?)null);
        var service = new UpdateCheckService(feed.Object, "1.0.0");
        await service.CheckForUpdatesAsync();
        service.IsUpdateAvailable.Should().BeTrue();

        (await service.CheckForUpdatesAsync()).Status.Should().Be(UpdateCheckStatus.Unknown);
        service.IsUpdateAvailable.Should().BeFalse();
        service.LatestVersion.Should().BeNull();
    }
}
