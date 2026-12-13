using System.Globalization;
using MediaMatch.Application.Matching;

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
            throw new ArgumentException(
                "A provider ID or candidate index is required.",
                nameof(options));
        }

        return new MatchSelection(
            provider,
            providerId,
            options.CandidateIndex);
    }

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
}
