using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Http;

/// <summary>
/// Pauses a provider host that keeps failing, then lets one request at a time test whether it answers again.
/// Safe for concurrent use; one instance is shared by every client.
/// </summary>
public sealed class ProviderOutageTracker
{
    /// <summary>
    /// How long failures must continue before a pause. Without it, one short network drop that
    /// hits several files matched at the same time would look like several failures in a row.
    /// </summary>
    internal static readonly TimeSpan MinimumOutage = TimeSpan.FromSeconds(5);

    /// <summary>The first pause. It doubles after each failed test, up to <see cref="MaximumPause"/>.</summary>
    internal static readonly TimeSpan InitialPause = TimeSpan.FromSeconds(30);

    internal static readonly TimeSpan MaximumPause = TimeSpan.FromMinutes(2);

    /// <summary>Failures further apart than this are not one outage.</summary>
    internal static readonly TimeSpan FailureMemory = TimeSpan.FromMinutes(2);

    private const int PauseThreshold = 3;

    // Each timeout already means a long silence, so two are enough.
    private const int TimeoutWeight = 2;

    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ProviderOutageTracker> _logger;
    private readonly ConcurrentDictionary<(string Provider, string Host), Circuit> _circuits = new();

    /// <summary>Initializes the tracker.</summary>
    public ProviderOutageTracker(
        TimeProvider? timeProvider = null,
        ILogger<ProviderOutageTracker>? logger = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<ProviderOutageTracker>.Instance;
    }

    /// <summary>Gets whether a new request to this provider would be refused right now.</summary>
    public bool IsPaused(string providerId, Uri? uri)
    {
        if (!_circuits.TryGetValue(Key(providerId, uri), out var circuit))
            return false;
        lock (circuit)
            return IsRefusing(circuit);
    }

    /// <summary>Throws when a new request to this provider would be refused right now.</summary>
    /// <exception cref="ProviderPausedException">The provider is paused.</exception>
    public void ThrowIfPaused(string providerId, Uri? uri)
    {
        if (IsPaused(providerId, uri))
            throw new ProviderPausedException(providerId);
    }

    /// <summary>Starts one attempt. Dispose it when the attempt ends, whatever the outcome.</summary>
    /// <param name="providerId">The provider that receives the request.</param>
    /// <param name="request">The request about to be sent.</param>
    /// <param name="ignorePause">Whether to send even during a pause, such as for a key test.</param>
    /// <exception cref="ProviderPausedException">The provider is paused.</exception>
    internal Attempt Begin(string providerId, HttpRequestMessage request, bool ignorePause)
    {
        var circuit = _circuits.GetOrAdd(Key(providerId, request.RequestUri), _ => new Circuit());
        lock (circuit)
        {
            var isTest = false;
            if (!ignorePause)
            {
                if (IsRefusing(circuit))
                    throw new ProviderPausedException(providerId);
                isTest = circuit.IsPaused;
                circuit.IsTesting |= isTest;
            }

            return new Attempt(this, circuit, providerId, request, isTest);
        }
    }

    private bool IsRefusing(Circuit circuit) =>
        circuit.IsPaused &&
        (circuit.IsTesting || _timeProvider.GetElapsedTime(circuit.PausedAt) < circuit.Pause);

    private void Answered(Circuit circuit, string providerId)
    {
        bool recovered;
        lock (circuit)
        {
            recovered = circuit.IsPaused;
            circuit.Reset();
        }

        if (recovered)
            _logger.LogInformation("Provider {Provider} answers again.", providerId);
    }

    private void Failed(Circuit circuit, Attempt attempt, bool timedOut, bool hostAnswered)
    {
        TimeSpan pause;
        lock (circuit)
        {
            if (circuit.IsPaused)
            {
                // Requests sent before the pause still end here; only the test may extend it.
                if (!attempt.IsTest)
                    return;
                circuit.Pause = circuit.Pause * 2 > MaximumPause ? MaximumPause : circuit.Pause * 2;
            }
            else
            {
                var now = _timeProvider.GetTimestamp();
                if (circuit.Failures > 0 &&
                    _timeProvider.GetElapsedTime(circuit.LastFailureAt, now) > FailureMemory)
                {
                    circuit.Reset();
                }

                if (circuit.Failures == 0)
                {
                    circuit.FirstFailureAt = now;
                    circuit.FirstRequest = attempt.RequestKey;
                }

                circuit.LastFailureAt = now;
                circuit.Failures += timedOut ? TimeoutWeight : 1;
                // A server that rejects one particular query with HTTP 5xx may be fine for all others.
                circuit.AffectsEveryRequest |=
                    !hostAnswered || !attempt.RequestKey.Equals(circuit.FirstRequest);
                if (circuit.Failures < PauseThreshold ||
                    !circuit.AffectsEveryRequest ||
                    _timeProvider.GetElapsedTime(circuit.FirstFailureAt, now) < MinimumOutage)
                {
                    return;
                }

                circuit.IsPaused = true;
                circuit.Pause = InitialPause;
            }

            circuit.PausedAt = _timeProvider.GetTimestamp();
            pause = circuit.Pause;
        }

        _logger.LogWarning(
            "Provider {Provider} is not responding. Skipping it for {Seconds} seconds.",
            attempt.ProviderId,
            pause.TotalSeconds);
    }

    private static (string, string) Key(string providerId, Uri? uri) =>
        // One provider can use several hosts, such as a separate download server.
        (providerId.ToLowerInvariant(), uri is { IsAbsoluteUri: true } ? uri.Authority : string.Empty);

    /// <summary>The shared state of one provider host. Guarded by locking the instance.</summary>
    private sealed class Circuit
    {
        public int Failures;
        public long FirstFailureAt;
        public long LastFailureAt;
        public object? FirstRequest;
        public bool AffectsEveryRequest;
        public bool IsPaused;
        public bool IsTesting;
        public long PausedAt;
        public TimeSpan Pause;

        public void Reset()
        {
            Failures = 0;
            FirstRequest = null;
            AffectsEveryRequest = false;
            IsPaused = false;
            IsTesting = false;
        }
    }

    /// <summary>One attempt whose outcome updates the shared state.</summary>
    internal sealed class Attempt : IDisposable
    {
        private readonly ProviderOutageTracker _owner;
        private readonly Circuit _circuit;

        internal Attempt(
            ProviderOutageTracker owner,
            object circuit,
            string providerId,
            HttpRequestMessage request,
            bool isTest)
        {
            _owner = owner;
            _circuit = (Circuit)circuit;
            ProviderId = providerId;
            // The body tells two POST requests apart, so each message counts as its own request.
            RequestKey = request.Method == HttpMethod.Get && request.RequestUri is { } uri ? uri : request;
            IsTest = isTest;
        }

        internal string ProviderId { get; }

        internal object RequestKey { get; }

        internal bool IsTest { get; }

        /// <summary>Records that the provider answered, even if it refused this request.</summary>
        public void Answered() => _owner.Answered(_circuit, ProviderId);

        /// <summary>Records that the provider did not answer usefully.</summary>
        /// <param name="timedOut">Whether the provider stayed silent.</param>
        /// <param name="hostAnswered">Whether a server replied with an error.</param>
        public void Failed(bool timedOut = false, bool hostAnswered = false) =>
            _owner.Failed(_circuit, this, timedOut, hostAnswered);

        /// <summary>Lets another request test the provider if this one was the test.</summary>
        public void Dispose()
        {
            if (!IsTest)
                return;
            lock (_circuit)
                _circuit.IsTesting = false;
        }
    }
}
