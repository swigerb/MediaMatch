namespace MediaMatch.App.Services;

public enum SettingsPersistenceScope
{
    Appearance,
    Patterns,
    OutputFolders
}

/// <summary>Coordinates preference saves across transient Settings page instances.</summary>
public sealed class SettingsPersistenceCoordinator
{
    private readonly object _sync = new();
    private readonly Task[] _tails;
    private readonly Func<TimeSpan, Task> _delayAsync;

    public SettingsPersistenceCoordinator()
        : this(delay => Task.Delay(delay))
    {
    }

    internal SettingsPersistenceCoordinator(Func<TimeSpan, Task> delayAsync)
    {
        ArgumentNullException.ThrowIfNull(delayAsync);
        _delayAsync = delayAsync;
        _tails = Enumerable.Repeat(Task.CompletedTask, 3).ToArray();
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
            var pending = RunAfterAsync(_tails[index], delay, operation);
            _tails[index] = pending;
            return pending;
        }
    }

    public async Task FlushAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_sync)
                pending = _tails.ToArray();

            await Task.WhenAll(pending).ConfigureAwait(false);

            lock (_sync)
            {
                if (pending.SequenceEqual(_tails, ReferenceEqualityComparer.Instance))
                    return;
            }
        }
    }

    private async Task RunAfterAsync(
        Task previous,
        TimeSpan delay,
        Func<Task> operation)
    {
        await previous.ConfigureAwait(false);
        await _delayAsync(delay).ConfigureAwait(false);
        await operation().ConfigureAwait(false);
    }
}
