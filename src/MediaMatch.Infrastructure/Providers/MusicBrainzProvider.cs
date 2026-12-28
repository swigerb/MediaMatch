using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Music metadata provider backed by the MusicBrainz REST API. The named HTTP client identifies Media Match and
/// keeps to the one request a second that MusicBrainz allows.
/// </summary>
public sealed partial class MusicBrainzProvider : IMusicProvider, IProviderCapabilitySource
{
    private const string BaseUrl = "https://musicbrainz.org/ws/2/";

    private readonly MediaMatchHttpClient _http;
    private readonly MetadataCache _cache;
    private readonly ILogger<MusicBrainzProvider> _logger;

    /// <inheritdoc />
    public string Name => "MusicBrainz";

    /// <inheritdoc />
    public ProviderCapability Capability => new("musicbrainz", Name, MediaKinds.Music, ProviderAuthMode.Keyless, true);

    /// <summary>Initializes a new instance of the <see cref="MusicBrainzProvider"/> class.</summary>
    public MusicBrainzProvider(
        MediaMatchHttpClient http,
        MetadataCache cache,
        ILogger<MusicBrainzProvider>? logger = null)
    {
        _http = http;
        _cache = cache;
        _logger = logger ?? NullLogger<MusicBrainzProvider>.Instance;
    }

    /// <inheritdoc />
    public Task<MusicTrack?> LookupAsync(string fingerprint, int duration, CancellationToken ct = default)
    {
        // MusicBrainz does not support fingerprint lookup directly — use AcoustID instead.
        return Task.FromResult<MusicTrack?>(null);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MusicTrack>> SearchAsync(string artist, string title, CancellationToken ct = default)
    {
        var query = Uri.EscapeDataString($"artist:\"{artist}\" AND recording:\"{title}\"");
        _logger.LogDebug("MusicBrainz search: artist={Artist} title={Title}", artist, title);

        try
        {
            var result = await _http
                .GetAsync(
                    $"{BaseUrl}recording?query={query}&fmt=json&limit=5",
                    MusicBrainzJsonContext.Default.MbRecordingSearchResponse,
                    ct)
                .ConfigureAwait(false);
            return result?.Recordings?
                .Select(recording => ToTrack(recording, album: null))
                .OfType<MusicTrack>()
                .ToList() ?? [];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            _logger.LogWarning(
                SensitiveDataRedactor.RedactException(ex),
                "MusicBrainz search failed for {Artist} - {Title}",
                artist,
                title);
            return [];
        }
    }

    /// <summary>Gets a song with its album, track and disc number.</summary>
    /// <param name="recordingId">The MusicBrainz recording ID.</param>
    /// <param name="album">The album the song probably belongs to; decides between several albums.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The song, or <see langword="null"/> when MusicBrainz doesn't know the ID.</returns>
    /// <exception cref="HttpRequestException">MusicBrainz didn't answer.</exception>
    internal async Task<MusicTrack?> GetTrackAsync(string recordingId, string? album, CancellationToken ct)
    {
        if (!Guid.TryParse(recordingId, out var id))
            return null;

        MbRecording recording;
        try
        {
            recording = await _cache.GetOrCreateAsync(
                new MetadataCacheKey("musicbrainz", "recording", id.ToString("D"), "none", "1"),
                async token => await _http.GetAsync(
                        $"{BaseUrl}recording/{id:D}?inc=artist-credits+releases+release-groups+media+genres&fmt=json",
                        MusicBrainzJsonContext.Default.MbRecording,
                        token)
                    .ConfigureAwait(false) ??
                    throw new HttpRequestException("MusicBrainz is busy.", null, HttpStatusCode.TooManyRequests),
                MusicBrainzJsonContext.Default.MbRecording,
                ct: ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        return ToTrack(recording, album);
    }

    private static MusicTrack? ToTrack(MbRecording recording, string? album)
    {
        var (artist, featured) = SplitCredit(recording.ArtistCredit);
        if (artist.Length == 0 || string.IsNullOrWhiteSpace(recording.Title))
            return null;

        var release = ChooseRelease(recording.Releases ?? [], album);
        var medium = release?.Media?.FirstOrDefault(value => value.FirstTrack is not null) ??
            release?.Media?.FirstOrDefault();
        var (albumArtist, _) = SplitCredit(release?.ArtistCredit);
        return new MusicTrack(
            Title: recording.Title,
            Artist: artist,
            Album: release?.Title,
            AlbumArtist: albumArtist.Length > 0 ? albumArtist : artist,
            TrackNumber: medium?.FirstTrack?.Position,
            DiscNumber: medium?.Position,
            Genre: recording.Genres?.MaxBy(genre => genre.Count)?.Name,
            Year: ParseYear(release?.ReleaseGroup?.FirstReleaseDate) ?? ParseYear(release?.Date),
            FeaturedArtists: featured.Count > 0 ? featured : null,
            MusicBrainzId: recording.Id,
            Duration: recording.Length / 1000);
    }

    // The same recording is often on a single, the album and many compilations.
    private static MbRelease? ChooseRelease(IEnumerable<MbRelease> releases, string? album)
    {
        var wanted = MusicText.Normalize(album);
        return releases
            .OrderBy(release => MatchesAlbum(release.Title) ? 0 : 1)
            .ThenBy(release => release.Status is null or "Official" ? 0 : 1)
            .ThenBy(release => release.ReleaseGroup switch
            {
                { PrimaryType: "Album", SecondaryTypes: null or { Count: 0 } } => 0,
                { PrimaryType: "EP" } => 1,
                { PrimaryType: "Single" } => 2,
                { PrimaryType: "Album" } => 3,
                _ => 4
            })
            .ThenBy(release => release.Date is { Length: >= 4 } date ? date : "9999", StringComparer.Ordinal)
            .ThenBy(release => release.Id, StringComparer.Ordinal)
            .FirstOrDefault();

        // The hint can be a folder name such as "1975 - A Night at the Opera [FLAC]".
        bool MatchesAlbum(string? title)
        {
            var name = MusicText.Normalize(title);
            return name.Length > 0 && (name == wanted || name.Length >= 4 && wanted.Contains(name, StringComparison.Ordinal));
        }
    }

    // "Queen & David Bowie" is one name; the names after "feat." are guests.
    private static (string Artist, List<string> Featured) SplitCredit(IReadOnlyList<MbArtistCredit>? credits)
    {
        var artist = string.Empty;
        var featured = new List<string>();
        var isGuest = false;
        foreach (var credit in credits ?? [])
        {
            var name = credit.Name ?? credit.Artist?.Name;
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var startsGuests =
                credit.JoinPhrase?.Trim().TrimEnd('.').ToLowerInvariant() is "feat" or "ft" or "featuring";
            if (isGuest)
                featured.Add(name);
            else
                artist += name + (startsGuests ? string.Empty : credit.JoinPhrase);
            isGuest |= startsGuests;
        }

        return (artist.Trim(), featured);
    }

    private static int? ParseYear(string? date) =>
        date is { Length: >= 4 } && int.TryParse(date[..4], out var year) ? year : null;

    // ── Response ────────────────────────────────────────────────

    private sealed class MbRecordingSearchResponse
    {
        [JsonPropertyName("recordings")]
        public List<MbRecording>? Recordings { get; set; }
    }

    private sealed class MbRecording
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("length")]
        public int? Length { get; set; }

        [JsonPropertyName("artist-credit")]
        public List<MbArtistCredit>? ArtistCredit { get; set; }

        [JsonPropertyName("releases")]
        public List<MbRelease>? Releases { get; set; }

        [JsonPropertyName("genres")]
        public List<MbGenre>? Genres { get; set; }
    }

    private sealed class MbArtistCredit
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("joinphrase")]
        public string? JoinPhrase { get; set; }

