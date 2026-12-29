using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Application.Services;

/// <summary>Refreshes the saved media servers after a rename, when the user turned that on.</summary>
public interface IMediaServerRefresher
{
    /// <summary>Sends one refresh to each saved server or library.</summary>
    /// <param name="renamed">The files that the run renamed.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>One outcome for each saved server; empty when nothing was refreshed.</returns>
    Task<IReadOnlyList<PostProcessActionOutcome>> RefreshAsync(
        IReadOnlyList<FileOrganizationResult> renamed,
        CancellationToken ct = default);
}

/// <inheritdoc />
public sealed class MediaServerRefresher : IMediaServerRefresher
{
    /// <summary>The name of the action that refreshes Plex.</summary>
    public const string PlexAction = "plex-refresh";

    /// <summary>The name of the action that refreshes Jellyfin.</summary>
    public const string JellyfinAction = "jellyfin-refresh";

    private readonly ISettingsRepository _settings;
    private readonly IInvocationSettingsContext _settingsContext;
    private readonly IReadOnlyList<IPostProcessAction> _servers;
    private readonly ILogger<PostProcessPipeline>? _logger;

    /// <summary>Initializes a new instance of the <see cref="MediaServerRefresher"/> class.</summary>
    /// <param name="settings">Reads the saved choice and connections.</param>
    /// <param name="settingsContext">Makes the refresh use the settings as they are saved now.</param>
    /// <param name="actions">The registered post-process actions.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    public MediaServerRefresher(
        ISettingsRepository settings,
        IInvocationSettingsContext settingsContext,
        IEnumerable<IPostProcessAction> actions,
        ILogger<PostProcessPipeline>? logger = null)
    {
        _settings = settings;
        _settingsContext = settingsContext;
        _servers = actions.Where(action => action.Name is PlexAction or JellyfinAction).ToList();
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PostProcessActionOutcome>> RefreshAsync(
        IReadOnlyList<FileOrganizationResult> renamed,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(renamed);
        if (!renamed.Any(result => result.Success))
            return [];

        var settings = await _settings.LoadAsync(ct).ConfigureAwait(false);
        if (!settings.RefreshMediaServersAfterRename)
            return [];

        using var scope = _settingsContext.BeginSettings(settings);

        // No mutation boundary: a slow server must not hold up the next rename.
        var pipeline = new PostProcessPipeline(_servers.Where(server => server.IsAvailable), _logger);
        var outcomes = await pipeline.ExecuteBatchAsync(renamed, ct: ct).ConfigureAwait(false);

        // Every successful file carries the same outcomes, because each server is refreshed once.
        return outcomes.FirstOrDefault(result => result.Count > 0) ?? [];
    }
}
