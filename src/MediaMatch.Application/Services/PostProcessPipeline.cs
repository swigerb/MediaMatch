using System.Diagnostics;
using MediaMatch.Core.Models;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Services;

/// <summary>Reports whether one requested post-process action completed.</summary>
/// <param name="ActionName">The stable action name.</param>
/// <param name="Success">Whether the action completed successfully.</param>
/// <param name="Reason">Why the action failed, when it gave a reason meant for the user.</param>
/// <param name="MediaServerFailure">What went wrong at a media server, for hosts that translate it.</param>
public sealed record PostProcessActionOutcome(
    string ActionName,
    bool Success,
    string? Reason = null,
    MediaServerFailure? MediaServerFailure = null);

/// <summary>
/// Executes configured post-processing actions after each successful rename.
/// Individual action failures are caught and logged — one failure doesn't stop others.
/// </summary>
public sealed class PostProcessPipeline
{
    private readonly IReadOnlyList<IPostProcessAction> _actions;
    private readonly ILogger<PostProcessPipeline> _logger;
    private readonly IMutationBoundary? _mutationBoundary;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostProcessPipeline"/> class.
    /// </summary>
    /// <param name="actions">The post-processing actions to execute after each rename.</param>
    /// <param name="logger">Optional logger instance.</param>
    public PostProcessPipeline(
        IEnumerable<IPostProcessAction> actions,
        ILogger<PostProcessPipeline>? logger = null,
        IMutationBoundary? mutationBoundary = null)
    {
        _actions = actions.ToList();
        _logger = logger ?? NullLogger<PostProcessPipeline>.Instance;
        _mutationBoundary = mutationBoundary;
    }

    /// <summary>
    /// Execute all configured and available actions for a rename result.
    /// </summary>
    /// <returns>One outcome for every action selected and processed.</returns>
    public Task<IReadOnlyList<PostProcessActionOutcome>> ExecuteAsync(
        FileOrganizationResult result,
        CancellationToken ct = default) =>
        ExecuteAsync(result, actionFilter: null, ct);

    /// <summary>
    /// Execute specific named actions for a rename result.
    /// </summary>
    /// <returns>One outcome for every filtered action processed.</returns>
    public Task<IReadOnlyList<PostProcessActionOutcome>> ExecuteAsync(
        FileOrganizationResult result,
        IReadOnlySet<string>? actionFilter,
        CancellationToken ct = default) =>
        RunAsync(
            Select(actionFilter),
            (action, token) => action.ExecuteAsync(result, token),
            resultCount: 1,
            ct);

    /// <summary>
    /// Execute the named actions for a whole rename run. Failed results are left alone. Per-file actions run
    /// for each successful result, then each <see cref="IBatchPostProcessAction"/> runs once for all of them.
    /// </summary>
    /// <param name="results">Every result of the run.</param>
    /// <param name="actionFilter">The action names to run, or <see langword="null"/> for all.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>
    /// The outcomes for each result, in the order of <paramref name="results"/>. A batch action's single
    /// outcome is repeated for every successful result. Failed results have no outcomes.
    /// </returns>
    public async Task<IReadOnlyList<IReadOnlyList<PostProcessActionOutcome>>> ExecuteBatchAsync(
        IReadOnlyList<FileOrganizationResult> results,
        IReadOnlySet<string>? actionFilter = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(results);

        var succeeded = results.Where(result => result.Success).ToList();
        if (succeeded.Count == 0)
            return [.. results.Select(_ => (IReadOnlyList<PostProcessActionOutcome>)[])];

        var selected = Select(actionFilter);
        var perFile = selected.Where(action => action is not IBatchPostProcessAction).ToList();
        var perBatch = selected.OfType<IBatchPostProcessAction>().ToList();

        var fileOutcomes = new List<IReadOnlyList<PostProcessActionOutcome>>(succeeded.Count);
        foreach (var result in succeeded)
        {
            fileOutcomes.Add(await RunAsync(
                perFile,
                (action, token) => action.ExecuteAsync(result, token),
                resultCount: 1,
                ct).ConfigureAwait(false));
        }

        var batchOutcomes = await RunAsync(
            perBatch,
            (action, token) => action.ExecuteBatchAsync(succeeded, token),
            succeeded.Count,
            ct).ConfigureAwait(false);

        var next = 0;
        return
        [
            .. results.Select(result => result.Success
                ? (IReadOnlyList<PostProcessActionOutcome>)[.. fileOutcomes[next++], .. batchOutcomes]
                : [])
        ];
    }

    private List<IPostProcessAction> Select(IReadOnlySet<string>? actionFilter) =>
        _actions
            .Where(action => actionFilter is null || actionFilter.Contains(action.Name))
            .ToList();

    private async Task<IReadOnlyList<PostProcessActionOutcome>> RunAsync<TAction>(
        IReadOnlyList<TAction> actions,
        Func<TAction, CancellationToken, Task> execute,
        int resultCount,
        CancellationToken ct)
        where TAction : IPostProcessAction
    {
        if (actions.Count == 0)
            return [];

        return _mutationBoundary is null
            ? await RunCoreAsync(actions, execute, resultCount, ct).ConfigureAwait(false)
            : await _mutationBoundary.ExecuteAsync(
                token => RunCoreAsync(actions, execute, resultCount, token),
                ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<PostProcessActionOutcome>> RunCoreAsync<TAction>(
        IReadOnlyList<TAction> actions,
        Func<TAction, CancellationToken, Task> execute,
        int resultCount,
        CancellationToken ct)
        where TAction : IPostProcessAction
    {
        var outcomes = new List<PostProcessActionOutcome>();
        foreach (var action in actions)
        {
            ct.ThrowIfCancellationRequested();

            if (!action.IsAvailable)
            {
                _logger.LogDebug("Post-process action {Action} is not available, skipping", action.Name);
                outcomes.Add(new(action.Name, false));
                continue;
            }

            using var activity = MediaMatchTelemetry.Source.StartActivity(
                $"mediamatch.postprocess.{action.Name}");

            try
            {
                _logger.LogInformation("Running post-process action: {Action}", action.Name);
                await execute(action, ct).ConfigureAwait(false);
                MediaMatchTelemetry.SetTag(activity, "result.count", resultCount);
                outcomes.Add(new(action.Name, true));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Post-process action {Action} failed", action.Name);
                MediaMatchTelemetry.SetTag(activity, "result.count", 0);
                var failure = ex as PostProcessActionException;
                outcomes.Add(new(action.Name, false, failure?.Message, failure?.MediaServerFailure));
                // Continue to next action — don't stop pipeline
            }
        }

        return outcomes;
    }
}
