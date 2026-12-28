using System.Globalization;
using MediaMatch.Application.Detection;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
using Scriban.Runtime;

namespace MediaMatch.Application.Expressions;

/// <summary>
/// Exposes media metadata as Scriban template variables.
/// Maps shorthand media bindings to Scriban ScriptObject properties.
/// </summary>
public sealed class MediaBindings : ScriptObject, IMediaBindings
{
    private MediaBindings() { }

    /// <summary>Create bindings for an episode file.</summary>
    public static MediaBindings ForEpisode(
        Episode episode,
        SeriesInfo? seriesInfo = null,
        string? filePath = null,
        MediaTechnicalInfo? techInfo = null,
        int? endEpisode = null,
        string? parsedOriginalFileNameStem = null,
        ExternalIds? providerIds = null)
    {
        var b = new MediaBindings();
        endEpisode ??= episode.EndEpisode;

        b.SetValue("n", episode.SeriesName, readOnly: false);
        b.SetValue("s", episode.Season, readOnly: false);
        b.SetValue("e", episode.EpisodeNumber, readOnly: false);
        b.SetValue("s00", episode.Season.ToString("D2"), readOnly: false);
        b.SetValue("e00", episode.EpisodeNumber.ToString("D2"), readOnly: false);
        b.SetValue("s00e00", $"S{episode.Season:D2}E{episode.EpisodeNumber:D2}", readOnly: false);
        b.SetValue("sxe", $"{episode.Season}x{episode.EpisodeNumber:D2}", readOnly: false);
        b.SetValue("t", episode.Title, readOnly: false);
        b.SetValue("airdate", episode.AirDate?.ToString(), readOnly: false);
        b.SetValue("absolute", episode.AbsoluteNumber, readOnly: false);

        // Multi-episode bindings
        b.SetValue("startEpisode", episode.EpisodeNumber, readOnly: false);
        b.SetValue("endEpisode", endEpisode ?? episode.EpisodeNumber, readOnly: false);
        b.SetValue("isMultiEpisode", endEpisode.HasValue && endEpisode.Value != episode.EpisodeNumber, readOnly: false);

        if (endEpisode.HasValue && endEpisode.Value != episode.EpisodeNumber)
        {
            // Multi-episode s00e00 ranges
            b.SetValue("s00e00", $"S{episode.Season:D2}E{episode.EpisodeNumber:D2}-E{endEpisode.Value:D2}", readOnly: false);
            b.SetValue("sxe", $"{episode.Season}x{episode.EpisodeNumber:D2}-{endEpisode.Value:D2}", readOnly: false);
        }

        if (seriesInfo is not null)
        {
            b.SetValue("series", seriesInfo, readOnly: false);
            b.SetValue("y", seriesInfo.StartDate?.Year, readOnly: false);
        }

        SetFileBindings(b, filePath, parsedOriginalFileNameStem);
        SetTechnicalBindings(b, techInfo);
        SetServerIdBindings(
            b,
            providerIds,
            seriesInfo?.ExternalIds,
            LegacyIds(seriesInfo?.ImdbId, seriesInfo?.TmdbId));
        SetMediaServerBindings(b, episode, seriesInfo, endEpisode);
        return b;
    }

    /// <summary>Create bindings for a movie file.</summary>
    public static MediaBindings ForMovie(
        Movie movie,
        MovieInfo? movieInfo = null,
        string? filePath = null,
        MediaTechnicalInfo? techInfo = null,
        string? parsedOriginalFileNameStem = null,
        ExternalIds? providerIds = null)
    {
        var b = new MediaBindings();

        b.SetValue("n", movie.Name, readOnly: false);
        b.SetValue("y", movie.Year, readOnly: false);
        b.SetValue("t", movie.Name, readOnly: false);

        if (movieInfo is not null)
        {
            b.SetValue("genre", movieInfo.Genres.Count > 0 ? movieInfo.Genres[0] : null, readOnly: false);
            b.SetValue("genres", movieInfo.Genres, readOnly: false);
            b.SetValue("rating", movieInfo.Rating, readOnly: false);
            b.SetValue("director", FirstCrewByJob(movieInfo.Crew, "Director"), readOnly: false);
            b.SetValue("actors", movieInfo.Cast.Select(p => p.Name).ToList(), readOnly: false);
            b.SetValue("certification", movieInfo.Certification, readOnly: false);
            b.SetValue("imdb", movieInfo.ImdbId, readOnly: false);
            b.SetValue("tmdb", movieInfo.TmdbId, readOnly: false);
        }

        SetFileBindings(b, filePath, parsedOriginalFileNameStem);
        SetTechnicalBindings(b, techInfo);
        SetServerIdBindings(
            b,
            providerIds,
            movie.ExternalIds,
            movieInfo?.ExternalIds,
            LegacyIds(movie.ImdbId, movie.TmdbId),
            LegacyIds(movieInfo?.ImdbId, movieInfo?.TmdbId));
        SetMediaServerBindings(b, movie);
        return b;
    }

    // ── IMediaBindings ──────────────────────────────────────────

    /// <inheritdoc />
    public object? GetValue(string name)
    {
        TryGetValue(null!, new Scriban.Parsing.SourceSpan(), name, out var value);
        return value;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> GetAllBindings()
    {
        var dict = new Dictionary<string, object?>();
        foreach (var member in GetMembers())
        {
            TryGetValue(null!, new Scriban.Parsing.SourceSpan(), member, out var value);
            dict[member] = value;
        }
        return dict;
    }

