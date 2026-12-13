using System.Text.RegularExpressions;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Services;

public sealed record RenamePathTransformOptions(
    bool Lowercase = false,
    bool SceneStyle = false,
    IReadOnlyList<string>? ReplacementsAfter = null);

public static class RenamePathTransformer
{
    public static string ApplyBeforeTemplate(
        string pattern,
        IReadOnlyList<string> replacements)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        return ApplyReplacementRules(pattern, replacements);
    }

    /// <summary>Applies ordered, bounded regular-expression replacement rules.</summary>
    public static string ApplyReplacementRules(
        string value,
        IReadOnlyList<string> replacements)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(replacements);
        return ApplyReplacements(value, replacements);
    }

    public static FileOrganizationPlan Apply(
        FileOrganizationPlan plan,
        RenamePathTransformOptions options)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Lowercase &&
            !options.SceneStyle &&
            (options.ReplacementsAfter?.Count ?? 0) == 0)
        {
            return plan;
        }

        var items = plan.Items
            .Select(item => Transform(plan.OutputRoot, item, options))
            .ToArray();
        return new FileOrganizationPlan(
            plan.Id,
            plan.OutputRoot,
            plan.Action,
            items);
    }

    public static IReadOnlyList<string> ValidateReplacementRules(
        IReadOnlyList<string> rules)
    {
        var errors = new List<string>();
        foreach (var rule in rules)
        {
            var separator = rule.IndexOf('=');
            if (separator < 1)
            {
                errors.Add($"Replacement '{rule}' must use SEARCH=REPLACEMENT syntax.");
                continue;
            }

            try
            {
                _ = new Regex(
                    rule[..separator],
                    RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException ex)
            {
                errors.Add($"Invalid replacement expression '{rule[..separator]}': {ex.Message}");
            }
        }

        return errors;
    }

    private static FileOrganizationResult Transform(
        string outputRoot,
        FileOrganizationResult item,
        RenamePathTransformOptions options)
    {
        if (!item.Success || string.IsNullOrWhiteSpace(item.NewPath))
            return item;

        var relative = Path.GetRelativePath(outputRoot, item.NewPath);
        var transformed = relative
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Select(segment => TransformSegment(segment, options))
            .ToArray();
        if (transformed.Any(string.IsNullOrWhiteSpace))
            return FileOrganizationResult.Failed(
                item.OriginalPath,
                "Naming options produced an empty path segment.");

        var destination = Path.Combine([outputRoot, .. transformed]);
        if (!DestinationPathSafety.TryCreateDestination(
                outputRoot,
                Path.GetRelativePath(outputRoot, destination),
                out var safeDestination,
                out var error))
        {
            return new FileOrganizationResult(
                item.OriginalPath,
                destination,
                item.MatchConfidence,
                item.MediaType,
                [error],
                Success: false,
                item.Identity,
                item.Candidates,
                item.UnitId);
        }

        return item with { NewPath = safeDestination };
    }

    private static string TransformSegment(
        string segment,
        RenamePathTransformOptions options)
    {
        var extension = Path.GetExtension(segment);
        var stem = extension.Length > 0
            ? segment[..^extension.Length]
            : segment;
        stem = ApplyReplacements(stem, options.ReplacementsAfter ?? []);
        if (options.SceneStyle)
        {
            stem = Regex.Replace(
                    stem,
                    "[^A-Za-z0-9]+",
                    ".",
                    RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1))
                .Trim('.');
        }

        if (options.Lowercase)
        {
            stem = stem.ToLowerInvariant();
            extension = extension.ToLowerInvariant();
        }

        return stem + extension;
    }

    private static string ApplyReplacements(
        string value,
        IReadOnlyList<string> replacements)
    {
        var transformed = value;
        foreach (var replacement in replacements)
        {
            var separator = replacement.IndexOf('=');
            if (separator < 1)
                throw new ArgumentException(
                    $"Replacement '{replacement}' must use SEARCH=REPLACEMENT syntax.",
                    nameof(replacements));
            transformed = Regex.Replace(
                transformed,
                replacement[..separator],
                replacement[(separator + 1)..],
                RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
        }

        return transformed;
    }
}
