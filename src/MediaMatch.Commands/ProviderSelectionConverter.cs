using System.Globalization;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Enums;

namespace MediaMatch.Commands;

public static class ProviderSelectionConverter
{
    public static MatchSelection? Convert(
        ProviderSelectionOptions? options,
        string? requestedMediaType = null,
        MediaType? detectedMediaType = null)
    {
        if (options is null)
            return null;

        var requestedDomain = TryParseMediaType(requestedMediaType, out var requestedType)
            ? requestedType
            : (MediaType?)null;
        var detectedDomain = detectedMediaType.HasValue
            ? detectedMediaType.Value
            : (MediaType?)null;
        var selectedMediaType = requestedDomain ?? detectedDomain;
        var selectionMediaType = ResolveMediaType(options, requestedMediaType);
        var provider = options.Provider;
        MediaType? routedMediaType = null;
        if (string.IsNullOrWhiteSpace(provider) &&
            (options.MovieProvider is not null ||
             options.EpisodeProvider is not null ||
             options.AnimeProvider is not null))
        {
            if (selectedMediaType is null)
            {
                var routes = new[]
                    {
                        options.MovieProvider,
                        options.EpisodeProvider,
                        options.AnimeProvider
                    }
                    .Count(value => !string.IsNullOrWhiteSpace(value));
                if (routes > 1)
                {
                    throw new ArgumentException(
                        "The provider route is ambiguous without a media type.",
                        nameof(options));
                }

                routedMediaType = options.MovieProvider is not null
                    ? MediaType.Movie
                    : options.EpisodeProvider is not null
                        ? MediaType.TvSeries
                        : MediaType.Anime;
            }
            else
            {
                routedMediaType = selectedMediaType;
            }

            provider = routedMediaType switch
            {
                MediaType.Movie => options.MovieProvider,
                MediaType.TvSeries => options.EpisodeProvider,
                MediaType.Anime => options.AnimeProvider,
                _ => null
            };
            if (string.IsNullOrWhiteSpace(provider))
                return null;
        }

        provider ??= InferProvider(options);
        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new ArgumentException(
                "An explicit provider is required for --provider-id or --candidate.",
                nameof(options));
        }

        var providerId = options.ProviderId ??
            options.TmdbId?.ToString(CultureInfo.InvariantCulture) ??
            options.TvdbId?.ToString(CultureInfo.InvariantCulture) ??
            options.TvmazeId?.ToString(CultureInfo.InvariantCulture) ??
            options.ImdbId;
        var mediaType = selectionMediaType ?? routedMediaType;
        if (string.IsNullOrWhiteSpace(providerId) &&
            !options.CandidateIndex.HasValue)
        {
            return MatchSelection.ForProvider(provider, mediaType);
        }

        return new MatchSelection(
            provider,
            providerId,
            options.CandidateIndex,
            mediaType: mediaType);
    }

    public static bool IsProviderOnly(ProviderSelectionOptions? options) =>
        options is not null &&
        (options.Provider is not null ||
            options.MovieProvider is not null ||
            options.EpisodeProvider is not null ||
            options.AnimeProvider is not null) &&
        string.IsNullOrWhiteSpace(options.ProviderId) &&
        string.IsNullOrWhiteSpace(options.ImdbId) &&
        !options.TmdbId.HasValue &&
        !options.TvdbId.HasValue &&
        !options.TvmazeId.HasValue &&
        !options.CandidateIndex.HasValue;

    public static bool HasExactIdentity(ProviderSelectionOptions? options) =>
        options is not null &&
        (!string.IsNullOrWhiteSpace(options.ProviderId) ||
         !string.IsNullOrWhiteSpace(options.ImdbId) ||
         options.TmdbId.HasValue ||
         options.TvdbId.HasValue ||
         options.TvmazeId.HasValue ||
         options.CandidateIndex.HasValue);

    public static string? InferProvider(ProviderSelectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.TmdbId.HasValue)
            return "tmdb";
        if (options.TvdbId.HasValue)
            return "tvdb";
        if (options.TvmazeId.HasValue)
            return "tvmaze";
        if (!string.IsNullOrWhiteSpace(options.ImdbId))
            return "omdb";
        return null;
    }

    /// <summary>Gets the movie or episode domain implied by provider and ID selectors.</summary>
    public static MediaType? GetMediaType(ProviderSelectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.AnimeProvider is not null &&
            options.MovieProvider is null &&
            options.EpisodeProvider is null)
            return MediaType.Anime;
        if (options.MovieProvider is not null &&
            options.EpisodeProvider is null &&
            options.AnimeProvider is null)
            return MediaType.Movie;
        if (options.EpisodeProvider is not null &&
            options.MovieProvider is null &&
            options.AnimeProvider is null)
            return MediaType.TvSeries;
        if (!string.IsNullOrWhiteSpace(options.ImdbId))
            return MediaType.Movie;
        if (options.TvdbId.HasValue || options.TvmazeId.HasValue)
            return MediaType.TvSeries;
        return null;
    }

    /// <summary>Parses an operation-level media override used by all command hosts.</summary>
    public static bool TryParseMediaType(string? requested, out MediaType mediaType)
    {
        mediaType = requested?.ToLowerInvariant() switch
        {
            "movie" => MediaType.Movie,
            "episode" or "series" or "tv" => MediaType.TvSeries,
            "anime" => MediaType.Anime,
            "music" => MediaType.Music,
            _ => MediaType.Unknown
        };
        return mediaType != MediaType.Unknown;
    }

    /// <summary>Combines operation and provider selector domains, rejecting conflicts.</summary>
    public static MediaType? ResolveMediaType(
        ProviderSelectionOptions options,
        string? requestedMediaType)
    {
        var providerType = GetMediaType(options);
        if (!TryParseMediaType(requestedMediaType, out var requestedType))
            return providerType;

        if (providerType is not null &&
            NormalizeDomain(providerType.Value) != NormalizeDomain(requestedType))
        {
            throw new ArgumentException(
                $"--media {requestedMediaType} conflicts with the provider or ID domain {providerType}.",
                nameof(options));
        }

        return requestedType;
    }

    /// <summary>Normalizes TV and anime domains to the same provider namespace.</summary>
    public static MediaType NormalizeDomain(MediaType mediaType) =>
        mediaType is MediaType.TvSeries or MediaType.Anime
            ? MediaType.TvSeries
            : mediaType;
}
