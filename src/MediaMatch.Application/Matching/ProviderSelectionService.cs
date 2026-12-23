using MediaMatch.Application.Metadata;
using MediaMatch.Application.Services;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.Application.Matching;

/// <summary>
/// Resolves an explicit candidate or provider-ID selection without ambiguous guessing.
/// </summary>
public sealed class ProviderSelectionService
{
    private readonly IReadOnlyList<IMovieProvider> _movieProviders;
    private readonly IReadOnlyList<IEpisodeProvider> _episodeProviders;
    private readonly IMediaProviderRegistry? _providerRegistry;

    /// <summary>Initializes the exact selection service.</summary>
    public ProviderSelectionService(
        IEnumerable<IMovieProvider> movieProviders,
        IEnumerable<IEpisodeProvider> episodeProviders,
        IMediaProviderRegistry? providerRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(movieProviders);
        ArgumentNullException.ThrowIfNull(episodeProviders);
        _movieProviders = movieProviders.ToList();
        _episodeProviders = episodeProviders.ToList();
        _providerRegistry = providerRegistry;
    }

    /// <summary>
    /// Resolves one exact movie candidate. A provider ID never invokes search.
    /// </summary>
    public async Task<SelectedMovie?> SelectMovieAsync(
        string query,
        int? year,
        MatchSelection selection,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentNullException.ThrowIfNull(selection);
        var provider = _movieProviders.FirstOrDefault(candidate =>
            MatchesProvider(candidate, selection.ProviderName));
        if (provider is null)
        {
            // Local IMDb participates in title searches through the unified registry only.
            if (selection.ProviderId is not { } id ||
                _providerRegistry?.Find(selection.ProviderName) is not { Id: "imdb-local", IsConfigured: true } index)
                return null;

            var candidate = await index.LookupByExternalIdAsync(ExternalIdType.Imdb, id, ct)
                .ConfigureAwait(false);
            if (candidate is not { Kind: MediaKinds.Movie } || candidate.ProviderId != id)
                return null;

            return new SelectedMovie(
                index.DisplayName,
                MetadataProviderChain.CreateMovie(candidate),
                MetadataProviderChain.CreateMovieInfo(candidate, candidate.ExternalIds),
                index.Id);
        }

        Movie selected;
        if (selection.ProviderId is not null)
        {
            if (provider is IProviderStringIdMovieProvider resolver)
            {
                if (!resolver.TryCreateMovieFromId(
                        selection.Title ?? query,
                        selection.Year ?? year,
                        selection.ProviderId,
                        out selected))
                {
                    throw new ArgumentException(
                        $"Provider '{provider.Name}' does not accept ID '{selection.ProviderId}'.",
                        nameof(selection));
                }
            }
            else if (!int.TryParse(
                         selection.ProviderId,
                         System.Globalization.NumberStyles.None,
                         System.Globalization.CultureInfo.InvariantCulture,
                         out var providerId))
            {
                throw new ArgumentException(
                    "The selected movie provider ID must be an integer.",
                    nameof(selection));
            }
            else
            {
                selected = new Movie(
                    selection.Title ?? query,
                    selection.Year ?? year ?? 0,
                    TmdbId: providerId);
            }
        }
        else
        {
            var candidates = await provider
                .SearchAsync(query, year, ct)
                .ConfigureAwait(false);
            var index = MatchAmbiguityPolicy.ResolveIndex(candidates.Count, selection);
            if (!index.HasValue)
                return null;

            selected = candidates[index.Value];
        }

        var info = await provider.GetMovieInfoAsync(selected, ct).ConfigureAwait(false);
        var resolvedMovie = new Movie(
            string.IsNullOrWhiteSpace(info.Name) ? selected.Name : info.Name,
            info.Year > 0 ? info.Year : selected.Year,
            info.TmdbId ?? selected.TmdbId,
            info.ImdbId ?? selected.ImdbId,
            selected.Language,
            info.ProviderId ?? selected.ProviderId);
        return new SelectedMovie(
            provider.Name,
            resolvedMovie,
            info,
            GetProviderKey(provider));
    }

    /// <summary>
    /// Resolves one exact series candidate. A provider ID never invokes search.
    /// </summary>
    public async Task<SelectedSeries?> SelectSeriesAsync(
        string query,
        MatchSelection selection,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentNullException.ThrowIfNull(selection);
        var provider = _episodeProviders.FirstOrDefault(candidate =>
            MatchesProvider(candidate, selection.ProviderName));
        if (provider is null)
            return null;

        SearchResult selected;
        if (selection.ProviderId is not null)
        {
            if (provider is IProviderStringIdEpisodeProvider resolver)
            {
                if (!resolver.TryCreateSeriesFromId(
                        selection.Title ?? query,
                        selection.ProviderId,
                        out selected))
                {
                    throw new ArgumentException(
                        $"Provider '{provider.Name}' does not accept ID '{selection.ProviderId}'.",
                        nameof(selection));
                }
            }
            else if (!int.TryParse(
                         selection.ProviderId,
                         System.Globalization.NumberStyles.None,
                         System.Globalization.CultureInfo.InvariantCulture,
                         out var providerId))
            {
                throw new ArgumentException(
                    "The selected series provider ID must be an integer.",
                    nameof(selection));
            }
            else
            {
                selected = new SearchResult(selection.Title ?? query, providerId);
            }
        }
        else
        {
            var candidates = await provider.SearchAsync(query, ct).ConfigureAwait(false);
            var index = MatchAmbiguityPolicy.ResolveIndex(candidates.Count, selection);
            if (!index.HasValue)
                return null;

            selected = candidates[index.Value];
        }

        var episodes = await provider
            .GetEpisodesAsync(selected, ct: ct)
            .ConfigureAwait(false);
        var seriesInfo = await provider
            .GetSeriesInfoAsync(selected, ct)
            .ConfigureAwait(false);
        return new SelectedSeries(
            provider.Name,
            selected,
            seriesInfo,
            episodes,
            GetProviderKey(provider));
    }

    private static bool MatchesProvider(object provider, string providerId) =>
        provider is IProviderIdentity identity &&
        MediaProviderCatalog.Canonicalize(identity.ProviderId).Equals(
            MediaProviderCatalog.Canonicalize(providerId),
            StringComparison.OrdinalIgnoreCase);

    private static string GetProviderKey(object provider) =>
        provider is IProviderIdentity identity
            ? identity.ProviderId
            : throw new InvalidOperationException(
                $"Provider '{provider.GetType().Name}' does not expose a stable ID.");
}

/// <summary>One explicitly selected movie and its detail record.</summary>
public sealed record SelectedMovie(
    string ProviderName,
    Movie Movie,
    MovieInfo Info,
    string ProviderKey);

/// <summary>One explicitly selected series and its exact provider data.</summary>
public sealed record SelectedSeries(
    string ProviderName,
    SearchResult Series,
    SeriesInfo Info,
    IReadOnlyList<Episode> Episodes,
    string ProviderKey);
