using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Sqlite;
using Moq;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class LocalImdbMetadataProviderTests
{
    [Fact]
    public async Task SearchAsync_DisabledOrMissingIndex_IsUnavailable()
    {
        var index = new Mock<ILocalImdbIndexService>();
        index.SetupGet(service => service.IsInstalled).Returns(false);
        var provider = CreateProvider(index.Object, enabled: true, includeTv: false);

        provider.IsConfigured.Should().BeFalse();
        (await provider.SearchAsync(new("Synthetic", MediaKinds.Movie)))
            .Should().BeEmpty();
        index.Verify(
            service => service.SearchAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SearchAsync_EnabledInstalledIndex_ReturnsExactImdbIdentity()
    {
        var title = new LocalImdbTitle(
            "tt9400001",
            "movie",
            "Synthetic Exact",
            "Synthetic Exact",
            2024,
            120);
        var index = new Mock<ILocalImdbIndexService>();
        index.SetupGet(service => service.IsInstalled).Returns(true);
        index.Setup(service => service.SearchAsync(
                "Synthetic Exact",
                2024,
                10,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([title]);
        var provider = CreateProvider(index.Object, enabled: true, includeTv: false);

        var candidates = await provider.SearchAsync(
            new("Synthetic Exact", MediaKinds.Movie, 2024));

        candidates.Should().ContainSingle();
        candidates[0].ExternalIds.ImdbId.Should().Be("tt9400001");
        candidates[0].ConfidenceScore.Should().Be(0.97f);
        candidates[0].ProviderSource.Should().Be("imdb-local");
    }

    [Fact]
    public async Task LookupAsync_ImdbId_ReturnsTitleAndHonorsTvSetting()
    {
        var index = new Mock<ILocalImdbIndexService>();
        index.SetupGet(service => service.IsInstalled).Returns(true);
        index.Setup(service => service.LookupAsync(
                "tt9400002",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LocalImdbTitle(
                "tt9400002",
                "tvSeries",
                "Synthetic Series",
                "Synthetic Series",
                2023,
                45));
        var disabled = CreateProvider(index.Object, enabled: true, includeTv: false);
        var enabled = CreateProvider(index.Object, enabled: true, includeTv: true);

        (await disabled.LookupByExternalIdAsync(
            ExternalIdType.Imdb,
            "tt9400002")).Should().BeNull();
        var candidate = await enabled.LookupByExternalIdAsync(
            ExternalIdType.Imdb,
            "tt9400002");

        candidate!.Kind.Should().Be(MediaKinds.TvEpisode);
        candidate.ProviderSeriesId.Should().Be("tt9400002");
        candidate.ExternalIds.ImdbId.Should().Be("tt9400002");
    }

    [Fact]
    public async Task SearchAsync_OriginalTitleMatch_EmitsMatchedTitle()
    {
        var title = new LocalImdbTitle(
            "tt9400003",
            "movie",
            "Synthetic Primary Title",
            "Le Titre Synthétique",
            2024,
            120);
        var index = new Mock<ILocalImdbIndexService>();
        index.SetupGet(service => service.IsInstalled).Returns(true);
        index.Setup(service => service.SearchAsync(
                "Le Titre Synthétique",
                2024,
                10,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([title]);
        var provider = CreateProvider(index.Object, enabled: true, includeTv: false);

        var candidates = await provider.SearchAsync(
            new("Le Titre Synthétique", MediaKinds.Movie, 2024));

        candidates.Should().ContainSingle();
        candidates[0].Title.Should().Be("Le Titre Synthétique");
        candidates[0].Aliases.Should().Equal("Synthetic Primary Title");
        candidates[0].ConfidenceScore.Should().Be(0.97f);
    }

    private static LocalImdbMetadataProvider CreateProvider(
        ILocalImdbIndexService index,
        bool enabled,
        bool includeTv)
    {
        var configuration = new Mock<ILiveProviderConfiguration>();
        configuration.SetupGet(config => config.Current).Returns(
            new ProviderConfiguration(
                new ApiConfiguration(),
                new ApiKeySettings(),
                new LocalImdbIndexSettings
                {
                    Enabled = enabled,
                    IncludeTv = includeTv
                }));
        return new(index, configuration.Object);
    }
}