    /// <inheritdoc />
    public bool HasBinding(string name) => Contains(name);

    // ── helpers ─────────────────────────────────────────────────

    private static void SetFileBindings(
        MediaBindings b,
        string? filePath,
        string? parsedOriginalFileNameStem = null)
    {
        if (filePath is not null)
        {
            b.SetValue(
                "fn",
                parsedOriginalFileNameStem ?? Path.GetFileNameWithoutExtension(filePath),
                readOnly: false);
            b.SetValue("ext", Path.GetExtension(filePath), readOnly: false);
            b.SetValue("extension", Path.GetExtension(filePath), readOnly: false);
            b.SetValue("file", filePath, readOnly: false);
        }

        // Bound even when the name carries no edition, so a pattern can use it for every file.
        b.SetValue(
            "edition",
            filePath is null ? null : ReleaseInfoParser.ParseEdition(Path.GetFileName(filePath)),
            readOnly: false);
    }

    private static string? FirstCrewByJob(IReadOnlyList<Person> crew, string job) =>
        crew.FirstOrDefault(p => string.Equals(p.Job, job, StringComparison.OrdinalIgnoreCase))?.Name;

    private static void SetTechnicalBindings(MediaBindings b, MediaTechnicalInfo? techInfo)
    {
        if (techInfo is null) return;

        b.SetValue("acf", techInfo.AudioChannels, readOnly: false);
        b.SetValue("dovi", techInfo.DolbyVision, readOnly: false);
        b.SetValue("hdr", techInfo.HdrFormat, readOnly: false);
        b.SetValue("resolution", techInfo.Resolution, readOnly: false);
        b.SetValue("bitdepth", techInfo.BitDepth, readOnly: false);
        b.SetValue("vf", techInfo.Resolution, readOnly: false);
        b.SetValue("vc", techInfo.VideoCodec, readOnly: false);
        b.SetValue("ac", techInfo.AudioCodec, readOnly: false);
        b.SetValue("channels", techInfo.AudioChannels, readOnly: false);
    }

    /// <summary>
    /// Binds each server ID from the first source that states it for that exact service. An ID
    /// that no source states stays bound as missing, so it is left out instead of being guessed.
    /// </summary>
    private static void SetServerIdBindings(MediaBindings b, params ExternalIds?[] sources)
    {
        var ids = sources.Aggregate(
            ExternalIds.Empty,
            (merged, source) => merged.Merge(source).Ids);
        b.SetValue("tmdbid", ids.TmdbId, readOnly: false);
        b.SetValue("imdbid", ids.ImdbId, readOnly: false);
        b.SetValue("tvdbid", ids.TvdbId, readOnly: false);
        b.SetValue("tvmazeid", ids.TvMazeId, readOnly: false);
    }

    private static ExternalIds LegacyIds(string? imdbId, int? tmdbId) =>
        new(ImdbId: imdbId, TmdbId: tmdbId?.ToString(CultureInfo.InvariantCulture));

    private static void SetMediaServerBindings(MediaBindings b, Episode episode, SeriesInfo? seriesInfo, int? endEpisode = null)
    {
        string mediaServerName;
        if (endEpisode.HasValue && endEpisode.Value != episode.EpisodeNumber)
        {
            // Multi-episode: SeriesName S01E01-S01E02
            mediaServerName = $"{episode.SeriesName} S{episode.Season:D2}E{episode.EpisodeNumber:D2}-S{episode.Season:D2}E{endEpisode.Value:D2}";
        }
        else
        {
            // Episode naming: SeriesName - SXXEXX - Title
            mediaServerName = $"{episode.SeriesName} - S{episode.Season:D2}E{episode.EpisodeNumber:D2}";
            if (!string.IsNullOrWhiteSpace(episode.Title))
                mediaServerName += $" - {episode.Title}";
        }
        b.SetValue("jellyfin", mediaServerName, readOnly: false);
        b.SetValue("plex", mediaServerName, readOnly: false);
    }

    private static void SetMediaServerBindings(MediaBindings b, Movie movie)
    {
        // Media-server movie naming: MovieName (Year)
        var mediaServerName = $"{movie.Name} ({movie.Year})";
        b.SetValue("jellyfin", mediaServerName, readOnly: false);
        b.SetValue("plex", mediaServerName, readOnly: false);
    }

    /// <summary>Create bindings for a music file.</summary>
    public static MediaBindings ForMusic(MusicTrack track, string? filePath = null)
    {
        var b = new MediaBindings();

        b.SetValue("artist", track.Artist, readOnly: false);
        b.SetValue("album", track.Album, readOnly: false);
        b.SetValue("albumartist", track.AlbumArtist ?? track.Artist, readOnly: false);
        b.SetValue("title", track.Title, readOnly: false);
        b.SetValue("t", track.Title, readOnly: false);
        b.SetValue("n", track.Artist, readOnly: false);
        b.SetValue("track", track.TrackNumber, readOnly: false);
        b.SetValue("disc", track.DiscNumber, readOnly: false);
        b.SetValue("genre", track.Genre, readOnly: false);
        b.SetValue("y", track.Year, readOnly: false);
        b.SetValue("featuring", track.DisplayArtist != track.Artist ? string.Join(", ", track.FeaturedArtists ?? []) : null, readOnly: false);

        SetFileBindings(b, filePath);
        return b;
    }
}
