using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Sqlite;

/// <summary>Offline IMDb identity provider backed by the profile-local FTS5 index.</summary>
public sealed class LocalImdbMetadataProvider :
    IMediaMetadataProvider,
    IExactIdMetadataProvider
{
    public const string ProviderId = "imdb-local";

    private readonly ILocalImdbIndexService _index;
    private readonly ILiveProviderConfiguration _configuration;

    /// <summary>Initializes the provider with the shared local index engine.</summary>
    public LocalImdbMetadataProvider(
        ILocalImdbIndexService index,
        ILiveProviderConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(configuration);
        _index = index;
        _configuration = configuration;
    }

    /// <inheritdoc />
    public string Id => ProviderId;

    /// <inheritdoc />
    public string DisplayName => "Local IMDb";

    /// <inheritdoc />
    public MediaKinds SupportedKinds =>
        MediaKinds.Movie |
        (GetSettings().IncludeTv ? MediaKinds.TvEpisode : MediaKinds.None);

    /// <inheritdoc />
    public ProviderAuthMode AuthMode => ProviderAuthMode.LocalIndex;

    /// <inheritdoc />
    public bool IsConfigured => GetSettings().Enabled && _index.IsInstalled;

    /// <inheritdoc />
    public string AttributionText => LocalImdbIndexTerms.Notice;

    /// <inheritdoc />
    public string AttributionUrl => "https://datasets.imdbws.com/";

    /// <inheritdoc />
    public async Task<IReadOnlyList<MediaCandidate>> SearchAsync(
        MediaSearchQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!IsConfigured || (SupportedKinds & query.Kind) == 0)
            return [];

        var titles = await _index
            .SearchAsync(query.Title, query.Year, ct: ct)
            .ConfigureAwait(false);
        return titles
            .Where(title => query.Kind == MediaKinds.Movie
                ? IsMovieType(title.TitleType)
                : IsTvType(title.TitleType))
            .Select(title => ToCandidate(
                title,
                query,
                title.PrimaryTitle.Equals(query.Title, StringComparison.OrdinalIgnoreCase) ||
                LocalImdbIndexService.NormalizeTitle(title.PrimaryTitle).Equals(
                    LocalImdbIndexService.NormalizeTitle(query.Title),
                    StringComparison.Ordinal)
                    ? 0.97f
                    : 0.85f))
            .ToList();
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        string providerSeriesId,
        SortOrder order = SortOrder.Airdate,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Episode>>([]);

    /// <inheritdoc />
    public async Task<MediaCandidate?> LookupByExternalIdAsync(
        ExternalIdType idType,
        string externalId,
        CancellationToken ct = default)
    {
        if (idType != ExternalIdType.Imdb || !IsConfigured)
            return null;

        var title = await _index.LookupAsync(externalId, ct).ConfigureAwait(false);
        if (title is null)
            return null;

        var kind = IsMovieType(title.TitleType)
            ? MediaKinds.Movie
            : MediaKinds.TvEpisode;
        if ((SupportedKinds & kind) == 0)
            return null;

        return ToCandidate(
            title,
            new(title.PrimaryTitle, kind, title.StartYear),
            1.0f);
    }

    private static MediaCandidate ToCandidate(
        LocalImdbTitle title,
        MediaSearchQuery query,
        float confidence) =>
        new(
            title.ImdbId,
            title.PrimaryTitle,
            query.Kind,
            ProviderSeriesId: query.Kind == MediaKinds.TvEpisode ? title.ImdbId : null,
            PremiereYear: title.StartYear,
            ConfidenceScore: confidence,
            Ids: new ExternalIds(ImdbId: title.ImdbId),
            ProviderSource: ProviderId);

    private LocalImdbIndexSettings GetSettings() =>
        _configuration.Current.LocalImdbIndex ?? new LocalImdbIndexSettings();

    private static bool IsMovieType(string type) =>
        type is "movie" or "tvMovie";

    private static bool IsTvType(string type) =>
        type is "tvSeries" or "tvMiniSeries";
}
