using MediaMatch.Core.Enums;
using MediaMatch.Core.Services;

namespace MediaMatch.Core.Configuration;

/// <summary>
/// Root application settings shared between the App and CLI.
/// Serialized to settings.json in the resolved MediaMatch settings directory.
/// </summary>
public sealed class AppSettings
{
    /// <summary>API key credentials for metadata providers.</summary>
    public ApiKeySettings ApiKeys { get; set; } = new();

    /// <summary>Default rename patterns per media type.</summary>
    public RenameSettings RenamePatterns { get; set; } = new();

    /// <summary>Metadata cache duration in minutes.</summary>
    public int CacheDurationMinutes { get; set; } = 60;

    /// <summary>Preferred display language for anime series titles.</summary>
    public AnimeTitleLanguage AnimeTitleLanguage { get; set; } = AnimeTitleLanguage.English;

    /// <summary>Root output folders for organized media.</summary>
    public OutputFolderSettings OutputFolders { get; set; } = new();

    /// <summary>Rename adjacent subtitles, metadata and artwork together with their video.</summary>
    public bool RenameCompanionFiles { get; set; } = true;

    /// <summary>Remove source folders that a Move leaves empty, below the folders that were added.</summary>
    public bool RemoveEmptySourceFolders { get; set; }

    /// <summary>Files that the desktop app saves beside renamed videos.</summary>
    public SavedFileSettings SavedFiles { get; set; } = new();

    /// <summary>The folder that is watched for new files.</summary>
    public FolderWatchSettings FolderWatch { get; set; } = new();

    /// <summary>Theme mode preference: System (default), Light, or Dark.</summary>
    public ThemeMode ThemeMode { get; set; } = ThemeMode.System;

    /// <summary>Font scale for accessibility: Small, Medium (default), Large, ExtraLarge.</summary>
    public FontScale FontScale { get; set; } = FontScale.Medium;

    /// <summary>Visible Episodes grid column keys, or null to use the default layout.</summary>
    public List<string>? EpisodeColumns { get; set; }

    /// <summary>Null on older profiles, false to request the Windows walkthrough again.</summary>
    public bool? HasSeenWalkthrough { get; set; }

    /// <summary>
    /// Enable opportunistic matching when strict matching (≥0.85) fails.
    /// Falls back to a 0.60 threshold and returns ranked suggestions.
    /// </summary>
    public bool EnableOpportunisticMode { get; set; } = true;

    /// <summary>Settings of the optional AI service that suggests matches.</summary>
    public LlmConfiguration LlmSettings { get; set; } = new();

    /// <summary>Multi-episode naming strategy.</summary>
    public MultiEpisodeNamingStrategy MultiEpisodeNaming { get; set; } = MultiEpisodeNamingStrategy.Plex;

    /// <summary>
    /// Custom preset definitions for quick-action context menu and batch operations.
    /// </summary>
    public List<PresetDefinitionSettings> Presets { get; set; } = [];

    /// <summary>Latest starter preset seed version applied to this settings profile.</summary>
    public int PresetStarterSeedVersion { get; set; }

    /// <summary>Prefer local metadata (NFO/XML) over online providers.</summary>
    public bool PreferLocalMetadata { get; set; } = true;

    /// <summary>Default rename pattern for music files.</summary>
    public string MusicRenamePattern { get; set; } = RenameSettings.DefaultMusicPattern;

    /// <summary>Locations of the helper tools that the user chose.</summary>
    public HelperToolSettings HelperTools { get; set; } = new();

    /// <summary>Post-processing actions to run after successful renames.</summary>
    public List<PostProcessActionSettings> PostProcessActions { get; set; } = [];

    /// <summary>Plex media server settings for post-processing.</summary>
    public PlexSettings Plex { get; set; } = new();

    /// <summary>Jellyfin media server settings for post-processing.</summary>
    public JellyfinSettings Jellyfin { get; set; } = new();

    /// <summary>Refresh the saved media servers after each rename in the desktop app.</summary>
    public bool RefreshMediaServersAfterRename { get; set; }

