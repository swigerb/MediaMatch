using System.Text.RegularExpressions;
using MediaMatch.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Detection;

/// <summary>
/// Detects music files and reads their embedded tags.
/// Handles multi-disc detection and featured artist extraction.
/// </summary>
public sealed partial class MusicDetector
{
    private static readonly HashSet<string> MusicExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".flac", ".m4a", ".ogg", ".wav", ".wma", ".aac", ".opus"
        };

    private readonly ILogger<MusicDetector> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MusicDetector"/> class.
    /// </summary>
    /// <param name="logger">Optional logger instance for diagnostic output.</param>
    public MusicDetector(ILogger<MusicDetector>? logger = null)
    {
        _logger = logger ?? NullLogger<MusicDetector>.Instance;
    }

    /// <summary>Returns true if the file extension is a known music format.</summary>
    public static bool IsMusicFile(string filePath) =>
        MusicExtensions.Contains(Path.GetExtension(filePath));

    /// <summary>
    /// Reads the song's embedded tags, or parses its file name when the tags have no title and artist.
    /// </summary>
    public MusicTrack? DetectFromFile(string filePath)
    {
        if (!File.Exists(filePath) || !IsMusicFile(filePath))
            return null;

        return ReadTags(filePath) ?? DetectFromFilename(filePath);
    }

    /// <summary>
    /// Parse artist and title from a filename like "Artist - Title.mp3".
    /// </summary>
    public MusicTrack? DetectFromFilename(string filePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(filePath);
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        // Pattern: "01 - Title", "01. Title", "Track - Artist - Title"
        var trackMatch = TrackNumberRegex().Match(fileName);
        int? trackNumber = null;
        var remaining = fileName;

        if (trackMatch.Success)
        {
            trackNumber = int.Parse(trackMatch.Groups[1].Value);
            remaining = trackMatch.Groups[2].Value.Trim();
        }

        // Try "Artist - Title" split
        var dashIdx = remaining.IndexOf(" - ", StringComparison.Ordinal);
        string artist, title;

        if (dashIdx > 0)
        {
            artist = remaining[..dashIdx].Trim();
            title = remaining[(dashIdx + 3)..].Trim();
        }
        else
        {
            artist = string.Empty;
            title = remaining;
        }

        var (cleanArtist, featured) = ExtractFeaturedArtists(artist, title);
        title = CleanTitle(title);

        var discNumber = DetectDiscNumber(filePath);

        return new MusicTrack(
            Title: title,
            Artist: cleanArtist,
            TrackNumber: trackNumber,
            DiscNumber: discNumber,
            TotalDiscs: DetectTotalDiscs(filePath),
            FeaturedArtists: featured.Count > 0 ? featured : null);
    }

    /// <summary>
    /// Extract featured artists from title/artist strings.
    /// Handles patterns like "feat.", "ft.", "featuring", "with", "&amp;".
    /// </summary>
    public static (string PrimaryArtist, List<string> Featured) ExtractFeaturedArtists(string artist, string title)
    {
        var featured = new List<string>();
        var primaryArtist = artist;

        // Extract from artist field: "Artist feat. Other"
        var artistFeatMatch = FeaturedArtistRegex().Match(artist);
        if (artistFeatMatch.Success)
        {
            primaryArtist = artist[..artistFeatMatch.Index].Trim();
            var featStr = artistFeatMatch.Groups[1].Value.Trim();
            featured.AddRange(SplitArtists(featStr));
        }

        // Extract from title: "Song (feat. Other)" or "Song [ft. Other]"
        var titleFeatMatch = FeaturedInTitleRegex().Match(title);
        if (titleFeatMatch.Success)
        {
            var featStr = titleFeatMatch.Groups[1].Value.Trim();
            featured.AddRange(SplitArtists(featStr));
        }

        return (primaryArtist, featured.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>
    /// Detect disc number from parent folder patterns like CD01, Disc 2, etc.
    /// </summary>
    public static int? DetectDiscNumber(string filePath)
    {
        var parentDir = Path.GetFileName(Path.GetDirectoryName(filePath));
        if (string.IsNullOrWhiteSpace(parentDir))
            return null;

        var match = DiscFolderRegex().Match(parentDir);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var disc))
            return disc;

        return null;
    }

    /// <summary>
    /// Detect total disc count by scanning parent folder for CD/Disc subfolder siblings.
    /// </summary>
    public static int? DetectTotalDiscs(string filePath)
    {
        var parentDir = Path.GetDirectoryName(filePath);
        if (parentDir is null) return null;

        var grandParent = Path.GetDirectoryName(parentDir);
        if (grandParent is null || !Directory.Exists(grandParent))
            return null;

        try
        {
            var discFolders = Directory.GetDirectories(grandParent)
                .Select(d => Path.GetFileName(d))
                .Count(name => DiscFolderRegex().IsMatch(name ?? string.Empty));

            return discFolders > 1 ? discFolders : null;
        }
        catch
        {
            return null;
        }
    }

    // ── Tag reading ─────────────────────────────────────────────

    /// <summary>
    /// Reads the song's embedded tags; returns <see langword="null"/> when the file has no title and artist tag.
    /// Never guesses from the file name.
    /// </summary>
    public MusicTrack? ReadTags(string filePath)
    {
        if (!File.Exists(filePath) || !IsMusicFile(filePath))
            return null;

        if (ReadRawTags(filePath) is not { Title: { } title, Artist: { } fullArtist } tags)
            return null;

        var (artist, featured) = ExtractFeaturedArtists(fullArtist, title);
        return new MusicTrack(
            Title: CleanTitle(title),
            Artist: artist,
            Album: tags.Album,
            AlbumArtist: tags.AlbumArtist,
            TrackNumber: tags.TrackNumber,
            DiscNumber: tags.DiscNumber ?? DetectDiscNumber(filePath),
            TotalDiscs: DetectTotalDiscs(filePath),
            Genre: tags.Genre,
            Year: tags.Year,
            FeaturedArtists: featured.Count > 0 ? featured : null);
    }

    /// <summary>
    /// Gets what the incomplete tags, the file name and the folder say about a song. It can be wrong, so it only
    /// helps to choose between songs that were found another way.
    /// </summary>
    public MusicTrack GetHint(string filePath)
    {
        var tags = IsMusicFile(filePath) && File.Exists(filePath) ? ReadRawTags(filePath) : null;
        var name = DetectFromFilename(filePath);
        var folder = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (DetectDiscNumber(filePath) is not null)
            folder = Path.GetDirectoryName(folder);

        return new MusicTrack(
            Title: CleanTitle(tags?.Title ?? name?.Title ?? string.Empty),
            Artist: tags?.Artist ?? name?.Artist ?? string.Empty,
            Album: tags?.Album ?? Path.GetFileName(folder));
    }

    private AudioTags? ReadRawTags(string filePath)
    {
        try
        {
            using var stream = new FileStream(
                filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return AudioTagReader.Read(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Failed to read tags from {File}", filePath);
            return null;
        }
    }

    // ── Helpers ──────────────────────────────────────────────────

    private static string CleanTitle(string title)
    {
        // Remove featured artist patterns from title
        return FeaturedInTitleRegex().Replace(title, string.Empty).Trim();
    }

    private static IEnumerable<string> SplitArtists(string artists)
    {
        return artists.Split([',', '&', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(a => !string.IsNullOrWhiteSpace(a));
    }

    // ── Regex patterns ──────────────────────────────────────────

    [GeneratedRegex(@"^\s*(\d{1,3})[\.\-\s]+(.+)$")]
    private static partial Regex TrackNumberRegex();

    [GeneratedRegex(@"\b(?:feat\.?|ft\.?|featuring)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex FeaturedArtistRegex();

    [GeneratedRegex(@"[\(\[]\s*(?:feat\.?|ft\.?|featuring|with)\s+([^\)\]]+)[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex FeaturedInTitleRegex();

    [GeneratedRegex(@"(?:CD|Disc|DISC|disk)\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex DiscFolderRegex();
}
