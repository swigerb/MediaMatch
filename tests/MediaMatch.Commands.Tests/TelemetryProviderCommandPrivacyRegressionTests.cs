using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Metadata;
using MediaMatch.Commands;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Commands.Tests;

public sealed class TelemetryProviderCommandPrivacyRegressionTests
{
    [Fact]
    public async Task ProvidersCommands_MarkersInApiKeyOrOutput_AreNotExported()
    {
        const string marker = "marker-provider-api-key";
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
            "telemetry.providers.root");
        root.Should().NotBeNull();

        var output = new RecordingOutput();
        var executor = new ProviderExecutor(
            new ProviderCommandHandler(
                new MediaProviderRegistry(
                    [CreateProvider("tmdb", marker)]),
                Mock.Of<IProviderCacheStatistics>()));
        var commandLine = new MediaMatchCommandLine(
            executor,
            new RegisteredDataSourceCatalog([], []));

        await commandLine.InvokeAsync(
            ["providers", "list", "--json"],
            output,
            Mock.Of<ICommandInteraction>());
        await commandLine.InvokeAsync(
            ["providers", "test", "tmdb"],
            output,
            Mock.Of<ICommandInteraction>());

        JsonSerializer.Serialize(output.Events).Should().NotContain(marker);
        foreach (var activity in stopped.Where(item => item.TraceId == root!.TraceId))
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
                !value.Contains(marker, StringComparison.Ordinal));
        }
    }

    private static IMediaMetadataProvider CreateProvider(
        string id,
        string marker)
    {
        var mock = new Mock<IMediaMetadataProvider>();
        mock.SetupGet(item => item.Id).Returns(id);
        mock.SetupGet(item => item.DisplayName).Returns($"TMDb-{marker}");
        mock.SetupGet(item => item.SupportedKinds).Returns(MediaKinds.Movie);
        mock.SetupGet(item => item.AuthMode).Returns(ProviderAuthMode.ApiKey);
        mock.SetupGet(item => item.IsConfigured).Returns(false);
        return mock.Object;
    }

    private sealed class RecordingOutput : IConsoleOutput
    {
        public List<CommandOutputEvent> Events { get; } = [];

        public ValueTask WriteAsync(
            CommandOutputEvent outputEvent,
            CancellationToken cancellationToken = default)
        {
            Events.Add(outputEvent);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ProviderExecutor(
        ProviderCommandHandler handler) : ICommandExecutor
    {
        public Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            var writer = new CommandEventWriter(context);
            return request switch
            {
                ProvidersListRequest list => handler.ListAsync(
                    list.Output,
                    writer,
                    cancellationToken),
                ProvidersTestRequest test => handler.TestAsync(
                    test.ProviderId,
                    test.Output,
                    writer,
                    cancellationToken),
                _ => throw new InvalidOperationException()
            };
        }
    }
}
