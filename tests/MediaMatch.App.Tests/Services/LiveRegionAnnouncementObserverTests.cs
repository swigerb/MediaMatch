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
        using var observer = new LiveRegionAnnouncementObserver(
            viewModel,
            nameof(ConsoleViewModel.LiveRegionText),
            () => viewModel.LiveRegionText,
            announcements.Add);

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
}

