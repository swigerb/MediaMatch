using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Finds MusicBrainz recordings by their sound with the AcoustID service.
/// A lookup names the application and, from 2027, the user it is made for.
/// </summary>
public sealed partial class AcoustIdProvider : IMusicProvider, IProviderCapabilitySource
{
    /// <summary>
    /// Media Match's own AcoustID application key, from https://acoustid.org/new-application. It identifies the
    /// application and isn't a secret. Sound lookups stay off while it is empty, unless the user saved a key.
    /// </summary>
    internal const string BuiltInApplicationKey = "ncQFe9dvJw";

    private const string LookupUrl = "https://api.acoustid.org/v2/lookup";

    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ApiKeySettings _apiKeys;
    private readonly ILiveProviderConfiguration? _liveConfiguration;
    private readonly ILogger<AcoustIdProvider> _logger;

    /// <inheritdoc />
    public string Name => "AcoustID";

    /// <inheritdoc />
    public ProviderCapability Capability => new(
        "acoustid", Name, MediaKinds.Music, ProviderAuthMode.ApiKey, MissingKey is null);

    /// <summary>Gets which key is missing, or <see langword="null"/> when lookups can be made.</summary>
    internal MusicIdentificationStatus? MissingKey =>
        ApplicationKey.Length == 0 ? MusicIdentificationStatus.ApplicationKeyMissing
        : UserKey.Length == 0 ? MusicIdentificationStatus.UserKeyMissing
        : null;

    private ApiKeySettings Keys => _liveConfiguration?.Current.ApiKeys ?? _apiKeys;

    private string ApplicationKey =>
        string.IsNullOrWhiteSpace(Keys.AcoustIdApiKey) ? BuiltInApplicationKey : Keys.AcoustIdApiKey.Trim();

    private string UserKey => Keys.AcoustIdUserKey.Trim();

    /// <summary>Initializes a new instance of the <see cref="AcoustIdProvider"/> class.</summary>
    public AcoustIdProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        ApiKeySettings apiKeys,
        ILogger<AcoustIdProvider>? logger = null,
        ILiveProviderConfiguration? liveConfiguration = null)
    {
        _http = http;
        _cache = cache;
        _apiKeys = apiKeys;
        _liveConfiguration = liveConfiguration;
        _logger = logger ?? NullLogger<AcoustIdProvider>.Instance;
    }

    /// <inheritdoc />
    public async Task<MusicTrack?> LookupAsync(string fingerprint, int duration, CancellationToken ct = default)
    {
        var (_, matches) = await FindAsync(fingerprint, duration, ct).ConfigureAwait(false);
        if (matches is not [{ Recordings: [var recording, ..] }, ..])
            return null;

        var album = recording.ReleaseGroups?.FirstOrDefault();
        return new MusicTrack(
            Title: recording.Title!,
            Artist: recording.ArtistName,
            Album: album?.Title,
            MusicBrainzId: recording.Id,
            Year: album?.FirstReleaseDate is { Length: >= 4 } date && int.TryParse(date[..4], out var year)
                ? year
                : null,
            Duration: duration);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<MusicTrack>> SearchAsync(string artist, string title, CancellationToken ct = default)
    {
        // AcoustID is fingerprint-only; search is not supported.
        return Task.FromResult<IReadOnlyList<MusicTrack>>(Array.Empty<MusicTrack>());
    }

    /// <summary>
    /// Finds the fingerprints that match, best first. Each one holds the named recordings linked to it.
    /// </summary>
    internal async Task<(MusicIdentificationStatus Status, IReadOnlyList<AcoustIdMatch> Matches)> FindAsync(
        string fingerprint,
        int duration,
        CancellationToken ct)
    {
        if (MissingKey is { } missing)
        {
            _logger.LogDebug("AcoustID lookup skipped: {Reason}", missing);
            return (missing, []);
        }

        var sound = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
        try
        {
            var response = await _cache.GetOrCreateAsync(
                new MetadataCacheKey("acoustid", "lookup", $"{sound}:{duration}", "none", "1"),
                async token => await _http.GetAsync(
                        $"{LookupUrl}?meta=recordings+releasegroups+sources+compress" +
                        $"&duration={duration}&fingerprint={Uri.EscapeDataString(fingerprint)}",
                        // Headers keep the keys out of logged addresses.
                        new Dictionary<string, string>
                        {
                            ["Acoustid-App-Key"] = ApplicationKey,
                            ["Acoustid-User-Key"] = UserKey
                        },
                        AcoustIdJsonContext.Default.AcoustIdResponse,
                        token)
                    .ConfigureAwait(false) ?? new AcoustIdResponse(),
                AcoustIdJsonContext.Default.AcoustIdResponse,
                ct: ct,
                isCacheable: static value => value.Results is { Count: > 0 }).ConfigureAwait(false);
            if (response.Results is null)
                return (MusicIdentificationStatus.Unavailable, []);

            var matches = response.Results
                .Select(match => match with
                {
                    Recordings = match.Recordings?
                        .Where(recording =>
                            !string.IsNullOrWhiteSpace(recording.Id) &&
                            !string.IsNullOrWhiteSpace(recording.Title))
                        .ToList()
                })
                .Where(match => match.Recordings is { Count: > 0 })
                .OrderByDescending(match => match.Score)
                .ToList();
            return (
                matches.Count > 0
                    ? MusicIdentificationStatus.Identified
                    : MusicIdentificationStatus.NotRecognized,
                matches);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            _logger.LogWarning(SensitiveDataRedactor.RedactException(ex), "AcoustID lookup failed");
            return (
                ex is HttpRequestException
                {
                    StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                }
                    ? MusicIdentificationStatus.KeyRejected
                    : MusicIdentificationStatus.Unavailable,
                []);
        }
    }

    // ── Response ────────────────────────────────────────────────

    internal sealed record AcoustIdResponse
    {
        [JsonPropertyName("results")]
        public List<AcoustIdMatch>? Results { get; init; }
    }

    internal sealed record AcoustIdMatch
    {
        [JsonPropertyName("score")]
        public double Score { get; init; }

        [JsonPropertyName("recordings")]
        public List<AcoustIdRecording>? Recordings { get; init; }
    }

    internal sealed record AcoustIdRecording
    {
        [JsonPropertyName("id")]
        public string? Id { get; init; }

        [JsonPropertyName("title")]
        public string? Title { get; init; }

        [JsonPropertyName("artists")]
        public List<AcoustIdArtist>? Artists { get; init; }

        [JsonPropertyName("releasegroups")]
        public List<AcoustIdReleaseGroup>? ReleaseGroups { get; init; }

        /// <summary>How many people linked this recording to the sound.</summary>
        [JsonPropertyName("sources")]
        public int? Sources { get; init; }

        [JsonIgnore]
        public string ArtistName => string.Concat(
            Artists?.Select((artist, index) =>
                artist.Name + (artist.JoinPhrase ?? (index < Artists.Count - 1 ? ", " : string.Empty))) ?? []);
    }

    internal sealed record AcoustIdArtist
    {
        [JsonPropertyName("name")]
        public string? Name { get; init; }

        [JsonPropertyName("joinphrase")]
        public string? JoinPhrase { get; init; }
    }

    internal sealed record AcoustIdReleaseGroup
    {
        [JsonPropertyName("title")]
        public string? Title { get; init; }

        [JsonPropertyName("firstreleasedate")]
        public string? FirstReleaseDate { get; init; }
    }

    [JsonSerializable(typeof(AcoustIdResponse))]
    private sealed partial class AcoustIdJsonContext : JsonSerializerContext;
}
