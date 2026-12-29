namespace MediaMatch.Core.Services;

/// <summary>
/// A post-process action did not complete. The message is shown to the user, so it must not contain secrets.
/// </summary>
public sealed class PostProcessActionException(
    string message,
    Exception? innerException = null,
    MediaServerFailure? mediaServerFailure = null)
    : Exception(message, innerException)
{
    /// <summary>Gets what went wrong at the media server, when the action talks to one.</summary>
    public MediaServerFailure? MediaServerFailure { get; } = mediaServerFailure;
}
