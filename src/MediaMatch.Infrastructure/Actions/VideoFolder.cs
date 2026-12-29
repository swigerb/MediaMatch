using System.Text.RegularExpressions;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;

namespace MediaMatch.Infrastructure.Actions;

/// <summary>Finds where the files that describe a video belong, and which of them exist already.</summary>
internal static partial class VideoFolder
{
    private static readonly string[] _pictureExtensions = [".jpg", ".jpeg", ".png", ".webp", ".tbn"];

    // Files that were renamed with their video. ffmpeg would accept a poster as input.
    private static readonly HashSet<string> _companionExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tbn", ".nfo", ".xml",
        ".srt", ".sub", ".ssa", ".ass", ".smi", ".idx", ".vtt"
    };

    /// <summary>Gets whether a renamed file is a subtitle, picture or information file instead of a video.</summary>
    public static bool IsCompanion(string path) => _companionExtensions.Contains(Path.GetExtension(path));

    /// <summary>Gets whether an identity is an episode of a series.</summary>
    public static bool IsSeries(MatchIdentity identity) =>
        identity.MediaType is MediaType.TvSeries or MediaType.Anime &&
        identity is { Season: not null, EpisodeNumber: not null };

    /// <summary>Gets the identifiers of the movie or series, including the one its match came from.</summary>
    public static ExternalIds GetIds(MatchIdentity identity)
    {
        var ids = identity.ExternalIds ?? ExternalIds.Empty;
        return string.Equals(identity.ProviderKey, "tmdb", StringComparison.OrdinalIgnoreCase)
            ? ids.Merge(ExternalIds.Create(ExternalIdType.Tmdb, identity.ProviderId)).Ids
            : ids;
    }

    /// <summary>
    /// Finds the folder that holds only this title: the folder of the video or, for a series, also
    /// the one above it. Returns <c>null</c> when no folder has the title's name, because a file such
    /// as <c>poster.jpg</c> would then describe everything else in that folder too.
    /// </summary>
    public static string? FindOwnFolder(string videoPath, MatchIdentity identity)
    {
        var folder = Path.GetDirectoryName(videoPath);
        if (IsNamedAfter(folder, identity.Title))
            return folder;

        var parent = Path.GetDirectoryName(folder);
        return IsSeries(identity) && IsNamedAfter(parent, identity.Title) ? parent : null;
    }

    /// <summary>Gets whether a folder has a picture with one of the names, in any common format.</summary>
    public static bool HasPicture(string folder, params IEnumerable<string> names) =>
        names.Any(name => _pictureExtensions.Any(extension => Path.Exists(Path.Combine(folder, name + extension))));

    private static bool IsNamedAfter(string? folder, string title)
    {
        var expected = Simplify(title);
        return expected.Length > 0 && Simplify(Path.GetFileName(folder) ?? string.Empty) == expected;
    }

    // "The Office (US) [tvdbid-73244]" and "the.office.2005" both become "theoffice".
    private static string Simplify(string name)
    {
        var plain = Qualifiers().Replace(name, " ").Trim();
        if (plain.Length == 0)
            plain = name;
        var withoutYear = TrailingYear().Replace(plain, string.Empty);
        return string.Concat((withoutYear.Length > 0 ? withoutYear : plain)
            .Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant));
    }

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]|\{[^}]*\}")]
    private static partial Regex Qualifiers();

    [GeneratedRegex(@"[\s._-]+(19|20)\d\d$")]
    private static partial Regex TrailingYear();
}
