using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Actions;

/// <summary>
/// Post-process action that triggers a Plex library section refresh via HTTP, once per rename run.
/// </summary>
public sealed class PlexRefreshAction : IBatchPostProcessAction
{
    /// <summary>Plex's own name for every library, used when no library is configured.</summary>
    private const string AllSections = "all";

    private readonly HttpClient _http;
    private readonly PlexSettings _settings;
    private readonly ILogger<PlexRefreshAction> _logger;

    /// <inheritdoc />
    public string Name => "plex-refresh";

    /// <inheritdoc />
    public bool IsAvailable => !string.IsNullOrWhiteSpace(_settings.Url) && !string.IsNullOrWhiteSpace(_settings.Token);

    /// <summary>
    /// Initializes a new instance of the <see cref="PlexRefreshAction"/> class.
    /// </summary>
    /// <param name="http">The HTTP client for sending refresh requests.</param>
    /// <param name="settings">Plex connection settings.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    public PlexRefreshAction(HttpClient http, PlexSettings settings, ILogger<PlexRefreshAction>? logger = null)
    {
        _http = http;
        _settings = settings;
        _logger = logger ?? NullLogger<PlexRefreshAction>.Instance;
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
            _logger.LogWarning("Plex refresh skipped — URL or token not configured");
            return;
        }

        var sections = _settings.LibrarySectionIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (sections.Count == 0)
            sections.Add(AllSections);

        var failures = new List<(string Section, PostProcessActionException Error)>();
        foreach (var section in sections)
        {
            try
            {
                await RefreshSectionAsync(section, ct).ConfigureAwait(false);
            }
            catch (PostProcessActionException ex)
            {
                _logger.LogWarning(ex, "Plex refresh failed for section {Section}", section);
                failures.Add((section, ex));

                // No answer at all: the other sections are on the same server.
                if (ex.InnerException is not null)
                    break;
            }
        }

        if (failures.Count == 0)
            return;

        if (sections.Count == 1 || failures[^1].Error.InnerException is not null)
            throw failures[^1].Error;

        throw new PostProcessActionException(string.Join(
            " ",
            failures.Select(failure => $"Library {failure.Section}: {failure.Error.Message}")));
    }

    private async Task RefreshSectionAsync(string section, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            MediaServerRequest.BuildUri(
                "Plex",
                _settings.Url,
                $"/library/sections/{Uri.EscapeDataString(section)}/refresh"));
        try
        {
            request.Headers.Add("X-Plex-Token", _settings.Token.Trim());
        }
        catch (FormatException)
        {
            throw new PostProcessActionException("The Plex token is not valid.");
        }

        var status = await MediaServerRequest.SendAsync(_http, request, "Plex", ct).ConfigureAwait(false);
        _logger.LogInformation("Plex refresh section {Section} accepted: {Status}", section, status);
    }
}
