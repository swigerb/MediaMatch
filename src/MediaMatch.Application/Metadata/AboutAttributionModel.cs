using MediaMatch.Core.Services;

namespace MediaMatch.Application.Metadata;

/// <summary>Registry-backed provider credits shown by each About page.</summary>
public sealed class AboutAttributionModel
{
    public AboutAttributionModel(IMediaProviderRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        TvMaze = Create(
            registry,
            "tvmaze",
            "TVmaze",
            new AttributionLink(
                "TVmaze API",
                "TVmaze source API",
                "TvMazeSourceLink"),
            new AttributionLink(
                "TVmaze license, CC BY-SA 4.0",
                "TVmaze license, CC BY-SA 4.0",
                "TvMazeLicenseLink",
                "https://creativecommons.org/licenses/by-sa/4.0/"));
        Wikidata = Create(
            registry,
            "wikidata",
            "Wikidata",
            new AttributionLink(
                "Wikidata",
                "Wikidata source",
                "WikidataSourceLink"),
            new AttributionLink(
                "Wikidata license, CC0 1.0",
                "Wikidata license, CC0 1.0",
                "WikidataLicenseLink",
                "https://creativecommons.org/publicdomain/zero/1.0/"));
        AniList = Create(
            registry,
            "anilist",
            "AniList",
            new AttributionLink(
                "AniList API",
                "AniList API",
                "AniListSourceLink"));
        Jikan = Create(
            registry,
            "jikan",
            "Jikan (MyAnimeList)",
            new AttributionLink(
                "Jikan API",
                "Jikan API",
                "JikanSourceLink"),
            new AttributionLink(
                "MyAnimeList",
                "MyAnimeList website",
                "MyAnimeListSourceLink",
                "https://myanimelist.net/"));
        Tmdb = Create(
            registry,
            "tmdb",
            "TMDB",
            new AttributionLink(
                "TMDB",
                "TMDB website",
                "TmdbSourceLink"));
        Omdb = Create(
            registry,
            "omdb",
            "OMDb",
            new AttributionLink(
                "OMDb API",
                "OMDb API",
                "OmdbSourceLink"));
        TheTvdb = Create(
            registry,
            "tvdb",
            "TheTVDB",
            new AttributionLink(
                "TheTVDB",
                "TheTVDB website",
                "TheTvdbSourceLink"));

        var imdbProvider = registry.Find("imdb-local");
        if (imdbProvider?.IsConfigured == true)
        {
            Imdb = Create(
                registry,
                "imdb-local",
                "IMDb Non-Commercial Datasets",
                new AttributionLink(
                    "IMDb Non-Commercial Datasets",
                    "IMDb Non-Commercial Datasets website",
                    "ImdbNonCommercialDatasetsLink"));
        }
    }

    public ProviderAttribution TvMaze { get; }

    public ProviderAttribution Wikidata { get; }

    public ProviderAttribution AniList { get; }

    public ProviderAttribution Jikan { get; }

    public ProviderAttribution Tmdb { get; }

    public ProviderAttribution Omdb { get; }

    public ProviderAttribution TheTvdb { get; }

    public ProviderAttribution? Imdb { get; }

    public IReadOnlyList<ProviderAttribution> OptionalSources =>
        Imdb is null ? [] : [Imdb];

    private static ProviderAttribution Create(
        IMediaProviderRegistry registry,
        string providerId,
        string displayName,
        AttributionLink primaryLink,
        AttributionLink? secondaryLink = null)
    {
        var provider = registry.Find(providerId)
            ?? throw new InvalidOperationException(
                $"The registered provider '{providerId}' is required by the About page.");
        if (string.IsNullOrWhiteSpace(provider.AttributionText))
        {
            throw new InvalidOperationException(
                $"Provider '{providerId}' is missing attribution text.");
        }

        var primaryUri = CreateHttpsUri(providerId, provider.AttributionUrl);
        var resolvedPrimaryLink = primaryLink with { Uri = primaryUri };
        var resolvedSecondaryLink = secondaryLink is null
            ? null
            : secondaryLink with
            {
                Uri = CreateHttpsUri(providerId, secondaryLink.Url)
            };

        return new ProviderAttribution(
            providerId,
            displayName,
            provider.AttributionText,
            resolvedPrimaryLink,
            resolvedSecondaryLink);
    }

    private static Uri CreateHttpsUri(string providerId, string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Provider '{providerId}' must have an absolute HTTPS attribution URL.");
        }

        return uri;
    }
}

/// <summary>One provider's visible About-page credit and links.</summary>
public sealed record ProviderAttribution(
    string ProviderId,
    string DisplayName,
    string AttributionText,
    AttributionLink PrimaryLink,
    AttributionLink? SecondaryLink)
{
    public AttributionLink Secondary =>
        SecondaryLink ?? throw new InvalidOperationException(
            $"Provider '{ProviderId}' has no secondary attribution link.");
}

/// <summary>An accessible, stable About-page attribution link.</summary>
public sealed record AttributionLink(
    string Text,
    string AutomationName,
    string AutomationId,
    string? Url = null)
{
    public Uri Uri { get; init; } = null!;
}
