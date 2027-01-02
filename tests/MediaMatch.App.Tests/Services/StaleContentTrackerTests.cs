using FluentAssertions;
using MediaMatch.App.Services;

namespace MediaMatch.App.Tests.Services;

public sealed class StaleContentTrackerTests
{
    [Fact]
    public void IsStale_ContentSeenFirstTime_IsCurrent()
    {
        var tracker = new StaleContentTracker();
        tracker.Invalidate();

        tracker.IsStale(new object()).Should().BeFalse();
    }

    [Fact]
    public void IsStale_AppearanceChangedAfterContentWasSeen_IsStaleUntilMarkedCurrent()
    {
        var tracker = new StaleContentTracker();
        var cachedPage = new object();
        tracker.IsStale(cachedPage);

        tracker.Invalidate();

        tracker.IsStale(cachedPage).Should().BeTrue();
        tracker.MarkCurrent(cachedPage);
        tracker.IsStale(cachedPage).Should().BeFalse();
    }

    [Fact]
    public void IsStale_SeveralChangesWhileAway_NeedsOneRefresh()
    {
        var tracker = new StaleContentTracker();
        var cachedPage = new object();
        var otherPage = new object();
        tracker.IsStale(cachedPage);
        tracker.IsStale(otherPage);

        tracker.Invalidate();
        tracker.Invalidate();
        tracker.MarkCurrent(cachedPage);

        tracker.IsStale(cachedPage).Should().BeFalse();
        tracker.IsStale(otherPage).Should().BeTrue();
    }
}
