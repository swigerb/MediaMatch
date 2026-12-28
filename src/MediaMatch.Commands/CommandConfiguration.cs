using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Services;

namespace MediaMatch.Commands;

/// <summary>Defines the shared flat configuration schema used by command hosts.</summary>
public static class CommandConfigurationKeys
{
    private static readonly string[] Keys =
    [
        "tmdb_api_key",
        "omdb_api_key",
        "tvdb_api_key",
        "tvdb_pin",
        "opensubtitles_api_key",
        "acoustid_api_key",
        "acoustid_user_key",
        "movie_pattern",
        "series_pattern",
        "anime_pattern",
        "anime_title_language",
        "music_pattern",
        "movies_root",
        "series_root",
        "music_root",
        "rename_companions",
        "remove_empty_folders",
        "ffprobe_path",
        "ffmpeg_path",
        "fpcalc_path",
        "cache_duration_minutes",
        "plex_url",
        "plex_token",
        "plex_sections",
        "jellyfin_url",
        "jellyfin_api_key",
        "openai_api_key",
        "azure_openai_api_key",
        "batch",
        "verbose",
        "no_style",
        "quiet",
        "format",
        "recursive",
        "mask",
        "ignore",
        "media",
        "hits",
        "language",
        "movie_api",
        "episode_api",
        "anime_api",
        "lower",
        "scene",
        "no_guess",
        "no_overwrite",
        "rename_action",
        "dry_run",
        "post_actions",
        "output",
        "replace_before",
        "replace_after",
        "media_dir",
        "require_confirm_noninteractive"
    ];

    /// <summary>Gets the supported stable configuration keys.</summary>
    public static IReadOnlyList<string> All => Keys;

    /// <summary>Returns whether a configuration key contains a credential.</summary>
    public static bool IsSecret(string key) => Normalize(key) is
        "tmdb_api_key" or
        "omdb_api_key" or
        "tvdb_api_key" or
        "tvdb_pin" or
        "opensubtitles_api_key" or
        "acoustid_api_key" or
        "acoustid_user_key" or
        "plex_token" or
        "jellyfin_api_key" or
        "openai_api_key" or
        "azure_openai_api_key";

    /// <summary>Gets the helper tool whose location a key holds, or null for any other key.</summary>
    public static HelperTool? GetHelperTool(string key) => Normalize(key) switch
    {
        "ffprobe_path" => HelperTool.Ffprobe,
        "ffmpeg_path" => HelperTool.Ffmpeg,
        "fpcalc_path" => HelperTool.Fpcalc,
        _ => null
    };

    /// <summary>Starts a chosen helper tool to confirm that it works before it is saved.</summary>
    /// <exception cref="ArgumentException">The value isn't a working copy of the tool.</exception>
    public static async Task CheckHelperToolAsync(
        string key,
        string value,
        IHelperToolRunner runner,
        CancellationToken ct = default)
    {
        if (GetHelperTool(key) is not { } tool || string.IsNullOrWhiteSpace(value))
            return;

        ValidateHelperToolPath(key, value);
        if (!await HelperToolCheck.WorksAsync(runner, tool, value.Trim(), ct).ConfigureAwait(false))
            throw new ArgumentException($"'{key}' is not a working {HelperToolCheck.GetName(tool)}: {value.Trim()}");
    }

    /// <summary>Formats a configuration value without exposing a credential.</summary>
    public static string Display(string key, string value, bool reveal) =>
        string.IsNullOrEmpty(value)
            ? "<not set>"
            : IsSecret(key) && !reveal
                ? "****"
                : value;

    /// <summary>Normalizes case, separators, and legacy aliases.</summary>
    public static string Normalize(string key) =>
        key.Trim().Replace('-', '_').ToLowerInvariant() switch
        {
            "rename_pattern" => "series_pattern",
            "movie_format" => "movie_pattern",
            "episode_format" => "series_pattern",
            "movie_directory" => "movies_root",
            "episode_directory" => "series_root",
            "open_subtitles_api_key" => "opensubtitles_api_key",
            "api_key_omdb" => "omdb_api_key",
            "api_key_tmdb" => "tmdb_api_key",
            "recurse" => "recursive",
            "lowercase" => "lower",
            "action" => "rename_action",
            "apply" => "post_actions",
            "output_root" => "output",
            "output_format" => "format",
            var normalized => normalized
        };

