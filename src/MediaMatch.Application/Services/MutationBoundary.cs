using MediaMatch.Core.Services;

namespace MediaMatch.Application.Services;

/// <summary>
/// Cancellation-aware in-process serialization for file mutations.
/// </summary>
public sealed class MutationBoundary : IMutationBoundary, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <inheritdoc />
    public async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            return await operation(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public Task ExecuteAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        return ExecuteAsync(
            async operationCt =>
            {
                await operation(operationCt).ConfigureAwait(false);
                return true;
            },
            ct);
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();
}
