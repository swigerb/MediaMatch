using System.Globalization;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Enums;

namespace MediaMatch.Commands;

public static class ProviderSelectionConverter
{
    public static MatchSelection? Convert(ProviderSelectionOptions? options)
    {
        if (options is null)
            return null;

        var provider = options.Provider ??
            options.MovieProvider ??
            options.EpisodeProvider ??
            InferProvider(options);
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
        if (string.IsNullOrWhiteSpace(providerId) &&
            !options.CandidateIndex.HasValue)
        {
            return MatchSelection.ForProvider(provider, GetMediaType(options));
        }

        return new MatchSelection(
            provider,
            providerId,
            options.CandidateIndex,
            mediaType: GetMediaType(options));
    }

    public static bool IsProviderOnly(ProviderSelectionOptions? options) =>
        options is not null &&
        (options.Provider is not null ||
            options.MovieProvider is not null ||
            options.EpisodeProvider is not null) &&
        string.IsNullOrWhiteSpace(options.ProviderId) &&
        string.IsNullOrWhiteSpace(options.ImdbId) &&
        !options.TmdbId.HasValue &&
        !options.TvdbId.HasValue &&
        !options.TvmazeId.HasValue &&
        !options.CandidateIndex.HasValue;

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

    private static MediaType? GetMediaType(ProviderSelectionOptions options) =>
        options.Provider is null
            ? options.MovieProvider is not null
                ? MediaType.Movie
                : options.EpisodeProvider is not null
                    ? MediaType.TvSeries
                    : null
            : null;
}
