using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Subtitle provider backed by the OpenSubtitles REST API v1.
/// </summary>
public sealed partial class OpenSubtitlesProvider :
    ISubtitleProvider,
    IProviderIdentity,
    IProviderCapabilitySource,
    IConfiguredMetadataProvider,
    ISubtitleDownloadQuotaSource
{
    private const string BaseUrl = "https://api.opensubtitles.com/api/v1";

    private readonly MediaMatchHttpClient _http;
    private readonly ApiConfiguration _config;
    private readonly ApiKeySettings _apiKeys;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<OpenSubtitlesProvider> _logger;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;
    private SubtitleDownloadQuota? _lastDownloadQuota;

    /// <inheritdoc />
    public string Name => "OpenSubtitles";

    /// <inheritdoc />
    public SubtitleDownloadQuota? LastDownloadQuota => Volatile.Read(ref _lastDownloadQuota);

    /// <inheritdoc />
    public string ProviderId => "opensubtitles";

    public ProviderCapability Capability => new(
        ProviderId, Name, MediaKinds.Subtitle, ProviderAuthMode.ApiKey, IsConfigured);

    /// <summary>Returns true if an OpenSubtitles API key has been configured.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(GetApiKey());

    /// <inheritdoc />
    public bool IsAvailable => IsConfigured;

    /// <summary>
    /// Initializes a new instance of the <see cref="OpenSubtitlesProvider"/> class.
    /// </summary>
    /// <param name="http">The HTTP client used for OpenSubtitles API requests.</param>
    /// <param name="config">API configuration settings.</param>
    /// <param name="apiKeys">API key settings containing the OpenSubtitles key.</param>
    /// <param name="logger">Logger instance.</param>
    public OpenSubtitlesProvider(
        MediaMatchHttpClient http,
        ApiConfiguration config,
        ApiKeySettings apiKeys,
        ILogger<OpenSubtitlesProvider> logger,
        ILiveProviderConfiguration? liveConfiguration = null,
        IProviderFailureDiagnostics? failureDiagnostics = null)
    {
        _http = http;
        _config = config;
        _apiKeys = apiKeys;
        _liveConfiguration = liveConfiguration;
        _logger = logger;
        _failureDiagnostics = failureDiagnostics;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SubtitleDescriptor>> SearchAsync(
        string query, string language, CancellationToken ct = default)
    {
        var apiKey = GetApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogDebug("OpenSubtitles API key not configured, skipping subtitle search");
            return [];
        }

        var encodedQuery = Uri.EscapeDataString(query);
        var url = $"{BaseUrl}/subtitles?query={encodedQuery}";
        if (!string.IsNullOrWhiteSpace(language) &&
            !string.Equals(language, "all", StringComparison.OrdinalIgnoreCase))
        {
            url += $"&languages={Uri.EscapeDataString(language)}";
        }

        return await SearchInternalAsync(url, apiKey, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SubtitleDescriptor>> SearchByHashAsync(
        string movieHash, long fileSize, string language, CancellationToken ct = default)
    {
        var apiKey = GetApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogDebug("OpenSubtitles API key not configured, skipping hash search");
            return [];
        }

        // Without "only", the API also returns other releases of the same title.
        var url = $"{BaseUrl}/subtitles?moviehash={Uri.EscapeDataString(movieHash)}&moviehash_match=only";
        if (!string.IsNullOrWhiteSpace(language) &&
            !string.Equals(language, "all", StringComparison.OrdinalIgnoreCase))
        {
            url += $"&languages={Uri.EscapeDataString(language)}";
        }

        var results = await SearchInternalAsync(url, apiKey, ct).ConfigureAwait(false);
        return results.Where(subtitle => subtitle.IsExactMatch).ToArray();
    }

    /// <inheritdoc />
    public async Task<Stream> DownloadAsync(SubtitleDescriptor subtitle, CancellationToken ct = default)
    {
        var apiKey = GetApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("OpenSubtitles API key is required to download subtitles.");

        if (string.IsNullOrEmpty(subtitle.DownloadUrl))
            throw new InvalidOperationException("Subtitle has no download URL.");

        _logger.LogInformation("Downloading subtitle {Name} from OpenSubtitles", subtitle.Name);

        // OpenSubtitles v1 download endpoint returns a JSON with a link
        try
        {
            var response = await _http.PostAsync(
                $"{BaseUrl}/download",
                new DownloadRequest(
                    int.Parse(subtitle.DownloadUrl, System.Globalization.CultureInfo.InvariantCulture),
                    SubFormat: "srt"),
                AuthHeaders(apiKey),
                OpenSubtitlesJsonContext.Default.DownloadRequest,
                OpenSubtitlesJsonContext.Default.DownloadResponse,
                ct,
                throwOnRateLimit: true).ConfigureAwait(false);

            if (response?.Link is null)
            {
                RecordRequestFailure(null);
                throw new InvalidOperationException("Failed to obtain download link from OpenSubtitles.");
            }

            if (response.Remaining is { } remaining)
            {
                var resetsAt = DateTimeOffset.TryParse(
                    response.ResetTimeUtc,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal,
                    out var reset)
                    ? reset
                    : (DateTimeOffset?)null;
                Volatile.Write(ref _lastDownloadQuota, new SubtitleDownloadQuota(remaining, resetsAt));
            }

            var stream = await _http.GetStreamAsync(
                response.Link,
                HttpResponseLimits.Subtitle,
                ct,
                throwOnRateLimit: true).ConfigureAwait(false);
            if (stream is not null)
                return stream;

            RecordRequestFailure(null);
            throw new InvalidOperationException("OpenSubtitles returned an empty download response.");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotAcceptable)
        {
            // /download answers 406 once the daily quota (100 without a user login) is used up.
            _failureDiagnostics?.Record(new ProviderFailure(
                Name,
                ProviderFailureKind.QuotaExceeded,
                ex.StatusCode));
            throw;
        }
        catch (HttpRequestException ex)
        {
            RecordHttpFailure(ex);
            throw;
        }
        catch (JsonException ex)
        {
            RecordRequestFailure(null);
            throw new InvalidOperationException("OpenSubtitles returned an invalid download response.", ex);
        }
    }

    private async Task<IReadOnlyList<SubtitleDescriptor>> SearchInternalAsync(
        string url,
        string apiKey,
        CancellationToken ct)
    {
        try
        {
            var response = await _http.GetAsync(
                url,
                AuthHeaders(apiKey),
                OpenSubtitlesJsonContext.Default.SearchResponse,
                ct,
                throwOnRateLimit: true).ConfigureAwait(false);
            if (response?.Data is null)
            {
                RecordRequestFailure(null);
                _logger.LogWarning(
                    "OpenSubtitles returned an invalid search response envelope for {Url}",
                    SensitiveDataRedactor.RedactUrl(url));
                return [];
            }

            var results = new List<SubtitleDescriptor>();

            foreach (var item in response.Data)
            {
                var attrs = item.Attributes;
                if (attrs is null) continue;

                var file = attrs.Files?.FirstOrDefault();

                // Downloads are requested as SubRip, so describe and name the file by what will be saved.
                results.Add(new SubtitleDescriptor(
                    Name: attrs.Release ?? attrs.FeatureDetails?.Title ?? "Unknown",
                    Language: attrs.Language ?? "en",
                    Format: SubtitleFormat.SubRip,
                    ProviderName: "OpenSubtitles",
                    DownloadUrl: file?.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Downloads: attrs.DownloadCount,
                    FileName: ToSrtFileName(file?.FileName),
                    IsExactMatch: attrs.MovieHashMatch is true));
            }

            _logger.LogDebug(
                "OpenSubtitles returned {Count} results for {Url}",
                results.Count,
                SensitiveDataRedactor.RedactUrl(url));
            return results;
        }
        catch (HttpRequestException ex)
        {
            RecordHttpFailure(ex);
            _logger.LogWarning(
                "OpenSubtitles search failed for {Url}: {Error}",
                SensitiveDataRedactor.RedactUrl(url),
                SensitiveDataRedactor.RedactText(ex.Message));
            return [];
        }
        catch (JsonException ex)
        {
            RecordRequestFailure(null);
            _logger.LogWarning(
                ex,
                "OpenSubtitles returned an invalid search response for {Url}",
                SensitiveDataRedactor.RedactUrl(url));
            return [];
        }
        catch (IOException ex)
        {
            RecordRequestFailure(null);
            _logger.LogWarning(
                ex,
                "OpenSubtitles search transport failed for {Url}",
                SensitiveDataRedactor.RedactUrl(url));
            return [];
        }
    }

    private void RecordHttpFailure(HttpRequestException exception)
    {
        if (HttpResponseLimits.IsExceeded(exception))
            _failureDiagnostics?.Record(new ProviderFailure(Name, ProviderFailureKind.ReplyTooLarge));
        else
            RecordRequestFailure(exception.StatusCode);
    }

    private void RecordRequestFailure(HttpStatusCode? statusCode)
    {
        if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _failureDiagnostics?.RecordAuthenticationFailure(
                Name,
                statusCode.Value,
                "opensubtitles_api_key");
            return;
        }

        _failureDiagnostics?.RecordRequestFailure(Name, statusCode);
    }

    private static string? ToSrtFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return fileName;

        return Path.GetExtension(fileName).ToLowerInvariant() is
            ".srt" or ".ass" or ".ssa" or ".sub" or ".smi" or ".vtt" or ".txt"
            ? Path.ChangeExtension(fileName, ".srt")
            : fileName + ".srt";
    }

    /// <summary>
    /// Builds the Api-Key header dictionary required by every OpenSubtitles REST API v1 request.
    /// </summary>
    private Dictionary<string, string> AuthHeaders(string apiKey)
    {
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Api-Key"] = apiKey
        };
    }

    private string GetApiKey() =>
        _liveConfiguration?.Current.ApiKeys.OpenSubtitlesApiKey ?? _apiKeys.OpenSubtitlesApiKey;

    // Private DTOs for OpenSubtitles REST API v1

    private sealed record DownloadRequest(
        [property: JsonPropertyName("file_id")] int FileId,
        [property: JsonPropertyName("sub_format")] string SubFormat);

    private sealed class DownloadResponse
    {
        [JsonPropertyName("link")]
        public string? Link { get; set; }

        [JsonPropertyName("remaining")]
        [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
        public int? Remaining { get; set; }

        [JsonPropertyName("reset_time_utc")]
        public string? ResetTimeUtc { get; set; }
    }

    private sealed class SearchResponse
    {
        [JsonPropertyName("data")]
        public List<SearchItem>? Data { get; set; }
    }

    private sealed class SearchItem
    {
        [JsonPropertyName("attributes")]
        public SubtitleAttributes? Attributes { get; set; }
    }

    private sealed class SubtitleAttributes
    {
        [JsonPropertyName("release")]
        public string? Release { get; set; }

        [JsonPropertyName("language")]
        public string? Language { get; set; }

        [JsonPropertyName("download_count")]
        public int? DownloadCount { get; set; }

        [JsonPropertyName("moviehash_match")]
        public bool? MovieHashMatch { get; set; }

        [JsonPropertyName("files")]
        public List<SubtitleFile>? Files { get; set; }

        [JsonPropertyName("feature_details")]
        public FeatureDetails? FeatureDetails { get; set; }
    }

    private sealed class SubtitleFile
    {
        [JsonPropertyName("file_id")]
        public int FileId { get; set; }

        [JsonPropertyName("file_name")]
        public string? FileName { get; set; }
    }

    private sealed class FeatureDetails
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("imdb_id")]
        public int? ImdbId { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(DownloadRequest))]
    [JsonSerializable(typeof(DownloadResponse))]
    [JsonSerializable(typeof(SearchResponse))]
    private partial class OpenSubtitlesJsonContext : JsonSerializerContext;
}