    /// <summary>Reads a typed setting through its stable command key.</summary>
    public static string Get(AppSettings settings, string key) =>
        Normalize(key) switch
        {
            "tmdb_api_key" => settings.ApiKeys.TmdbApiKey,
            "omdb_api_key" => settings.ApiKeys.OmdbApiKey,
            "tvdb_api_key" => settings.ApiKeys.TvdbApiKey,
            "tvdb_pin" => settings.ApiKeys.TvdbPin,
            "opensubtitles_api_key" => settings.ApiKeys.OpenSubtitlesApiKey,
            "acoustid_api_key" => settings.ApiKeys.AcoustIdApiKey,
            "acoustid_user_key" => settings.ApiKeys.AcoustIdUserKey,
            "movie_pattern" => settings.RenamePatterns.MoviePattern,
            "series_pattern" => settings.RenamePatterns.SeriesPattern,
            "anime_pattern" => settings.RenamePatterns.AnimePattern,
            "anime_title_language" => settings.AnimeTitleLanguage
                .ToString()
                .ToLowerInvariant(),
            "music_pattern" => settings.MusicRenamePattern,
            "movies_root" => settings.OutputFolders.MoviesRoot,
            "series_root" => settings.OutputFolders.SeriesRoot,
            "music_root" => settings.OutputFolders.MusicRoot,
            "rename_companions" => Boolean(settings.RenameCompanionFiles),
            "remove_empty_folders" => Boolean(settings.RemoveEmptySourceFolders),
            "ffprobe_path" => settings.HelperTools.FfprobePath,
            "ffmpeg_path" => settings.HelperTools.FfmpegPath,
            "fpcalc_path" => settings.HelperTools.FpcalcPath,
            "cache_duration_minutes" => settings.CacheDurationMinutes.ToString(
                CultureInfo.InvariantCulture),
            "plex_url" => settings.Plex.Url,
            "plex_token" => settings.Plex.Token,
            "plex_sections" => string.Join(',', settings.Plex.LibrarySectionIds),
            "jellyfin_url" => settings.Jellyfin.Url,
            "jellyfin_api_key" => settings.Jellyfin.ApiKey,
            "openai_api_key" => settings.LlmSettings.OpenAiApiKey,
            "azure_openai_api_key" => settings.LlmSettings.AzureOpenAiApiKey,
            "batch" => Boolean(settings.CommandDefaults.Batch),
            "verbose" => Boolean(settings.CommandDefaults.Verbose),
            "no_style" => Boolean(settings.CommandDefaults.NoStyle),
            "quiet" => Boolean(settings.CommandDefaults.Quiet),
            "format" => settings.CommandDefaults.Format,
            "recursive" => Boolean(settings.CommandDefaults.Recursive),
            "mask" => List(settings.CommandDefaults.Mask),
            "ignore" => List(settings.CommandDefaults.Ignore),
            "media" => settings.CommandDefaults.MediaType ?? string.Empty,
            "hits" => settings.CommandDefaults.Hits.ToString(CultureInfo.InvariantCulture),
            "language" => settings.CommandDefaults.Language ?? string.Empty,
            "movie_api" => settings.CommandDefaults.MovieApi ?? string.Empty,
            "episode_api" => settings.CommandDefaults.EpisodeApi ?? string.Empty,
            "anime_api" => settings.CommandDefaults.AnimeApi ?? string.Empty,
            "lower" => Boolean(settings.CommandDefaults.Lowercase),
            "scene" => Boolean(settings.CommandDefaults.Scene),
            "no_guess" => Boolean(settings.CommandDefaults.NoGuess),
            "no_overwrite" => Boolean(settings.CommandDefaults.NoOverwrite),
            "rename_action" => settings.CommandDefaults.RenameAction
                .ToString()
                .ToLowerInvariant(),
            "dry_run" => Boolean(settings.CommandDefaults.DryRun),
            "post_actions" => List(settings.CommandDefaults.PostActions),
            "output" => settings.CommandDefaults.OutputRoot ?? string.Empty,
            "replace_before" => ReplacementRules(
                settings.CommandDefaults.ReplacementsBefore),
            "replace_after" => ReplacementRules(
                settings.CommandDefaults.ReplacementsAfter),
            "media_dir" => settings.CommandDefaults.MediaDirectory ?? string.Empty,
            "require_confirm_noninteractive" => Boolean(
                settings.CommandDefaults.RequireConfirmNonInteractive),
            _ => throw Unsupported(key)
        };