    /// <summary>Performance tuning for file scanning and metadata resolution.</summary>
    public PerformanceSettings Performance { get; set; } = new();

    /// <summary>Metadata provider features that require explicit activation.</summary>
    public MetadataSettings Metadata { get; set; } = new();

    /// <summary>Reusable defaults for terminal and native command invocations.</summary>
    public CommandDefaultSettings CommandDefaults { get; set; } = new();
}

/// <summary>Choices of files to save beside videos after a rename. Existing files are never replaced.</summary>
public sealed class SavedFileSettings
{
    /// <summary>Gets or sets whether NFO files are saved.</summary>
    public bool Nfo { get; set; }

    /// <summary>Gets or sets whether posters are saved. Needs a TMDb API key.</summary>
    public bool Posters { get; set; }

    /// <summary>Gets or sets whether backgrounds are saved. Needs a TMDb API key.</summary>
    public bool Backgrounds { get; set; }

    /// <summary>Gets the names of the post-processing actions that save the chosen files.</summary>
    public IReadOnlySet<string> GetActionNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Nfo)
            names.Add("nfo");
        if (Posters)
            names.Add("poster");
        if (Backgrounds)
            names.Add("background");
        return names;
    }
}

/// <summary>Settings for optional metadata provider features.</summary>
public sealed class MetadataSettings
{
    /// <summary>Opt-in local IMDb non-commercial dataset index settings.</summary>
    public LocalImdbIndexSettings LocalImdbIndex { get; set; } = new();
}

/// <summary>Settings for the profile-local IMDb dataset index.</summary>
public sealed class LocalImdbIndexSettings
{
    /// <summary>Whether the local index participates in automatic metadata resolution.</summary>
    public bool Enabled { get; set; }

    /// <summary>Whether TV series and miniseries titles are included.</summary>
    public bool IncludeTv { get; set; }

    /// <summary>Whether adult titles are included.</summary>
    public bool IncludeAdult { get; set; }
}

/// <summary>Invocation-local defaults shared by terminal and native command hosts.</summary>
public sealed class CommandDefaultSettings
{
    public bool Batch { get; set; }
    public bool Verbose { get; set; }
    public bool NoStyle { get; set; }
    public bool Quiet { get; set; }
    public string Format { get; set; } = "table";
    public bool Recursive { get; set; }
    public List<string> Mask { get; set; } = [];
    public List<string> Ignore { get; set; } = [];
    public string? MediaType { get; set; }
    public int Hits { get; set; } = 10;
    public string? Language { get; set; }
    public string? MovieApi { get; set; }
    public string? EpisodeApi { get; set; }
    public string? AnimeApi { get; set; }
    public bool Lowercase { get; set; }
    public bool Scene { get; set; }
    public bool NoGuess { get; set; }
    public bool NoOverwrite { get; set; }
    public RenameAction RenameAction { get; set; } = RenameAction.Move;
    public bool DryRun { get; set; }
    public List<string> PostActions { get; set; } = [];
    public string? OutputRoot { get; set; }
    public List<ReplacementRule> ReplacementsBefore { get; set; } = [];
    public List<ReplacementRule> ReplacementsAfter { get; set; } = [];

    /// <summary>Default media directory used when a path-taking command receives no path.</summary>
    public string? MediaDirectory { get; set; }

    /// <summary>Refuses unreviewed non-interactive mutations unless they are explicitly confirmed (opt-in).</summary>
    public bool RequireConfirmNonInteractive { get; set; }
}

/// <summary>
/// Multi-episode naming conventions for different media servers.
/// </summary>
public enum MultiEpisodeNamingStrategy
{
    /// <summary>Plex style: Show - S01E01-E02 - Title1 &amp; Title2.mkv</summary>
    Plex = 0,

    /// <summary>Jellyfin style: Show S01E01-S01E02.mkv</summary>
    Jellyfin = 1,

    /// <summary>Custom pattern using {startEpisode} and {endEpisode} tokens.</summary>
    Custom = 2
}

