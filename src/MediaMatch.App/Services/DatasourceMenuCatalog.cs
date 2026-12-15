using MediaMatch.Application.Metadata;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.App.Services;

/// <summary>One registry-driven datasource model shared by Home and preset editing.</summary>
public sealed class DatasourceMenuCatalog
{
    private readonly MediaProviderCatalog? _providerCatalog;

    public DatasourceMenuCatalog(IMediaProviderRegistry? registry = null)
    {
        _providerCatalog = registry is null ? null : new MediaProviderCatalog(registry);
        Automatic = new DatasourceMenuItem(
            "auto",
            "auto",
            MediaKinds.None,
            "Automatic (Smart)",
            "DatasourceAutoMenuItem",
            isConfigured: true);
        Items = (DatasourceMenuItem[])
        [
            Create("tvmaze", "tvmaze", MediaKinds.TvEpisode, "TVmaze (Free)", "MatchWithTvMazeMenuItem"),
            Create("tmdb", "tmdb_tv", MediaKinds.TvEpisode, "TMDB (API Key)", "DatasourceTmdbTvMenuItem"),
            Create("tvdb", "tvdb", MediaKinds.TvEpisode, "TheTVDB (PIN/Key)", "DatasourceTvDbMenuItem"),
            Create("omdb", "omdb_tv", MediaKinds.TvEpisode, "OMDb (API Key)", "DatasourceOmdbTvMenuItem"),
            Create("imdb-local", "imdb-local", MediaKinds.Movie, "Local IMDb Index (Offline)",
                "DatasourceImdbLocalMenuItem"),
            Create("wikidata", "wikidata", MediaKinds.Movie, "Wikidata (Free)", "MatchWithWikidataMenuItem"),
            Create("tmdb", "tmdb", MediaKinds.Movie, "TMDB (API Key)", "DatasourceTmdbMovieMenuItem"),
            Create("omdb", "omdb", MediaKinds.Movie, "OMDb (API Key)", "DatasourceOmdbMovieMenuItem"),
            Create("anilist", "anilist", MediaKinds.Anime, "AniList (Free)", "DatasourceAniListMenuItem"),
            Create("jikan", "jikan", MediaKinds.Anime, "Jikan (Free)", "DatasourceJikanMenuItem")
        ];
    }

    public DatasourceMenuItem Automatic { get; }

    public IReadOnlyList<DatasourceMenuItem> Items { get; }

    public DatasourceMenuItem Get(string selectionValue)
    {
        var exact = Items.FirstOrDefault(item =>
            item.SelectionValue.Equals(selectionValue, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact;

        var canonical = MediaProviderCatalog.Canonicalize(selectionValue);
        return Items.FirstOrDefault(item =>
                   item.SelectionValue.Equals(canonical, StringComparison.OrdinalIgnoreCase))
            ?? Items.FirstOrDefault(item =>
                item.ProviderId.Equals(canonical, StringComparison.OrdinalIgnoreCase))
            ?? Automatic;
    }

    public MediaProviderCatalogEntry? FindProvider(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return _providerCatalog?.Find(value);
    }

    public IReadOnlyList<string> CanonicalIds =>
        _providerCatalog?.Entries
            .Select(entry => entry.Id)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray()
        ??
        Items
            .Select(item => item.ProviderId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public IReadOnlyList<MediaProviderCatalogEntry> ProviderEntries =>
        _providerCatalog?.Entries ?? [];

    public IReadOnlyList<DatasourceMenuItem> PresetItems =>
        Items
            .Where(item => item.IsAvailable)
            .GroupBy(item => item.ProviderId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(item => item.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private DatasourceMenuItem Create(
        string providerId,
        string selectionValue,
        MediaKinds requiredKind,
        string label,
        string automationId)
    {
        var provider = _providerCatalog?.Entries.FirstOrDefault(entry =>
            entry.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase));
        return new DatasourceMenuItem(
            providerId,
            selectionValue,
            requiredKind,
            label,
            automationId,
            provider,
            provider?.IsConfigured ?? _providerCatalog is null);
    }
}

/// <summary>One user-selectable datasource menu row.</summary>
public sealed class DatasourceMenuItem
{
    private readonly MediaProviderCatalogEntry? _provider;
    private readonly bool _fallbackConfigured;
    private readonly string _fallbackLabel;

    public DatasourceMenuItem(
        string providerId,
        string selectionValue,
        MediaKinds requiredKind,
        string label,
        string automationId,
        MediaProviderCatalogEntry? provider = null,
        bool isConfigured = false)
    {
        ProviderId = providerId;
        SelectionValue = selectionValue;
        RequiredKind = requiredKind;
        _fallbackLabel = label;
        AutomationId = automationId;
        _provider = provider;
        _fallbackConfigured = isConfigured;
    }

    public string ProviderId { get; }

    public string SelectionValue { get; }

    public MediaKinds RequiredKind { get; }

    public string Label
    {
        get
        {
            if (_provider is null || ProviderId == "auto")
                return _fallbackLabel;

            var authLabel = AuthMode switch
            {
                ProviderAuthMode.ApiKey => "API Key",
                ProviderAuthMode.SubscriberPin => "PIN/Key",
                ProviderAuthMode.LocalIndex => "Offline",
                _ => "Free"
            };
            return $"{_provider.DisplayName} ({authLabel})";
        }
    }

    public string AutomationId { get; }

    public ProviderAuthMode AuthMode => _provider?.AuthMode ?? ProviderAuthMode.Keyless;

    public MediaKinds SupportedKinds => _provider?.SupportedKinds ?? MediaKinds.None;

    public bool IsConfigured => _provider?.IsConfigured ?? _fallbackConfigured;

    public bool IsAvailable =>
        _provider is null && _fallbackConfigured ||
        RequiredKind != MediaKinds.None &&
        (SupportedKinds & RequiredKind) != 0;

    public string Text
    {
        get
        {
            if (IsConfigured)
                return Label;

            return AuthMode == ProviderAuthMode.LocalIndex
                ? $"{Label} (Download index in Settings)"
                : $"{Label} (Configure key in Settings)";
        }
    }

    public string? SettingsSection => ProviderId switch
    {
        "tmdb" => "tmdb",
        "tvdb" => "tvdb",
        "omdb" => "omdb",
        "imdb-local" => "imdb-local",
        _ => null
    };

}
