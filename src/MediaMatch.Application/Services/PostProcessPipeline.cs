using System.Diagnostics;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Services;

/// <summary>Reports whether one requested post-process action completed.</summary>
/// <param name="ActionName">The stable action name.</param>
/// <param name="Success">Whether the action completed successfully.</param>
public sealed record PostProcessActionOutcome(string ActionName, bool Success);

/// <summary>
/// Executes configured post-processing actions after each successful rename.
/// Individual action failures are caught and logged — one failure doesn't stop others.
/// </summary>
public sealed class PostProcessPipeline
{
    private static readonly ActivitySource ActivitySrc = new("MediaMatch", "0.1.0");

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
        _mutationBoundary is null
            ? ExecuteCoreAsync(result, actionFilter, ct)
            : _mutationBoundary.ExecuteAsync(
                token => ExecuteCoreAsync(result, actionFilter, token),
                ct);

    private async Task<IReadOnlyList<PostProcessActionOutcome>> ExecuteCoreAsync(
        FileOrganizationResult result,
        IReadOnlySet<string>? actionFilter,
        CancellationToken ct)
    {
        var outcomes = new List<PostProcessActionOutcome>();
        foreach (var action in _actions)
        {
            ct.ThrowIfCancellationRequested();

            // Filter by name if specified
            if (actionFilter is not null && !actionFilter.Contains(action.Name))
                continue;

            if (!action.IsAvailable)
            {
                _logger.LogDebug("Post-process action {Action} is not available, skipping", action.Name);
                outcomes.Add(new(action.Name, false));
                continue;
            }

            using var activity = ActivitySrc.StartActivity($"mediamatch.postprocess.{action.Name}");
            activity?.SetTag("mediamatch.action", action.Name);
            activity?.SetTag("mediamatch.file", result.NewPath ?? result.OriginalPath);

            try
            {
                _logger.LogInformation("Running post-process action: {Action}", action.Name);
                await action.ExecuteAsync(result, ct).ConfigureAwait(false);
                activity?.SetTag("mediamatch.action.success", true);
                outcomes.Add(new(action.Name, true));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Post-process action {Action} failed", action.Name);
                activity?.SetTag("mediamatch.action.success", false);
                activity?.SetTag("mediamatch.action.error", ex.Message);
                outcomes.Add(new(action.Name, false));
                // Continue to next action — don't stop pipeline
            }
        }

        return outcomes;
    }
}
