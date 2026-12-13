using System.Globalization;
using MediaMatch.Core.Configuration;

namespace MediaMatch.CLI.Infrastructure;

/// <summary>Maps CLI keys to the shared typed application settings model.</summary>
internal static class CliConfigurationKeys
{
    private static readonly string[] Keys =
    [
        "tmdb_api_key",
        "omdb_api_key",
        "tvdb_api_key",
        "tvdb_pin",
        "opensubtitles_api_key",
        "acoustid_api_key",
        "movie_pattern",
        "series_pattern",
        "anime_pattern",
        "music_pattern",
        "movies_root",
        "series_root",
        "cache_duration_minutes",
        "plex_url",
        "plex_token",
        "plex_sections",
        "jellyfin_url",
        "jellyfin_api_key",
        "openai_api_key",
        "azure_openai_api_key"
    ];

    /// <summary>Gets all supported, stable CLI configuration keys.</summary>
    public static IReadOnlyList<string> All => Keys;

    /// <summary>Returns whether the key stores a credential.</summary>
    public static bool IsSecret(string key) => Normalize(key) switch
    {
        "tmdb_api_key" or
        "omdb_api_key" or
        "tvdb_api_key" or
        "tvdb_pin" or
        "opensubtitles_api_key" or
        "acoustid_api_key" or
        "plex_token" or
        "jellyfin_api_key" or
        "openai_api_key" or
        "azure_openai_api_key" => true,
        _ => false
    };

    /// <summary>Reads a typed value from settings.</summary>
    public static string Get(AppSettings settings, string key) => Normalize(key) switch
    {
        "tmdb_api_key" => settings.ApiKeys.TmdbApiKey,
        "omdb_api_key" => settings.ApiKeys.OmdbApiKey,
        "tvdb_api_key" => settings.ApiKeys.TvdbApiKey,
        "tvdb_pin" => settings.ApiKeys.TvdbPin,
        "opensubtitles_api_key" => settings.ApiKeys.OpenSubtitlesApiKey,
        "acoustid_api_key" => settings.ApiKeys.AcoustIdApiKey,
        "movie_pattern" => settings.RenamePatterns.MoviePattern,
        "series_pattern" => settings.RenamePatterns.SeriesPattern,
        "anime_pattern" => settings.RenamePatterns.AnimePattern,
        "music_pattern" => settings.MusicRenamePattern,
        "movies_root" => settings.OutputFolders.MoviesRoot,
        "series_root" => settings.OutputFolders.SeriesRoot,
        "cache_duration_minutes" => settings.CacheDurationMinutes.ToString(CultureInfo.InvariantCulture),
        "plex_url" => settings.Plex.Url,
        "plex_token" => settings.Plex.Token,
        "plex_sections" => string.Join(',', settings.Plex.LibrarySectionIds),
        "jellyfin_url" => settings.Jellyfin.Url,
        "jellyfin_api_key" => settings.Jellyfin.ApiKey,
        "openai_api_key" => settings.LlmSettings.OpenAiApiKey,
        "azure_openai_api_key" => settings.LlmSettings.AzureOpenAiApiKey,
        _ => throw UnsupportedKey(key)
    };

    /// <summary>Writes a validated CLI value into typed settings.</summary>
    public static void Set(AppSettings settings, string key, string value)
    {
        switch (Normalize(key))
        {
            case "tmdb_api_key":
                settings.ApiKeys.TmdbApiKey = value;
                break;
            case "omdb_api_key":
                settings.ApiKeys.OmdbApiKey = value;
                break;
            case "tvdb_api_key":
                settings.ApiKeys.TvdbApiKey = value;
                break;
            case "tvdb_pin":
                settings.ApiKeys.TvdbPin = value;
                break;
            case "opensubtitles_api_key":
                settings.ApiKeys.OpenSubtitlesApiKey = value;
                break;
            case "acoustid_api_key":
                settings.ApiKeys.AcoustIdApiKey = value;
                break;
            case "movie_pattern":
                settings.RenamePatterns.MoviePattern = value;
                break;
            case "series_pattern":
                settings.RenamePatterns.SeriesPattern = value;
                break;
            case "anime_pattern":
                settings.RenamePatterns.AnimePattern = value;
                break;
            case "music_pattern":
                settings.MusicRenamePattern = value;
                break;
            case "movies_root":
                settings.OutputFolders.MoviesRoot = value;
                break;
            case "series_root":
                settings.OutputFolders.SeriesRoot = value;
                break;
            case "cache_duration_minutes":
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) ||
                    minutes <= 0)
                    throw new ArgumentException($"'{key}' must be a positive integer.");
                settings.CacheDurationMinutes = minutes;
                break;
            case "plex_url":
                settings.Plex.Url = value;
                break;
            case "plex_token":
                settings.Plex.Token = value;
                break;
            case "plex_sections":
                settings.Plex.LibrarySectionIds = value
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();
                break;
            case "jellyfin_url":
                settings.Jellyfin.Url = value;
                break;
            case "jellyfin_api_key":
                settings.Jellyfin.ApiKey = value;
                break;
            case "openai_api_key":
                settings.LlmSettings.OpenAiApiKey = value;
                break;
            case "azure_openai_api_key":
                settings.LlmSettings.AzureOpenAiApiKey = value;
                break;
            default:
                throw UnsupportedKey(key);
        }
    }

    /// <summary>Normalizes case and aliases used by the legacy CLI store.</summary>
    public static string Normalize(string key) => key.Trim().Replace('-', '_').ToLowerInvariant() switch
    {
        "rename_pattern" => "series_pattern",
        "open_subtitles_api_key" => "opensubtitles_api_key",
        var normalized => normalized
    };

    private static ArgumentException UnsupportedKey(string key) =>
        new($"Unsupported configuration key '{key}'. Supported keys: {string.Join(", ", Keys)}.");
}