    /// <summary>Validates and writes a stable command value into typed settings.</summary>
    public static void Set(AppSettings settings, string key, string value)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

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
            case "acoustid_user_key":
                settings.ApiKeys.AcoustIdUserKey = value;
                break;
            case "movie_pattern":
                ValidateRenamePattern(key, value);
                settings.RenamePatterns.MoviePattern = value;
                break;
            case "series_pattern":
                ValidateRenamePattern(key, value);
                settings.RenamePatterns.SeriesPattern = value;
                break;
            case "anime_pattern":
                ValidateRenamePattern(key, value);
                settings.RenamePatterns.AnimePattern = value;
                break;
            case "anime_title_language":
                if (!Enum.TryParse<AnimeTitleLanguage>(
                        value,
                        ignoreCase: true,
                        out var animeTitleLanguage) ||
                    !Enum.IsDefined(animeTitleLanguage))
                {
                    throw new ArgumentException(
                        $"'{key}' must be either English or Romaji.");
                }
                settings.AnimeTitleLanguage = animeTitleLanguage;
                break;
            case "music_pattern":
                ValidateRenamePattern(key, value);
                settings.MusicRenamePattern = value;
                break;
            case "movies_root":
                settings.OutputFolders.MoviesRoot = value;
                break;
            case "series_root":
                settings.OutputFolders.SeriesRoot = value;
                break;
            case "music_root":
                settings.OutputFolders.MusicRoot = value;
                break;
            case "rename_companions":
                settings.RenameCompanionFiles = ParseBoolean(key, value);
                break;
            case "remove_empty_folders":
                settings.RemoveEmptySourceFolders = ParseBoolean(key, value);
                break;
            case "ffprobe_path" or "ffmpeg_path" or "fpcalc_path":
                ValidateHelperToolPath(key, value);
                settings.HelperTools.SetPath(GetHelperTool(key)!.Value, value.Trim());
                break;
            case "cache_duration_minutes":
                if (!int.TryParse(
                        value,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var minutes) ||
                    minutes < 1)
                {
                    throw new ArgumentException($"'{key}' must be a positive integer.");
                }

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
                    .Split(
                        ',',
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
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
            case "batch":
                settings.CommandDefaults.Batch = ParseBoolean(key, value);
                break;
            case "verbose":
                settings.CommandDefaults.Verbose = ParseBoolean(key, value);
                break;
            case "no_style":
                settings.CommandDefaults.NoStyle = ParseBoolean(key, value);
                break;
            case "quiet":
                settings.CommandDefaults.Quiet = ParseBoolean(key, value);
                break;
            case "format":
                settings.CommandDefaults.Format = value.Trim().ToLowerInvariant() switch
                {
                    "table" => "table",
                    "json" => "json",
                    "json-compact" or "json_compact" => "json-compact",
                    _ => throw new ArgumentException($"'{key}' must be table, json, or json-compact.")
                };
                break;
            case "recursive":
                settings.CommandDefaults.Recursive = ParseBoolean(key, value);
                break;
            case "mask":
                settings.CommandDefaults.Mask = ParseList(value);
                break;
            case "ignore":
                settings.CommandDefaults.Ignore = ValidatePatterns(
                    key,
                    ParseList(value));
                break;
            case "media":
                settings.CommandDefaults.MediaType = ParseNullableMediaType(key, value);
                break;
            case "hits":
                if (!int.TryParse(
                        value,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var hits) ||
                    hits < 1)
                {
                    throw new ArgumentException($"'{key}' must be a positive integer.");
                }
                settings.CommandDefaults.Hits = hits;
                break;
            case "language":
                settings.CommandDefaults.Language = ParseOptionalText(key, value);
                break;
            case "movie_api":
                settings.CommandDefaults.MovieApi = ParseOptionalText(key, value);
                break;
            case "episode_api":
                settings.CommandDefaults.EpisodeApi = ParseOptionalText(key, value);
                break;
            case "anime_api":
                settings.CommandDefaults.AnimeApi = ParseOptionalText(key, value);
                break;
            case "lower":
                settings.CommandDefaults.Lowercase = ParseBoolean(key, value);
                break;
            case "scene":
                settings.CommandDefaults.Scene = ParseBoolean(key, value);
                break;
            case "no_guess":
                settings.CommandDefaults.NoGuess = ParseBoolean(key, value);
                break;
            case "no_overwrite":
                settings.CommandDefaults.NoOverwrite = ParseBoolean(key, value);
                break;
            case "rename_action":
                if (!Enum.TryParse<RenameAction>(
                        value,
                        ignoreCase: true,
                        out var action) ||
                    action is RenameAction.Symlink or RenameAction.Reflink ||
                    !Enum.IsDefined(action))
                {
                    throw new ArgumentException(
                        $"'{key}' must be one of move, copy, hardlink, clone, or test.");
                }
                settings.CommandDefaults.RenameAction = action;
                break;
            case "dry_run":
                settings.CommandDefaults.DryRun = ParseBoolean(key, value);
                break;
            case "post_actions":
                settings.CommandDefaults.PostActions = ParseList(value);
                break;
            case "output":
                settings.CommandDefaults.OutputRoot = ParseOptionalText(key, value);
                break;
            case "replace_before":
                settings.CommandDefaults.ReplacementsBefore = ValidateReplacements(
                    key,
                    ParseReplacementRules(key, value));
                break;
            case "replace_after":
                settings.CommandDefaults.ReplacementsAfter = ValidateReplacements(
                    key,
                    ParseReplacementRules(key, value));
                break;
            case "media_dir":
                settings.CommandDefaults.MediaDirectory = ParseOptionalText(key, value);
                break;
            case "require_confirm_noninteractive":
                settings.CommandDefaults.RequireConfirmNonInteractive = ParseBoolean(key, value);
                break;
            default:
                throw Unsupported(key);
        }
    }

    /// <summary>Validates and writes a typed JSON file value into settings.</summary>
    public static void SetJson(AppSettings settings, string key, JsonElement value)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(key);
        var normalized = Normalize(key);
        var defaults = settings.CommandDefaults;

        switch (normalized)
        {
            case "ffprobe_path" or "ffmpeg_path" or "fpcalc_path":
                throw new ArgumentException(
                    $"'{normalized}' applies to this computer. Save it with 'config set' instead of a configuration file.");
            case "batch" or "verbose" or "no_style" or "quiet" or "recursive" or
                "lower" or "scene" or "no_guess" or "no_overwrite" or "dry_run" or
                "require_confirm_noninteractive":
                RequireKind(normalized, value, JsonValueKind.True, JsonValueKind.False);
                Set(settings, normalized, Boolean(value.GetBoolean()));
                break;
            case "hits":
                RequireKind(normalized, value, JsonValueKind.Number);
                Set(settings, normalized, value.GetRawText());
                break;
            case "mask" or "ignore" or "post_actions":
                RequireKind(normalized, value, JsonValueKind.Array, JsonValueKind.String);
                if (value.ValueKind is JsonValueKind.Array)
                {
                    var values = ReadStringList(normalized, value);
                    switch (normalized)
                    {
                        case "mask": defaults.Mask = ValidateListItems(normalized, values); break;
                        case "ignore": defaults.Ignore = ValidatePatterns(normalized, values); break;
                        case "post_actions":
                            defaults.PostActions = ValidateListItems(normalized, values);
                            break;
                    }
                }
                else
                {
                    Set(settings, normalized, value.GetString()!);
                }
                break;
            case "replace_before" or "replace_after":
                var rules = ReadReplacementRules(normalized, value);
                if (normalized == "replace_before")
                    defaults.ReplacementsBefore = ValidateReplacements(normalized, rules);
                else
                    defaults.ReplacementsAfter = ValidateReplacements(normalized, rules);
                break;
            case "media" or "language" or "movie_api" or "episode_api" or "anime_api" or "output" or
                "media_dir":
                RequireKind(normalized, value, JsonValueKind.String, JsonValueKind.Null);
                Set(settings, normalized, value.ValueKind is JsonValueKind.Null
                    ? string.Empty
                    : value.GetString()!);
                break;
            case "format" or "rename_action":
                RequireKind(normalized, value, JsonValueKind.String);
                Set(settings, normalized, value.GetString()!);
                break;
            default:
                if (value.ValueKind is not JsonValueKind.String and not JsonValueKind.Number)
                    throw ValueKindError(normalized, "a string or number");
                Set(settings, normalized, value.ValueKind is JsonValueKind.String
                    ? value.GetString()!
                    : value.GetRawText());
                break;
        }
    }

    /// <summary>Creates the stable unsupported-key diagnostic.</summary>
    public static ArgumentException Unsupported(string key)
    {
        var normalized = key.Trim().Replace('-', '_').ToLowerInvariant();
        var directiveMessage = normalized switch
        {
            "config_path" or "config_ignore" or "config_dump" =>
                $"Configuration key '{key}' is invocation-only; use --{normalized.Replace('_', '-')} for this invocation.",
            "yes" or "confirmed" or "plan" or "save_plan" or "candidate" or
                "provider" or "provider_id" or "id_imdb" or "id_tmdb" or
                "id_tvdb" or "id_tvmaze" =>
                $"Configuration key '{key}' carries one-shot approval or identity authority and cannot be a default.",
            "no_cache" or "clear_cache" or "local_only" or "legacy" or
                "detect_only" or "version" =>
                $"Configuration key '{key}' is an invocation-only directive and cannot be a default.",
            "api_key_tvmaze" =>
                "TVmaze is keyless; 'api_key_tvmaze' is not supported.",
            "test" =>
                "Configuration key 'test' is an mNamer invocation-only directive; use 'dry_run' for a MediaMatch preview default.",
            _ => null
        };
        return new ArgumentException(
            directiveMessage ??
            $"Unsupported configuration key '{key}'. Supported keys: {string.Join(", ", Keys)}.");
    }

    private static void ValidateHelperToolPath(string key, string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !HelperToolCheck.IsProgram(value.Trim()))
            throw new ArgumentException($"'{key}' must be the full path of an existing program, or empty.");
    }

    private static bool ParseBoolean(string key, string value)
    {
        if (bool.TryParse(value, out var result))
            return result;
        throw new ArgumentException($"'{key}' must be either true or false.");
    }

    private static string? ParseNullableMediaType(string key, string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        return normalized switch
        {
            "" or "auto" => null,
            "movie" or "episode" or "series" or "tv" or "anime" or "music" => normalized,
            _ => throw new ArgumentException(
                $"'{key}' must be auto, movie, episode, series, tv, anime, or music.")
        };
    }

    private static string? ParseOptionalText(string key, string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
            return null;
        if (trimmed.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException($"'{key}' cannot contain a line break.");
        return value;
    }

    private static List<string> ParseList(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];
        var trimmed = value.TrimStart();
        if (trimmed.StartsWith('['))
        {
            try
            {
                using var document = JsonDocument.Parse(value);
                return ReadStringList("list", document.RootElement);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException("List value must contain valid JSON string items.", ex);
            }
        }
        return value
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    private static List<ReplacementRule> ParseReplacementRules(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];
        var trimmed = value.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var document = JsonDocument.Parse(value);
                return ReadReplacementRules(Normalize(key), document.RootElement);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException("Replacement value must contain valid JSON.", ex);
            }
        }
        return ParseList(value).Select(ReplacementRule.Parse).ToList();
    }

    private static List<ReplacementRule> ReadReplacementRules(
        string key,
        JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Object)
        {
            var rules = new List<ReplacementRule>();
            foreach (var property in value.EnumerateObject())
            {
                if (property.Value.ValueKind is not JsonValueKind.String)
                    throw ValueKindError(key, "string object values");
                rules.Add(new ReplacementRule(property.Name, property.Value.GetString()!));
            }
            return rules;
        }

        if (value.ValueKind is JsonValueKind.Array)
        {
            var rules = new List<ReplacementRule>();
            foreach (var item in value.EnumerateArray())
            {
                try
                {
                    rules.Add(JsonSerializer.Deserialize<ReplacementRule>(
                        item.GetRawText())!);
                }
                catch (JsonException ex)
                {
                    throw new ArgumentException(
                        $"Configuration key '{key}' replacement items must be SEARCH=REPLACE strings or structured objects.",
                        ex);
                }
            }
            return rules;
        }

        if (value.ValueKind is JsonValueKind.String)
            return [ReplacementRule.Parse(value.GetString()!)];

        throw ValueKindError(key, "an object, array, or string");
    }

    private static List<string> ValidatePatterns(string key, List<string> patterns)
    {
        foreach (var pattern in patterns)
        {
            if (string.IsNullOrWhiteSpace(pattern))
                throw new ArgumentException($"'{key}' cannot contain an empty pattern.");
            try
            {
                _ = new Regex(
                    pattern,
                    RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException(
                    $"'{key}' contains invalid regular expression '{pattern}': {ex.Message}",
                    ex);
            }
        }
        return patterns;
    }

    private static List<ReplacementRule> ValidateReplacements(
        string key,
        List<ReplacementRule> rules)
    {
        var errors = RenamePathTransformer.ValidateReplacementRulePairs(rules);
        if (errors.Count > 0)
            throw new ArgumentException($"'{key}': {errors[0]}");
        return rules;
    }

    private static void ValidateRenamePattern(string key, string value)
    {
        if (!CommandRenamePatternValidator.TryValidate(value, out var error))
            throw new ArgumentException($"'{key}': {error}");
    }

    private static List<string> ValidateListItems(string key, List<string> values)
    {
        if (values.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException($"'{key}' cannot contain an empty item.");
        return values;
    }

    private static List<string> ReadStringList(string key, JsonElement value)
    {
        var values = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind is not JsonValueKind.String)
                throw ValueKindError(key, "string array items");
            values.Add(item.GetString()!);
        }
        return values;
    }

    private static void RequireKind(
        string key,
        JsonElement value,
        params JsonValueKind[] accepted)
    {
        if (!accepted.Contains(value.ValueKind))
            throw ValueKindError(key, string.Join(" or ", accepted.Select(kind => kind.ToString())));
    }

    private static ArgumentException ValueKindError(string key, string expected) =>
        new($"Configuration key '{key}' must contain {expected}.");

    private static string Boolean(bool value) =>
        value ? "true" : "false";

    private static string List(IReadOnlyList<string> values) =>
        JsonSerializer.Serialize(values);

    private static string ReplacementRules(IReadOnlyList<ReplacementRule> rules) =>
        JsonSerializer.Serialize(rules);
}

