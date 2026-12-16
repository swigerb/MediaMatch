namespace MediaMatch.Core.Providers;

/// <summary>Validates canonical IMDb title IDs.</summary>
public static class ImdbProviderId
{
    /// <summary>Returns whether the value is a canonical IMDb title ID.</summary>
    public static bool IsCanonical(string? value) =>
        value is not null &&
        IsWellFormed(value) &&
        value.StartsWith("tt", StringComparison.Ordinal);

    /// <summary>Returns whether the value can be normalized as an IMDb title ID.</summary>
    public static bool IsWellFormed(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed is { Length: >= 9 } &&
            trimmed.StartsWith("tt", StringComparison.OrdinalIgnoreCase) &&
            trimmed.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    /// <summary>Returns a canonical IMDb title ID.</summary>
    public static string Normalize(string value) =>
        "tt" + value.Trim()[2..];
}
