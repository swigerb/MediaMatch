using System.Collections.Concurrent;
using System.Diagnostics;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Observability;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TelemetryRegressionCollection
{
    public const string Name = "MediaMatch telemetry regression";
}

[Collection(TelemetryRegressionCollection.Name)]
public sealed class TelemetryErrorPrivacyRegressionTests
{
    [Fact]
    public async Task AiRenameProviderThrowsMarkerException_SpanStatusAndEventsContainNoMarker()
    {
        const string marker = "marker-exception-secret";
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
            "telemetry.ai.error.root");
        root.Should().NotBeNull();

        var provider = new Mock<ILlmProvider>();
        provider.SetupGet(item => item.Name).Returns("Failing");
        provider.SetupGet(item => item.IsAvailable).Returns(true);
        provider
            .Setup(item => item.GenerateRenameAsync(
                It.IsAny<string>(),
                It.IsAny<MediaContext>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(marker));

        var service = new AiRenameService([provider.Object]);
        var result = await service.SuggestRenameAsync(new MediaContext(
            "marker-private.mkv",
            "Movie",
            "Marker Private Title",
            null,
            null,
            2024,
            "1080p",
            "RARBG"));

        result.Should().BeNull();
        var span = stopped.Single(activity =>
            activity.TraceId == root!.TraceId &&
            activity.OperationName == "mediamatch.ai.rename");

        span.StatusDescription.Should().BeNull();
        span.StatusDescription.Should().NotContain(marker);
        span.Events.SelectMany(eventData =>
                eventData.Tags.Select(tag => $"{tag.Key}={tag.Value}")
                    .Append(eventData.Name))
            .Should().OnlyContain(text => !text.Contains(marker, StringComparison.Ordinal));
    }
}
