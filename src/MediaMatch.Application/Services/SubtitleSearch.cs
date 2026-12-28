using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;

namespace MediaMatch.Application.Services;

/// <summary>Searches for subtitles made for the exact video file first, then by name.</summary>
public static class SubtitleSearch
{
    /// <summary>Returns exact matches for the file followed by the other results for the query.</summary>
    public static async Task<IReadOnlyList<SubtitleDescriptor>> SearchAsync(
        ISubtitleProvider provider,
        string videoPath,
        string query,
        string language,
        CancellationToken ct = default)
    {
        var exact = await FindExactAsync(provider, videoPath, language, ct).ConfigureAwait(false);
        var byName = await provider.SearchAsync(query, language, ct).ConfigureAwait(false);
        return Combine(exact, byName);
    }

    /// <summary>
    /// Returns the subtitles made for this exact file, or none when it cannot be hashed or the lookup fails.
    /// </summary>
    public static async Task<IReadOnlyList<SubtitleDescriptor>> FindExactAsync(
        ISubtitleProvider provider,
        string videoPath,
        string language,
        CancellationToken ct = default)
    {
        var hash = await OpenSubtitlesHash.TryComputeAsync(videoPath, ct).ConfigureAwait(false);
        if (hash is null)
            return [];

        try
        {
            var found = await provider
                .SearchByHashAsync(hash.Value, hash.FileSize, language, ct)
                .ConfigureAwait(false);
            return found.Where(subtitle => subtitle.IsExactMatch).ToArray();
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // The name search that follows reports the provider's problem if it persists.
            return [];
        }
    }

    /// <summary>Puts exact matches first and leaves out their repeats among the name results.</summary>
    public static IReadOnlyList<SubtitleDescriptor> Combine(
        IReadOnlyList<SubtitleDescriptor> exact,
        IReadOnlyList<SubtitleDescriptor> byName)
    {
        if (exact.Count == 0)
            return byName;

        var exactFiles = exact
            .Where(subtitle => !string.IsNullOrWhiteSpace(subtitle.DownloadUrl))
            .Select(subtitle => (subtitle.ProviderName, subtitle.DownloadUrl))
            .ToHashSet();
        return
        [
            .. exact,
            .. byName.Where(subtitle => !exactFiles.Contains((subtitle.ProviderName, subtitle.DownloadUrl)))
        ];
    }
}
