using System.Threading.RateLimiting;

namespace MediaMatch.Infrastructure.Http;

/// <summary>
/// Exact rolling-window limiter using the process time provider for deterministic pacing.
/// The queue is unbounded but callers acquire at bounded batch concurrency.
/// </summary>
public sealed class TimeProviderRollingWindowRateLimiter : RateLimiter
{
    private readonly int _permitLimit;
    private readonly TimeSpan _window;
    private readonly TimeProvider _timeProvider;
    private readonly Queue<long> _timestamps = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _successful;
    private bool _disposed;

    /// <summary>Initializes an exact rolling-window limiter.</summary>
    public TimeProviderRollingWindowRateLimiter(
        int permitLimit,
        TimeSpan window,
        TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(permitLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        _permitLimit = permitLimit;
        _window = window;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public override TimeSpan? IdleDuration =>
        _timestamps.Count == 0 ? null : TimeSpan.Zero;

    /// <inheritdoc />
    public override RateLimiterStatistics? GetStatistics()
    {
        var now = _timeProvider.GetTimestamp();
        lock (_timestamps)
        {
            Prune(now);
            return new RateLimiterStatistics
            {
                CurrentAvailablePermits = Math.Max(0, _permitLimit - _timestamps.Count),
                TotalSuccessfulLeases = Interlocked.Read(ref _successful)
            };
        }
    }

    /// <inheritdoc />
    protected override RateLimitLease AttemptAcquireCore(int permitCount)
    {
        if (permitCount != 1)
            throw new ArgumentOutOfRangeException(
                nameof(permitCount),
                "This limiter acquires one request at a time.");
        lock (_timestamps)
        {
            var now = _timeProvider.GetTimestamp();
            Prune(now);
            if (_timestamps.Count >= _permitLimit)
                return new AcquiredLease(false);

            _timestamps.Enqueue(now);
            Interlocked.Increment(ref _successful);
            return new AcquiredLease(true);
        }
    }

    /// <inheritdoc />
    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(
        int permitCount,
        CancellationToken cancellationToken)
    {
        if (permitCount != 1)
            throw new ArgumentOutOfRangeException(
                nameof(permitCount),
                "This limiter acquires one request at a time.");

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var now = _timeProvider.GetTimestamp();
                TimeSpan wait;
                lock (_timestamps)
                {
                    Prune(now);
                    if (_timestamps.Count < _permitLimit)
                    {
                        _timestamps.Enqueue(now);
                        Interlocked.Increment(ref _successful);
                        return new AcquiredLease(true);
                    }

                    var elapsed = _timeProvider.GetElapsedTime(_timestamps.Peek(), now);
                    wait = _window - elapsed;
                }

                if (wait <= TimeSpan.Zero)
                    wait = TimeSpan.FromMilliseconds(1);
                await Task.Delay(wait, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private void Prune(long now)
    {
        var windowTicks = _window.Ticks * _timeProvider.TimestampFrequency /
            TimeSpan.TicksPerSecond;
        while (_timestamps.Count > 0 && now - _timestamps.Peek() >= windowTicks)
            _timestamps.Dequeue();
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (_disposed)
            return;

        if (disposing)
            _gate.Dispose();
        _disposed = true;
        base.Dispose(disposing);
    }

    private sealed class AcquiredLease(bool acquired) : RateLimitLease
    {
        public override bool IsAcquired { get; } = acquired;

        public override IEnumerable<string> MetadataNames => [];

        public override bool TryGetMetadata(
            string metadataName,
            out object? metadata)
        {
            metadata = null;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}
