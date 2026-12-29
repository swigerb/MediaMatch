using MediaMatch.Core.Models;

namespace MediaMatch.Core.Services;

/// <summary>How an attempt to identify a song by its sound ended.</summary>
public enum MusicIdentificationStatus
{
    /// <summary>At least one known song sounds like the file.</summary>
    Identified,

    /// <summary>No known song sounds like the file.</summary>
    NotRecognized,

    /// <summary>The fingerprint tool isn't installed.</summary>
    ToolMissing,

    /// <summary>The fingerprint tool couldn't read the file.</summary>
    Unreadable,

    /// <summary>This build has no AcoustID application key.</summary>
    ApplicationKeyMissing,

    /// <summary>The user hasn't added their AcoustID key.</summary>
    UserKeyMissing,

    /// <summary>AcoustID refused the request, usually because a key is wrong.</summary>
    KeyRejected,

    /// <summary>An online service didn't answer.</summary>
    Unavailable
}

/// <summary>A song that sounds like the file.</summary>
/// <param name="Track">The song. Only a single candidate has its album and track details filled in.</param>
/// <param name="Score">How well the sound matches, between 0 and 1.</param>
public sealed record MusicCandidate(MusicTrack Track, float Score);

/// <summary>The result of identifying a song by its sound.</summary>
/// <param name="Status">How the attempt ended.</param>
/// <param name="Candidates">The songs to choose from, best first; empty unless identified.</param>
public sealed record MusicIdentification(
    MusicIdentificationStatus Status,
    IReadOnlyList<MusicCandidate> Candidates)
{
    /// <summary>Creates a result without a song.</summary>
    public static MusicIdentification None(MusicIdentificationStatus status) => new(status, []);
}

/// <summary>Identifies songs by their sound and gets their details from MusicBrainz.</summary>
public interface IMusicIdentifier
{
    /// <summary>Identifies a song by its sound.</summary>
    /// <param name="filePath">The audio file.</param>
    /// <param name="hint">
    /// What the tags or the file name say about the song. It only decides between songs and albums that match
    /// the sound equally well.
    /// </param>
    /// <param name="ct">A cancellation token.</param>
    Task<MusicIdentification> IdentifyAsync(
        string filePath,
        MusicTrack? hint = null,
        CancellationToken ct = default);

    /// <summary>Gets the details of a known MusicBrainz recording.</summary>
    /// <returns>The song, or <see langword="null"/> when MusicBrainz doesn't know it or doesn't answer.</returns>
    Task<MusicTrack?> GetTrackAsync(
        string recordingId,
        string filePath,
        MusicTrack? hint = null,
        CancellationToken ct = default);
}