/// <summary>Identifies the effective source for one command invocation.</summary>
public enum CommandConfigurationSource
{
    Defaults,
    Persisted,
    File
}

/// <summary>Immutable source metadata and settings resolved for one command invocation.</summary>
public sealed record CommandConfigurationSnapshot(
    AppSettings Settings,
    CommandConfigurationSource Source,
    string? FilePath = null,
    string? RequestedPath = null,
    bool RequestedIgnore = false)
{
    /// <summary>Returns whether host services require an invocation-local settings scope.</summary>
    public bool RequiresInvocationScope => Source is not CommandConfigurationSource.Persisted;

    /// <summary>Gets the warning required when updating persisted values behind a discovered file.</summary>
    public string? DiscoveredFileMutationWarning =>
        Source is CommandConfigurationSource.File &&
        RequestedPath is null
            ? "Saved to shared settings, but a discovered .mediamatch.json still overrides " +
              "the value for command invocations."
            : null;

    /// <summary>Gets a value-safe diagnostic description of precedence and source.</summary>
    public string Diagnostic =>
        Source switch
        {
            CommandConfigurationSource.Defaults =>
                "configuration=defaults; precedence=defaults -> command-line; persisted and file configuration bypassed",
            CommandConfigurationSource.Persisted =>
                "configuration=persisted; precedence=defaults -> persisted -> command-line; no configuration file discovered",
            CommandConfigurationSource.File =>
                $"configuration=file; path={FilePath}; precedence=defaults -> file -> command-line",
            _ => "configuration=unknown"
        };
}

