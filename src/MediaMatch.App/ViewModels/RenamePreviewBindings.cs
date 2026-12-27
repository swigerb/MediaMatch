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
            "Inception.2010.Remastered.mkv", technical);
        var series = EpisodeSample("Breaking Bad", "Pilot", new SimpleDate(2008, 1, 20), technical,
            new ExternalIds("tt0903747", "1396", "81189", "169"));
        var anime = EpisodeSample("Cowboy Bebop", "Asteroid Blues", new SimpleDate(1998, 10, 24), technical,
            new ExternalIds("tt0213338", "30991", "76885"));
        return (movie, series, anime);
    }

    private static IMediaBindings EpisodeSample(
        string name, string title, SimpleDate premiere, MediaTechnicalInfo technical, ExternalIds ids) =>
        MediaBindings.ForEpisode(
            new Episode(name, 1, 1, title, AbsoluteNumber: 1, AirDate: premiere),
            new SeriesInfo(name, null, null, null, null, null, null, [], StartDate: premiere, ExternalIds: ids),
            $"{name.Replace(' ', '.')}.S01E01.mkv", technical);
}
