namespace MediaMatch.Core.Models;

/// <summary>
/// Represents a series search result returned by a metadata provider.
/// </summary>
/// <param name="Name">The series title.</param>
/// <param name="Id">The provider-specific series identifier.</param>
/// <param name="AliasNames">Alternative titles or aliases for the series.</param>
/// <param name="ExternalIds">Known cross-provider identifiers.</param>
/// <param name="Status">The provider's current series status, when available.</param>
/// <param name="ProviderId">The stable provider ID when the legacy numeric ID is not sufficient.</param>
/// <param name="Details">Series details already returned by the search endpoint, if complete.</param>
/// <param name="YearRange">Year or year range from a summary-only search.</param>
/// <param name="MediaType">Provider classification from a summary-only search.</param>
/// <param name="PosterUrl">Poster from a summary-only search.</param>
public sealed record SearchResult(
    string Name,
    int Id,
    IReadOnlyList<string>? AliasNames = null,
    ExternalIds? ExternalIds = null,
    string? Status = null,
    string? ProviderId = null,
    SeriesInfo? Details = null,
    string? YearRange = null,
    string? MediaType = null,
    string? PosterUrl = null)
{
    /// <summary>Gets the stable provider ID, including providers with string identities.</summary>
    public string StableId =>
        ProviderId ??
        Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override string ToString() => Name;
}