/// <summary>The command configuration options extracted before CLI service construction.</summary>
public sealed record CommandConfigurationArguments(
    string? ConfigurationPath,
    bool IgnoreConfiguration);

/// <summary>Resolves file-local command configuration without mutating process or persisted state.</summary>
public static class CommandConfigurationResolver
{
    /// <summary>The MediaMatch command configuration filename.</summary>
    public const string FileName = ".mediamatch.json";

    /// <summary>Parses configuration options with the shared command grammar.</summary>
    public static CommandConfigurationArguments ReadArguments(
        IReadOnlyList<string> arguments,
        string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var parsed = MediaMatchCommandLine.ParseConfiguration(
            arguments,
            workingDirectory);
        if (parsed.Errors.Count > 0)
        {
            throw new SettingsPersistenceException(
                string.Join(Environment.NewLine, parsed.Errors));
        }

        return parsed.Configuration;
    }

    /// <summary>Validates shared command configuration option combinations.</summary>
    public static string? Validate(
        string? configurationPath,
        bool ignoreConfiguration,
        string? commandName)
    {
        if (ignoreConfiguration && configurationPath is not null)
            return "--config-ignore cannot be combined with --config-path.";
        if (configurationPath is not null && string.IsNullOrWhiteSpace(configurationPath))
            return "--config-path cannot be empty.";
        var requiresSharedSettings = commandName is
            "config set" or "config recovery show" or "context set" or "context unset" or "context clear";
        if (ignoreConfiguration && requiresSharedSettings)
        {
            return "--config-ignore cannot be combined with this configuration command.";
        }
        if (configurationPath is not null && requiresSharedSettings)
        {
            return "--config-path cannot be combined with this configuration command.";
        }

        return null;
    }

