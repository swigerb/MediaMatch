namespace MediaMatch.Core.Services;

/// <summary>Checks that a media server can be reached and lets MediaMatch refresh its library.</summary>
public interface IMediaServerConnectionTester
{
    /// <summary>Signs in to the server without changing anything on it.</summary>
    /// <param name="server">The kind of server that is expected at the address.</param>
    /// <param name="address">The server address, such as <c>http://192.168.1.20:32400</c>.</param>
    /// <param name="credential">The Plex token or Jellyfin API key.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns><see langword="null"/> when the connection works, otherwise what went wrong.</returns>
    Task<MediaServerFailure?> TestAsync(
        MediaServerKind server,
        string address,
        string credential,
        CancellationToken ct = default);
}
