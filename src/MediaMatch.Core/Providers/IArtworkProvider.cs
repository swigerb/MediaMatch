using MediaMatch.Core.Models;

namespace MediaMatch.Core.Providers;

/// <summary>
/// Provides artwork retrieval for series and movies.
/// </summary>
public interface IArtworkProvider
{
    /// <summary>Gets the display name of this provider.</summary>
    string Name { get; }

    /// <summary>
    /// Gets a value indicating whether the provider has what it needs, such as an API key.
    /// </summary>
    bool IsConfigured { get; }

    /// <summary>
    /// Finds the TMDb identifier of a title from any of its other identifiers.
    /// </summary>
    /// <param name="ids">The known identifiers of the movie or series.</param>
    /// <param name="isSeries">Whether the title is a series instead of a movie.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The identifier, or <c>null</c> when TMDb doesn't know the title.</returns>
    Task<int?> FindTmdbIdAsync(ExternalIds? ids, bool isSeries, CancellationToken ct = default);

    /// <summary>
    /// Retrieves artwork for the specified series.
    /// </summary>
    /// <param name="tmdbId">The TMDb identifier for the series.</param>
    /// <param name="type">An optional artwork type filter.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>A read-only list of artwork items.</returns>
    Task<IReadOnlyList<Artwork>> GetArtworkAsync(int tmdbId, ArtworkType? type = null, CancellationToken ct = default);

    /// <summary>
    /// Retrieves artwork for the specified movie.
    /// </summary>
    /// <param name="tmdbId">The TMDb identifier for the movie.</param>
    /// <param name="type">An optional artwork type filter.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>A read-only list of artwork items.</returns>
    Task<IReadOnlyList<Artwork>> GetMovieArtworkAsync(int tmdbId, ArtworkType? type = null, CancellationToken ct = default);
}