/// <summary>
/// A named preset for quick rename/organize operations.
/// Used by both the Shell Extension context menu and the App UI.
/// </summary>
public sealed class PresetDefinitionSettings
{
    /// <summary>Display name (e.g., "TV Shows → Plex").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Rename pattern tokens (e.g., "{SeriesName}/Season {Season}/...").</summary>
    public string RenamePattern { get; set; } = string.Empty;

    /// <summary>Target output folder.</summary>
    public string OutputFolder { get; set; } = string.Empty;

    /// <summary>Whether this preset always writes beside the source files.</summary>
    public bool InPlace { get; set; }

    /// <summary>Optional post-rename actions.</summary>
    public List<string> PostActions { get; set; } = [];

    /// <summary>Automatic matching datasource: auto, tvmaze, tmdb, tmdb_tv, tvdb, or wikidata.</summary>
    public string Datasource { get; set; } = "auto";

    /// <summary>ISO language code for metadata lookups.</summary>
    public string Language { get; set; } = "en";

    /// <summary>Episode ordering: airdate, dvd, absolute.</summary>
    public string EpisodeOrder { get; set; } = "airdate";

    /// <summary>Match mode: opportunistic or strict.</summary>
    public string MatchMode { get; set; } = "opportunistic";

    /// <summary>Rename action to perform (Move, Copy, etc.).</summary>
    public RenameAction RenameActionType { get; set; } = RenameAction.Move;

    /// <summary>Source input folder path.</summary>
    public string InputFolder { get; set; } = string.Empty;

    /// <summary>Glob pattern to filter input files (e.g., "*.mkv, *.mp4").</summary>
    public string IncludeFilter { get; set; } = string.Empty;

    /// <summary>Exact directory names to exclude relative to the scan root.</summary>
    public List<string> ExcludeDirectories { get; set; } = [];

    /// <summary>Keyboard shortcut (e.g., "Ctrl+Shift+1").</summary>
    public string KeyboardShortcut { get; set; } = string.Empty;
}

/// <summary>
/// API key values for external metadata services.
/// Values are persisted separately through <see cref="ISecureCredentialStore"/>.
/// </summary>
public sealed class ApiKeySettings
{
    /// <summary>Gets or sets the TMDb API key.</summary>
    public string TmdbApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the OMDb API key.</summary>
    public string OmdbApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the TVDb API key.</summary>
    public string TvdbApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional TVDb subscriber PIN.</summary>
    public string TvdbPin { get; set; } = string.Empty;

    /// <summary>Gets or sets the OpenSubtitles API key.</summary>
    public string OpenSubtitlesApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets an AcoustID application key that replaces the one built into Media Match.</summary>
    public string AcoustIdApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the user's own AcoustID key, which AcoustID requires for lookups from 2027.</summary>
    public string AcoustIdUserKey { get; set; } = string.Empty;
}

/// <summary>
/// Default rename patterns for each media type.
/// Uses Scriban shorthand tokens such as {n}, {y}, {s00}, {s00e00}, and {t}.
/// </summary>
public sealed class RenameSettings
{
    /// <summary>The supported default movie rename pattern.</summary>
    public const string DefaultMoviePattern = "{n} ({y})/{n} ({y}){extension}";

    /// <summary>The supported default TV series rename pattern.</summary>
    public const string DefaultSeriesPattern =
        "{n}/Season {s00}/{n} - {s00e00} - {t}{extension}";

    /// <summary>The supported default anime rename pattern.</summary>
    public const string DefaultAnimePattern = DefaultSeriesPattern;

    /// <summary>The supported default music rename pattern.</summary>
    public const string DefaultMusicPattern =
        "{albumartist}/{album}/{disc}-{track} {title}{extension}";

    /// <summary>Gets or sets the rename pattern for movie files.</summary>
    public string MoviePattern { get; set; } = DefaultMoviePattern;

    /// <summary>Gets or sets the rename pattern for TV series episodes.</summary>
    public string SeriesPattern { get; set; } = DefaultSeriesPattern;

    /// <summary>Gets or sets the rename pattern for anime episodes.</summary>
    public string AnimePattern { get; set; } = DefaultAnimePattern;

