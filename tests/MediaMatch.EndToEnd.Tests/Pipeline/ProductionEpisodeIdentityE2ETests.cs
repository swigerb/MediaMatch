using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Application.Pipeline;
using MediaMatch.EndToEnd.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace MediaMatch.EndToEnd.Tests.Pipeline;

public sealed class ProductionEpisodeIdentityE2ETests
{
    [Fact]
    public async Task DailyDate_ResolvedFromProductionDi_MatchesExactAirDate()
    {
        var provider = new FixtureEpisodeProvider(
            "Daily Show",
            42,
            [
                Episode("Daily Show", 18, 100, new SimpleDate(2026, 12, 11)),
                Episode("Daily Show", 18, 101, new SimpleDate(2026, 12, 12))
            ]);
        var pipeline = CreatePipeline(provider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Wrong Show", "Season 09", "Daily.Show.2026-12-12.mkv"));

        result.IsApplyReady.Should().BeTrue();
        result.MediaType.Should().Be(MediaType.TvSeries);
        result.Episode!.EpisodeNumber.Should().Be(101);
        provider.SearchQueries.Should().Equal("Daily Show");
    }

    [Fact]
    public async Task NumericEpisode_InExactParentSeasonLayout_MatchesFolderHint()
    {
        var provider = new FixtureEpisodeProvider(
            "Example Show",
            7,
            [Episode("Example Show", 2, 3)]);
        var pipeline = CreatePipeline(provider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Example Show", "Season 02", "03.mkv"));

        result.IsApplyReady.Should().BeTrue();
        result.Episode!.Season.Should().Be(2);
        result.Episode.EpisodeNumber.Should().Be(3);
        provider.SearchQueries.Should().Equal("Example Show");
    }

    [Fact]
    public async Task ExplicitFilenameIdentity_OverridesConflictingSeasonFolder()
    {
        var provider = new FixtureEpisodeProvider(
            "Example Show",
            7,
            [
                Episode("Example Show", 2, 3),
                Episode("Example Show", 9, 3)
            ]);
        var pipeline = CreatePipeline(provider);

        var result = await pipeline.ProcessAsync(
            Path.Combine("Example Show", "Season 09", "Example.Show.S02E03.mkv"));

        result.IsApplyReady.Should().BeTrue();
        result.Episode!.Season.Should().Be(2);
        result.Episode.EpisodeNumber.Should().Be(3);
    }

    [Theory]
    [InlineData("Extras")]
    [InlineData("Season 02")]
    public async Task NumericEpisode_OutsideExactParentSeasonShape_DoesNotQueryProvider(
        string finalDirectory)
    {
        var provider = new FixtureEpisodeProvider(
            "Example Show",
            7,
            [Episode("Example Show", 2, 3)]);
        var pipeline = CreatePipeline(provider);
        var fileName = string.Equals(
            finalDirectory,
            "Extras",
            StringComparison.Ordinal)
            ? Path.Combine("Example Show", "Season 02", finalDirectory, "03.mkv")
            : Path.Combine("Example Show", finalDirectory, "03.1080p.mkv");

        var result = await pipeline.ProcessAsync(fileName);

        result.IsApplyReady.Should().BeFalse();
        provider.SearchQueries.Should().BeEmpty();
    }

    private static IMatchingPipeline CreatePipeline(FixtureEpisodeProvider provider)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new AppSettings { EnableOpportunisticMode = false });
        services.AddSingleton<IEpisodeProvider>(provider);
        services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
        return services.BuildServiceProvider().GetRequiredService<IMatchingPipeline>();
    }

    private static Episode Episode(
        string series,
        int season,
        int episode,
        SimpleDate? airDate = null) =>
        new(series, season, episode, $"Episode {episode}", AirDate: airDate);
}
