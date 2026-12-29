using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Actions;

/// <summary>
/// Post-process action that triggers a Jellyfin library refresh via HTTP, once per rename run.
/// </summary>
public sealed class JellyfinRefreshAction : IBatchPostProcessAction
{
    private readonly HttpClient _http;
    private readonly JellyfinSettings _settings;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<JellyfinRefreshAction> _logger;

    /// <inheritdoc />
    public string Name => "jellyfin-refresh";

    /// <inheritdoc />
    public bool IsAvailable => IsConfigured(Settings);

    private JellyfinSettings Settings => _liveConfiguration?.Current.Jellyfin ?? _settings;

    /// <summary>
    /// Initializes a new instance of the <see cref="JellyfinRefreshAction"/> class.
    /// </summary>
    /// <param name="http">The HTTP client for sending refresh requests.</param>
    /// <param name="settings">Jellyfin connection settings.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    /// <param name="liveConfiguration">Supplies the current settings instead of <paramref name="settings"/>.</param>
    public JellyfinRefreshAction(
        HttpClient http,
        JellyfinSettings settings,
        ILogger<JellyfinRefreshAction>? logger = null,
        ILiveProviderConfiguration? liveConfiguration = null)
    {
        _liveConfiguration = liveConfiguration;
        _http = http;
        _settings = settings;
        _logger = logger ?? NullLogger<JellyfinRefreshAction>.Instance;
    }

    /// <inheritdoc />
    public Task ExecuteAsync(FileOrganizationResult result, CancellationToken ct = default) =>
        ExecuteBatchAsync([result], ct);

    /// <inheritdoc />
    public async Task ExecuteBatchAsync(
        IReadOnlyList<FileOrganizationResult> results,
        CancellationToken ct = default)
    {
        var settings = Settings;
        if (!IsConfigured(settings))
        {
            _logger.LogWarning("Jellyfin refresh skipped — URL or API key not configured");
            return;
        }

        using var request = MediaServerRequest.CreateJellyfin(
            HttpMethod.Post, settings.Url, "/Library/Refresh", settings.ApiKey);
        var status = await MediaServerRequest.SendAsync(_http, request, "Jellyfin", ct).ConfigureAwait(false);
        _logger.LogInformation("Jellyfin library refresh accepted: {Status}", status);
    }

    private static bool IsConfigured(JellyfinSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.Url) && !string.IsNullOrWhiteSpace(settings.ApiKey);
}
