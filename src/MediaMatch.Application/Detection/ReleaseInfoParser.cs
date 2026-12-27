using System.Globalization;
using System.Text.RegularExpressions;
using MediaMatch.Core.Enums;

namespace MediaMatch.Application.Detection;

/// <summary>
/// Parses media release filenames to extract season/episode numbers, quality, codecs, and other metadata.
/// </summary>
public sealed partial class ReleaseInfoParser
{
    // ── Season / Episode ────────────────────────────────────────────────

    // S01E02, S1E2, S01E02E03, S01E02E03E04, S01E02-E05
    [GeneratedRegex(@"[Ss](\d{1,2})\s*[Ee](\d{1,3})(?:\s*(-)?\s*[Ee](\d{1,3}))*", RegexOptions.Compiled)]
    private static partial Regex SxxExxRegex();

    // S01E01-S01E02 (cross-season-style multi-episode)
    [GeneratedRegex(@"[Ss](\d{1,2})[Ee](\d{1,3})\s*-\s*[Ss](\d{1,2})[Ee](\d{1,3})", RegexOptions.Compiled)]
    private static partial Regex SxxExxSxxExxRegex();

    // 1x01-1x02 or 1x01-02
    [GeneratedRegex(@"(\d{1,2})[xX](\d{2,3})\s*-\s*(?:\d{1,2}[xX])?(\d{2,3})", RegexOptions.Compiled)]
    private static partial Regex NxNNRangeRegex();

    // 1x02, 01x02 (single)
    [GeneratedRegex(@"(\d{1,2})[xX](\d{2,3})", RegexOptions.Compiled)]
    private static partial Regex NxNNRegex();

    // Episode 1-2, Ep.01-02
    [GeneratedRegex(@"[Ee](?:p\.?|pisode)\s*(\d{1,4})\s*-\s*(\d{1,4})", RegexOptions.Compiled)]
    private static partial Regex EpisodeRangeWordRegex();

    // Season 1 Episode 2
    [GeneratedRegex(@"[Ss]eason\s+(\d{1,2})\s+[Ee]pisode\s+(\d{1,3})", RegexOptions.Compiled)]
    private static partial Regex SeasonEpisodeWordRegex();

