namespace MediaMatch.Core.Services;

/// <summary>
/// Serializes filesystem mutations that share an application service provider.
/// </summary>
public interface IMutationBoundary
{
    /// <summary>
    /// Runs a mutation after any currently active mutation completes.
    /// </summary>
    /// <typeparam name="T">The operation result type.</typeparam>
    /// <param name="operation">The mutation to execute with the caller's cancellation token.</param>
    /// <param name="ct">A cancellation token used while queued and during execution.</param>
    /// <returns>The mutation result.</returns>
    Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken ct = default);

    /// <summary>
    /// Runs a mutation after any currently active mutation completes.
    /// </summary>
    /// <param name="operation">The mutation to execute with the caller's cancellation token.</param>
    /// <param name="ct">A cancellation token used while queued and during execution.</param>
    Task ExecuteAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken ct = default);
}