    /// <summary>Resolves one invocation's effective settings and source.</summary>
    public static async Task<CommandConfigurationSnapshot> ResolveAsync(
        string? configurationPath,
        bool ignoreConfiguration,
        string workingDirectory,
        Func<CancellationToken, Task<AppSettings>> loadPersisted,
        CancellationToken cancellationToken = default,
        string? homeDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentNullException.ThrowIfNull(loadPersisted);
        var validationError = Validate(
            configurationPath,
            ignoreConfiguration,
            commandName: null);
        if (validationError is not null)
            throw new SettingsPersistenceException(validationError);

        var invocationDirectory = GetFullPath(workingDirectory);
        if (ignoreConfiguration)
            return new(
                new AppSettings(),
                CommandConfigurationSource.Defaults,
                RequestedIgnore: true);

        string? selectedPath;
        if (configurationPath is not null)
        {
            selectedPath = ResolvePath(invocationDirectory, configurationPath);
            if (!File.Exists(selectedPath))
            {
                throw new SettingsPersistenceException(
                    $"Explicit configuration file not found: {selectedPath}");
            }
        }
        else
        {
            selectedPath = Discover(invocationDirectory, homeDirectory);
        }

        if (selectedPath is null)
        {
            var persisted = await loadPersisted(cancellationToken).ConfigureAwait(false);
            NormalizePathSettings(persisted, invocationDirectory);
            return new(persisted, CommandConfigurationSource.Persisted);
        }

        var settings = await LoadFileAsync(
                selectedPath,
                invocationDirectory,
                cancellationToken)
            .ConfigureAwait(false);
        return new(
            settings,
            CommandConfigurationSource.File,
            selectedPath,
            configurationPath);
    }

