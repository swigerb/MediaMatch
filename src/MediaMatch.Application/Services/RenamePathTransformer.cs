using System.Text.RegularExpressions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Services;

public sealed record RenamePathTransformOptions(
    bool Lowercase = false,
    bool SceneStyle = false,
    IReadOnlyList<ReplacementRule>? ReplacementsAfter = null);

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
        return ApplyReplacementRulePairs(
            value,
            replacements.Select(ReplacementRule.Parse).ToArray());
    }

    /// <summary>Applies ordered, bounded structured replacement rules.</summary>
    public static string ApplyReplacementRulePairs(
        string value,
        IReadOnlyList<ReplacementRule> replacements)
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
            .Select(item => Transform(plan.RootFor(item), item, options))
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
            try
            {
                var parsed = ReplacementRule.Parse(rule);
                if (ValidateReplacementRulePair(parsed) is { } error)
                    errors.Add(error);
            }
            catch (ArgumentException ex)
            {
                errors.Add(ex.Message);
            }
        }

        return errors;
    }

    /// <summary>Validates replacement search expressions in a structured list.</summary>
    public static IReadOnlyList<string> ValidateReplacementRules(
        IReadOnlyList<ReplacementRule> rules) =>
        ValidateReplacementRulePairs(rules);

    /// <summary>Validates structured replacement search expressions.</summary>
    public static IReadOnlyList<string> ValidateReplacementRulePairs(
        IReadOnlyList<ReplacementRule> rules)
    {
        var errors = new List<string>();
        foreach (var rule in rules)
        {
            if (ValidateReplacementRulePair(rule) is { } error)
                errors.Add(error);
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
                item.UnitId,
                OutputRoot: item.OutputRoot);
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
        stem = ApplyReplacements(
            stem,
            options.ReplacementsAfter ?? Array.Empty<ReplacementRule>());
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
        IReadOnlyList<ReplacementRule> replacements)
    {
        var transformed = value;
        foreach (var replacement in replacements)
        {
            transformed = Regex.Replace(
                transformed,
                replacement.Search,
                replacement.Replace,
                RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
        }

        return transformed;
    }

    private static string? ValidateReplacementRulePair(ReplacementRule rule)
    {
        var display = rule.ToDelimitedString();
        try
        {
            _ = new Regex(
                rule.Search,
                RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
            return null;
        }
        catch (ArgumentException ex)
        {
            return $"Invalid replacement expression '{display}': {ex.Message}";
        }
    }
}
