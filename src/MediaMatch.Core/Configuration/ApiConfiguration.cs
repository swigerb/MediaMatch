namespace MediaMatch.Core.Configuration;

/// <summary>
/// Configuration settings for external metadata API providers.
/// </summary>
public sealed class ApiConfiguration
{
    /// <summary>TMDb API key (v3 auth).</summary>
    public string TmdbApiKey { get; set; } = string.Empty;

    /// <summary>TMDb API base URL.</summary>
    public string TmdbBaseUrl { get; set; } = "https://api.themoviedb.org/3";

    /// <summary>TMDb image base URL.</summary>
    public string TmdbImageBaseUrl { get; set; } = "https://image.tmdb.org/t/p/original";

    /// <summary>OMDb API key.</summary>
    public string OmdbApiKey { get; set; } = string.Empty;

    /// <summary>OMDb API base URL.</summary>
    public string OmdbBaseUrl { get; set; } = "https://www.omdbapi.com";

    /// <summary>TVDb API key (v4 auth).</summary>
    public string TvdbApiKey { get; set; } = string.Empty;

    /// <summary>Optional TVDb subscriber PIN sent as <c>pin</c> during v4 login.</summary>
    public string TvdbPin { get; set; } = string.Empty;

    /// <summary>TVDb API base URL (v4).</summary>
    public string TvdbBaseUrl { get; set; } = "https://api4.thetvdb.com/v4";

    /// <summary>TVmaze public API base URL.</summary>
    public string TvMazeBaseUrl { get; set; } = "https://api.tvmaze.com";

    /// <summary>Wikidata public API base URL.</summary>
    public string WikidataBaseUrl { get; set; } = "https://www.wikidata.org/w/api.php";

    /// <summary>AniList public GraphQL endpoint.</summary>
    public string AniListBaseUrl { get; set; } = "https://graphql.anilist.co";

    /// <summary>Jikan public REST API base URL.</summary>
    public string JikanBaseUrl { get; set; } = "https://api.jikan.moe/v4";

    /// <summary>Total metadata HTTP operation timeout, including throttling and retries, in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Maximum additional attempts for transient failures, including HTTP 429.</summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>Metadata cache TTL in minutes.</summary>
    public int CacheTtlMinutes { get; set; } = 60;

    /// <summary>Preferred language code (e.g. "en-US").</summary>
    public string Language { get; set; } = "en-US";
}
