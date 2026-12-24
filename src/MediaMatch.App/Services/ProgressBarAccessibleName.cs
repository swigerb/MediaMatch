namespace MediaMatch.App.Services;

/// <summary>
/// Separates the state prefix WinUI adds to a progress bar's automation name ("Busy", "Paused",
/// "Error") from the author's name; WinUI concatenates them without a separator.
/// </summary>
internal static class ProgressBarAccessibleName
{
    public static string Separate(string? peerName, string? authoredName)
    {
        var name = peerName ?? string.Empty;
        if (string.IsNullOrEmpty(authoredName) ||
            name.Length <= authoredName.Length ||
            !name.EndsWith(authoredName, StringComparison.Ordinal))
        {
            return name;
        }

        var prefix = name[..^authoredName.Length].TrimEnd();
        if (prefix.Length == 0)
            return authoredName;

        return char.IsPunctuation(prefix[^1])
            ? $"{prefix} {authoredName}"
            : $"{prefix}, {authoredName}";
    }
}
