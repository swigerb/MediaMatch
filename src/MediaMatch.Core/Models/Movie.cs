namespace MediaMatch.Core.Models;

/// <summary>
/// Represents a movie search result with basic identifying information.
/// </summary>
/// <param name="Name">The title of the movie.</param>
/// <param name="Year">The release year.</param>
/// <param name="TmdbId">The TMDb identifier, or <c>null</c> if unavailable.</param>
/// <param name="ImdbId">The IMDb identifier (e.g., <c>"tt0137523"</c>), or <c>null</c> if unavailable.</param>
/// <param name="Language">The original language code, or <c>null</c> if unknown.</param>
/// <param name="ProviderId">The provider-native stable identifier, when it is not an IMDb or TMDb ID.</param>
/// <param name="ExternalIds">Cross-provider identities known for the movie.</param>
public sealed record Movie(
    string Name,
    int Year,
    int? TmdbId = null,
    string? ImdbId = null,
    string? Language = null,
    string? ProviderId = null,
    ExternalIds? ExternalIds = null);
