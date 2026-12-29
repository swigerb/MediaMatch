using MediaMatch.Core.Models;

namespace MediaMatch.Application.Pipeline;

/// <summary>
/// One preview that spans several calls, because files with another naming pattern or destination
/// need a call of their own. The calls share one limit on files in progress and one progress receiver.
/// </summary>
/// <param name="progress">
/// Receives each file's preview as soon as it is ready, from any thread and in any order. The previews
/// have no companions, conflict checks or validation yet, so they are for display only.
/// </param>
public sealed class PreviewBatch(IProgress<FileOrganizationResult>? progress = null)
{
    /// <summary>
    /// Files in progress at once. Each file sends one request at a time, so this also bounds how many
    /// requests wait in a provider's rate limiter, and how many ffprobe processes run.
    /// </summary>
    internal const int MaxConcurrentFiles = 4;

    private readonly SemaphoreSlim _slots = new(MaxConcurrentFiles, MaxConcurrentFiles);

    /// <summary>
    /// Starts a preview for every group and returns the results in group order. A failure cancels the
    /// other groups, and the call returns only after all of them have ended.
    /// </summary>
    public static async Task<IReadOnlyList<TResult>> PreviewGroupsAsync<TGroup, TResult>(
        IEnumerable<TGroup> groups,
        Func<TGroup, CancellationToken, Task<TResult>> preview,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(preview);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        return await Task.WhenAll(groups.Select(PreviewAsync).ToArray()).ConfigureAwait(false);

        async Task<TResult> PreviewAsync(TGroup group)
        {
            try
            {
                stop.Token.ThrowIfCancellationRequested();
                return await preview(group, stop.Token).ConfigureAwait(false);
            }
            catch
            {
                await stop.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="process"/> for every file, a few at a time, and returns the results in input
    /// order. A failure or a cancellation stops files that have not started, and the call returns only
    /// after the files in progress have ended.
    /// </summary>
    internal async Task<IReadOnlyList<T>> RunAsync<T>(
        IReadOnlyList<string> filePaths,
        Func<string, CancellationToken, Task<T>> process,
        CancellationToken ct)
    {
        var results = new T[filePaths.Count];
        if (filePaths.Count > 1)
        {
            await Parallel.ForAsync(
                    0,
                    filePaths.Count,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = MaxConcurrentFiles,
                        CancellationToken = ct
                    },
                    async (index, token) => await ProcessAsync(index, token).ConfigureAwait(false))
                .ConfigureAwait(false);
        }
        else if (filePaths.Count == 1)
        {
            await ProcessAsync(0, ct).ConfigureAwait(false);
        }

        return results;

        async Task ProcessAsync(int index, CancellationToken token)
        {
            await _slots.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var result = await process(filePaths[index], token).ConfigureAwait(false);
                results[index] = result;
                if (result is FileOrganizationResult preview && !token.IsCancellationRequested)
                    progress?.Report(preview);
            }
            finally
            {
                _slots.Release();
            }
        }
    }
}
