using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Moq;

namespace MediaMatch.Infrastructure.Tests.Configuration;

public sealed class LiveSettingsServiceTests
{
    [Fact]
    public async Task ConcurrentInvocationSnapshots_DisposeNestedScopesBeforeEachFlowReturns()
    {
        var context = new MetadataRequestContext();
        var baseSettings = new AppSettings();
        baseSettings.ApiKeys.TmdbApiKey = "base-key";
        var firstSettings = new AppSettings();
        firstSettings.ApiKeys.TmdbApiKey = "first-key";
        var secondSettings = new AppSettings();
        secondSettings.ApiKeys.TmdbApiKey = "second-key";
        var live = new LiveProviderConfiguration(
            new ApiConfiguration
            {
                TmdbBaseUrl = "https://synthetic.test/tmdb",
                TimeoutSeconds = 1,
                MaxRetries = 0
            },
            baseSettings,
            context);
        using var inheritedScope = context.BeginSettings(baseSettings);
        var bothEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredCount = 0;

        async Task<string> RunFlowAsync(AppSettings snapshot, string nestedKey)
        {
            var nestedScope = context.BeginSettings(snapshot);
            var nestedKeyObserved = live.Current.ApiKeys.TmdbApiKey;
            nestedKeyObserved.Should().Be(nestedKey);
            if (Interlocked.Increment(ref enteredCount) == 2)
                bothEntered.SetResult();
            await release.Task;
            live.Current.ApiKeys.TmdbApiKey.Should().Be(nestedKey);
            nestedScope.Dispose();
            context.Settings.Should().BeSameAs(baseSettings);
            live.Current.ApiKeys.TmdbApiKey.Should().Be("base-key");
            return nestedKeyObserved;
        }

        var firstFlow = RunFlowAsync(firstSettings, "first-key");
        var secondFlow = RunFlowAsync(secondSettings, "second-key");
        await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        live.Current.ApiKeys.TmdbApiKey.Should().Be("base-key");
        release.SetResult();
        var keys = await Task.WhenAll(firstFlow, secondFlow);

        keys.Should().Equal("first-key", "second-key");
        context.Settings.Should().BeSameAs(baseSettings);
        live.Current.ApiKeys.TmdbApiKey.Should().Be("base-key");
    }

    [Fact]
    public void InvocationSettings_DefaultSnapshot_IsLocalAndRestoresLiveConfiguration()
    {
        var saved = new AppSettings
        {
            ApiKeys = new ApiKeySettings
            {
                TmdbApiKey = "saved-key"
            }
        };
        var requestContext = new MetadataRequestContext();
        var configuration = new LiveProviderConfiguration(
            new ApiConfiguration(),
            saved,
            requestContext);

        configuration.Current.Api.TmdbApiKey.Should().Be("saved-key");
        using (requestContext.BeginSettings(new AppSettings()))
        {
            configuration.Current.Api.TmdbApiKey.Should().BeEmpty();
            requestContext.Settings.Should().NotBeNull();
        }
        requestContext.Settings.Should().BeNull();
        configuration.Current.Api.TmdbApiKey.Should().Be("saved-key");
    }

    [Fact]
    public void LiveProviderConfiguration_Apply_PublishesConfigurationApplied()
    {
        var configuration = new LiveProviderConfiguration(
            new ApiConfiguration(),
            new AppSettings());
        var applied = 0;
        string? observedKey = null;
        configuration.ConfigurationApplied += (_, _) =>
        {
            observedKey = configuration.Current.Api.OmdbApiKey;
            applied++;
        };

        configuration.Apply(new AppSettings
        {
            ApiKeys = new ApiKeySettings { OmdbApiKey = "configured" }
        });

        applied.Should().Be(1);
        observedKey.Should().Be("configured");
        configuration.Current.Api.OmdbApiKey.Should().Be("configured");
    }

    [Fact]
    public async Task ApplySavedAsync_PersistentPurgeFails_ThrowsAfterApplyingSettings()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            nameof(LiveSettingsServiceTests),
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(root)!);
        await File.WriteAllTextAsync(root, "not a directory");
        try
        {
            var previous = new AppSettings();
            var saved = new AppSettings
            {
                ApiKeys = new ApiKeySettings
                {
                    TmdbApiKey = "new-key"
                }
            };
            var repository = new Mock<ISettingsRepository>();
            repository.Setup(value => value.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(saved);
            var liveConfiguration = new LiveProviderConfiguration(
                new ApiConfiguration(),
                previous);
            using var memory = new MemoryCache(new MemoryCacheOptions());
            var metadataCache = new MetadataCache(
                memory,
                persistentCacheDirectory: root);
            var service = new LiveSettingsService(
                repository.Object,
                liveConfiguration,
                memory,
                metadataCache);

            var action = () => service.ApplySavedAsync();

            await action.Should().ThrowAsync<PersistentCachePurgeException>()
                .WithMessage("*Settings were saved*incomplete*");
            liveConfiguration.Current.Api.TmdbApiKey.Should().Be("new-key");
        }
        finally
        {
            File.Delete(root);
        }
    }
}
