using System.Collections.Concurrent;
using System.Diagnostics;
using FluentAssertions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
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
    public async Task AiServiceThrowsMarkerException_SpanStatusAndEventsContainNoMarker()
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
        provider.SetupGet(item => item.Type).Returns(LlmProviderType.Ollama);
        provider
            .Setup(item => item.AskAsync(
                It.IsAny<LlmConfiguration>(), It.IsAny<LlmQuestion>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(marker));
        var settings = new Mock<ISettingsRepository>();
        settings.Setup(item => item.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings { LlmSettings = { Provider = LlmProviderType.Ollama } });

        var service = new MatchSuggestionService(
            [provider.Object], settings.Object, Mock.Of<ISuggestedTitleSearchPipeline>());
        await service.Invoking(item => item.SuggestAsync("marker-private.mkv"))
            .Should().ThrowAsync<InvalidOperationException>();

        var span = stopped.Single(activity =>
            activity.TraceId == root!.TraceId &&
            activity.OperationName == "mediamatch.ai.suggest");

        span.StatusDescription.Should().BeNull();
        span.TagObjects.Should().NotContain(tag => $"{tag.Value}".Contains("marker"));
        span.Events.SelectMany(eventData =>
                eventData.Tags.Select(tag => $"{tag.Key}={tag.Value}")
                    .Append(eventData.Name))
            .Should().OnlyContain(text => !text.Contains(marker, StringComparison.Ordinal));
    }
}
