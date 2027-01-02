using System.Text.Json.Serialization;
using MediaMatch.Core.Enums;

namespace MediaMatch.Core.Models;

/// <summary>
/// Immutable identity evidence used to generate one reviewed rename destination.
/// </summary>
public sealed record MatchIdentity(
    MediaType MediaType,
    string Title,
    int? Year,
    int? Season,
    int? EpisodeNumber,
    string? EpisodeTitle,
    string ProviderSource,
    string? ProviderId,
    int? EndEpisode = null,
    float? Confidence = null,
    [property: JsonIgnore] string? Network = null,
    [property: JsonIgnore] string? Country = null,
    [property: JsonIgnore] string? Synopsis = null,
    [property: JsonIgnore] string? PosterUrl = null,
    [property: JsonIgnore] int? PremiereYear = null,
    [property: JsonIgnore] string? Status = null,
    ExternalIds? ExternalIds = null,
    string? ProviderKey = null,
    [property: JsonIgnore] SimpleDate? AirDate = null,
    [property: JsonIgnore] IReadOnlyList<string>? Genres = null,
    [property: JsonIgnore] double? Rating = null)
{
    /// <summary>Creates identity evidence from the exact provider match used by preview.</summary>
    public static MatchIdentity From(MatchResult result)
    {
        if (result.Movie is not null)
        {
            var providerId = result.Movie.ProviderId
                ?? result.Movie.TmdbId?.ToString()
                ?? result.Movie.ImdbId;
            return new MatchIdentity(
                result.MediaType,
                result.Movie.Name,
                result.Movie.Year,
                null,
                null,
                null,
                result.ProviderSource,
                providerId,
                Confidence: result.Confidence,
                Synopsis: result.MovieInfo?.Overview,
                PosterUrl: result.MovieInfo?.PosterUrl,
                PremiereYear: result.Movie.Year,
                ExternalIds: result.MovieInfo?.ExternalIds ?? result.Movie.ExternalIds,
                ProviderKey: result.ProviderKey,
                Genres: result.MovieInfo?.Genres,
                Rating: result.MovieInfo?.Rating);
        }

        if (result.Episode is not null)
        {
            return new MatchIdentity(
                result.MediaType,
                result.Episode.SeriesName,
                result.SeriesInfo?.StartDate?.Year,
                result.Episode.Season,
                result.Episode.EpisodeNumber,
                result.Episode.Title,
                result.ProviderSource,
                result.Episode.SeriesId,
                result.EndEpisode ?? result.Episode.EndEpisode,
                result.Confidence,
                result.SeriesInfo?.Network,
                result.SeriesInfo?.Country,
                result.SeriesInfo?.Overview,
                result.SeriesInfo?.PosterUrl,
                result.SeriesInfo?.StartDate?.Year,
                result.SeriesInfo?.Status,
                result.SeriesInfo?.ExternalIds,
                result.ProviderKey,
                result.Episode.AirDate,
                result.SeriesInfo?.Genres,
                result.SeriesInfo?.Rating);
        }

        if (result.Music is not null)
            return From(result.Music, result.ProviderSource, result.ProviderKey, result.Confidence);

        return new MatchIdentity(
            result.MediaType,
            string.Empty,
            null,
            null,
            null,
            null,
            result.ProviderSource,
            null);
    }

    /// <summary>Creates identity evidence for a song, which is known by its artist and title.</summary>
    public static MatchIdentity From(
        MusicTrack track,
        string providerSource,
        string? providerKey,
        float confidence) =>
        new(
            MediaType.Music,
            string.IsNullOrWhiteSpace(track.Artist) ? track.Title : $"{track.Artist} - {track.Title}",
            track.Year,
            null,
            null,
            null,
            providerSource,
            track.MusicBrainzId,
            Confidence: confidence,
            ProviderKey: providerKey);

    /// <summary>Gets the concise human-readable identity shown for review.</summary>
    public string DisplayText
    {
        get
        {
            if (MediaType is MediaType.TvSeries or MediaType.Anime &&
                Season.HasValue &&
                EpisodeNumber.HasValue)
            {
                var episodeRange = EndEpisode.HasValue && EndEpisode.Value != EpisodeNumber.Value
                    ? $"S{Season.Value:D2}E{EpisodeNumber.Value:D2}-E{EndEpisode.Value:D2}"
                    : $"S{Season.Value:D2}E{EpisodeNumber.Value:D2}";
                var episode = $"{Title} {episodeRange}";
                return string.IsNullOrWhiteSpace(EpisodeTitle)
                    ? episode
                    : $"{episode} - {EpisodeTitle}";
            }

            return Year.HasValue ? $"{Title} ({Year})" : Title;
        }
    }
}