    // Season 2 - 05, S02 - 05
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:Season\s+|S)(\d{1,2})\s*-\s*(\d{1,3})(?!\d)", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex SeasonDashEpisodeRegex();

    // Absolute range: 01-02 (at start or after space/bracket)
    [GeneratedRegex(@"(?:^|[\s\[])(\d{2,3})\s*-\s*(\d{2,3})(?=[\s\].]|$)", RegexOptions.Compiled)]
    private static partial Regex AbsoluteRangeRegex();

    // Episode 42 (absolute numbering)
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?<![Ss]eason\s{0,4})[Ee](?:pisode)?\s*(\d{1,4})(?!\s*[xX])", RegexOptions.Compiled)]
    private static partial Regex AbsoluteEpisodeRegex();

    // Fansub convention: "[Group] Title - 01" (leading group required).
    [GeneratedRegex(@"^\[[^\]]+\].*?(?<separator>\s-\s)(?<episode>\d{1,3})(?:v\d+)?(?=[\s\[\].-]|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex FansubEpisodeRegex();

    // Common ungrouped anime convention: "Title - 01" or "Title - 01v2".
    [GeneratedRegex(@"(?<separator>[\s.]-[\s.])(?<episode>\d{1,2})(?:v\d+)?(?=[\s\[\].-]|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex PlainAnimeEpisodeRegex();

    [GeneratedRegex(@"(?<separator>[\s.]-[\s.])(?<episode>\d{1,3})(?:v\d+)?(?=[\s\[\].-]|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitAnimeEpisodeRegex();

    // ── Quality ─────────────────────────────────────────────────────────

    [GeneratedRegex(@"(?:2160[pi]|4[Kk]|UHD)", RegexOptions.Compiled)]
    private static partial Regex Quality4KRegex();

    [GeneratedRegex(@"1080[pi]", RegexOptions.Compiled)]
    private static partial Regex Quality1080Regex();

    [GeneratedRegex(@"720[pi]", RegexOptions.Compiled)]
    private static partial Regex Quality720Regex();

    [GeneratedRegex(@"(?:480[pi]|576[pi]|\bSD\b)", RegexOptions.Compiled)]
    private static partial Regex QualitySDRegex();

    [GeneratedRegex(@"8[Kk]|4320[pi]", RegexOptions.Compiled)]
    private static partial Regex Quality8KRegex();

    // ── Video Source ────────────────────────────────────────────────────

    [GeneratedRegex(@"\b(Blu-?Ray|BDRip|BRRip|BDREMUX)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SourceBluRayRegex();

    [GeneratedRegex(@"\b(WEB-?DL|WEBRip|WEBDL|WEB)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SourceWebRegex();

    [GeneratedRegex(@"\b(HDTV|PDTV|DSR)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SourceHDTVRegex();

    [GeneratedRegex(@"\b(DVDRip|DVDR|DVD5|DVD9)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SourceDVDRegex();

    [GeneratedRegex(@"\b(HDRip)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SourceHDRipRegex();

    [GeneratedRegex(@"\b(CAM|HDCAM)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SourceCamRegex();

    [GeneratedRegex(@"\b(TS|TELESYNC|TELECINE|TC)\b", RegexOptions.Compiled)]
    private static partial Regex SourceTeleSyncRegex();

    // ── Video Codec ─────────────────────────────────────────────────────

    [GeneratedRegex(@"\b[xXhH]\.?264\b|AVC", RegexOptions.Compiled)]
    private static partial Regex CodecH264Regex();

    [GeneratedRegex(@"\b[xXhH]\.?265\b|HEVC", RegexOptions.Compiled)]
    private static partial Regex CodecH265Regex();

    [GeneratedRegex(@"\bAV1\b", RegexOptions.Compiled)]
    private static partial Regex CodecAV1Regex();

    [GeneratedRegex(@"\bVP9\b", RegexOptions.Compiled)]
    private static partial Regex CodecVP9Regex();

    // ── Audio Codec ─────────────────────────────────────────────────────

    [GeneratedRegex(@"\b(DTS-HD(?:\.?MA)?|DTS-X|DTS)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AudioDTSRegex();

    [GeneratedRegex(@"\b(TrueHD|Atmos)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AudioTrueHDRegex();

    [GeneratedRegex(@"\bAAC\b", RegexOptions.Compiled)]
    private static partial Regex AudioAACRegex();

    [GeneratedRegex(@"\bAC-?3\b|EAC-?3|\bDD5?\.1\b|\bDolby\s?Digital\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AudioAC3Regex();

    [GeneratedRegex(@"\bFLAC\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AudioFLACRegex();

    [GeneratedRegex(@"\bMP3\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AudioMP3Regex();

    // ── Release Group ───────────────────────────────────────────────────

    // -GroupName at end (before extension)
    [GeneratedRegex(@"-([A-Za-z0-9]+)(?:\.[a-z]{2,4})?$", RegexOptions.Compiled)]
    private static partial Regex ReleaseGroupDashRegex();

    // [GroupName] at start
    [GeneratedRegex(@"^\[([^\]]+)\]", RegexOptions.Compiled)]
    private static partial Regex ReleaseGroupBracketRegex();

    // ── Year ────────────────────────────────────────────────────────────

    [GeneratedRegex(@"(?<!\d)((?:19|20)\d{2})(?!\d|[xX]\d{3,4})", RegexOptions.Compiled)]
    private static partial Regex YearRegex();

    // ── Language ─────────────────────────────────────────────────────────

    [GeneratedRegex(@"\b(MULTI|MULTi|DUAL|FRENCH|GERMAN|SPANISH|ITALIAN|PORTUGUESE|RUSSIAN|JAPANESE|KOREAN|CHINESE|HINDI|ARABIC|SWEDISH|NORWEGIAN|DANISH|FINNISH|DUTCH|POLISH|TURKISH|CZECH|HUNGARIAN|ROMANIAN|THAI|VIETNAMESE|INDONESIAN|MALAY|FILIPINO|ENGLISH|ENG|FRE|GER|SPA|ITA|POR|RUS|JPN|KOR|CHI|HIN|ARA)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex LanguageRegex();

    // ── Cleaning ────────────────────────────────────────────────────────

    // Known noise tokens used when cleaning a title
    [GeneratedRegex(@"\b(REPACK|PROPER|INTERNAL|LIMITED|EXTENDED|UNRATED|THEATRICAL|DIRECTORS\.?CUT|DC|IMAX|REMUX|RARBG|YTS|YIFY|AMZN|NF|DSNP|HMAX|ATVP|PCOK|BluRay|Blu-?Ray|BDRip|BRRip|WEB-?DL|WEBRip|WEBDL|WEB|HDTV|DVDRip|HDRip|CAM|TELESYNC|TS|REMASTERED|COMPLETE|10bit|8bit|HDR10\+?|HDR|DV|DoVi|Dolby\.?Vision|Atmos|QHD)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex NoiseTokenRegex();

    // ── Edition ─────────────────────────────────────────────────────────

    // Media-server tag: {edition-Director's Cut} or [edition-Extended]
    [GeneratedRegex(@"[\[{]edition-(?<name>[^\]}]+)[\]}]", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex EditionTagRegex();

    // The year or episode that ends the title. A word before it belongs to the title.
    [GeneratedRegex(@"(?<!\d)(?:19|20)\d{2}(?!\d|[pPiI]|[xX]\d)|[Ss]\d{1,2}[Ee]\d{1,3}(?:-?[Ee]\d{1,3})*", RegexOptions.Compiled)]
    private static partial Regex TitleEndRegex();

    // An edition only counts when release details or the end of the name follow it, so that an
    // episode called "The Extended Family" doesn't get an edition.
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?<name>Director'?s[ ._]?Cut|Final[ ._]Cut|(?:Special|Collector'?s|Ultimate|Criterion)[ ._](?:Edition|Collection)|(?:Extended|Unrated|Theatrical|Remastered|IMAX)(?:[ ._](?:Cut|Edition))?)(?=[ ._\])]*(?:$|-[A-Za-z0-9]+$|[\[(]|[ ._\-](?:Director|Final[ ._]Cut|Extended|Unrated|Theatrical|Remastered|IMAX|REPACK|PROPER|INTERNAL|MULTI|\d{3,4}[pi]\b|4K|UHD|Blu-?Ray|BDRip|BRRip|WEB|HDTV|DVD|HDRip|REMUX|[xh]\.?26[45]|HEVC|AV1|HDR|DV\b|10bit)))", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex EditionRegex();

    // ── HDR / Dolby Vision / Channels / Bit Depth ────────────────────

    [GeneratedRegex(@"\bHDR10\+", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex Hdr10PlusRegex();

    [GeneratedRegex(@"\bHDR10\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex Hdr10Regex();

    [GeneratedRegex(@"\bHLG\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex HlgRegex();

    [GeneratedRegex(@"\bHDR\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex HdrGenericRegex();

    [GeneratedRegex(@"\bDoVi\s*P(\d)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DoViProfileRegex();

    [GeneratedRegex(@"\b(?:DoVi|DV|Dolby\.?Vision)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DolbyVisionRegex();

    [GeneratedRegex(@"\b(?:7\.1\s*Atmos|7\.1)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex Channels71Regex();

    [GeneratedRegex(@"\b5\.1\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex Channels51Regex();

    [GeneratedRegex(@"\b10bit\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex BitDepth10Regex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.Compiled)]
    private static partial Regex CollapseWhitespaceRegex();

    [GeneratedRegex(@"\s*-\s*$", RegexOptions.Compiled)]
    private static partial Regex TrailingDashRegex();

    // ────────────────────────────────────────────────────────────────────
    // Public API
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Parses season and episode numbers from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>A <see cref="SeasonEpisodeMatch"/> if found; otherwise, <see langword="null"/>.</returns>
    public SeasonEpisodeMatch? ParseSeasonEpisode(string fileName)
    {
        var name = StripExtension(fileName);

        // S01E01-S01E02 (cross-reference multi-episode)
        var m = SxxExxSxxExxRegex().Match(name);
        if (m.Success)
        {
            int season = int.Parse(m.Groups[1].Value);
            int startEp = int.Parse(m.Groups[2].Value);
            int endSeason = int.Parse(m.Groups[3].Value);
            int endEp = int.Parse(m.Groups[4].Value);
            return new SeasonEpisodeMatch(
                season,
                startEp,
                endEp,
                IsUnsupportedRange: endSeason != season);
        }

        // S01E01, S01E01E02, S01E01E02E03, S01E01-E03
        m = SxxExxRegex().Match(name);
        if (m.Success)
        {
            int season = int.Parse(m.Groups[1].Value);
            int episode = int.Parse(m.Groups[2].Value);
            var following = m.Groups[4].Captures
                .Select(capture => int.Parse(capture.Value))
                .ToArray();
            if (following.Length == 0)
                return new SeasonEpisodeMatch(season, episode);

            // One dash spans a range. Otherwise every episode is listed, so a gap means the
            // file doesn't hold the episodes that a range would claim.
            var isSpan = following.Length == 1 && m.Groups[3].Success;
            var isConsecutive = following
                .Select((number, index) => number == episode + index + 1)
                .All(matches => matches);
            return new SeasonEpisodeMatch(
                season,
                episode,
                following[^1],
                IsUnsupportedRange: !isSpan &&
                    !isConsecutive &&
                    following[^1] != episode);
        }

        // 1x01-1x02 or 1x01-02
        m = NxNNRangeRegex().Match(name);
        if (m.Success)
        {
            return new SeasonEpisodeMatch(
                int.Parse(m.Groups[1].Value),
                int.Parse(m.Groups[2].Value),
                int.Parse(m.Groups[3].Value));
        }

        // 1x02 (single)
        m = NxNNRegex().Match(name);
        if (m.Success)
        {
            return new SeasonEpisodeMatch(
                int.Parse(m.Groups[1].Value),
                int.Parse(m.Groups[2].Value));
        }

        // Episode 1-2, Ep.01-02
        m = EpisodeRangeWordRegex().Match(name);
        if (m.Success)
        {
            int startEp = int.Parse(m.Groups[1].Value);
            int endEp = int.Parse(m.Groups[2].Value);
            return new SeasonEpisodeMatch(Season: 1, Episode: startEp, EndEpisode: endEp, AbsoluteNumber: startEp);
        }

        m = SeasonEpisodeWordRegex().Match(name);
        if (m.Success)
        {
            return new SeasonEpisodeMatch(
                int.Parse(m.Groups[1].Value),
                int.Parse(m.Groups[2].Value));
        }

        m = SeasonDashEpisodeRegex().Match(name);
        if (m.Success)
        {
            return new SeasonEpisodeMatch(
                int.Parse(m.Groups[1].Value),
                int.Parse(m.Groups[2].Value));
        }

        // Absolute range: 01-02
        m = AbsoluteRangeRegex().Match(name);
        if (m.Success)
        {
            int startEp = int.Parse(m.Groups[1].Value);
            int endEp = int.Parse(m.Groups[2].Value);
            // Only treat as episode range if endEp > startEp and both are reasonable episode numbers
            if (endEp > startEp && startEp <= 999)
            {
                return new SeasonEpisodeMatch(Season: 1, Episode: startEp, EndEpisode: endEp, AbsoluteNumber: startEp);
            }
        }

        m = AbsoluteEpisodeRegex().Match(name);
        if (m.Success)
        {
            int abs = int.Parse(m.Groups[1].Value);
            return new SeasonEpisodeMatch(Season: 1, Episode: abs, AbsoluteNumber: abs);
        }

        m = FansubEpisodeRegex().Match(name);
        if (m.Success)
        {
            int abs = int.Parse(m.Groups["episode"].Value);
            return new SeasonEpisodeMatch(Season: 1, Episode: abs, AbsoluteNumber: abs);
        }

        m = PlainAnimeEpisodeRegex().Match(name);
        if (m.Success)
        {
            int abs = int.Parse(m.Groups["episode"].Value);
            return new SeasonEpisodeMatch(Season: 1, Episode: abs, AbsoluteNumber: abs);
        }

        return null;
    }

    /// <summary>Parses anime episode numbers, including explicit three-digit absolute numbering.</summary>
    public SeasonEpisodeMatch? ParseAnimeSeasonEpisode(string fileName)
    {
        var parsed = ParseSeasonEpisode(fileName);
        if (parsed is not null)
            return parsed;

        var match = ExplicitAnimeEpisodeRegex().Match(StripExtension(fileName));
        if (!match.Success)
            return null;

        var absolute = int.Parse(match.Groups["episode"].Value);
        return new SeasonEpisodeMatch(
            Season: 1,
            Episode: absolute,
            AbsoluteNumber: absolute);
    }

    /// <summary>
    /// Parses the edition that a filename states, such as a director's cut.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The edition name, or <see langword="null"/> when the filename states none.</returns>
    public static string? ParseEdition(string fileName)
    {
        var name = StripExtension(fileName);
        var tag = EditionTagRegex().Match(name);
        if (tag.Success)
            return tag.Groups["name"].Value.Trim() is { Length: > 0 } value ? value : null;

        var titleEnd = TitleEndRegex().Matches(name).LastOrDefault(match => match.Index > 0);
        if (titleEnd is null)
            return null;

        var edition = EditionRegex().Match(name, titleEnd.Index + titleEnd.Length);
        if (!edition.Success)
            return null;

        var words = edition.Groups["name"].Value
            .Replace('.', ' ')
            .Replace('_', ' ')
            .ToLowerInvariant();
        return words.StartsWith("director", StringComparison.Ordinal) ? "Director's Cut"
            : words.StartsWith("collector", StringComparison.Ordinal) ? "Collector's Edition"
            : words.StartsWith("imax", StringComparison.Ordinal) ? "IMAX"
            : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(words);
    }

    /// <summary>
    /// Parses the release year from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The year if found; otherwise, <see langword="null"/>.</returns>
    public int? ParseYear(string fileName)
    {
        var name = StripExtension(fileName);
        var latestPlausibleYear = DateTime.UtcNow.Year + 1;
        foreach (var match in YearRegex().Matches(name).Cast<Match>().Reverse())
        {
            var year = int.Parse(match.Groups[1].Value);
            if (year >= 1888 && year <= latestPlausibleYear && match.Index > 0)
                return year;
        }

        return null;
    }

    /// <summary>
    /// Parses the video quality (e.g., 1080p, 4K) from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The detected <see cref="VideoQuality"/>.</returns>
    public VideoQuality ParseVideoQuality(string fileName)
    {
        var name = StripExtension(fileName);

        if (Quality8KRegex().IsMatch(name))
            return VideoQuality.UHD8K;
        if (Quality4KRegex().IsMatch(name))
            return VideoQuality.UHD4K;
        if (Quality1080Regex().IsMatch(name))
            return VideoQuality.HD1080p;
        if (Quality720Regex().IsMatch(name))
            return VideoQuality.HD720p;
        if (QualitySDRegex().IsMatch(name))
            return VideoQuality.SD;

        return VideoQuality.Unknown;
    }

    /// <summary>
    /// Parses the release group name from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The release group name if found; otherwise, <see langword="null"/>.</returns>
    public string? ParseReleaseGroup(string fileName)
    {
        var name = StripExtension(fileName);

        var m = ReleaseGroupBracketRegex().Match(name);
        if (m.Success)
            return m.Groups[1].Value.Trim();

        m = ReleaseGroupDashRegex().Match(name);
        if (m.Success)
        {
            string group = m.Groups[1].Value;
            // Exclude common codec/quality tokens that happen to sit at the end
            if (IsKnownToken(group))
                return null;
            return group;
        }

        return null;
    }

    /// <summary>
    /// Parses the video source (e.g., BluRay, WEB-DL) from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The video source if found; otherwise, <see langword="null"/>.</returns>
    public string? ParseVideoSource(string fileName)
    {
        var name = StripExtension(fileName);

        if (SourceBluRayRegex().IsMatch(name)) return "BluRay";
        if (SourceWebRegex().IsMatch(name))    return "WEB-DL";
        if (SourceHDTVRegex().IsMatch(name))   return "HDTV";
        if (SourceDVDRegex().IsMatch(name))    return "DVD";
        if (SourceHDRipRegex().IsMatch(name))  return "HDRip";
        if (SourceCamRegex().IsMatch(name))    return "CAM";
        if (SourceTeleSyncRegex().IsMatch(name)) return "TELESYNC";

        return null;
    }

    /// <summary>
    /// Parses the video codec (e.g., H.265, AV1) from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The video codec if found; otherwise, <see langword="null"/>.</returns>
    public string? ParseVideoCodec(string fileName)
    {
        var name = StripExtension(fileName);

        if (CodecH265Regex().IsMatch(name)) return "H.265";
        if (CodecH264Regex().IsMatch(name)) return "H.264";
        if (CodecAV1Regex().IsMatch(name))  return "AV1";
        if (CodecVP9Regex().IsMatch(name))  return "VP9";

        return null;
    }

    /// <summary>
    /// Parses the audio codec (e.g., TrueHD, DTS, AAC) from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The audio codec if found; otherwise, <see langword="null"/>.</returns>
    public string? ParseAudioCodec(string fileName)
    {
        var name = StripExtension(fileName);

        if (AudioTrueHDRegex().IsMatch(name)) return "TrueHD";
        if (AudioDTSRegex().IsMatch(name))    return "DTS";
        if (AudioAC3Regex().IsMatch(name))    return "AC3";
        if (AudioAACRegex().IsMatch(name))    return "AAC";
        if (AudioFLACRegex().IsMatch(name))   return "FLAC";
        if (AudioMP3Regex().IsMatch(name))    return "MP3";

        return null;
    }

    /// <summary>
    /// Extracts a clean title by stripping release noise, codecs, quality tags, and group names from a filename.
    /// </summary>
    /// <param name="fileName">The filename to clean.</param>
    /// <returns>The cleaned title string.</returns>
    public string CleanTitle(string fileName) =>
        CleanTitle(fileName, allowExtendedAnimeNumber: false);

    /// <summary>Cleans an anime title while preserving safe explicit absolute-number boundaries.</summary>
    public string CleanAnimeTitle(string fileName) =>
        CleanTitle(fileName, allowExtendedAnimeNumber: true);

    private string CleanTitle(string fileName, bool allowExtendedAnimeNumber)
    {
        var name = StripExtension(fileName);
        var fansubMatch = FansubEpisodeRegex().Match(name);
        var releaseGroupMatch = ReleaseGroupBracketRegex().Match(name);

        // Remove bracketed groups at start (e.g. [SubGroup])
        name = ReleaseGroupBracketRegex().Replace(name, "");

        var boundary = name.Length;
        if (fansubMatch.Success)
        {
            SetBoundary(
                fansubMatch.Groups["separator"].Index - releaseGroupMatch.Length,
                ref boundary);
        }
        SetFirstBoundary(
            (allowExtendedAnimeNumber
                ? ExplicitAnimeEpisodeRegex().Match(name)
                : PlainAnimeEpisodeRegex().Match(name)),
            ref boundary);

        SetFirstBoundary(SxxExxSxxExxRegex().Match(name), ref boundary);
        SetFirstBoundary(SxxExxRegex().Match(name), ref boundary);
        SetFirstBoundary(NxNNRangeRegex().Match(name), ref boundary);
        SetFirstBoundary(NxNNRegex().Match(name), ref boundary);
        SetFirstBoundary(EpisodeRangeWordRegex().Match(name), ref boundary);
        SetFirstBoundary(SeasonEpisodeWordRegex().Match(name), ref boundary);
        SetFirstBoundary(SeasonDashEpisodeRegex().Match(name), ref boundary);
        SetFirstBoundary(AbsoluteRangeRegex().Match(name), ref boundary);
        SetFirstBoundary(AbsoluteEpisodeRegex().Match(name), ref boundary);

        if (FindPlausibleYearMatch(name) is { Index: > 0 } yearMatch)
            SetYearBoundary(name, yearMatch, ref boundary);

        SetFirstBoundary(Quality8KRegex().Match(name), ref boundary);
        SetFirstBoundary(Quality4KRegex().Match(name), ref boundary);
        SetFirstBoundary(Quality1080Regex().Match(name), ref boundary);
        SetFirstBoundary(Quality720Regex().Match(name), ref boundary);
        SetFirstBoundary(QualitySDRegex().Match(name), ref boundary);
        SetFirstBoundary(SourceBluRayRegex().Match(name), ref boundary);
        SetFirstBoundary(SourceWebRegex().Match(name), ref boundary);
        SetFirstBoundary(SourceHDTVRegex().Match(name), ref boundary);
        SetFirstBoundary(SourceDVDRegex().Match(name), ref boundary);
        SetFirstBoundary(SourceHDRipRegex().Match(name), ref boundary);
        SetFirstBoundary(CodecH265Regex().Match(name), ref boundary);
        SetFirstBoundary(CodecH264Regex().Match(name), ref boundary);
        SetFirstBoundary(CodecAV1Regex().Match(name), ref boundary);
        SetFirstBoundary(CodecVP9Regex().Match(name), ref boundary);
        SetFirstBoundary(AudioDTSRegex().Match(name), ref boundary);
        SetFirstBoundary(AudioTrueHDRegex().Match(name), ref boundary);
        SetFirstBoundary(AudioAACRegex().Match(name), ref boundary);
        SetFirstBoundary(AudioAC3Regex().Match(name), ref boundary);
        SetFirstBoundary(AudioFLACRegex().Match(name), ref boundary);
        SetFirstBoundary(AudioMP3Regex().Match(name), ref boundary);

        if (boundary < name.Length)
            name = name[..boundary];

        // Replace dots / underscores with spaces and collapse whitespace
        name = name.Replace('.', ' ').Replace('_', ' ');
        name = CollapseWhitespaceRegex().Replace(name, " ");

        // Remove trailing dash/group fragment
        name = TrailingDashRegex().Replace(name, "");

        return name.Trim();
    }

    /// <summary>
    /// Parses the language tag from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The language code in uppercase if found; otherwise, <see langword="null"/>.</returns>
    public string? ParseLanguage(string fileName)
    {
        var m = LanguageRegex().Match(StripExtension(fileName));
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>
    /// Parses the HDR format (e.g., HDR10, HDR10+, HLG) from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The HDR format if found; otherwise, <see langword="null"/>.</returns>
    public string? ParseHdrFormat(string fileName)
    {
        var name = StripExtension(fileName);
        if (Hdr10PlusRegex().IsMatch(name)) return "HDR10+";
        if (Hdr10Regex().IsMatch(name)) return "HDR10";
        if (HlgRegex().IsMatch(name)) return "HLG";
        if (HdrGenericRegex().IsMatch(name)) return "HDR10";
        return null;
    }

    /// <summary>
    /// Parses the Dolby Vision profile from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The Dolby Vision descriptor if found; otherwise, <see langword="null"/>.</returns>
    public string? ParseDolbyVision(string fileName)
    {
        var name = StripExtension(fileName);
        var profileMatch = DoViProfileRegex().Match(name);
        if (profileMatch.Success) return $"DoVi P{profileMatch.Groups[1].Value}";
        if (DolbyVisionRegex().IsMatch(name)) return "DV";
        return null;
    }

    /// <summary>
    /// Parses the audio channel layout (e.g., 5.1, 7.1 Atmos) from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The audio channel layout if found; otherwise, <see langword="null"/>.</returns>
    public string? ParseAudioChannels(string fileName)
    {
        var name = StripExtension(fileName);
        if (Channels71Regex().IsMatch(name))
            return AudioTrueHDRegex().IsMatch(name) ? "7.1 Atmos" : "7.1";
        if (Channels51Regex().IsMatch(name)) return "5.1";
        return null;
    }

    /// <summary>
    /// Parses the bit depth (e.g., 10bit) from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>The bit depth if found; otherwise, <see langword="null"/>.</returns>
    public string? ParseBitDepth(string fileName)
    {
        var name = StripExtension(fileName);
        if (BitDepth10Regex().IsMatch(name)) return "10bit";
        return null;
    }

    /// <summary>
    /// Parses all available release metadata from a media filename.
    /// </summary>
    /// <param name="fileName">The filename to parse.</param>
    /// <returns>A <see cref="ReleaseInfo"/> containing all detected metadata.</returns>
    public ReleaseInfo Parse(string fileName)
    {
        return new ReleaseInfo(
            OriginalFileName: fileName,
            CleanTitle: CleanTitle(fileName),
            SeasonEpisode: ParseSeasonEpisode(fileName),
            Year: ParseYear(fileName),
            Quality: ParseVideoQuality(fileName),
            VideoSource: ParseVideoSource(fileName),
            VideoCodec: ParseVideoCodec(fileName),
            AudioCodec: ParseAudioCodec(fileName),
            ReleaseGroup: ParseReleaseGroup(fileName),
            Language: ParseLanguage(fileName),
            HdrFormat: ParseHdrFormat(fileName),
            DolbyVision: ParseDolbyVision(fileName),
            AudioChannels: ParseAudioChannels(fileName),
            BitDepth: ParseBitDepth(fileName));
    }

    // ────────────────────────────────────────────────────────────────────
    // Helpers
    // ────────────────────────────────────────────────────────────────────

    private static string StripExtension(string fileName)
    {
        // Only strip known media extensions
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext))
            return fileName;

        return KnownExtensions.Contains(ext)
            ? Path.GetFileNameWithoutExtension(fileName)
            : fileName;
    }

    private static bool IsKnownToken(string value)
    {
        return NoiseTokens.Contains(value, StringComparer.OrdinalIgnoreCase);
    }

    private static void SetFirstBoundary(Match match, ref int boundary)
    {
        if (match.Success && match.Index < boundary)
            boundary = match.Index;
    }

    private static void SetBoundary(int index, ref int boundary)
    {
        if (index >= 0 && index < boundary)
            boundary = index;
    }

    private static void SetYearBoundary(string name, Match match, ref int boundary)
    {
        var index = match.Index;
        if (index > 0 && char.IsWhiteSpace(name[index - 1]))
            index--;
        if (index > 0 && name[index - 1] is '(' or '[')
            index--;

        SetBoundary(index, ref boundary);
    }

    private static Match? FindPlausibleYearMatch(string name)
    {
        var latestPlausibleYear = DateTime.UtcNow.Year + 1;
        foreach (var match in YearRegex().Matches(name).Cast<Match>().Reverse())
        {
            var year = int.Parse(match.Groups[1].Value);
            if (year >= 1888 && year <= latestPlausibleYear)
                return match;
        }

        return null;
    }

    private static readonly HashSet<string> KnownExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".mkv", ".mp4", ".avi", ".wmv", ".flv", ".mov", ".m4v",
            ".mpg", ".mpeg", ".ts", ".m2ts", ".vob", ".webm", ".ogv",
            ".srt", ".sub", ".ssa", ".ass", ".idx",
            ".mp3", ".flac", ".ogg", ".m4a", ".wav", ".wma", ".aac",
        };

    private static readonly HashSet<string> NoiseTokens =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "x264", "x265", "h264", "h265", "HEVC", "AVC", "AV1", "VP9",
            "AAC", "AC3", "DTS", "FLAC", "MP3", "TrueHD", "Atmos",
            "720p", "1080p", "2160p", "4K", "UHD", "SD", "480p", "QHD",
            "BluRay", "WEB", "WEBDL", "WEBRip", "HDTV", "DVDRip", "HDRip",
            "REPACK", "PROPER", "INTERNAL", "REMUX", "mkv", "mp4",
            "HDR10", "HDR", "HLG", "DV", "DoVi", "DolbyVision",
            "10bit", "8bit",
        };
}
