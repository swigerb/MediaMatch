using FluentAssertions;
using MediaMatch.Core.Models;
using MediaMatch.Infrastructure.Caching;

namespace MediaMatch.Infrastructure.Tests.Caching;

public sealed class MetadataCachePolicyTests
{
    [Theory]
    [InlineData("Running")]
    [InlineData("Returning Series")]
    [InlineData("In Development")]
    public void GetTtl_ActiveSeries_UsesTwentyFourHours(string status)
    {
        var key = new MetadataCacheKey("tvmaze", "series-info", "42", "none", "1");
        var value = CreateSeries(status);

        MetadataCachePolicy.GetTtl(
                key,
                value,
                TimeSpan.FromDays(30),
                new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                true)
            .Should().Be(TimeSpan.FromHours(24));
    }

    [Fact]
    public void GetTtl_EndedSeriesAndReleasedMovie_UsesThirtyDays()
    {
        var key = new MetadataCacheKey("tvmaze", "details", "42", "none", "1");
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        MetadataCachePolicy.GetTtl(
            key,
            CreateSeries("Ended"),
            TimeSpan.FromMinutes(60),
            now,
            true).Should().Be(TimeSpan.FromDays(30));
        MetadataCachePolicy.GetTtl(
            key,
            CreateMovie(2025),
            TimeSpan.FromMinutes(60),
            now,
            true).Should().Be(TimeSpan.FromDays(30));
    }

    [Fact]
    public void GetTtl_SearchUnreleasedAndNegative_ApplyComplianceCeilings()
    {
        var search = new MetadataCacheKey("tmdb", "movie-search", "matrix", "en", "1");
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        MetadataCachePolicy.GetTtl(
                search,
                "value",
                TimeSpan.FromDays(365),
                now,
                true)
            .Should().Be(TimeSpan.FromHours(24));
        MetadataCachePolicy.GetTtl(
                new MetadataCacheKey("tmdb", "movie-info", "future", "en", "1"),
                CreateMovie(2027),
                TimeSpan.FromDays(365),
                now,
                true)
            .Should().Be(TimeSpan.FromHours(24));
        MetadataCachePolicy.GetTtl(
                search,
                "negative",
                TimeSpan.FromDays(365),
                now,
                false)
            .Should().Be(TimeSpan.FromHours(1));
        MetadataCachePolicy.GetTtl(
                new MetadataCacheKey("tmdb", "other", "id", "en", "1"),
                "value",
                TimeSpan.FromDays(365),
                now,
                true)
            .Should().Be(MetadataCachePolicy.MaximumTtl);
    }

    private static SeriesInfo CreateSeries(string status) =>
        new("Series", "1", null, null, status, null, null, []);

    private static MovieInfo CreateMovie(int year) =>
        new("Movie", year, 1, null, null, null, null, null, null, null, [], [], []);
}
