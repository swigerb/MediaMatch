using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.Application.Metadata;

/// <summary>Stable catalog over the unified providers registered by a composition root.</summary>
public sealed class MediaProviderRegistry : IMediaProviderRegistry
{
    private readonly IReadOnlyDictionary<string, IMediaMetadataProvider> _byId;

    public MediaProviderRegistry(IEnumerable<IMediaMetadataProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        Providers = providers
            .GroupBy(provider => provider.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList()
            .AsReadOnly();
        _byId = Providers.ToDictionary(
            provider => provider.Id,
            StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<IMediaMetadataProvider> Providers { get; }

    public IReadOnlyList<IMediaMetadataProvider> GetProviders(MediaKinds kind) =>
        Providers
            .Where(provider => (provider.SupportedKinds & kind) != 0)
            .ToList()
            .AsReadOnly();

    public IMediaMetadataProvider? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        if (_byId.TryGetValue(id.Trim(), out var provider))
            return provider;

        var normalized = Normalize(id);
        return Providers.FirstOrDefault(candidate =>
            Normalize(candidate.DisplayName).Equals(normalized, StringComparison.Ordinal));
    }

    private static string Normalize(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
