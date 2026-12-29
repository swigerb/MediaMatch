using MediaMatch.Application.Services;
using MediaMatch.Core.Services;

namespace MediaMatch.App.Services;

/// <summary>Describes media server results in the app's language.</summary>
internal static class MediaServerText
{
    /// <summary>Returns a complete sentence that says what went wrong and what to do about it.</summary>
    public static string Describe(MediaServerKind server, MediaServerFailure? failure) => failure?.Problem switch
    {
        MediaServerProblem.InvalidAddress => UiText.Format("MediaServerInvalidAddress", server),
        MediaServerProblem.InvalidCredential => UiText.Format("MediaServerInvalidCredential", server),
        MediaServerProblem.SignInRefused => UiText.Format("MediaServerSignInRefused", server),
        MediaServerProblem.NotFound => UiText.Format("MediaServerNotFound", server),
        MediaServerProblem.Redirected => UiText.Format("MediaServerRedirected", server, failure.Address),
        MediaServerProblem.TimedOut => UiText.Format("MediaServerTimedOut", server),
        MediaServerProblem.InsecureConnection => UiText.Format("MediaServerInsecureConnection", server),
        MediaServerProblem.UnexpectedAnswer => UiText.Format("MediaServerUnexpectedAnswer", server),
        MediaServerProblem.ServerError => UiText.Format("MediaServerError", server, failure.StatusCode),
        _ => UiText.Format("MediaServerUnreachable", server)
    };

    /// <summary>Summarizes a library refresh after a rename that itself succeeded.</summary>
    public static string DescribeRefresh(IReadOnlyList<PostProcessActionOutcome> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        var failures = outcomes.Where(outcome => !outcome.Success)
            .Select(outcome => Describe(Server(outcome), outcome.MediaServerFailure))
            .ToList();
        return failures.Count > 0
            ? UiText.Format("HomeLibraryRefreshFailed", string.Join(" ", failures))
            : UiText.Format("HomeLibraryRefreshStarted", string.Join(", ", outcomes.Select(Server)));
    }

    private static MediaServerKind Server(PostProcessActionOutcome outcome) =>
        outcome.ActionName == MediaServerRefresher.JellyfinAction
            ? MediaServerKind.Jellyfin
            : MediaServerKind.Plex;
}
