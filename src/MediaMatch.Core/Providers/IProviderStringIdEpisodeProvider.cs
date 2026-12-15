using MediaMatch.Core.Models;

namespace MediaMatch.Core.Providers;

/// <summary>Resolves a provider-specific string ID without guessing another provider's namespace.</summary>
public interface IProviderStringIdEpisodeProvider
{
    /// <summary>Tries to create one exact series identity from a provider-specific string ID.</summary>
    bool TryCreateSeriesFromId(
        string query,
        string providerId,
        out SearchResult series);
}
