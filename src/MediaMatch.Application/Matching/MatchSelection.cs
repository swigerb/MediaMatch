namespace MediaMatch.Application.Matching;

/// <summary>
/// Explicitly selects a provider candidate or bypasses search with a provider ID.
/// </summary>
public sealed record MatchSelection
{
    /// <summary>Initializes an explicit provider match selection.</summary>
    public MatchSelection(
        string providerName,
        string? providerId = null,
        int? candidateIndex = null,
        string? title = null,
        int? year = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        if (string.IsNullOrWhiteSpace(providerId) && !candidateIndex.HasValue)
        {
            throw new ArgumentException(
                "A provider ID or candidate index is required.",
                nameof(providerId));
        }

        if (candidateIndex < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(candidateIndex),
                "Candidate indexes are one-based.");
        }

        ProviderName = providerName.Trim();
        ProviderId = string.IsNullOrWhiteSpace(providerId) ? null : providerId.Trim();
        CandidateIndex = candidateIndex;
        Title = title;
        Year = year;
    }

    /// <summary>Gets the exact provider to use.</summary>
    public string ProviderName { get; }

    /// <summary>Gets the optional provider-specific ID that bypasses search.</summary>
    public string? ProviderId { get; }

    /// <summary>Gets the optional one-based candidate index.</summary>
    public int? CandidateIndex { get; }

    /// <summary>Gets an optional title for a direct-ID lookup.</summary>
    public string? Title { get; }

    /// <summary>Gets an optional year for a direct-ID lookup.</summary>
    public int? Year { get; }
}
