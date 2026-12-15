using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.Application.Metadata;

/// <summary>One registry-backed datasource model shared by all product selectors.</summary>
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
        Items = DatasourceSelectionCatalog.Items
            .Select(Create)
            .ToArray();
    }

    public DatasourceMenuItem Automatic { get; }

    public IReadOnlyList<DatasourceMenuItem> Items { get; }

    public DatasourceMenuItem Get(string selectionValue)
    {
        var selection = DatasourceSelectionCatalog.Find(selectionValue);
        if (selection is not null)
        {
            return Items.First(item =>
                item.SelectionValue.Equals(
                    selection.SelectionValue,
                    StringComparison.OrdinalIgnoreCase));
        }

        return Automatic;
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
            .OrderBy(item => item.RequiredKind)
            .ThenBy(item => item.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private DatasourceMenuItem Create(DatasourceSelection selection)
    {
        var provider = _providerCatalog?.Entries.FirstOrDefault(entry =>
            entry.Id.Equals(selection.ProviderId, StringComparison.OrdinalIgnoreCase));
        return new DatasourceMenuItem(
            selection.ProviderId,
            selection.SelectionValue,
            selection.RequiredKind,
            selection.FallbackLabel,
            selection.AutomationId,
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
            var kindLabel = RequiredKind switch
            {
                MediaKinds.TvEpisode => " - TV",
                MediaKinds.Movie => " - Movies",
                _ => string.Empty
            };
            return $"{_provider.DisplayName}{kindLabel} ({authLabel})";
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

    public string Text => IsConfigured
        ? Label
        : AuthMode == ProviderAuthMode.LocalIndex
            ? $"{Label} (Download index in Settings)"
            : $"{Label} (Configure key in Settings)";

    public string? SettingsSection => ProviderId switch
    {
        "tmdb" => "tmdb",
        "tvdb" => "tvdb",
        "omdb" => "omdb",
        "imdb-local" => "imdb-local",
        _ => null
    };
}
