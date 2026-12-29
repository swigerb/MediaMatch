using System.Text.Json;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>
/// Identifies songs with a Chromaprint fingerprint and AcoustID, then gets their details from MusicBrainz.
/// Only the fingerprint and the song's length leave the computer.
/// </summary>
public sealed class MusicIdentifier : IMusicIdentifier
{
    private const int MaxCandidates = 5;

    // A lower score means that most of the sound differs.
    private const double MinimumScore = 0.5;

    // AcoustID itself compares the first two minutes.
    private const string FingerprintSeconds = "120";
    private static readonly TimeSpan FingerprintTimeout = TimeSpan.FromMinutes(1);

    private readonly IHelperToolLocator _tools;
    private readonly IHelperToolRunner _runner;
    private readonly AcoustIdProvider _acoustId;
    private readonly MusicBrainzProvider _musicBrainz;
    private readonly MetadataCache _cache;
    private readonly ILogger<MusicIdentifier> _logger;

    /// <summary>Initializes the identifier.</summary>
    public MusicIdentifier(
        IHelperToolLocator tools,
        IHelperToolRunner runner,
        AcoustIdProvider acoustId,
        MusicBrainzProvider musicBrainz,
        MetadataCache cache,
        ILogger<MusicIdentifier>? logger = null)
    {
        _tools = tools;
        _runner = runner;
        _acoustId = acoustId;
        _musicBrainz = musicBrainz;
        _cache = cache;
        _logger = logger ?? NullLogger<MusicIdentifier>.Instance;
    }

    /// <inheritdoc />
    public async Task<MusicIdentification> IdentifyAsync(
        string filePath,
        MusicTrack? hint = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (_tools.Find(HelperTool.Fpcalc) is not { } fpcalc)
            return MusicIdentification.None(MusicIdentificationStatus.ToolMissing);
        if (_acoustId.MissingKey is { } missingKey)
            return MusicIdentification.None(missingKey);
        if (await GetFingerprintAsync(fpcalc, filePath, ct).ConfigureAwait(false) is not { } sound)
            return MusicIdentification.None(MusicIdentificationStatus.Unreadable);

        var (status, matches) = await _acoustId
            .FindAsync(sound.Fingerprint, sound.Duration, ct)
            .ConfigureAwait(false);
        if (status is not MusicIdentificationStatus.Identified)
            return MusicIdentification.None(status);

        var candidates = ChooseSongs(matches, hint);
        if (candidates.Count == 0)
            return MusicIdentification.None(MusicIdentificationStatus.NotRecognized);
        if (candidates.Count > 1)
            return new MusicIdentification(MusicIdentificationStatus.Identified, candidates);

        try
        {
            var track = await _musicBrainz
                .GetTrackAsync(candidates[0].Track.MusicBrainzId!, hint?.Album, ct)
                .ConfigureAwait(false);
            return track is null
                ? MusicIdentification.None(MusicIdentificationStatus.NotRecognized)
                : new MusicIdentification(
                    MusicIdentificationStatus.Identified,
                    [candidates[0] with { Track = track }]);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            LogMusicBrainzFailure(ex);
            return MusicIdentification.None(MusicIdentificationStatus.Unavailable);
        }
    }

    /// <inheritdoc />
    public async Task<MusicTrack?> GetTrackAsync(
        string recordingId,
        string filePath,
        MusicTrack? hint = null,
        CancellationToken ct = default)
    {
        try
        {
            return await _musicBrainz.GetTrackAsync(recordingId, hint?.Album, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            LogMusicBrainzFailure(ex);
            return null;
        }
    }

    private void LogMusicBrainzFailure(Exception ex) =>
        _logger.LogWarning(SensitiveDataRedactor.RedactException(ex), "MusicBrainz lookup failed");

    /// <summary>
    /// Merges recordings of the same song and keeps the names that enough people gave to the best matching sound.
    /// </summary>
    private static List<MusicCandidate> ChooseSongs(
        IReadOnlyList<AcoustIdProvider.AcoustIdMatch> matches,
        MusicTrack? hint)
    {
        var best = matches[0];
        if (best.Score < MinimumScore)
            return [];

        var songs = best.Recordings!
            .GroupBy(recording =>
                $"{MusicText.Normalize(recording.ArtistName)}\n{MusicText.Normalize(recording.Title)}")
            .Select(group => (
                Votes: group.Sum(recording => recording.Sources ?? 1),
                Recording: group.MaxBy(recording => recording.Sources ?? 1)!))
            .OrderByDescending(song => song.Votes)
            .ToList();

        // A few wrong links are common, so a name needs at least half the votes of the most common one.
        songs = songs.Where(song => song.Votes * 2 >= songs[0].Votes).ToList();
        if (songs.Count > 1 && MusicText.Normalize(hint?.Title) is { Length: > 0 } title)
        {
            var named = songs
                .Where(song => MusicText.Normalize(song.Recording.Title) == title)
                .ToList();
            if (named.Count == 1)
                songs = named;
        }

        return songs
            .Take(MaxCandidates)
            .Select(song => new MusicCandidate(
                new MusicTrack(
                    song.Recording.Title!,
                    song.Recording.ArtistName,
                    MusicBrainzId: song.Recording.Id),
                (float)Math.Min(best.Score, 1)))
            .ToList();
    }

    private async Task<Sound?> GetFingerprintAsync(string fpcalc, string filePath, CancellationToken ct)
    {
        var file = new FileInfo(Path.GetFullPath(filePath));
        if (!file.Exists)
            return null;

        return await _cache.GetOrCreateAsync(
            $"fingerprint:{file.FullName}:{file.Length}:{file.LastWriteTimeUtc.Ticks}",
            async () =>
            {
                var result = await _runner
                    .RunAsync(
                        new HelperToolRequest(
                            fpcalc,
                            ["-json", "-length", FingerprintSeconds, file.FullName],
                            FingerprintTimeout),
                        ct)
                    .ConfigureAwait(false);

                // fpcalc reports damage at the end of a file as an error but still prints a usable fingerprint.
                if (result.Outcome is HelperToolOutcome.Exited && Parse(result.Output) is { } sound)
                    return sound;

                _logger.LogWarning(
                    "fpcalc could not read {File} ({Outcome}, exit code {ExitCode}): {Error}",
                    file.FullName,
                    result.Outcome,
                    result.ExitCode,
                    result.Error.Trim());
                return null;
            }).ConfigureAwait(false);
    }

    private static Sound? Parse(string output)
    {
        try
        {
            using var document = JsonDocument.Parse(output);
            var fingerprint = document.RootElement.GetProperty("fingerprint").GetString();
            var duration = (int)Math.Round(document.RootElement.GetProperty("duration").GetDouble());
            return string.IsNullOrEmpty(fingerprint) || duration <= 0 ? null : new Sound(fingerprint, duration);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private sealed record Sound(string Fingerprint, int Duration);
}
