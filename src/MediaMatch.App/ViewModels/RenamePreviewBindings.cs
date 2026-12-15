using MediaMatch.Application.Expressions;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;

namespace MediaMatch.App.ViewModels;

internal static class RenamePreviewBindings
{
    public static (IMediaBindings Movie, IMediaBindings Series, IMediaBindings Anime) Create()
    {
        var technical = new MediaTechnicalInfo("5.1", "Dolby Vision", "HDR10", "1080p", "10bit", "HEVC", "AAC");
        var movie = MediaBindings.ForMovie(
            new Movie("Inception", 2010),
            new MovieInfo("Inception", 2010, 27205, "tt1375666", null, null, null, 8.8, 148,
                "PG-13", new[] { "Science Fiction" }, [], new[] { new Person("Christopher Nolan", Job: "Director") }),
            "Inception.2010.mkv", technical);
        var series = EpisodeSample("Breaking Bad", "Pilot", new SimpleDate(2008, 1, 20), technical);
        var anime = EpisodeSample("Cowboy Bebop", "Asteroid Blues", new SimpleDate(1998, 10, 24), technical);
        return (movie, series, anime);
    }

    private static IMediaBindings EpisodeSample(
        string name, string title, SimpleDate premiere, MediaTechnicalInfo technical) =>
        MediaBindings.ForEpisode(
            new Episode(name, 1, 1, title, AbsoluteNumber: 1, AirDate: premiere),
            new SeriesInfo(name, null, null, null, null, null, null, [], StartDate: premiere),
            $"{name.Replace(' ', '.')}.S01E01.mkv", technical);
}
