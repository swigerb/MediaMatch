using System.Text.Json;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Actions;

/// <summary>Tests a media server connection with a read that needs the same rights as a library refresh.</summary>
public sealed class MediaServerConnectionTester : IMediaServerConnectionTester
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly IHttpClientFactory _httpClients;
    private readonly ILogger<MediaServerConnectionTester> _logger;

    /// <summary>Initializes a new instance of the <see cref="MediaServerConnectionTester"/> class.</summary>
    /// <param name="httpClients">Creates the client for each server.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    public MediaServerConnectionTester(
        IHttpClientFactory httpClients,
        ILogger<MediaServerConnectionTester>? logger = null)
    {
        _httpClients = httpClients;
        _logger = logger ?? NullLogger<MediaServerConnectionTester>.Instance;
    }

    /// <inheritdoc />
    public async Task<MediaServerFailure?> TestAsync(
        MediaServerKind server,
        string address,
        string credential,
        CancellationToken ct = default)
    {
        var name = server.ToString();
        try
        {
            using var request = Create(server, address, credential);
            await MediaServerRequest.SendAsync(
                _httpClients.CreateClient(name),
                request,
                name,
                ct,
                answer => IsExpected(server, answer),
                Timeout).ConfigureAwait(false);
            return null;
        }
        catch (PostProcessActionException ex) when (ex.MediaServerFailure is { } failure)
        {
            _logger.LogInformation("{Server} connection test failed: {Problem}", name, failure.Problem);
            return failure;
        }
    }

    private static HttpRequestMessage Create(MediaServerKind server, string address, string credential)
    {
        if (server == MediaServerKind.Jellyfin)
        {
            // Like the refresh, this list is for administrators only.
            return MediaServerRequest.CreateJellyfin(
                HttpMethod.Get, address, "/Library/VirtualFolders", credential);
        }

        var request = MediaServerRequest.CreatePlex(HttpMethod.Get, address, "/library/sections", credential);
        request.Headers.Accept.ParseAdd("application/json");
        return request;
    }

    private static bool IsExpected(MediaServerKind server, JsonElement answer) =>
        server == MediaServerKind.Jellyfin
            ? answer.ValueKind == JsonValueKind.Array
            : answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("MediaContainer", out _);
}
