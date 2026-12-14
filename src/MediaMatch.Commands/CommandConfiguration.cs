using System.Globalization;
using System.Text.Json;
using MediaMatch.Core.Configuration;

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
        "plex_token" or
        "jellyfin_api_key" or
        "openai_api_key" or
        "azure_openai_api_key";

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
            "open_subtitles_api_key" => "opensubtitles_api_key",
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
            "movie_pattern" => settings.RenamePatterns.MoviePattern,
            "series_pattern" => settings.RenamePatterns.SeriesPattern,
            "anime_pattern" => settings.RenamePatterns.AnimePattern,
            "music_pattern" => settings.MusicRenamePattern,
            "movies_root" => settings.OutputFolders.MoviesRoot,
            "series_root" => settings.OutputFolders.SeriesRoot,
            "cache_duration_minutes" => settings.CacheDurationMinutes.ToString(
                CultureInfo.InvariantCulture),
            "plex_url" => settings.Plex.Url,
            "plex_token" => settings.Plex.Token,
            "plex_sections" => string.Join(',', settings.Plex.LibrarySectionIds),
            "jellyfin_url" => settings.Jellyfin.Url,
            "jellyfin_api_key" => settings.Jellyfin.ApiKey,
            "openai_api_key" => settings.LlmSettings.OpenAiApiKey,
            "azure_openai_api_key" => settings.LlmSettings.AzureOpenAiApiKey,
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
            default:
                throw Unsupported(key);
        }
    }

    private static ArgumentException Unsupported(string key) =>
        new(
            $"Unsupported configuration key '{key}'. Supported keys: " +
            $"{string.Join(", ", Keys)}.");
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
        if (ignoreConfiguration &&
            commandName is "config set" or "config check" or "config recovery show")
        {
            return "--config-ignore cannot be combined with this configuration command.";
        }
        if (configurationPath is not null &&
            commandName is "config set" or "config recovery show")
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

                var value = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString()!,
                    JsonValueKind.Number => property.Value.GetRawText(),
                    _ => throw new SettingsPersistenceException(
                        $"Configuration key '{property.Name}' in '{path}' must be a string or number.")
                };
                try
                {
                    CommandConfigurationKeys.Set(settings, normalized, value);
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
    }

    private static string CommandConfigurationKeysUnsupportedMessage(string key) =>
        $"Unsupported configuration key '{key}'. Supported keys: " +
        $"{string.Join(", ", CommandConfigurationKeys.All)}.";
}
