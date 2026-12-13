using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class UpdateViewModelTests
{
    [Fact]
    public async Task CheckForUpdatesAsync_Unsupported_DoesNotReportUpToDate()
    {
        var service = new Mock<IUpdateCheckService>();
        service.Setup(s => s.CheckForUpdatesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpdateCheckResult(UpdateCheckStatus.Unsupported));
        var vm = new UpdateViewModel(
            service.Object, NullLogger<UpdateViewModel>.Instance);

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        vm.IsUpdateAvailable.Should().BeFalse();
        vm.LatestVersion.Should().BeNull();
        vm.ReleaseNotes.Should().BeNull();
        vm.StatusMessage.Should().Contain("aren't supported");
    }

    [Fact]
    public async Task CheckForUpdatesAsync_UpdateAvailable_PreservesOnlyActualReleaseDetails()
    {
        var service = new Mock<IUpdateCheckService>();
        service.Setup(s => s.CheckForUpdatesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpdateCheckResult(
                UpdateCheckStatus.UpdateAvailable,
                "0.4.0",
                "Release notes"));
        var vm = new UpdateViewModel(
            service.Object, NullLogger<UpdateViewModel>.Instance);

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        vm.IsUpdateAvailable.Should().BeTrue();
        vm.LatestVersion.Should().Be("0.4.0");
        vm.ReleaseNotes.Should().Be("Release notes");
    }
}
