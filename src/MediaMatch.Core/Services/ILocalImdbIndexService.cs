namespace MediaMatch.Core.Services;

/// <summary>Required notice for IMDb non-commercial dataset use.</summary>
public static class LocalImdbIndexTerms
{
    public const string Notice =
        "Uses IMDb Non-Commercial Datasets for personal and non-commercial use only. " +
        "Information courtesy of IMDb (https://www.imdb.com). " +
        "Used with permission for personal/non-commercial use.";
}

/// <summary>Progress emitted while a local IMDb dataset index is built.</summary>
public sealed record LocalImdbIndexProgress(
    string Phase,
    long Completed,
    long? Total,
    string Message);

/// <summary>Options controlling which IMDb dataset title rows are indexed.</summary>
public sealed record LocalImdbIndexOptions(
    bool IncludeTv,
    bool IncludeAdult = false);

/// <summary>Current profile-local IMDb index status.</summary>
public sealed record LocalImdbIndexStatus(
    bool IsInstalled,
    long TitleCount,
    DateTimeOffset? LastUpdatedUtc,
    long SizeBytes,
    bool IncludesTv,
    bool IncludesAdult,
    int SchemaVersion = 0);

/// <summary>One title stored in the local IMDb dataset index.</summary>
public sealed record LocalImdbTitle(
    string ImdbId,
    string TitleType,
    string PrimaryTitle,
    string OriginalTitle,
    int? StartYear,
    int? RuntimeMinutes);

/// <summary>Manages and queries the opt-in profile-local IMDb dataset index.</summary>
public interface ILocalImdbIndexService
{
    /// <summary>Gets whether the current index file is installed.</summary>
    bool IsInstalled { get; }

    /// <summary>Reads status without creating or changing the index.</summary>
    Task<LocalImdbIndexStatus> GetStatusAsync(CancellationToken ct = default);

    /// <summary>Downloads and atomically installs a new index after explicit terms acceptance.</summary>
    Task<LocalImdbIndexStatus> UpdateAsync(
        LocalImdbIndexOptions options,
        bool acceptTerms,
        IProgress<LocalImdbIndexProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>Safely removes an installed index.</summary>
    Task RemoveAsync(CancellationToken ct = default);

    /// <summary>Searches exact normalized title/year first, then full-text title matches.</summary>
    Task<IReadOnlyList<LocalImdbTitle>> SearchAsync(
        string title,
        int? year,
        int limit = 10,
        CancellationToken ct = default);

    /// <summary>Looks up an exact IMDb title identifier.</summary>
    Task<LocalImdbTitle?> LookupAsync(
        string imdbId,
        CancellationToken ct = default);
}

/// <summary>Signals that no explicit non-commercial dataset terms acceptance was provided.</summary>
public sealed class LocalImdbTermsNotAcceptedException()
    : InvalidOperationException(
        "Explicit acceptance of the IMDb non-commercial dataset terms is required.");
