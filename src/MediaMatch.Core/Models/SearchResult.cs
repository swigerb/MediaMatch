namespace MediaMatch.Core.Models;

/// <summary>
/// Represents a series search result returned by a metadata provider.
/// </summary>
/// <param name="Name">The series title.</param>
/// <param name="Id">The provider-specific series identifier.</param>
/// <param name="AliasNames">Alternative titles or aliases for the series.</param>
/// <param name="Status">The provider's current series status, when available.</param>
public sealed record SearchResult(
    string Name,
    int Id,
    IReadOnlyList<string>? AliasNames = null,
    ExternalIds? ExternalIds = null,
    string? Status = null)
{
    /// <inheritdoc />
    public override string ToString() => Name;
}
