using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;

namespace MediaMatch.Application.Services;

public interface IRenameRequestPlanner
{
    RenameRequestPlan Plan(AppSettings settings, IReadOnlyList<string> files, RenameRequestOptions options);
}

public sealed record RenameRequestOptions(
    PresetDefinitionSettings? Preset = null,
    MediaType? MediaType = null,
    string? Pattern = null,
    string? MovieFormat = null,
    string? EpisodeFormat = null,
    string? OutputRoot = null,
    string? MovieOutputRoot = null,
    string? EpisodeOutputRoot = null,
    string? WorkingDirectory = null)
{
    public static MatchingOptions Matching(
        MediaType mediaType,
        MatchSelection? selection,
        IReadOnlyList<ReplacementRule> replacements,
        int? hits) =>
        new(mediaType == Core.Enums.MediaType.Unknown ? null : mediaType, selection,
            parsedMetadata: new ParsedMetadataTransformOptions(replacements),
            maxCandidates: hits) { DeferCompanionExpansion = true };
}

public sealed record RenameTarget(
    MediaType MediaType, string Pattern, string OutputRoot, bool InPlace, bool ExplicitOutput);

public sealed record RenameRequestPlan(IReadOnlyDictionary<string, RenameTarget> Targets, string WorkingDirectory)
{
    // Independent previews may have different roots; a reviewed mutation must never widen its authority.
    public (string OutputRoot, bool InPlace) RequireSingleDestination()
    {
        if (Targets.Values.All(target => target.InPlace))
            return (RenamePlanDestinationNormalizer.GetCommonSourceRoot(
                Targets.Keys.Select(path => Path.GetFullPath(path, WorkingDirectory))), true);

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var first = Targets.Values.First();
        if (Targets.Values.Any(target => target.InPlace || target.ExplicitOutput != first.ExplicitOutput ||
            !comparer.Equals(target.OutputRoot, first.OutputRoot)))
            throw new InvalidOperationException(
                "Movies and TV files require different output roots. Select a preset output folder, specify --output or process each media type separately.");
        return (first.OutputRoot, false);
    }
}
