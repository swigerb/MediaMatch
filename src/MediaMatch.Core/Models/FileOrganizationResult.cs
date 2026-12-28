using MediaMatch.Core.Enums;

namespace MediaMatch.Core.Models;

/// <summary>
/// Represents the result of a file organization operation — maps an original path to a new path
/// with confidence and diagnostic information.
/// </summary>
/// <param name="OriginalPath">The original file path before organization.</param>
/// <param name="NewPath">The destination file path, or <c>null</c> if organization failed.</param>
/// <param name="MatchConfidence">The metadata match confidence score between 0 and 1.</param>
/// <param name="MediaType">The detected media type of the file.</param>
/// <param name="Warnings">The list of diagnostic warnings generated during organization.</param>
/// <param name="Success">A value indicating whether the organization succeeded.</param>
/// <param name="Identity">The identity evidence that produced the destination, if matched.</param>
/// <param name="Candidates">All tied top-confidence identities requiring review, if ambiguous.</param>
/// <param name="UnitId">The stable identity of the atomic companion unit, if assigned.</param>
/// <param name="ConflictResolution">The explicit conflict handling selected during review.</param>
/// <param name="ExistingDestinationSha256">The reviewed bytes of an occupied destination approved for replacement.</param>
/// <param name="ReviewedSourceSha256">The reviewed source bytes expected at replacement execution.</param>
/// <param name="OutputRoot">The output root that must contain this item, or <c>null</c> to use the plan's root.</param>
public sealed record FileOrganizationResult(
    string OriginalPath,
    string? NewPath,
    float MatchConfidence,
    MediaType MediaType,
    IReadOnlyList<string> Warnings,
    bool Success,
    MatchIdentity? Identity = null,
    IReadOnlyList<MatchIdentity>? Candidates = null,
    Guid UnitId = default,
    ConflictResolution ConflictResolution = ConflictResolution.Ask,
    string? ExistingDestinationSha256 = null,
    string? ReviewedSourceSha256 = null,
    string? OutputRoot = null)
{
    /// <summary>Creates a failed <see cref="FileOrganizationResult"/> with the specified reason.</summary>
    /// <param name="originalPath">The original file path.</param>
    /// <param name="reason">The failure reason.</param>
    /// <returns>A failed <see cref="FileOrganizationResult"/>.</returns>
    public static FileOrganizationResult Failed(string originalPath, string reason) =>
        new(originalPath, null, 0f, MediaType.Unknown, [reason], Success: false);
}
