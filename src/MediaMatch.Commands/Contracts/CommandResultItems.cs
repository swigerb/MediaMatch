using MediaMatch.Application.Matching;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;

namespace MediaMatch.Commands;

public sealed record CommandMatchItem(
    string File,
    string Path,
    string Type,
    string MediaType,
    double Confidence,
    string? Title,
    int? Season,
    int? Episode,
    int? Year,
    string? Provider,
    string? ProviderId,
    string? MatchIdentity,
    bool Matched,
    bool IsMatch,
    bool IsAmbiguous,
    bool ApplyReady,
    bool IsApplyReady,
    IReadOnlyList<MatchIdentity> Candidates)
{
    public static CommandMatchItem Create(
        MediaAnalysisResult analysis,
        MatchResult? match,
        int hits)
    {
        var identity = match is null ? null : Core.Models.MatchIdentity.From(match);
        return new(
            analysis.FilePath,
            analysis.FilePath,
            analysis.MediaType.ToString(),
            (match?.MediaType ?? analysis.MediaType).ToString(),
            Math.Round(analysis.Confidence, 2),
            analysis.CleanTitle,
            analysis.Season,
            analysis.Episode,
            identity?.Year ?? analysis.Year,
            identity?.ProviderSource,
            identity?.ProviderId,
            identity?.DisplayText,
            match?.IsMatch ?? false,
            match?.IsMatch ?? false,
            match?.IsAmbiguous ?? false,
            match?.IsApplyReady ?? false,
            match?.IsApplyReady ?? false,
            match?.Candidates?.Take(hits).ToArray() ?? []);
    }
}

public sealed record CommandSubtitleItem(
    string Name,
    string Language,
    string Format,
    string? Provider,
    long? Downloads)
{
    public int? FileId { get; init; }

    public bool ExactMatch { get; init; }

    // The OpenSubtitles descriptor stores a numeric file ID, not a public download link.
    internal static int? OpenSubtitlesFileId(SubtitleDescriptor subtitle) =>
        string.Equals(subtitle.ProviderName, "OpenSubtitles", StringComparison.OrdinalIgnoreCase) &&
        int.TryParse(subtitle.DownloadUrl, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    public static CommandSubtitleItem Create(SubtitleDescriptor subtitle) =>
        new(
            subtitle.Name,
            subtitle.Language,
            subtitle.Format.ToString(),
            subtitle.ProviderName,
            subtitle.Downloads)
            {
                FileId = OpenSubtitlesFileId(subtitle),
                ExactMatch = subtitle.IsExactMatch
            };
}

public sealed record CommandUndoItem(
    Guid EntryId,
    Guid? SessionId,
    string Original,
    string NewPath,
    string Action,
    string MediaType,
    string State,
    DateTimeOffset Timestamp,
    bool Preview,
    bool Applied,
    bool? Succeeded,
    string? Message)
{
    public static CommandUndoItem PreviewEntry(UndoEntry entry) =>
        Create(entry, preview: true, applied: false, succeeded: null, message: null);

    public static CommandUndoItem AppliedEntry(
        UndoEntry entry,
        bool succeeded,
        string message) =>
        Create(entry, preview: false, applied: true, succeeded, message);

    public static CommandUndoItem PreflightFailure(
        UndoEntry entry,
        string message) =>
        Create(entry, preview: false, applied: false, succeeded: false, message);

    public static CommandUndoItem AppliedEntry(
        UndoEntry entry,
        UndoEntryResult result) =>
        AppliedEntry(entry, result.Success, result.Reason);

    private static CommandUndoItem Create(
        UndoEntry entry,
        bool preview,
        bool applied,
        bool? succeeded,
        string? message) =>
        new(
            entry.EntryId,
            entry.SessionId == Guid.Empty ? null : entry.SessionId,
            entry.OriginalPath,
            entry.NewPath,
            entry.Action.ToString(),
            entry.MediaType.ToString(),
            entry.State.ToString(),
            entry.Timestamp,
            preview,
            applied,
            succeeded,
            message);
}
