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
    public static CommandSubtitleItem Create(SubtitleDescriptor subtitle) =>
        new(
            subtitle.Name,
            subtitle.Language,
            subtitle.Format.ToString(),
            subtitle.ProviderName,
            subtitle.Downloads);
}
