using System.Collections.Concurrent;
using System.Diagnostics;
using FluentAssertions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Detection;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Providers;
using Moq;

namespace MediaMatch.Application.Tests.Observability;

[Collection(TelemetryRegressionCollection.Name)]
public sealed class TelemetryFlowPrivacyRegressionTests
{
    [Fact]
    public async Task MatchingAndOpportunisticFlows_MarkersAreAbsentFromEveryCapturedSpan()
    {
        const string markerTitle = "Marker Private Title";
        const string markerPath = @"C:\private\Marker Private Title\episode.mkv";

        var stopped = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MediaMatchTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllData,
            ActivityStopped = stopped.Add
        };
        ActivitySource.AddActivityListener(listener);

        using var root = MediaMatchTelemetry.Source.StartActivity(
            "telemetry.flow.root");
        root.Should().NotBeNull();

        var episodeProvider = new Mock<IEpisodeProvider>();
        episodeProvider.SetupGet(provider => provider.Name).Returns("TestProvider");
        episodeProvider
            .Setup(provider => provider.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new SearchResult(markerTitle, 1)
            ]);
        episodeProvider
            .Setup(provider => provider.GetEpisodesAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<SortOrder>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new Episode(markerTitle, 1, 1, "Pilot")
            ]);
        episodeProvider
            .Setup(provider => provider.GetSeriesInfoAsync(
                It.IsAny<SearchResult>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeriesInfo(
                markerTitle,
                "1",
                null,
                null,
                null,
                8,
                null,
                []));

        var pipeline = new MatchingPipeline(
            [episodeProvider.Object],
            []);
        await pipeline.ProcessAsync(markerPath);

        var detection = new DetectionResult(
            markerPath,
            MediaType.TvSeries,
            new ReleaseInfo(
                markerPath,
                markerTitle,
                new SeasonEpisodeMatch(1, 1),
                2024,
                VideoQuality.HD1080p,
                null,
                null,
                null,
                null,
                null),
            0.8f);
        var opportunistic = new OpportunisticMatcher(
            [episodeProvider.Object],
            []);
        await opportunistic.SuggestAsync(markerPath, detection);

        foreach (var activity in stopped.Where(item =>
                     item.TraceId == root!.TraceId))
        {
            var text = new[]
            {
                activity.OperationName,
                activity.DisplayName,
                activity.StatusDescription ?? string.Empty
            }.Concat(activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"))
                .Concat(activity.Events.SelectMany(eventData =>
                    eventData.Tags
                        .Select(tag => $"{tag.Key}={tag.Value}")
                        .Append(eventData.Name)));

            text.Should().OnlyContain(value =>
                !value.Contains(markerTitle, StringComparison.Ordinal) &&
                !value.Contains(markerPath, StringComparison.Ordinal));
        }
    }
}
