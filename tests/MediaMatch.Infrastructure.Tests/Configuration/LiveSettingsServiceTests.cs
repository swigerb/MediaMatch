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
