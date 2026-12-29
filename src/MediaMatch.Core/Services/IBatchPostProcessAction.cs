using MediaMatch.Core.Models;

namespace MediaMatch.Core.Services;

/// <summary>
/// Post-processing action that covers a whole rename run at once, such as a media server refresh.
/// It runs one time, after every file in the run is done.
/// </summary>
public interface IBatchPostProcessAction : IPostProcessAction
{
    /// <summary>
    /// Execute the action once for all completed renames of a run.
    /// </summary>
    /// <param name="results">The successful results of the run.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <exception cref="PostProcessActionException">The action did not complete.</exception>
    Task ExecuteBatchAsync(IReadOnlyList<FileOrganizationResult> results, CancellationToken ct = default);
}
