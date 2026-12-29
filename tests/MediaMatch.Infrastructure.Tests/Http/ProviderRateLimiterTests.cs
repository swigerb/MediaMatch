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
            using var lease = await limiter.AcquireAsync().AsTask()
                .WaitAsync(TimeSpan.FromSeconds(60));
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
        var nineteenthLease = await nineteenth.WaitAsync(TimeSpan.FromSeconds(60));
        acquired.Add(time.GetUtcNow());
        nineteenthLease.Dispose();

        acquired
            .Where(timestamp => timestamp > acquired[^1].AddSeconds(-10))
            .Should()
            .HaveCount(1);
    }

    [Fact]
    public void TmdbLimiter_RollingSecond_StaysUnderFortyRequests()
    {
        var time = new FakeTimeProvider();
        using var registry = new ProviderRateLimiterRegistry(time);
        var limiter = registry.Get(ProviderHttpClientNames.Tmdb).Single();

        var acquired = Enumerable.Range(0, 100)
            .Count(_ => limiter.AttemptAcquire().IsAcquired);
        time.Advance(TimeSpan.FromSeconds(1));

        acquired.Should().Be(35);
        limiter.AttemptAcquire().IsAcquired.Should().BeTrue();
    }

    [Fact]
    public async Task WikidataLimiter_ConcurrentRequests_NeverExceedsTwo()
    {
        var time = new FakeTimeProvider();
        using var registry = new ProviderRateLimiterRegistry(time);
        var concurrency = registry.Get(ProviderHttpClientNames.Wikidata)[0];
        var first = await concurrency.AcquireAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(60));
        var second = await concurrency.AcquireAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(60));
        var third = concurrency.AcquireAsync().AsTask();
        await Task.Yield();

        first.IsAcquired.Should().BeTrue();
        second.IsAcquired.Should().BeTrue();
        third.IsCompleted.Should().BeFalse();
        first.Dispose();
        using var thirdLease = await third.WaitAsync(TimeSpan.FromSeconds(60));
        thirdLease.IsAcquired.Should().BeTrue();
        second.Dispose();
    }

    [Fact]
    public async Task WikidataLimiter_SixthRequestInOneSecond_Waits()
    {
        var time = new FakeTimeProvider();
        using var registry = new ProviderRateLimiterRegistry(time);
        var perSecond = registry.Get(ProviderHttpClientNames.Wikidata)[1];
        for (var index = 0; index < 5; index++)
            (await perSecond.AcquireAsync().AsTask()
                .WaitAsync(TimeSpan.FromSeconds(60))).Dispose();

        var sixth = perSecond.AcquireAsync().AsTask();
        await Task.Yield();
        sixth.IsCompleted.Should().BeFalse();

        time.Advance(TimeSpan.FromSeconds(1));
        (await sixth.WaitAsync(TimeSpan.FromSeconds(60))).Dispose();
    }

    [Fact]
    public async Task JikanLimiter_ThirdRequestInOneSecond_Waits()
    {
        var time = new FakeTimeProvider();
        using var registry = new ProviderRateLimiterRegistry(time);
        var perSecond = registry.Get(ProviderHttpClientNames.Jikan)[0];
        (await perSecond.AcquireAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(60))).Dispose();
        (await perSecond.AcquireAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(60))).Dispose();
        var third = perSecond.AcquireAsync().AsTask();
        await Task.Yield();

        third.IsCompleted.Should().BeFalse();
        time.Advance(TimeSpan.FromSeconds(1));
        using var thirdLease = await third.WaitAsync(TimeSpan.FromSeconds(60));
        thirdLease.IsAcquired.Should().BeTrue();
    }

    [Fact]
    public async Task JikanLimiter_SixtyFirstRequestInOneMinute_Waits()
    {
        var time = new FakeTimeProvider();
        using var registry = new ProviderRateLimiterRegistry(time);
        var perMinute = registry.Get(ProviderHttpClientNames.Jikan)[1];
        for (var index = 0; index < 60; index++)
            (await perMinute.AcquireAsync().AsTask()
                .WaitAsync(TimeSpan.FromSeconds(60))).Dispose();

        var sixtyFirst = perMinute.AcquireAsync().AsTask();
        await Task.Yield();
        sixtyFirst.IsCompleted.Should().BeFalse();

        time.Advance(TimeSpan.FromMinutes(1));
        (await sixtyFirst.WaitAsync(TimeSpan.FromSeconds(60))).Dispose();
    }

    [Fact]
    public async Task AniListLimiter_ThirdRequestInFourSeconds_Waits()
    {
        var time = new FakeTimeProvider();
        using var registry = new ProviderRateLimiterRegistry(time);
        var burst = registry.Get(ProviderHttpClientNames.AniList)[0];
        (await burst.AcquireAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(60))).Dispose();
        (await burst.AcquireAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(60))).Dispose();

        var third = burst.AcquireAsync().AsTask();
        await Task.Yield();
        third.IsCompleted.Should().BeFalse();

        time.Advance(TimeSpan.FromSeconds(4));
        (await third.WaitAsync(TimeSpan.FromSeconds(60))).Dispose();
    }
}