        [JsonPropertyName("artist")]
        public MbArtist? Artist { get; set; }
    }

    private sealed class MbArtist
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private sealed class MbGenre
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("count")]
        public int Count { get; set; }
    }

    private sealed class MbRelease
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("date")]
        public string? Date { get; set; }

        [JsonPropertyName("artist-credit")]
        public List<MbArtistCredit>? ArtistCredit { get; set; }

        [JsonPropertyName("release-group")]
        public MbReleaseGroup? ReleaseGroup { get; set; }

        [JsonPropertyName("media")]
        public List<MbMedium>? Media { get; set; }
    }

    private sealed class MbReleaseGroup
    {
        [JsonPropertyName("primary-type")]
        public string? PrimaryType { get; set; }

        [JsonPropertyName("secondary-types")]
        public List<string>? SecondaryTypes { get; set; }

        [JsonPropertyName("first-release-date")]
        public string? FirstReleaseDate { get; set; }
    }

    private sealed class MbMedium
    {
        [JsonPropertyName("position")]
        public int? Position { get; set; }

        /// <summary>The recording's own track, in a lookup.</summary>
        [JsonPropertyName("tracks")]
        public List<MbTrack>? Tracks { get; set; }

        /// <summary>The recording's own track, in a search.</summary>
        [JsonPropertyName("track")]
        public List<MbTrack>? Track { get; set; }

        [JsonIgnore]
        public MbTrack? FirstTrack => (Tracks ?? Track)?.FirstOrDefault();
    }

    private sealed class MbTrack
    {
        [JsonPropertyName("position")]
        public int? Position { get; set; }
    }

    [JsonSerializable(typeof(MbRecordingSearchResponse))]
    [JsonSerializable(typeof(MbRecording))]
    private sealed partial class MusicBrainzJsonContext : JsonSerializerContext;
}
