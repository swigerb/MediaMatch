using MediaMatch.Core.Models;

namespace MediaMatch.Core.Providers;

/// <summary>Resolves a provider-specific string ID without guessing another provider's namespace.</summary>
public interface IProviderStringIdMovieProvider
{
    bool TryCreateMovieFromId(
        string query,
        int? year,
        string providerId,
        out Movie movie);
}
