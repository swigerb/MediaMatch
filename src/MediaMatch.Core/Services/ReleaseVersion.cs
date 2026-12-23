using System.Globalization;

namespace MediaMatch.Core.Services;

/// <summary>Compares MediaMatch release versions (SemVer 2.0 precedence, build metadata ignored).</summary>
public static class ReleaseVersion
{
    public static string StripMetadata(string version)
    {
        var text = version.Trim().TrimStart('v', 'V');
        var plus = text.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? text : text[..plus];
    }

    /// <summary>Returns a negative value when <paramref name="left"/> precedes <paramref name="right"/>.</summary>
    public static int Compare(string left, string right)
    {
        var (leftCore, leftPre) = Split(StripMetadata(left));
        var (rightCore, rightPre) = Split(StripMetadata(right));
        for (var index = 0; index < Math.Max(leftCore.Length, rightCore.Length); index++)
        {
            var a = index < leftCore.Length ? leftCore[index] : 0;
            var b = index < rightCore.Length ? rightCore[index] : 0;
            if (a != b)
                return a.CompareTo(b);
        }

        if (leftPre.Length == 0 && rightPre.Length == 0)
            return 0;
        if (leftPre.Length == 0)
            return 1;
        if (rightPre.Length == 0)
            return -1;

        for (var index = 0; index < Math.Min(leftPre.Length, rightPre.Length); index++)
        {
            var aNumeric = long.TryParse(leftPre[index], NumberStyles.None, CultureInfo.InvariantCulture, out var a);
            var bNumeric = long.TryParse(rightPre[index], NumberStyles.None, CultureInfo.InvariantCulture, out var b);
            var result = (aNumeric, bNumeric) switch
            {
                (true, true) => a.CompareTo(b),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(leftPre[index], rightPre[index])
            };
            if (result != 0)
                return result;
        }

        return leftPre.Length.CompareTo(rightPre.Length);
    }

    private static (long[] Core, string[] Prerelease) Split(string version)
    {
        var dash = version.IndexOf('-', StringComparison.Ordinal);
        var core = dash < 0 ? version : version[..dash];
        var prerelease = dash < 0 ? [] : version[(dash + 1)..].Split('.');
        var numbers = core
            .Split('.')
            .Select(part => long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0)
            .ToArray();
        return (numbers, prerelease);
    }
}
