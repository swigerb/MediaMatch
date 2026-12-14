using MediaMatch.Application.Services;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;

namespace MediaMatch.Application.Commands;

/// <summary>Combines committed rename results with any requested post-action outcomes.</summary>
public sealed record RenameExecutionResult(
    FileOrganizationResult Organization,
    bool? PostActionsSucceeded = null,
    IReadOnlyList<string>? PostActionWarnings = null)
{
    public IReadOnlyList<string> EffectivePostActionWarnings =>
        PostActionWarnings ?? [];

    public bool OverallSuccess =>
        Organization.Success &&
        (PostActionsSucceeded ?? true);
}

/// <summary>Serializable rename outcome shared by command hosts.</summary>
public sealed record RenameExecutionItem(
    string Original,
    string? NewPath,
    float Confidence,
    bool Success,
    bool RenameSucceeded,
    bool? PostActionsSucceeded,
    IReadOnlyList<string> Warnings,
    bool DryRun,
    IReadOnlyList<MatchIdentity>? Candidates);

/// <summary>Validates and executes rename post-actions for all command hosts.</summary>
public static class RenamePostActionService
{
    public static bool TrySelect(
        string? value,
        bool isDryRun,
        IEnumerable<IPostProcessAction> availableActions,
        out IReadOnlySet<string> selected,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(availableActions);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        selected = names;
        error = null;
        if (value is null)
            return true;

        if (string.IsNullOrWhiteSpace(value))
        {
            error = "--apply requires at least one action name.";
            return false;
        }

        if (isDryRun)
        {
            error = "--apply cannot be used with --dry-run or --action test.";
            return false;
        }

        var known = availableActions
            .ToDictionary(action => action.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var name in value.Split(
                     ',',
                     StringSplitOptions.RemoveEmptyEntries |
                     StringSplitOptions.TrimEntries))
        {
            if (!known.TryGetValue(name, out var action))
            {
                error =
                    $"Unsupported post-action '{name}'. " +
                    $"Supported: {string.Join(", ", known.Keys.Order())}.";
                return false;
            }

            if (!action.IsAvailable)
            {
                error =
                    $"Post-action '{name}' is unavailable. " +
                    "Check its required configuration or tools.";
                return false;
            }

            names.Add(action.Name);
        }

        if (names.Count == 0)
        {
            error = "--apply requires at least one action name.";
            return false;
        }

        return true;
    }

    public static async Task<IReadOnlyList<RenameExecutionResult>> ExecuteAfterApplyAsync(
        IReadOnlyList<FileOrganizationResult> appliedResults,
        IReadOnlySet<string> selected,
        PostProcessPipeline pipeline,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(appliedResults);
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(pipeline);

        var executionResults = new RenameExecutionResult[appliedResults.Count];
        for (var index = 0; index < appliedResults.Count; index++)
        {
            var result = appliedResults[index];
            if (!result.Success || selected.Count == 0)
            {
                executionResults[index] = new RenameExecutionResult(result);
                continue;
            }

            var outcomes = await pipeline
                .ExecuteAsync(result, selected, cancellationToken)
                .ConfigureAwait(false);
            executionResults[index] = ApplyOutcomes(result, outcomes);
        }

        return executionResults;
    }

    public static RenameExecutionResult ApplyOutcomes(
        FileOrganizationResult result,
        IReadOnlyList<PostProcessActionOutcome> outcomes)
    {
        var failures = outcomes
            .Where(outcome => !outcome.Success)
            .Select(outcome =>
                $"Post-action '{outcome.ActionName}' failed or was unavailable.")
            .ToList();
        if (outcomes.Count == 0)
            failures.Add("No requested post-action completed.");

        return new RenameExecutionResult(
            result,
            failures.Count == 0,
            failures);
    }

    public static RenameExecutionItem CreateItem(
        RenameExecutionResult result,
        bool dryRun)
    {
        ArgumentNullException.ThrowIfNull(result);
        var organization = result.Organization;
        var warnings = organization.Warnings
            .Concat(result.EffectivePostActionWarnings)
            .ToArray();
        return new RenameExecutionItem(
            organization.OriginalPath,
            organization.NewPath,
            (float)Math.Round(organization.MatchConfidence, 2),
            result.OverallSuccess,
            organization.Success,
            result.PostActionsSucceeded,
            warnings,
            dryRun,
            organization.Candidates);
    }
}
