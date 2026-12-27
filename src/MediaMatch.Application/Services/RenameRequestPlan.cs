using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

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
    MediaType MediaType, string Pattern, string OutputRoot, bool InPlace);

public sealed record RenameRequestPlan(IReadOnlyDictionary<string, RenameTarget> Targets, string WorkingDirectory)
{
    /// <summary>Creates the one destination routing shared by preview, apply and saved plans.</summary>
    public RenameDestinations CreateDestinations() => new(this);
}

/// <summary>
/// Routes each file of one reviewed plan to its own output root. Files that share the plan's
/// root carry no root of their own, so single-root plans stay unchanged.
/// </summary>
public sealed class RenameDestinations
{
    private readonly IReadOnlyDictionary<string, RenameTarget> _targets;
    private readonly bool _allInPlace;

    internal RenameDestinations(RenameRequestPlan plan)
    {
        _targets = plan.Targets;
        _allInPlace = _targets.Values.All(target => target.InPlace);
        OutputRoot = _allInPlace
            ? RenamePlanDestinationNormalizer.GetCommonSourceRoot(
                _targets.Keys.Select(path => Path.GetFullPath(path, plan.WorkingDirectory)))
            : _targets.Values.First(target => !target.InPlace).OutputRoot;
    }

    /// <summary>Gets the plan's root, which applies to every item without its own root.</summary>
    public string OutputRoot { get; }

    /// <summary>Returns the root used to preview one requested file.</summary>
    public string RootFor(string path) => _targets[path].OutputRoot;

    /// <summary>Routes every item in a plan to its own root.</summary>
    public FileOrganizationPlan Resolve(FileOrganizationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan with { OutputRoot = OutputRoot, Items = plan.Items.Select(Resolve).ToArray() };
    }

    /// <summary>
    /// Assigns one previewed item its root and keeps an in-place item beside its source.
    /// A companion follows the video that owns it.
    /// </summary>
    public FileOrganizationResult Resolve(FileOrganizationResult item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_allInPlace)
            return RenamePlanDestinationNormalizer.NormalizeInPlace(OutputRoot, item);

        if (!_targets.TryGetValue(item.OriginalPath, out var target) &&
            (CompanionFileMatcher.FindOwningPrimary(item.OriginalPath, _targets.Keys) is not { } primary ||
             !_targets.TryGetValue(primary, out target)))
        {
            return item;
        }

        if (target.InPlace)
        {
            var folder = Path.TrimEndingDirectorySeparator(
                Path.GetDirectoryName(Path.GetFullPath(item.OriginalPath)) ?? target.OutputRoot);
            return RenamePlanDestinationNormalizer.NormalizeInPlace(folder, item) with { OutputRoot = folder };
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return item with
        {
            OutputRoot = comparer.Equals(target.OutputRoot, OutputRoot) ? null : target.OutputRoot
        };
    }
}
