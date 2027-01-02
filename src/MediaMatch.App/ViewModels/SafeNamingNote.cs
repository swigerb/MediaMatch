using System.Text.RegularExpressions;
using MediaMatch.Application.Services;

namespace MediaMatch.App.ViewModels;

/// <summary>
/// Explains safe file naming adjustments in plain words: the original value, the new value and why it changed.
/// </summary>
internal static partial class SafeNamingNote
{
    private const string InvalidCharacters = "<>:\"/\\|?*";

    // The sanitizer appends "-" to a reserved device name, before any extension.
    [GeneratedRegex(
        @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])-(?:\..*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedNameWithSuffix();

    /// <summary>Returns the details of every adjustment in <paramref name="warnings"/>, or an empty string when there is none.</summary>
    public static string Details(IEnumerable<string> warnings)
    {
        var blocks = new List<string>();
        foreach (var warning in warnings)
        {
            if (!SafeNamingAdjustment.TryParse(warning, out var field, out var original, out var adjusted))
                continue;

            var lines = new List<string>
            {
                UiText.Format("ReviewSafeNameChanged", UiText.Get(ExpressionEditorViewModel.AdjustedFieldKey(field))),
                UiText.Format("ReviewSafeNameOriginal", original),
                UiText.Format("ReviewSafeNameNew", adjusted)
            };
            lines.AddRange(Reasons(original, adjusted).Select(reason => UiText.Format("ReviewSafeNameWhy", reason)));
            blocks.Add(string.Join(Environment.NewLine, lines));
        }

        if (blocks.Count == 0)
            return string.Empty;

        blocks.Add(UiText.Get("ReviewSafeNameInfo"));
        return string.Join(Environment.NewLine + Environment.NewLine, blocks);
    }

    /// <summary>Returns one plain reason for each rule that changed <paramref name="original"/>.</summary>
    internal static IReadOnlyList<string> Reasons(string original, string adjusted)
    {
        var reasons = new List<string>();
        if (original.Any(ch => ch < 32 || InvalidCharacters.Contains(ch)))
            reasons.Add(UiText.Get("ReviewSafeNameReasonCharacters"));
        if (original.EndsWith('.') || original.EndsWith(' '))
            reasons.Add(UiText.Get("ReviewSafeNameReasonEnd"));
        if (ReservedNameWithSuffix().IsMatch(adjusted))
            reasons.Add(UiText.Get("ReviewSafeNameReasonReserved"));
        if (reasons.Count == 0)
            reasons.Add(UiText.Get("ReviewSafeNameReasonCharacters"));
        return reasons;
    }
}