    /// <summary>
    /// Gets or sets the naming style last chosen in Settings. Plex, Jellyfin and Kodi share
    /// one pattern set, so only this name tells them apart. See <see cref="NamingStyles"/>.
    /// </summary>
    public string NamingStyle { get; set; } = string.Empty;
}

/// <summary>
/// Root output folder paths for organized media.
/// </summary>
public sealed class OutputFolderSettings
{
    /// <summary>Gets or sets the root output folder for organized movie files.</summary>
    public string MoviesRoot { get; set; } = string.Empty;

    /// <summary>Gets or sets the root output folder for organized TV series files.</summary>
    public string SeriesRoot { get; set; } = string.Empty;

    /// <summary>Gets or sets the root output folder for organized songs. Empty keeps them in their own folder.</summary>
    public string MusicRoot { get; set; } = string.Empty;
}

/// <summary>Full paths of helper tools chosen by the user. An empty path means the tool is found automatically.</summary>
public sealed class HelperToolSettings
{
    /// <summary>Gets or sets the full path of ffprobe.</summary>
    public string FfprobePath { get; set; } = string.Empty;

    /// <summary>Gets or sets the full path of ffmpeg.</summary>
    public string FfmpegPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the full path of fpcalc.</summary>
    public string FpcalcPath { get; set; } = string.Empty;

    /// <summary>Gets the chosen path of a tool.</summary>
    public string GetPath(HelperTool tool) => tool switch
    {
        HelperTool.Ffprobe => FfprobePath,
        HelperTool.Ffmpeg => FfmpegPath,
        HelperTool.Fpcalc => FpcalcPath,
        _ => string.Empty
    };

    /// <summary>Sets the chosen path of a tool.</summary>
    public void SetPath(HelperTool tool, string path)
    {
        switch (tool)
        {
            case HelperTool.Ffprobe: FfprobePath = path; break;
            case HelperTool.Ffmpeg: FfmpegPath = path; break;
            case HelperTool.Fpcalc: FpcalcPath = path; break;
            default: throw new ArgumentOutOfRangeException(nameof(tool));
        }
    }
}

/// <summary>Configuration for a post-processing action.</summary>
public sealed class PostProcessActionSettings
{
    /// <summary>Action name (e.g., "plex-refresh", "thumbnail", "poster", "custom-script").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Whether this action is enabled.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Optional configuration value (e.g., script path for custom-script).</summary>
    public string? Config { get; set; }
}

/// <summary>Plex media server connection settings.</summary>
public sealed class PlexSettings
{
    /// <summary>Gets or sets the Plex server URL.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Gets or sets the Plex authentication token.</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>Gets or sets the library section IDs to refresh after rename. Empty refreshes every library.</summary>
    public List<string> LibrarySectionIds { get; set; } = [];
}

/// <summary>Jellyfin media server connection settings.</summary>
public sealed class JellyfinSettings
{
    /// <summary>Gets or sets the Jellyfin server URL.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Gets or sets the Jellyfin API key.</summary>
    public string ApiKey { get; set; } = string.Empty;
}

/// <summary>App theme modes.</summary>
public enum ThemeMode
{
    /// <summary>Follows the operating system theme.</summary>
    System = 0,

    /// <summary>Light theme.</summary>
    Light = 1,

    /// <summary>Dark theme.</summary>
    Dark = 2
}

/// <summary>Accessibility font scale levels.</summary>
public enum FontScale
{
    /// <summary>Smaller than default font size.</summary>
    Small = 0,

    /// <summary>Default font size.</summary>
    Medium = 1,

    /// <summary>Larger than default font size.</summary>
    Large = 2,

    /// <summary>Maximum font size for accessibility.</summary>
    ExtraLarge = 3
}

/// <summary>Preferred title form for anime provider results.</summary>
public enum AnimeTitleLanguage
{
    /// <summary>Use the English title, then Romaji and Native as fallbacks.</summary>
    English = 0,

    /// <summary>Use the Romaji title, then English and Native as fallbacks.</summary>
    Romaji = 1
}
