using System.Diagnostics;
using FluentAssertions;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Time.Testing;

namespace MediaMatch.Infrastructure.Tests.Http;

public sealed class ProviderRateLimiterTests
{
    [Fact]
    public async Task TvMazeLimiter_RollingTenSecondWindow_NeverExceedsEighteen()
    {
        var time = new FakeTimeProvider(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var registry = new ProviderRateLimiterRegistry(time);
        var limiter = registry.Get(ProviderHttpClientNames.TvMaze).Single();
        var acquired = new List<DateTimeOffset>();

        for (var index = 0; index < 18; index++)
        {
            using var lease = await limiter.AcquireAsync();
            lease.IsAcquired.Should().BeTrue();
            acquired.Add(time.GetUtcNow());
        }

        var nineteenth = limiter.AcquireAsync().AsTask();
        await Task.Yield();
        nineteenth.IsCompleted.Should().BeFalse();

        time.Advance(TimeSpan.FromSeconds(9.999));
        await Task.Yield();
        nineteenth.IsCompleted.Should().BeFalse();
        time.Advance(TimeSpan.FromMilliseconds(1));
        var nineteenthLease = await nineteenth;
        acquired.Add(time.GetUtcNow());
        nineteenthLease.Dispose();

        acquired
            .Where(timestamp => timestamp > acquired[^1].AddSeconds(-10))
            .Should()
            .HaveCount(1);
    }

    [Fact]
    public async Task WikidataLimiter_ConcurrentRequests_NeverExceedsTwo()
    {
        using var registry = new ProviderRateLimiterRegistry();
        var concurrency = registry.Get(ProviderHttpClientNames.Wikidata)[0];
        var first = await concurrency.AcquireAsync();
        var second = await concurrency.AcquireAsync();
        var third = concurrency.AcquireAsync().AsTask();
        await Task.Yield();

        first.IsAcquired.Should().BeTrue();
        second.IsAcquired.Should().BeTrue();
        third.IsCompleted.Should().BeFalse();
        first.Dispose();
        using var thirdLease = await third;
        thirdLease.IsAcquired.Should().BeTrue();
        second.Dispose();
    }

    [Fact]
    public async Task JikanLimiter_ThirdImmediateRequest_WaitsUntilNextWindow()
    {
        using var registry = new ProviderRateLimiterRegistry();
        var perSecond = registry.Get(ProviderHttpClientNames.Jikan)[0];
        var first = await perSecond.AcquireAsync();
        var second = await perSecond.AcquireAsync();
        var started = Stopwatch.GetTimestamp();
        var third = perSecond.AcquireAsync().AsTask();
        await Task.Delay(50);

        third.IsCompleted.Should().BeFalse();
        first.Dispose();
        second.Dispose();
        using var thirdLease = await third.WaitAsync(TimeSpan.FromSeconds(2));
        Stopwatch.GetElapsedTime(started).Should().BeGreaterThanOrEqualTo(
            TimeSpan.FromMilliseconds(800));
        thirdLease.IsAcquired.Should().BeTrue();
    }
}
