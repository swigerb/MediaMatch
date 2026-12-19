using System.Collections.Concurrent;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;

namespace MediaMatch.Application.Services;

/// <summary>
/// Revalidates saved reviewed-plan source fingerprints inside the apply workflow.
/// </summary>
public sealed class ReviewedPlanExecutionGuard
{
    private readonly IChecksumService _checksumService;
    private readonly ConcurrentDictionary<Guid, ExecutionSnapshot> _snapshots = new();

    /// <summary>
    /// Initializes a reviewed-plan execution guard.
    /// </summary>
    /// <param name="checksumService">Checksum service used for source validation.</param>
    public ReviewedPlanExecutionGuard(IChecksumService checksumService)
    {
        ArgumentNullException.ThrowIfNull(checksumService);
        _checksumService = checksumService;
    }

    internal IDisposable Register(
        FileOrganizationPlan plan,
        IReadOnlyDictionary<string, string> sourceHashes)
    {
        var snapshot = new ExecutionSnapshot(sourceHashes);
        _snapshots[plan.Id] = snapshot;
        return new Registration(this, plan.Id, snapshot);
    }

    /// <summary>
    /// Revalidates all registered source fingerprints when an executor needs an explicit preflight.
    /// </summary>
    /// <param name="plan">Plan about to be executed.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task ValidateAsync(
        FileOrganizationPlan plan,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!_snapshots.TryGetValue(plan.Id, out var snapshot))
            return;

        foreach (var item in plan.Items)
        {
            ct.ThrowIfCancellationRequested();
            await ValidateItemAsync(snapshot, item, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Revalidates one registered source immediately before its mutation.
    /// </summary>
    /// <param name="plan">Plan currently being executed.</param>
    /// <param name="item">Item about to be mutated.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task ValidateItemAsync(
        FileOrganizationPlan plan,
        FileOrganizationResult item,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(item);
        if (_snapshots.TryGetValue(plan.Id, out var snapshot))
            await ValidateItemAsync(snapshot, item, ct).ConfigureAwait(false);
    }

    private async Task ValidateItemAsync(
        ExecutionSnapshot snapshot,
        FileOrganizationResult item,
        CancellationToken ct)
    {
        if (!snapshot.SourceHashes.TryGetValue(item.OriginalPath, out var expectedHash) ||
            !File.Exists(item.OriginalPath))
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed source is missing: {item.OriginalPath}");
        }

        var currentHash = await _checksumService
            .ComputeAsync(item.OriginalPath, ChecksumAlgorithm.Sha256, ct: ct)
            .ConfigureAwait(false);
        if (!string.Equals(currentHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed source changed after plan approval: {item.OriginalPath}");
        }

        if (item.ConflictResolution != Core.Enums.ConflictResolution.Replace)
            return;

        if (string.IsNullOrWhiteSpace(item.ExistingDestinationSha256) ||
            item.NewPath is null ||
            !File.Exists(item.NewPath))
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed replacement destination is missing: {item.NewPath}");
        }

        var destinationHash = await _checksumService
            .ComputeAsync(item.NewPath, ChecksumAlgorithm.Sha256, ct: ct)
            .ConfigureAwait(false);
        if (!string.Equals(
                destinationHash,
                item.ExistingDestinationSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed replacement destination changed: {item.NewPath}");
        }
    }

    private void Unregister(Guid planId, ExecutionSnapshot snapshot)
    {
        if (_snapshots.TryGetValue(planId, out var current) &&
            ReferenceEquals(current, snapshot))
        {
            _snapshots.TryRemove(new KeyValuePair<Guid, ExecutionSnapshot>(planId, snapshot));
        }
    }

    private sealed record ExecutionSnapshot(
        IReadOnlyDictionary<string, string> SourceHashes);

    private sealed class Registration(
        ReviewedPlanExecutionGuard owner,
        Guid planId,
        ExecutionSnapshot snapshot) : IDisposable
    {
        public void Dispose() => owner.Unregister(planId, snapshot);
    }
}
