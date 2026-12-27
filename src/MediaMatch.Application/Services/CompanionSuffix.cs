namespace MediaMatch.Application.Services;

/// <summary>
/// Recognizes the qualifiers that media servers allow after a video's file name, so a companion
/// such as <c>Movie.en.forced.srt</c> is told apart from another title such as <c>Movie.Returns.srt</c>.
/// </summary>
internal static class CompanionSuffix
{
    private static readonly char[] _separators = ['.', '-', '_', ' ', '(', ')', '[', ']'];

    private static readonly HashSet<string> _languages = CreateSet(
        // ISO 639-1
        """
        aa ab ae af ak am an ar as av ay az ba be bg bi bm bn bo br bs ca ce ch co cr cs cu cv cy da de
        dv dz ee el en eo es et eu fa ff fi fj fo fr fy ga gd gl gn gu gv ha he hi ho hr ht hu hy hz ia
        id ie ig ii ik in io is it iu iw ja jp jv ka kg ki kj kk kl km kn ko kr ks ku kv kw ky la lb lg
        li ln lo lt lu lv mg mh mi mk ml mn mr ms mt my na nb nd ne ng nl nn no nr nv ny oc oj om or os
        pa pi pl ps pt qu rm rn ro ru rw sa sc sd se sg si sk sl sm sn so sq sr ss st su sv sw ta te tg
        th ti tk tl tn to tr ts tt tw ty ug uk ur uz ve vi vo wa wo xh yi yo za zh zu
        """,
        // ISO 639-2 codes and the common variants that subtitle sites use
        """
        afr alb amh ara arm aze baq bel ben bos bre bul bur cat ces chi chs cht cym cze dan deu dut ell
        eng epo esp est eus fas fil fin fra fre geo ger gla gle glg gre guj hat hau heb hin hrv hun hye
        ice ind isl ita jav jpn kan kat kaz khm kin kir kor kur lao lat lav lit ltz mac mal mao mar may
        mkd mlg mlt mon mri msa mul mya nep nld nob nno nor pan per pob pol por pus ron rum run rus sin
        slk slo slv sna som spa sqi srp sun swa swe tam tat tel tgk tgl tha tib tuk tur uig ukr und urd
        uzb vie wel xho yid yor yue zho zul
        """,
        """
        albanian arabic armenian basque belarusian bengali bosnian brazilian bulgarian burmese cantonese
        castellano catalan chinese croatian czech danish dutch english espanol estonian filipino finnish
        flemish french galician georgian german greek hebrew hindi hungarian icelandic indonesian
        italian japanese kannada kazakh khmer korean latin latino latvian lithuanian macedonian malay
        malayalam mandarin marathi mongolian nepali norwegian persian polish portuguese punjabi romanian
        russian serbian sinhala slovak slovenian spanish swahili swedish tagalog tamil telugu thai
        turkish ukrainian urdu uzbek vietnamese welsh
        """);

    private static readonly HashSet<string> _regions = CreateSet(
        "419 ar at au be br ca ch cl cn co cyrl de es fr gb hans hant hk ie in it jp kr latam latn mo mx nl nz pt ro sg tw uk us za");

    private static readonly HashSet<string> _subtitleFlags = CreateSet(
        "cc commentary default dub dubbed forced foreign full hearing hi impaired lyrics sdh signs songs");

    private static readonly HashSet<string> _artwork = CreateSet(
        "back backdrop background banner box boxart cdart characterart clearart clearlogo cover disc discart fanart " +
        "front keyart landscape logo poster square still thumb thumbnail");

    public static bool IsSubtitleQualifier(ReadOnlySpan<char> suffix)
    {
        var known = false;
        foreach (var token in Split(suffix))
        {
            // A number is only a track or copy number once a language or flag came first.
            if (_languages.Contains(token) || _subtitleFlags.Contains(token))
                known = true;
            else if (!IsNumberedTrack(token) && !(known && (_regions.Contains(token) || IsNumber(token))))
                return false;
        }

        return known || Split(suffix).Any(IsNumberedTrack);
    }

    public static bool IsArtworkQualifier(ReadOnlySpan<char> suffix)
    {
        var known = false;
        foreach (var token in Split(suffix))
        {
            if (_artwork.Contains(token.TrimEnd("0123456789".ToCharArray())))
                known = true;
            else if (!IsNumber(token))
                return false;
        }

        return known;
    }

    private static string[] Split(ReadOnlySpan<char> suffix) =>
        suffix.ToString().Split(_separators, StringSplitOptions.RemoveEmptyEntries);

    private static bool IsNumber(string token) => token.Length <= 3 && token.All(char.IsAsciiDigit);

    private static bool IsNumberedTrack(string token) =>
        token.StartsWith("track", StringComparison.OrdinalIgnoreCase) && IsNumber(token["track".Length..]);

    private static HashSet<string> CreateSet(params string[] lists) =>
        lists
            .SelectMany(list => list.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}
