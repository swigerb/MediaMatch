using System.Net.Http.Headers;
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
    private readonly ILogger<JellyfinRefreshAction> _logger;

    /// <inheritdoc />
    public string Name => "jellyfin-refresh";

    /// <inheritdoc />
    public bool IsAvailable => !string.IsNullOrWhiteSpace(_settings.Url) && !string.IsNullOrWhiteSpace(_settings.ApiKey);

    /// <summary>
    /// Initializes a new instance of the <see cref="JellyfinRefreshAction"/> class.
    /// </summary>
    /// <param name="http">The HTTP client for sending refresh requests.</param>
    /// <param name="settings">Jellyfin connection settings.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    public JellyfinRefreshAction(HttpClient http, JellyfinSettings settings, ILogger<JellyfinRefreshAction>? logger = null)
    {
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
        if (!IsAvailable)
        {
            _logger.LogWarning("Jellyfin refresh skipped — URL or API key not configured");
            return;
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            MediaServerRequest.BuildUri("Jellyfin", _settings.Url, "/Library/Refresh"));

        // Jellyfin 12 turns off X-Emby-Authorization and the other older sign-in headers by default.
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "MediaBrowser",
            $"Token=\"{Uri.EscapeDataString(_settings.ApiKey.Trim())}\"");

        var status = await MediaServerRequest.SendAsync(_http, request, "Jellyfin", ct).ConfigureAwait(false);
        _logger.LogInformation("Jellyfin library refresh accepted: {Status}", status);
    }
}
