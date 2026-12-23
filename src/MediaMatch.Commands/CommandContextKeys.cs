using MediaMatch.Core.Configuration;

namespace MediaMatch.Commands;

/// <summary>A user-facing <c>context</c> key backed by an existing configuration key.</summary>
/// <param name="Name">The context key, for example <c>provider.movie</c>.</param>
/// <param name="ConfigurationKey">The backing <see cref="CommandConfigurationKeys"/> key.</param>
/// <param name="Description">A short description for <c>context key list</c>.</param>
public sealed record CommandContextKey(
    string Name,
    string ConfigurationKey,
    string Description)
{
    /// <summary>Gets the environment variable that overrides this key for one invocation.</summary>
    public string EnvironmentVariable =>
        "MEDIAMATCH_" + Name.Replace('.', '_').ToUpperInvariant();
}

/// <summary>The supported <c>context</c> keys. None of them hold credentials.</summary>
public static class CommandContextKeys
{
    public static IReadOnlyList<CommandContextKey> All { get; } =
    [
        new("provider.movie", "movie_api", "Default movie metadata provider."),
        new("provider.episode", "episode_api", "Default TV episode metadata provider."),
        new("format.movie", "movie_pattern", "Movie rename template."),
        new("format.episode", "series_pattern", "TV episode rename template."),
        new("root.movie", "movies_root", "Destination root for movies."),
        new("root.episode", "series_root", "Destination root for TV episodes."),
        new("media_dir", "media_dir", "Default path for scan, match, and rename when no path is given."),
        new("action", "rename_action", "Default rename action: move, copy, hardlink, clone, or test."),
        new("language", "language", "Default metadata language (for example en or de).")
    ];

    public static IReadOnlyList<string> Names { get; } = All.Select(key => key.Name).ToArray();

    /// <summary>Finds a context key by name (case-insensitive, '_' and '-' accepted for '.').</summary>
    public static CommandContextKey? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var normalized = name.Trim().ToLowerInvariant();
        return All.FirstOrDefault(key =>
            key.Name.Equals(normalized, StringComparison.Ordinal) ||
            key.Name.Replace('.', '_').Equals(normalized.Replace('-', '_'), StringComparison.Ordinal));
    }

    /// <summary>Returns the error shown for an unknown key.</summary>
    public static string UnknownKeyMessage(string? name) =>
        $"Unknown context key '{name}'. Valid keys: {string.Join(", ", Names)}.";

    /// <summary>
    /// Supplies <c>media_dir</c> to scan, match, and preview/apply rename requests that name no path.
    /// Reviewed-plan applies are never changed.
    /// </summary>
    public static CommandRequest ApplyMediaDirectory(
        CommandRequest request,
        string? mediaDirectory,
        out bool applied)
    {
        ArgumentNullException.ThrowIfNull(request);
        applied = false;
        if (string.IsNullOrWhiteSpace(mediaDirectory))
            return request;
        string[] paths = [mediaDirectory];
        CommandRequest updated = request switch
        {
            ScanRequest { Paths.Count: 0 } scan => scan with { Paths = paths },
            MatchRequest { Paths.Count: 0 } match => match with { Paths = paths },
            RenameRequest { Paths.Count: 0, PlanPath: null } rename => rename with { Paths = paths },
            _ => request
        };
        applied = !ReferenceEquals(updated, request);
        return updated;
    }

    /// <summary>
    /// Applies <c>MEDIAMATCH_&lt;KEY&gt;</c> environment overrides to in-memory settings for one invocation.
    /// Overrides are validated like saved values and are never persisted.
    /// </summary>
    /// <returns>The keys that were overridden.</returns>
    /// <exception cref="ArgumentException">An environment value is invalid.</exception>
    public static IReadOnlyList<CommandContextKey> ApplyEnvironment(
        AppSettings settings,
        Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(environment);
        var applied = new List<CommandContextKey>();
        foreach (var key in All)
        {
            var value = environment(key.EnvironmentVariable);
            if (string.IsNullOrWhiteSpace(value))
                continue;
            try
            {
                CommandConfigurationKeys.Set(settings, key.ConfigurationKey, value.Trim());
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException($"{key.EnvironmentVariable}: {ex.Message}", ex);
            }
            applied.Add(key);
        }

        return applied;
    }
}
