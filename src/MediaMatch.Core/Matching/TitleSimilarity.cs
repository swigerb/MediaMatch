using System.Text.RegularExpressions;

namespace MediaMatch.Core.Matching;

/// <summary>Computes normalized title similarity using longest common subsequence scoring.</summary>
public static partial class TitleSimilarity
{
    [GeneratedRegex(@"[\p{P}\p{S}]+", RegexOptions.Compiled)]
    private static partial Regex PunctuationPattern();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex WhitespacePattern();

    /// <summary>Returns the strongest normalized similarity across the candidate titles.</summary>
    public static float Compare(string expected, params string?[] candidates)
    {
        if (string.IsNullOrWhiteSpace(expected))
            return 0f;

        var normalizedExpected = Normalize(expected);
        if (normalizedExpected.Length == 0)
            return 0f;

        return candidates
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate))
            .Select(candidate => Normalize(candidate!))
            .Where(candidate => candidate.Length > 0)
            .Select(candidate => normalizedExpected.Equals(
                candidate,
                StringComparison.Ordinal)
                ? 1f
                : GetSimilarity(normalizedExpected, candidate))
            .DefaultIfEmpty(0f)
            .Max();
    }

    private static float GetSimilarity(string left, string right)
    {
        if (left.Length == 0 || right.Length == 0)
            return 0f;

        var commonLength = LongestCommonSubsequenceLength(left, right);
        return 2f * commonLength / (left.Length + right.Length);
    }

    private static int LongestCommonSubsequenceLength(
        ReadOnlySpan<char> left,
        ReadOnlySpan<char> right)
    {
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var i = 1; i <= left.Length; i++)
        {
            for (var j = 1; j <= right.Length; j++)
            {
                current[j] = left[i - 1] == right[j - 1]
                    ? previous[j - 1] + 1
                    : Math.Max(previous[j], current[j - 1]);
            }

            (previous, current) = (current, previous);
            Array.Clear(current);
        }

        return previous[right.Length];
    }

    /// <summary>Normalizes a title for punctuation-insensitive identity comparison.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var result = value.ToLowerInvariant();
        result = PunctuationPattern().Replace(result, " ");
        result = WhitespacePattern().Replace(result, " ");
        return result.Trim();
    }
}
