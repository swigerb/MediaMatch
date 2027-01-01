using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Paths;
using MediaMatch.Infrastructure.Persistence;
using Moq;

namespace MediaMatch.App.Tests.Services;

public sealed class WalkthroughStartupTests
{
    [Theory]
    [InlineData(false, null, true)]
    [InlineData(true, null, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public void ShouldStart_OnlyForFreshProfilesOrExplicitReset(
        bool settingsExist, bool? hasSeen, bool expected)
    {
        WalkthroughStartup.ShouldStart(settingsExist, hasSeen, _ => null, captureBuild: false)
            .Should().Be(expected);
    }

    [Theory]
    [InlineData(MediaMatchPaths.SettingsDirectoryVariable, false)]
    [InlineData(MediaMatchPaths.LogDirectoryVariable, false)]
    [InlineData("CI", false)]
    [InlineData("GITHUB_ACTIONS", false)]
    [InlineData("WINAPP_UI_WORKFLOW_ID", false)]
    [InlineData(null, true)]
    public void ShouldStart_EachAutomationSignalSuppressesFirstRunAndReset(
        string? variable, bool captureBuild)
    {
        string? EnvironmentValue(string name) => name == variable ? "1" : null;

        WalkthroughStartup.ShouldStart(false, null, EnvironmentValue, captureBuild).Should().BeFalse();
        WalkthroughStartup.ShouldStart(true, false, EnvironmentValue, captureBuild).Should().BeFalse();
    }

    [Fact]
    public async Task TryClaimAsync_FreshProfile_AllowsOnlyOneWindowAndPersistsBeforeDismissal()
    {
        var directory = Directory.CreateTempSubdirectory("mm_walkthrough_");
        try
        {
            var encryption = Mock.Of<ISettingsEncryption>();
            using var first = new SettingsRepository(encryption, directory.FullName);
            using var second = new SettingsRepository(encryption, directory.FullName);
            var fresh = await first.LoadAsync();
            WalkthroughStartup.ShouldStart(first.SettingsFileExists(), fresh.HasSeenWalkthrough,
                _ => null, captureBuild: false).Should().BeTrue();

            var results = await Task.WhenAll(
                WalkthroughStartup.TryClaimAsync(first),
                WalkthroughStartup.TryClaimAsync(second));

            results.Should().BeEquivalentTo([true, false]);
            using var reopened = new SettingsRepository(encryption, directory.FullName);
            (await reopened.LoadAsync()).HasSeenWalkthrough.Should().BeTrue();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task LegacyProfile_SkipsWalkthroughUntilReset_ThenPersistsClaimAcrossRestarts()
    {
        var directory = Directory.CreateTempSubdirectory("mm_walkthrough_");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "settings.json"), "{}");
            var encryption = Mock.Of<ISettingsEncryption>();
            using (var repository = new SettingsRepository(encryption, directory.FullName))
            {
                var legacy = await repository.LoadAsync();
                legacy.HasSeenWalkthrough.Should().BeNull();
                WalkthroughStartup.ShouldStart(repository.SettingsFileExists(), legacy.HasSeenWalkthrough,
                    _ => null, captureBuild: false).Should().BeFalse();

                await repository.UpdateAsync(settings => settings.HasSeenWalkthrough = false);
                var reset = await repository.LoadAsync();
                WalkthroughStartup.ShouldStart(repository.SettingsFileExists(), reset.HasSeenWalkthrough,
                    _ => null, captureBuild: false).Should().BeTrue();
                (await WalkthroughStartup.TryClaimAsync(repository)).Should().BeTrue();
            }

            using var reopened = new SettingsRepository(encryption, directory.FullName);
            (await reopened.LoadAsync()).HasSeenWalkthrough.Should().BeTrue();
            (await WalkthroughStartup.TryClaimAsync(reopened)).Should().BeFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