    private static async Task<AppSettings> LoadFileAsync(
        string path,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            using var document = await JsonDocument
                .ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new SettingsPersistenceException(
                    $"Configuration file '{path}' must contain a JSON object.");
            }

            var settings = new AppSettings();
            var normalizedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var normalized = CommandConfigurationKeys.Normalize(property.Name);
                if (!CommandConfigurationKeys.All.Contains(
                        normalized,
                        StringComparer.OrdinalIgnoreCase))
                {
                    throw new SettingsPersistenceException(
                        CommandConfigurationKeysUnsupportedMessage(property.Name));
                }

                if (!normalizedKeys.Add(normalized))
                {
                    throw new SettingsPersistenceException(
                        $"Configuration file '{path}' defines '{normalized}' more than once.");
                }

                try
                {
                    CommandConfigurationKeys.SetJson(settings, normalized, property.Value);
                }
                catch (ArgumentException ex)
                {
                    throw new SettingsPersistenceException(
                        $"Configuration file '{path}' has invalid key '{property.Name}': {ex.Message}",
                        ex);
                }
            }

            NormalizePathSettings(settings, workingDirectory);
            return settings;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SettingsPersistenceException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            var location = ex.LineNumber is null
                ? string.Empty
                : $" at line {ex.LineNumber.Value + 1}";
            throw new SettingsPersistenceException(
                $"Configuration file '{path}' contains malformed JSON{location}.",
                ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SettingsPersistenceException(
                $"Configuration file '{path}' could not be read.",
                ex);
        }
    }

    private static string? Discover(string workingDirectory, string? homeDirectory)
    {
        var visitedHome = false;
        var current = new DirectoryInfo(workingDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, FileName);
            if (File.Exists(candidate))
                return GetFullPath(candidate);
            if (!string.IsNullOrWhiteSpace(homeDirectory) &&
                PathsEqual(current.FullName, homeDirectory))
            {
                visitedHome = true;
            }
            current = current.Parent;
        }

        if (visitedHome)
            return null;
        var home = homeDirectory;
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            return null;
        var homeCandidate = Path.Combine(GetFullPath(home), FileName);
        return File.Exists(homeCandidate) ? GetFullPath(homeCandidate) : null;
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(
            GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
            GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);

    private static string ResolvePath(string workingDirectory, string path) =>
        GetFullPath(
            Path.IsPathRooted(path)
                ? path
                : Path.Combine(workingDirectory, path));

    private static string GetFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is
            ArgumentException or
            NotSupportedException or
            PathTooLongException)
        {
            throw new SettingsPersistenceException(
                "Configuration contains an invalid file-system path.",
                ex);
        }
    }

    private static string ResolveOptionalPath(string workingDirectory, string path) =>
        string.IsNullOrWhiteSpace(path)
            ? path
            : ResolvePath(workingDirectory, path);

    private static void NormalizePathSettings(
        AppSettings settings,
        string workingDirectory)
    {
        settings.OutputFolders.MoviesRoot = ResolveOptionalPath(
            workingDirectory,
            settings.OutputFolders.MoviesRoot);
        settings.OutputFolders.SeriesRoot = ResolveOptionalPath(
            workingDirectory,
            settings.OutputFolders.SeriesRoot);
        settings.OutputFolders.MusicRoot = ResolveOptionalPath(
            workingDirectory,
            settings.OutputFolders.MusicRoot);
        if (settings.CommandDefaults.OutputRoot is not null)
        {
            settings.CommandDefaults.OutputRoot = ResolvePath(
                workingDirectory,
                settings.CommandDefaults.OutputRoot);
        }
    }

    private static string CommandConfigurationKeysUnsupportedMessage(string key) =>
        CommandConfigurationKeys.Unsupported(key).Message;
}
