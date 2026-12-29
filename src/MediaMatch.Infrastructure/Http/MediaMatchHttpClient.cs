using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.Logging;
using Polly.Timeout;

namespace MediaMatch.Infrastructure.Http;

/// <summary>
/// Resilient HTTP client wrapper with retry logic, rate limiting, and
/// consistent user-agent headers for metadata API calls.
/// </summary>
public sealed class MediaMatchHttpClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly ILogger<MediaMatchHttpClient> _logger;
    private readonly int _maxRetries;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _operationTimeout;
    private readonly TimeSpan _maxRetryDelay;

    // The default leaves headroom under TMDb's 40 requests per 10 second limit.
    private readonly SemaphoreSlim _rateLimitGate = new(1, 1);
    private readonly Queue<DateTimeOffset> _requestTimestamps = new();
    private readonly int _rateLimitMax;
    private readonly bool _useInternalTransportPolicies;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;
    private readonly IProviderHealthMonitor? _healthMonitor;
    private readonly ProviderOutageTracker? _outages;
    private readonly string _providerName;
    private const int RateLimitWindow = 10;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediaMatchHttpClient"/> class.
    /// </summary>
    /// <param name="http">The underlying <see cref="HttpClient"/> to use for requests.</param>
    /// <param name="logger">Logger for diagnostics and retry information.</param>
    /// <param name="maxRetries">Maximum number of retries for transient failures.</param>
    /// <param name="timeProvider">Clock used for deadlines, throttling and retry delays.</param>
    /// <param name="operationTimeout">Total operation budget, including retries; defaults to 30 seconds.</param>
    /// <param name="maxRetryDelay">Maximum individual backoff; defaults to 30 seconds.</param>
    /// <param name="rateLimitMax">Maximum requests retained in the ten-second throttle window.</param>
    /// <param name="useInternalTransportPolicies">
    /// Whether retry and rate limiting are performed by this wrapper. Factory-backed production clients disable this
    /// to avoid multiplying resilience attempts.
    /// </param>
    /// <param name="outages">Skips requests while the provider is known to be down.</param>
    public MediaMatchHttpClient(
        HttpClient http,
        ILogger<MediaMatchHttpClient> logger,
        int maxRetries = 3,
        TimeProvider? timeProvider = null,
        TimeSpan? operationTimeout = null,
        TimeSpan? maxRetryDelay = null,
        int rateLimitMax = 38,
        bool useInternalTransportPolicies = true,
        IProviderFailureDiagnostics? failureDiagnostics = null,
        string providerName = "metadata provider",
        IProviderHealthMonitor? healthMonitor = null,
        ProviderOutageTracker? outages = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetries);
        ArgumentOutOfRangeException.ThrowIfLessThan(rateLimitMax, 1);
        _http = http;
        _logger = logger;
        _maxRetries = maxRetries;
        _rateLimitMax = rateLimitMax;
        _useInternalTransportPolicies = useInternalTransportPolicies;
        _failureDiagnostics = failureDiagnostics;
        _healthMonitor = healthMonitor;
        _outages = outages;
        _providerName = string.IsNullOrWhiteSpace(providerName)
            ? "metadata provider"
            : providerName;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _operationTimeout = operationTimeout ?? TimeSpan.FromSeconds(30);
        _maxRetryDelay = maxRetryDelay ?? TimeSpan.FromSeconds(Math.Min(30, _operationTimeout.TotalSeconds));
        if (_operationTimeout <= TimeSpan.Zero || _operationTimeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(operationTimeout));
        if (_maxRetryDelay < TimeSpan.Zero || _maxRetryDelay > _operationTimeout)
            throw new ArgumentOutOfRangeException(nameof(maxRetryDelay));

        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("MediaMatch/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    /// <summary>
    /// Sends a GET request and deserialises the JSON response.
    /// Handles transient failures and rate-limit back-off automatically.
    /// </summary>
    [RequiresUnreferencedCode("Uses reflection-based JSON metadata. Use the JsonTypeInfo overload for trim-safe calls.")]
    public Task<T?> GetAsync<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(
        string url,
        CancellationToken ct = default)
        => GetAsync<T>(url, headers: null, ct);

    /// <summary>
    /// Sends a GET request with optional custom headers and deserialises the JSON response.
    /// </summary>
    [RequiresUnreferencedCode("Uses reflection-based JSON metadata. Use the JsonTypeInfo overload for trim-safe calls.")]
    public Task<T?> GetAsync<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(
        string url,
        IDictionary<string, string>? headers,
        CancellationToken ct = default)
        => SendAsync<T>(url, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyHeaders(request, headers);
            return request;
        },
        (content, token) => content.ReadFromJsonAsync<T>(JsonOptions, token),
        ct);

    /// <summary>
    /// Sends a GET request and deserializes the response using source-generated JSON metadata.
    /// </summary>
    public Task<T?> GetAsync<T>(
        string url,
        JsonTypeInfo<T> jsonTypeInfo,
        CancellationToken ct = default) =>
        GetAsync(url, headers: null, jsonTypeInfo, ct);

    /// <summary>
    /// Sends a GET request with optional headers and source-generated JSON metadata.
    /// </summary>
    public Task<T?> GetAsync<T>(
        string url,
        IDictionary<string, string>? headers,
        JsonTypeInfo<T> jsonTypeInfo,
        CancellationToken ct = default,
        bool throwOnRateLimit = false)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        return SendAsync<T>(url, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyHeaders(request, headers);
            return request;
        },
        (content, token) => content.ReadFromJsonAsync(jsonTypeInfo, token),
        ct,
        throwOnRateLimit: throwOnRateLimit);
    }

    /// <summary>
    /// Sends a GET request and reads the response body as text.
    /// </summary>
    public Task<string?> GetStringAsync(
        string url,
        CancellationToken ct = default) =>
        GetStringAsync(url, beforeAttempt: null, ct);

    /// <summary>
    /// Sends a GET request and reads the response body as text after applying an
    /// optional per-attempt throttle.
    /// </summary>
    public Task<string?> GetStringAsync(
        string url,
        Func<CancellationToken, Task>? beforeAttempt,
        CancellationToken ct = default) =>
        SendAsync(
            url,
            () => new HttpRequestMessage(HttpMethod.Get, url),
            ReadStringAsync,
            ct,
            beforeAttempt);

    /// <summary>
    /// Sends a GET request and buffers the response body into an owned stream.
    /// </summary>
    /// <param name="maxBytes">The largest accepted body, from <see cref="HttpResponseLimits"/>.</param>
    public Task<Stream?> GetStreamAsync(
        string url,
        long maxBytes,
        CancellationToken ct = default,
        bool throwOnRateLimit = false) =>
        SendAsync(
            url,
            () => new HttpRequestMessage(HttpMethod.Get, url),
            ReadStreamAsync,
            ct,
            throwOnRateLimit: throwOnRateLimit,
            maxBytes: maxBytes);

    /// <summary>
    /// Sends a POST request with a JSON body and deserialises the response.
    /// </summary>
    [RequiresUnreferencedCode("Uses reflection-based JSON metadata. Use the JsonTypeInfo overload for trim-safe calls.")]
    public Task<TResponse?> PostAsync<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TRequest,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TResponse>(
        string url,
        TRequest body,
        CancellationToken ct = default)
        => PostAsync<TRequest, TResponse>(url, body, headers: null, ct);

    /// <summary>
    /// Sends a POST request with a JSON body and optional custom headers, then deserialises the response.
    /// </summary>
    [RequiresUnreferencedCode("Uses reflection-based JSON metadata. Use the JsonTypeInfo overload for trim-safe calls.")]
    public Task<TResponse?> PostAsync<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TRequest,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TResponse>(
        string url,
        TRequest body,
        IDictionary<string, string>? headers,
        CancellationToken ct = default)
        => SendAsync<TResponse>(url, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(body, options: JsonOptions)
            };
            ApplyHeaders(request, headers);
            return request;
        },
        (content, token) => content.ReadFromJsonAsync<TResponse>(JsonOptions, token),
        ct);

    /// <summary>
    /// Sends a POST request using source-generated request and response JSON metadata.
    /// </summary>
    public Task<TResponse?> PostAsync<TRequest, TResponse>(
        string url,
        TRequest body,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken ct = default,
        bool throwOnRateLimit = false) =>
        PostAsync(
            url,
            body,
            headers: null,
            requestTypeInfo,
            responseTypeInfo,
            ct,
            throwOnRateLimit);

    /// <summary>
    /// Sends a POST request with optional headers and source-generated JSON metadata.
    /// </summary>
    public Task<TResponse?> PostAsync<TRequest, TResponse>(
        string url,
        TRequest body,
        IDictionary<string, string>? headers,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken ct = default,
        bool throwOnRateLimit = false)
    {
        ArgumentNullException.ThrowIfNull(requestTypeInfo);
        ArgumentNullException.ThrowIfNull(responseTypeInfo);
        return SendAsync<TResponse>(url, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(body, requestTypeInfo)
            };
            ApplyHeaders(request, headers);
            return request;
        },
        (content, token) => content.ReadFromJsonAsync(responseTypeInfo, token),
        ct,
        throwOnRateLimit: throwOnRateLimit);
    }

    // A timeout is a provider failure, not a cancellation: callers catch HttpRequestException and
    // continue with the next provider, while only the caller's own token cancels the operation.
    private async Task<T?> SendAsync<T>(
        string url,
        Func<HttpRequestMessage> createRequest,
        Func<HttpContent, CancellationToken, Task<T?>> readResponse,
        CancellationToken ct,
        Func<CancellationToken, Task>? beforeAttempt = null,
        bool throwOnRateLimit = false,
        long maxBytes = HttpResponseLimits.Metadata)
    {
        using var deadline = new CancellationTokenSource(_operationTimeout, _timeProvider);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        try
        {
            return await SendCoreAsync(
                    url, createRequest, readResponse, ct, cancellation.Token, beforeAttempt, throwOnRateLimit, maxBytes)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (
            !ct.IsCancellationRequested &&
            (ex is TimeoutRejectedException or OperationCanceledException { InnerException: TimeoutException } ||
             ex is OperationCanceledException && deadline.IsCancellationRequested))
        {
            _logger.LogWarning(
                "{Provider} did not respond in time to {Url}",
                _providerName,
                SensitiveDataRedactor.RedactUrl(url));
            RecordUnavailableFailure(statusCode: null);
            RecordHealth(new ProviderHealth(true, TimedOut: true));
            RecordSkipIfPaused(url);
            var message = $"{_providerName} did not respond in time.";
            throw new HttpRequestException(message, new TimeoutException(message));
        }
        catch (JsonException)
        {
            RecordHealth(new ProviderHealth(true));
            throw;
        }
    }

    private async Task<T?> SendCoreAsync<T>(
        string url,
        Func<HttpRequestMessage> createRequest,
        Func<HttpContent, CancellationToken, Task<T?>> readResponse,
        CancellationToken callerToken,
        CancellationToken token,
        Func<CancellationToken, Task>? beforeAttempt,
        bool throwOnRateLimit,
        long maxBytes)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            ThrowIfPaused(url);
            if (_useInternalTransportPolicies)
                await EnforceRateLimitAsync(token).ConfigureAwait(false);
            if (beforeAttempt is not null)
                await beforeAttempt(token).ConfigureAwait(false);
            TimeSpan delay;
            try
            {
                using var request = createRequest();
                request.Options.Set(ProviderOutageHandler.CallerToken, callerToken);
                using var response = await _http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < _maxRetries)
                {
                    delay = GetRetryDelay(response.Headers.RetryAfter, attempt);
                    _logger.LogWarning(
                        "Rate limited on {Url}, retry {Attempt}/{Max} in {Seconds}s",
                        SensitiveDataRedactor.RedactUrl(url),
                        attempt + 1,
                        _maxRetries,
                        delay.TotalSeconds);
                }
                else if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    _logger.LogWarning(
                        "Rate-limit retries exhausted on {Url}; {Disposition}.",
                        SensitiveDataRedactor.RedactUrl(url),
                        throwOnRateLimit
                            ? "raising the provider failure"
                            : "returning no provider result");
                    if (throwOnRateLimit)
                        response.EnsureSuccessStatusCode();
                    RecordUnavailableFailure(HttpStatusCode.TooManyRequests);
                    RecordHealth(new ProviderHealth(true, StatusCode: HttpStatusCode.TooManyRequests));
                    return default;
                }
                else
                {
                    response.EnsureSuccessStatusCode();
                    await BufferAsync(response.Content, maxBytes, token).ConfigureAwait(false);
                    var result = await readResponse(response.Content, token).ConfigureAwait(false);
                    RecordHealth(ProviderHealth.Healthy);
                    return result;
                }
            }
            catch (ProviderPausedException)
            {
                RecordSkip();
                throw;
            }
            catch (HttpRequestException ex) when (HttpResponseLimits.IsExceeded(ex))
            {
                _logger.LogWarning(
                    "{Provider} sent a reply that is larger than {MaxBytes} bytes for {Url}; it was not read further.",
                    _providerName,
                    maxBytes,
                    SensitiveDataRedactor.RedactUrl(url));
                var displayName = ProviderHttpClientNames.GetDisplayName(_providerName);
                _failureDiagnostics?.RecordReplyTooLarge(displayName);
                RecordHealth(new ProviderHealth(true));
                throw HttpResponseLimits.CreateException(displayName, maxBytes);
            }
            catch (HttpRequestException ex) when (attempt < _maxRetries && IsTransient(ex))
            {
                delay = GetRetryDelay(null, attempt);
                _logger.LogWarning(
                    "Transient failure on {Url}, retry {Attempt}/{Max} in {Delay}s: {Error}",
                    SensitiveDataRedactor.RedactUrl(url),
                    attempt + 1,
                    _maxRetries,
                    delay.TotalSeconds,
                    SensitiveDataRedactor.RedactText(ex.Message));
            }
            catch (HttpRequestException ex)
            {
                RecordUnavailableFailure(ex.StatusCode);
                // An answer that says "no such title" proves that the provider works.
                RecordHealth(ex.StatusCode == HttpStatusCode.NotFound
                    ? ProviderHealth.Healthy
                    : new ProviderHealth(true, StatusCode: ex.StatusCode));
                RecordSkipIfPaused(url);
                throw SensitiveDataRedactor.RedactException(ex);
            }
            await Task.Delay(delay, _timeProvider, token).ConfigureAwait(false);
        }
    }

    // Stops at the limit whether or not the reply states its length.
    private static async Task BufferAsync(HttpContent content, long maxBytes, CancellationToken token)
    {
        try
        {
            await content.LoadIntoBufferAsync(maxBytes, token).ConfigureAwait(false);
        }
        catch (HttpRequestException) when (token.IsCancellationRequested)
        {
            // Cancelling can surface as a broken connection.
            throw new OperationCanceledException(token);
        }
    }

    private static async Task<Stream?> ReadStreamAsync(
        HttpContent content,
        CancellationToken ct)
    {
        var stream = new MemoryStream();
        try
        {
            await content.CopyToAsync(stream, ct).ConfigureAwait(false);
            stream.Position = 0;
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<string?> ReadStringAsync(
        HttpContent content,
        CancellationToken ct) =>
        await content.ReadAsStringAsync(ct).ConfigureAwait(false);

    private TimeSpan GetRetryDelay(RetryConditionHeaderValue? retryAfter, int attempt)
    {
        var delay = retryAfter?.Delta ??
            (retryAfter?.Date - _timeProvider.GetUtcNow()) ??
            TimeSpan.FromSeconds(Math.Pow(2, Math.Min(attempt + 1, 20)));
        return delay < TimeSpan.Zero ? TimeSpan.Zero :
            delay > _maxRetryDelay ? _maxRetryDelay : delay;
    }

    private static void ApplyHeaders(HttpRequestMessage request, IDictionary<string, string>? headers)
    {
        if (headers is null) return;
        foreach (var (key, value) in headers)
        {
            // TryAddWithoutValidation tolerates non-standard header values (e.g. raw bearer tokens).
            request.Headers.TryAddWithoutValidation(key, value);
        }
    }

    private void RecordUnavailableFailure(HttpStatusCode? statusCode) =>
        _failureDiagnostics?.RecordUnavailable(_providerName, statusCode);

    private void ThrowIfPaused(string url)
    {
        if (!IsPaused(url))
            return;
        RecordSkip();
        throw new ProviderPausedException(_providerName);
    }

    // The failure that starts a pause also counts as skipped, so that a single file explains itself.
    private void RecordSkipIfPaused(string url)
    {
        if (IsPaused(url))
            RecordSkipped();
    }

    private bool IsPaused(string url) =>
        _outages is not null &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        _outages.IsPaused(_providerName, uri);

    private void RecordSkip()
    {
        RecordUnavailableFailure(statusCode: null);
        RecordSkipped();
    }

    private void RecordSkipped() =>
        _failureDiagnostics?.RecordSkipped(ProviderHttpClientNames.GetDisplayName(_providerName));

    private void RecordHealth(ProviderHealth health) => _healthMonitor?.Record(_providerName, health);

    private async Task EnforceRateLimitAsync(CancellationToken ct)
    {
        await _rateLimitGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.GetUtcNow();
            var cutoff = now.AddSeconds(-RateLimitWindow);

            while (_requestTimestamps.Count > 0 && _requestTimestamps.Peek() < cutoff)
                _requestTimestamps.Dequeue();

            if (_requestTimestamps.Count >= _rateLimitMax)
            {
                var oldest = _requestTimestamps.Peek();
                var waitTime = oldest.AddSeconds(RateLimitWindow) - now;
                if (waitTime > TimeSpan.Zero)
                {
                    using var activity = MediaMatchTelemetry.Source.StartActivity(
                        MediaMatchTelemetry.RateLimitWait);
                    MediaMatchTelemetry.SetTag(
                        activity,
                        "ratelimit.wait_ms",
                        waitTime.TotalMilliseconds);
                    await Task.Delay(waitTime, _timeProvider, ct).ConfigureAwait(false);
                }
            }

            _requestTimestamps.Enqueue(_timeProvider.GetUtcNow());
        }
        finally
        {
            _rateLimitGate.Release();
        }
    }

    private static bool IsTransient(HttpRequestException ex)
    {
        return ex.StatusCode is HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout
            or HttpStatusCode.RequestTimeout
            or null; // network-level failures
    }
}
