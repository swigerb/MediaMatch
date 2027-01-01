using FluentAssertions;
using MediaMatch.Application.Metadata;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class AboutAttributionModelTests
{
    private const string TmdbAttribution =
        "This product uses the TMDB API but is not endorsed or certified by TMDB.";
    private const string ImdbAttribution =
        "Information courtesy of IMDb (https://www.imdb.com). " +
        "Used with permission for personal/non-commercial use.";

    [Fact]
    public void AboutViewModel_ConfiguredImdbIndex_ContainsExactTmdbAndImdbAttribution()
    {
        var registry = CreateRegistry(includeConfiguredImdb: true);

        var viewModel = new AboutViewModel(new AboutAttributionModel(registry));

        viewModel.Attributions.Tmdb.AttributionText.Should().Be(TmdbAttribution);
        viewModel.Attributions.Imdb.Should().NotBeNull();
        viewModel.Attributions.Imdb!.AttributionText.Should().Be(ImdbAttribution);
    }

    [Fact]
    public void AboutViewModel_Description_ReportsOnlyShippedEndToEndCapabilities()
    {
        var viewModel = new AboutViewModel(new AboutAttributionModel(
            CreateRegistry(includeConfiguredImdb: false)));

        viewModel.Description.Should().Contain("TV episodes and movies")
            .And.NotContain("music")
            .And.NotContain("Move, Copy, or Symlink");
    }

    [Fact]
    public void AboutAttributionModel_RequiredAndOptionalSources_UseStableRegistryOrder()
    {
        var registry = CreateRegistry(includeConfiguredImdb: true);

        var model = new AboutAttributionModel(registry);

        model.Sources.Select(source => source.ProviderId).Should().Equal(
            "tvmaze",
            "wikidata",
            "anilist",
            "jikan",
            "tmdb",
            "omdb",
            "tvdb",
            "nfo",
            "xml",
            "anidb",
            "acoustid",
            "musicbrainz",
            "imdb-local");
        model.Sources.SelectMany(source => source.Links)
            .Select(link => link.AutomationId)
            .Should().Contain(
            [
                "TvMazeSourceLink",
                "TvMazeLicenseLink",
                "WikidataSourceLink",
                "WikidataLicenseLink",
                "JikanSourceLink",
                "MyAnimeListSourceLink",
                "TmdbSourceLink",
                "ImdbNonCommercialDatasetsLink"
            ]);
    }

    [Fact]
    public void AboutAttributionModel_UnconfiguredImdbIndex_OmitsOptionalCredit()
    {
        var registry = CreateRegistry(includeConfiguredImdb: false);

        var model = new AboutAttributionModel(registry);

        model.Imdb.Should().BeNull();
        model.OptionalSources.Select(source => source.ProviderId).Should().Equal("acoustid", "musicbrainz");
    }

    [Fact]
    public void GetFooterVersion_SharesAboutVersionAndKeepsBuildMetadataInDetails()
    {
        var about = new AboutViewModel(new AboutAttributionModel(CreateRegistry(includeConfiguredImdb: false)));
        var assembly = typeof(AboutViewModel).Assembly;
        AppVersionFormatter.GetFooterVersion(assembly).Should().StartWith($"Media Match {about.Version} · ")
            .And.NotContain("+");
        AppVersionFormatter.GetFooterVersion(assembly, includeBuild: true)
            .Should().StartWith($"{about.EnvironmentSummary.Split(Environment.NewLine)[0]} · ");
    }

    [Fact]
    public void AboutViewModel_UsesInformationalVersionOnlyForEnvironmentReport()
    {
        var viewModel = new AboutViewModel(new AboutAttributionModel(
            CreateRegistry(includeConfiguredImdb: false)));
        var assembly = typeof(AboutViewModel).Assembly;
        var informationalVersion =
            AppVersionFormatter.GetInformationalVersion(assembly);

        viewModel.Version.Should().Be(
            AppVersionFormatter.GetDisplayVersion(assembly));
        viewModel.Version.Should().NotContain("+");
        viewModel.EnvironmentSummary.Should().StartWith(
            $"Media Match {informationalVersion}{Environment.NewLine}");
    }

    private static IMediaProviderRegistry CreateRegistry(bool includeConfiguredImdb)
    {
        var providers = new[]
        {
            CreateProvider(
                "tvmaze",
                "TV data provided by TVmaze, licensed under CC BY-SA 4.0.",
                "https://www.tvmaze.com/api"),
            CreateProvider(
                "wikidata",
                "Movie data from Wikidata, available under CC0 1.0 (public domain).",
                "https://www.wikidata.org/"),
            CreateProvider(
                "anilist",
                "Anime data provided by the AniList public API.",
                "https://anilist.co/"),
            CreateProvider(
                "jikan",
                "Anime episode data provided by Jikan, an unofficial MyAnimeList API.",
                "https://jikan.moe/"),
            CreateProvider("tmdb", TmdbAttribution, "https://www.themoviedb.org/"),
            CreateProvider(
                "omdb",
                "Optional BYOK provider: OMDb API.",
                "https://www.omdbapi.com/"),
            CreateProvider(
                "tvdb",
                "Optional BYOK provider: TheTVDB. Metadata provided by TheTVDB.",
                "https://thetvdb.com/"),
            CreateProvider(
                "nfo",
                "Local metadata read from NFO sidecar files.",
                "https://github.com/swigerb/MediaMatch"),
            CreateProvider(
                "xml",
                "Local metadata read from XML sidecar files.",
                "https://github.com/swigerb/MediaMatch"),
            CreateProvider(
                "anidb",
                "Metadata supplied by AniDB.",
                "https://anidb.net/"),
            CreateProvider(
                "imdb-local",
                ImdbAttribution,
                "https://developer.imdb.com/non-commercial-datasets/",
                includeConfiguredImdb)
        };
        var registry = new Mock<IMediaProviderRegistry>();
        registry.SetupGet(candidate => candidate.Providers).Returns(providers);
        foreach (var provider in providers)
        {
            registry
                .Setup(candidate => candidate.Find(provider.Id))
                .Returns(provider);
        }

        return registry.Object;
    }

    private static IMediaMetadataProvider CreateProvider(
        string id,
        string attributionText,
        string attributionUrl,
        bool isConfigured = false)
    {
        var provider = new Mock<IMediaMetadataProvider>();
        provider.SetupGet(candidate => candidate.Id).Returns(id);
        provider.SetupGet(candidate => candidate.DisplayName).Returns(id);
        provider.SetupGet(candidate => candidate.AttributionText).Returns(attributionText);
        provider.SetupGet(candidate => candidate.AttributionUrl).Returns(attributionUrl);
        provider.SetupGet(candidate => candidate.IsConfigured).Returns(isConfigured);
        return provider.Object;
    }
}
