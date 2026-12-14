namespace MediaMatch.Core.Providers;

/// <summary>Validates and normalizes Wikidata entity IDs.</summary>
public static class WikidataProviderId
{
    /// <summary>Returns whether the value is a canonical Wikidata QID.</summary>
    public static bool IsCanonical(string? value) =>
        IsWellFormed(value) && value![0] == 'Q';

    /// <summary>Returns whether the value has the Wikidata QID namespace and a positive ID.</summary>
    public static bool IsWellFormed(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length < 2 ||
            value[0] is not ('Q' or 'q') ||
            value[1] is < '1' or > '9')
        {
            return false;
        }

        return value.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    /// <summary>Normalizes a well-formed Wikidata QID to its uppercase canonical form.</summary>
    public static string Normalize(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!IsWellFormed(value))
            throw new ArgumentException("Value must be a Wikidata QID.", nameof(value));

        return $"Q{value.AsSpan(1)}";
    }
}
