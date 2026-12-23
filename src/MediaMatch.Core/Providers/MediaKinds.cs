namespace MediaMatch.Core.Providers;

/// <summary>Media categories supported by a metadata provider.</summary>
[Flags]
public enum MediaKinds
{
    None = 0,
    TvEpisode = 1,
    Movie = 2,
    Anime = 4,
    Music = 8,
    Subtitle = 16
}
