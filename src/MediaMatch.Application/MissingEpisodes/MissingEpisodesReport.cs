using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;

namespace MediaMatch.Application.MissingEpisodes;

/// <summary>Describes one check of a library for missing episodes.</summary>
/// <param name="Files">The files in the library. Files that aren't videos are ignored.</param>
/// <param name="ProviderId">The service whose episode lists are used.</param>
/// <param name="Order">The episode order that the file names follow.</param>
/// <param name="IncludeSpecials">Whether missing specials are listed.</param>
/// <param name="SeriesId">The service's identifier when every file belongs to one known show.</param>
public sealed record MissingEpisodesRequest(
    IReadOnlyList<string> Files,
    string ProviderId,
    SortOrder Order = SortOrder.Airdate,
    bool IncludeSpecials = false,
    string? SeriesId = null);

/// <summary>Reports how far a check has come.</summary>
public sealed record MissingEpisodesProgress(int Completed, int Total, string ShowName);

/// <summary>The result for one library.</summary>
/// <param name="ProviderId">The service whose episode lists were used.</param>
/// <param name="ProviderName">The display name of that service.</param>
/// <param name="Order">The episode order that was compared.</param>
/// <param name="Shows">The shows found in the library, by name.</param>
/// <param name="IgnoredFileCount">The number of videos whose names don't identify an episode.</param>
public sealed record MissingEpisodesReport(
    string ProviderId,
    string ProviderName,
    SortOrder Order,
    IReadOnlyList<MissingEpisodesShow> Shows,
    int IgnoredFileCount)
{
    /// <summary>Gets the number of missing episodes in all shows.</summary>
    public int MissingCount => Shows.Sum(show => show.MissingCount);
}

/// <summary>States what is known about one show.</summary>
public enum MissingEpisodesStatus
{
    /// <summary>Every episode that has aired is in the library.</summary>
    Complete,

    /// <summary>At least one episode is missing.</summary>
    HasGaps,

    /// <summary>The service has no show with this name.</summary>
    NotIdentified,

    /// <summary>The service has no episode list for this show in the chosen order.</summary>
    NoEpisodeList,

    /// <summary>None of the files fit the episode list, so any gap would be a guess.</summary>
    NumberingMismatch,

    /// <summary>The service didn't answer, so nothing is known about this show.</summary>
    ServiceUnavailable
}

/// <summary>The result for one show.</summary>
/// <param name="Name">The show's name, from the service when it was identified.</param>
/// <param name="SeriesId">The service's identifier, when the show was identified.</param>
/// <param name="Status">What is known about the show.</param>
/// <param name="FileCount">The number of video files that belong to the show.</param>
/// <param name="Seasons">The seasons that have gaps.</param>
/// <param name="UnmatchedFiles">Files of this show that couldn't be tied to an episode.</param>
/// <param name="IsNameAmbiguous">Whether several shows fit the name equally well.</param>
/// <param name="Failure">Why the service gave no answer, when that is known.</param>
public sealed record MissingEpisodesShow(
    string Name,
    string? SeriesId,
    MissingEpisodesStatus Status,
    int FileCount,
    IReadOnlyList<MissingEpisodesSeason> Seasons,
    IReadOnlyList<string> UnmatchedFiles,
    bool IsNameAmbiguous = false,
    ProviderFailure? Failure = null)
{
    /// <summary>Gets the number of missing episodes.</summary>
    public int MissingCount => Seasons.Sum(season => season.Episodes.Count);
}

/// <summary>The missing episodes in one season. Season 0 holds the specials.</summary>
/// <param name="Season">The season number.</param>
/// <param name="IsWholeSeason">Whether the library has no episode of this season.</param>
/// <param name="Episodes">The missing episodes in order.</param>
public sealed record MissingEpisodesSeason(
    int Season,
    bool IsWholeSeason,
    IReadOnlyList<Episode> Episodes);
