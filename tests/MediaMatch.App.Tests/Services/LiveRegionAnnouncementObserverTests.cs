using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Tests.Services;

public sealed class LiveRegionAnnouncementObserverTests
{
    [Fact]
    public void Policy_SuppressesDuplicateAndEmptyTextButAllowsARepeatedReturn()
    {
        var policy = new LiveRegionAnnouncementPolicy();

        policy.TryGetAnnouncement("Ready", out var first).Should().BeTrue();
        first.Should().Be("Ready");
        policy.TryGetAnnouncement("Ready", out _).Should().BeFalse();
        policy.TryGetAnnouncement(string.Empty, out _).Should().BeFalse();
        policy.TryGetAnnouncement("Ready", out var second).Should().BeTrue();
        second.Should().Be("Ready");
    }

    [Fact]
    public void PropertyChanges_AnnounceDistinctNonEmptyTextOnceWhileAttached()
    {
        var viewModel = new ConsoleViewModel();
        var announcements = new List<string>();
        var policy = new LiveRegionAnnouncementPolicy();
        using var observer = new LiveRegionAnnouncementObserver(
            viewModel,
            nameof(ConsoleViewModel.LiveRegionText),
            () => viewModel.LiveRegionText,
            text =>
            {
                if (policy.TryGetAnnouncement(text, out var announcement))
                    announcements.Add(announcement);
            });

        observer.Attach();
        viewModel.LiveRegionText = "Completed.";
        viewModel.LiveRegionText = "Completed.";
        viewModel.LiveRegionText = string.Empty;
        viewModel.LiveRegionText = "Completed.";
        observer.Detach();
        viewModel.LiveRegionText = "Failed.";

        announcements.Should().Equal("Completed.", "Completed.");
    }

    [Fact]
    public void PropertyChanges_ForwardEmptyTextSoRaisePolicyCanReset()
    {
        var viewModel = new ConsoleViewModel();
        var observed = new List<string>();
        using var observer = new LiveRegionAnnouncementObserver(
            viewModel,
            nameof(ConsoleViewModel.LiveRegionText),
            () => viewModel.LiveRegionText,
            observed.Add);

        observer.Attach();
        viewModel.LiveRegionText = "Completed.";
        viewModel.LiveRegionText = string.Empty;

        observed.Should().Equal("Completed.", string.Empty);
    }

    [Fact]
    public void Attach_IsIdempotentAndAnnouncesEachNewSubscriptionTextOnce()
    {
        var viewModel = new ConsoleViewModel();
        var announcements = new List<string>();
        using var observer = new LiveRegionAnnouncementObserver(
            viewModel,
            nameof(ConsoleViewModel.LiveRegionText),
            () => viewModel.LiveRegionText,
            announcements.Add);

        observer.Attach();
        observer.Attach();
        viewModel.LiveRegionText = "Copied.";
        observer.Detach();
        observer.Attach();
        viewModel.LiveRegionText = "Cleared.";

        announcements.Should().Equal("Copied.", "Cleared.");
    }

    [Fact]
    public void HomeStatusPolicy_AnnouncesStartAndTerminalWhileSuppressingProgressFlood()
    {
        var policy = new HomeStatusAnnouncementPolicy();
        var provider = new object();
        policy.TryGetAnnouncement(provider, false, "Ready", out _).Should().BeFalse();
        policy.TryGetAnnouncement(provider, true, "Ready", out _).Should().BeFalse();
        policy.TryGetAnnouncement(provider, true, "Renaming 0/500...", out var started)
            .Should().BeTrue();
        started.Should().Be("Renaming 0/500...");

        for (var index = 1; index <= 500; index++)
        {
            policy.TryGetAnnouncement(
                provider,
                true,
                $"Renaming {index}/500...",
                out _).Should().BeFalse();
        }

        policy.TryGetAnnouncement(provider, false, "Done - 500 applied, 0 failed.", out var terminal)
            .Should().BeTrue();
        terminal.Should().Be("Done - 500 applied, 0 failed.");
        policy.TryGetAnnouncement(provider, false, "Ready", out _).Should().BeFalse();
    }

    [Fact]
    public void HomeStatusPolicy_UsesLatestTextAtStartAndSwitchingPanelsIsSilent()
    {
        var policy = new HomeStatusAnnouncementPolicy();
        var first = new object();
        var second = new object();
        policy.TryGetAnnouncement(first, false, "Ready", out _).Should().BeFalse();
        policy.TryGetAnnouncement(first, true, "Searching...", out var started)
            .Should().BeTrue();
        started.Should().Be("Searching...");

        policy.TryGetAnnouncement(second, true, "Searching episodes...", out _).Should().BeFalse();
        policy.TryGetAnnouncement(first, true, "Searching 2...", out _).Should().BeFalse();
        policy.TryGetAnnouncement(first, false, "Failed", out var terminal).Should().BeTrue();
        terminal.Should().Be("Failed");
    }
}

