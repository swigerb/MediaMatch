using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.App.Services;

public enum SettingsPersistenceScope
{
    Appearance,
    Patterns,
    OutputFolders,
    FileHandling,
    MediaServers
}

/// <summary>Coordinates preference saves across transient Settings page instances.</summary>
public sealed class SettingsPersistenceCoordinator
{
    private readonly object _sync = new();
    private readonly ScopeState[] _scopes;
    private readonly Func<TimeSpan, Task> _delayAsync;
    private readonly ILogger<SettingsPersistenceCoordinator> _logger;

    public SettingsPersistenceCoordinator(
        ILogger<SettingsPersistenceCoordinator>? logger = null)
        : this(delay => Task.Delay(delay), logger)
    {
    }

    internal SettingsPersistenceCoordinator(
        Func<TimeSpan, Task> delayAsync,
        ILogger<SettingsPersistenceCoordinator>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(delayAsync);
        _delayAsync = delayAsync;
        _logger = logger ?? NullLogger<SettingsPersistenceCoordinator>.Instance;
        _scopes = Enumerable.Range(0, Enum.GetValues<SettingsPersistenceScope>().Length)
            .Select(_ => new ScopeState())
            .ToArray();
    }

    public Task ScheduleAsync(
        SettingsPersistenceScope scope,
        TimeSpan delay,
        Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        lock (_sync)
        {
            var index = (int)scope;
            var state = _scopes[index];
            state.Pending = new PendingOperation(
                delay,
                operation,
                SynchronizationContext.Current);
            if (!state.IsRunning)
            {
                state.IsRunning = true;
                state.Tail = RunPendingAsync(scope, state);
            }

            return state.Tail;
        }
    }

    public async Task FlushAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_sync)
            {
                pending = _scopes
                    .Select(state => state.Tail)
                    .ToArray();
            }

            await Task.WhenAll(pending).ConfigureAwait(false);

            lock (_sync)
            {
                if (pending.SequenceEqual(
                        _scopes.Select(state => state.Tail),
                        ReferenceEqualityComparer.Instance) &&
                    _scopes.All(state =>
                        !state.IsRunning &&
                        state.Pending is null))
                {
                    return;
                }
            }
        }
    }

    private async Task RunPendingAsync(
        SettingsPersistenceScope scope,
        ScopeState state)
    {
        while (true)
        {
            PendingOperation pending;
            lock (_sync)
            {
                pending = state.Pending ??
                    throw new InvalidOperationException(
                        "A settings persistence operation is missing.");
            }

            try
            {
                await _delayAsync(pending.Delay).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ReportFailure(scope, ex, "debounce");
            }

            lock (_sync)
            {
                pending = state.Pending!;
                state.Pending = null;
            }

            try
            {
                await InvokeOnContextAsync(
                    pending.Operation,
                    pending.SynchronizationContext).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ReportFailure(scope, ex, "persistence");
            }

            lock (_sync)
            {
                if (state.Pending is null)
                {
                    state.IsRunning = false;
                    return;
                }
            }
        }
    }

    private static Task InvokeOnContextAsync(
        Func<Task> operation,
        SynchronizationContext? synchronizationContext)
    {
        if (synchronizationContext is null ||
            ReferenceEquals(
                SynchronizationContext.Current,
                synchronizationContext))
        {
            return operation();
        }

        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            synchronizationContext.Post(_ =>
            {
                try
                {
                    _ = CompleteAsync(operation(), completion);
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            }, null);
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }

        return completion.Task;
    }

    private static async Task CompleteAsync(
        Task operation,
        TaskCompletionSource completion)
    {
        try
        {
            await operation.ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }

    private void ReportFailure(
        SettingsPersistenceScope scope,
        Exception exception,
        string phase)
    {
        _logger.LogError(
            exception,
            "Instant-apply settings {Phase} for {Scope} failed; the scope remains available for later saves",
            phase,
            scope);
    }

    private sealed class ScopeState
    {
        public Task Tail { get; set; } = Task.CompletedTask;
        public PendingOperation? Pending { get; set; }
        public bool IsRunning { get; set; }
    }

    private sealed record PendingOperation(
        TimeSpan Delay,
        Func<Task> Operation,
        SynchronizationContext? SynchronizationContext);
}

/// <summary>Serializes the cancel-and-retry flow used when the main window closes.</summary>
internal sealed class SettingsCloseFlushGate
{
    private readonly object _sync = new();
    private bool _flushStarted;
    private bool _closeAllowed;

    public bool ShouldCancelClose
    {
        get
        {
            lock (_sync)
                return !_closeAllowed;
        }
    }

    public bool TryBeginFlush()
    {
        lock (_sync)
        {
            if (_closeAllowed || _flushStarted)
                return false;

            _flushStarted = true;
            return true;
        }
    }

    public void AllowClose()
    {
        lock (_sync)
            _closeAllowed = true;
    }
}
