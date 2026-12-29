using MediaMatch.Core.Services;

namespace MediaMatch.Application.Pipeline;

/// <summary>Says why a song without complete tags couldn't be named and what the user can do about it.</summary>
public static class MusicMatchExplanation
{
    public const string ToolMissing =
        "This song's tags are incomplete. To identify songs by sound, install fpcalc (Chromaprint) or choose it in Settings.";
    public const string UserKeyMissing =
        "This song's tags are incomplete. To identify songs by sound, add your free AcoustID key in Settings.";
    public const string ApplicationKeyMissing =
        "This song's tags are incomplete, and this version of Media Match can't identify songs by sound.";
    public const string KeyRejected = "AcoustID refused the request. Check your AcoustID key in Settings.";
    public const string Unreadable = "The sound of this file couldn't be read.";
    public const string NotRecognized = "No known song sounds like this file.";
    public const string Unavailable = "The song couldn't be identified because an online music service didn't answer. Try again later.";

    /// <summary>Gets the explanation for an attempt that found no song.</summary>
    public static string? For(MusicIdentificationStatus status) => status switch
    {
        MusicIdentificationStatus.ToolMissing => ToolMissing,
        MusicIdentificationStatus.UserKeyMissing => UserKeyMissing,
        MusicIdentificationStatus.ApplicationKeyMissing => ApplicationKeyMissing,
        MusicIdentificationStatus.KeyRejected => KeyRejected,
        MusicIdentificationStatus.Unreadable => Unreadable,
        MusicIdentificationStatus.NotRecognized => NotRecognized,
        MusicIdentificationStatus.Unavailable => Unavailable,
        _ => null
    };
}
