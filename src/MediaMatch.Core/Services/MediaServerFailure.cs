namespace MediaMatch.Core.Services;

/// <summary>A media server whose library MediaMatch can refresh.</summary>
public enum MediaServerKind
{
    /// <summary>Plex Media Server.</summary>
    Plex,

    /// <summary>Jellyfin.</summary>
    Jellyfin
}

/// <summary>Why a request to a media server did not succeed.</summary>
public enum MediaServerProblem
{
    /// <summary>The configured address is not an HTTP address.</summary>
    InvalidAddress,

    /// <summary>The token or API key can't be sent, because it has characters that no server accepts.</summary>
    InvalidCredential,

    /// <summary>The server refused the token or API key.</summary>
    SignInRefused,

    /// <summary>The server has no such library or address.</summary>
    NotFound,

    /// <summary>The address leads to another one, where the sign-in is not sent.</summary>
    Redirected,

    /// <summary>The server did not answer in time.</summary>
    TimedOut,

    /// <summary>No connection could be made.</summary>
    Unreachable,

    /// <summary>The secure connection failed, usually because the certificate is not trusted.</summary>
    InsecureConnection,

    /// <summary>Something else than the expected media server answered.</summary>
    UnexpectedAnswer,

    /// <summary>The server answered with another HTTP error.</summary>
    ServerError
}

/// <summary>Describes a failed media server request, so that each host can word it in its own language.</summary>
/// <param name="Problem">What went wrong.</param>
/// <param name="StatusCode">The HTTP status, when the server answered.</param>
/// <param name="Address">The address that the server redirects to.</param>
public sealed record MediaServerFailure(
    MediaServerProblem Problem,
    int? StatusCode = null,
    string? Address = null);
