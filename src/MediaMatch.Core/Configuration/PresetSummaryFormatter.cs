using MediaMatch.Core.Enums;

namespace MediaMatch.Core.Configuration;

public static class PresetSummaryFormatter
{
    public static string Format(
        string? inputFolder,
        string? outputFolder,
        string? datasource,
        string? keyboardShortcut,
        RenameAction renameAction,
        bool inPlace = false)
    {
        var input = string.IsNullOrWhiteSpace(inputFolder)
            ? "current folder"
            : inputFolder.Trim();
        var output = !string.IsNullOrWhiteSpace(outputFolder)
            ? outputFolder.Trim()
            : inPlace
                ? "in place"
                : "Default output folders";
        var shortcut = string.IsNullOrWhiteSpace(keyboardShortcut)
            ? "none"
            : keyboardShortcut.Trim();

        return $"Input: {input} · Datasource: {GetDatasourceLabel(datasource)} · Output: {output} · Action: {GetActionLabel(renameAction)} · Shortcut: {shortcut}";
    }

    public static string GetDatasourceLabel(string? datasource) =>
        datasource?.Trim().ToLowerInvariant() switch
        {
            null or "" or "auto" => "Automatic",
            "tvmaze" => "TVmaze",
            "tmdb_tv" => "TMDB - TV",
            "tvdb" => "TheTVDB",
            "omdb_tv" => "OMDb - TV",
            "imdb-local" => "Local IMDb Index",
            "wikidata" => "Wikidata",
            "tmdb" or "themoviedb" => "TMDB - Movies",
            "omdb" => "OMDb - Movies",
            "anilist" => "AniList",
            "jikan" => "Jikan",
            _ => datasource!.Trim()
        };

    public static string GetActionLabel(RenameAction action) =>
        action switch
        {
            RenameAction.Move => "Move",
            RenameAction.Copy => "Copy",
            RenameAction.Reflink => "Keep link",
            RenameAction.Symlink => "Symbolic link",
            RenameAction.Hardlink => "Hard link",
            _ => action.ToString()
        };
}
