using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.Application.Metadata;

/// <summary>Registry projection exposed to datasource selectors and command-line flags.</summary>
public sealed class MediaProviderCatalog
{
    private static readonly HashSet<string> InternalProviderIds =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "nfo",
            "xml",
            "anidb"
        };

    private static readonly IReadOnlyDictionary<string, string> LegacyAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["themoviedb"] = "tmdb",
            ["themoviedbtv"] = "tmdb",
            ["tmdbtv"] = "tmdb",
            ["tmdb_tv"] = "tmdb",
            ["tvdb"] = "tvdb",
            ["thetvdb"] = "tvdb",
            ["tvmaze"] = "tvmaze",
            ["imdb-local"] = "imdb-local",
            ["imdblocal"] = "imdb-local",
            ["localimdb"] = "imdb-local"
        };

    public MediaProviderCatalog(IMediaProviderRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Entries = registry.Providers
            .Where(provider => !InternalProviderIds.Contains(provider.Id))
            .Select(provider => new MediaProviderCatalogEntry(provider))
            .ToArray();
    }

    public IReadOnlyList<MediaProviderCatalogEntry> Entries { get; }

    public IReadOnlyList<MediaProviderCatalogEntry> GetProviders(MediaKinds kind) =>
        Entries
            .Where(entry => (entry.SupportedKinds & kind) != 0)
            .ToArray();

    public MediaProviderCatalogEntry? Find(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var id = Canonicalize(value);
        return Entries.FirstOrDefault(entry =>
            entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    public static string Canonicalize(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = new string(
            value.Trim()
                .Where(char.IsLetterOrDigit)
                .Select(char.ToLowerInvariant)
                .ToArray());
        if (LegacyAliases.TryGetValue(normalized, out var alias))
            return alias;
        if (LegacyAliases.TryGetValue(value.Trim(), out alias))
            return alias;
        return normalized;
    }
}

/// <summary>Stable, live provider metadata for UI and CLI parity.</summary>
public sealed class MediaProviderCatalogEntry
{
    private readonly IMediaMetadataProvider? _provider;
    private readonly string _id = string.Empty;
    private readonly string _displayName = string.Empty;
    private readonly MediaKinds _supportedKinds;
    private readonly ProviderAuthMode _authMode;
    private readonly bool _isConfigured;

    public MediaProviderCatalogEntry(IMediaMetadataProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
    }

    public MediaProviderCatalogEntry(
        string id,
        string displayName,
        MediaKinds supportedKinds,
        ProviderAuthMode authMode,
        bool isConfigured)
    {
        _id = id;
        _displayName = displayName;
        _supportedKinds = supportedKinds;
        _authMode = authMode;
        _isConfigured = isConfigured;
    }

    public string Id => _provider?.Id ?? _id;

    public string DisplayName => _provider?.DisplayName ?? _displayName;

    public MediaKinds SupportedKinds => _provider?.SupportedKinds ?? _supportedKinds;

    public ProviderAuthMode AuthMode => _provider?.AuthMode ?? _authMode;

    public bool IsConfigured => _provider?.IsConfigured ?? _isConfigured;

    public static MediaProviderCatalogEntry From(IMediaMetadataProvider provider) =>
        new(provider);

    public void Deconstruct(
        out string id,
        out string displayName,
        out MediaKinds supportedKinds,
        out ProviderAuthMode authMode,
        out bool isConfigured)
    {
        id = Id;
        displayName = DisplayName;
        supportedKinds = SupportedKinds;
        authMode = AuthMode;
        isConfigured = IsConfigured;
    }
}
