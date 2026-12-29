using MediaMatch.Core.Models;

namespace MediaMatch.Application.MissingEpisodes;

/// <summary>Lists the episodes that a library lacks.</summary>
public interface IMissingEpisodesService
{
    /// <summary>Gets the configured services that have complete episode lists, by identifier.</summary>
    IReadOnlyList<string> AvailableProviderIds { get; }

    /// <summary>Compares each show in the library with its episode list. Never changes files.</summary>
    Task<MissingEpisodesReport> FindAsync(
        MissingEpisodesRequest request,
        IProgress<MissingEpisodesProgress>? progress = null,
        CancellationToken ct = default);
}

/// <summary>States which services and episode orders the check supports.</summary>
public static class MissingEpisodesSupport
{
    /// <summary>
    /// Gets the services that list every episode with its air date. The others would report
    /// gaps that don't exist, or episodes that haven't aired.
    /// </summary>
    public static IReadOnlyList<string> ProviderIds { get; } = ["tmdb", "tvdb", "tvmaze"];

    /// <summary>Gets whether a service can list episodes in an order. Only TheTVDB has DVD order.</summary>
    public static bool Supports(string providerId, SortOrder order) =>
        order != SortOrder.DvdOrder || providerId.Equals("tvdb", StringComparison.OrdinalIgnoreCase);
}
