using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Compares song, artist and album names that different people typed.</summary>
internal static partial class MusicText
{
    /// <summary>
    /// Reduces a name to its lowercase letters and digits, without accents, a leading "The" or a remaster note.
    /// </summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var text = LeadingArticleRegex().Replace(RemasterRegex().Replace(value, " "), string.Empty);
        var result = new StringBuilder(text.Length);
        foreach (var character in text.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(character))
                result.Append(char.ToLower(character, CultureInfo.InvariantCulture));
        }

        return result.ToString();
    }

    [GeneratedRegex(@"[(\[][^)\]]*remaster[^)\]]*[)\]]|\s-\s[^-]*remaster.*$", RegexOptions.IgnoreCase)]
    private static partial Regex RemasterRegex();

    [GeneratedRegex(@"^\s*the\s+(?=\S)", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingArticleRegex();
}
