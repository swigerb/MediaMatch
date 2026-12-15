using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.App.Tests.Services;

public sealed class UpdateCheckServiceTests
{
    [Fact]
    public async Task CheckForUpdatesAsync_Stub_ReportsUnsupportedWithoutFalseSuccess()
    {
        var service = new UpdateCheckService(
            NullLogger<UpdateCheckService>.Instance);

        var result = await service.CheckForUpdatesAsync();

        service.SupportsUpdateChecks.Should().BeFalse();
        result.Status.Should().Be(UpdateCheckStatus.Unsupported);
        result.LatestVersion.Should().BeNull();
        result.ReleaseNotes.Should().BeNull();
        service.IsUpdateAvailable.Should().BeFalse();
    }
}
