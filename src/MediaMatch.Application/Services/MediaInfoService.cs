using System.Collections.Concurrent;
using System.Text.Json;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Services;

/// <summary>
/// Extracts complete raw media properties from files by running ffprobe.
/// Parses ALL properties from every stream into dictionaries, enabling
/// expression bindings like {video[0].DisplayAspectRatioString}.
/// Details are remembered until the file or the chosen ffprobe changes. Safe for concurrent use.
/// </summary>
public sealed class MediaInfoService : IMediaInfoService
{
    // Long enough for a sleeping disk or a slow network share.
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    private const int MaximumRememberedFiles = 2000;

    private readonly ConcurrentDictionary<string, RememberedDetails> _remembered = new(StringComparer.Ordinal);
    private readonly IHelperToolLocator _tools;
    private readonly IHelperToolRunner _runner;
    private readonly ILogger<MediaInfoService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediaInfoService"/> class.
    /// </summary>
    /// <param name="tools">Finds ffprobe.</param>
    /// <param name="runner">Starts ffprobe.</param>
    /// <param name="logger">Optional logger instance.</param>
    public MediaInfoService(
        IHelperToolLocator tools,
        IHelperToolRunner runner,
        ILogger<MediaInfoService>? logger = null)
    {
        _tools = tools;
        _runner = runner;
        _logger = logger ?? NullLogger<MediaInfoService>.Instance;
    }

    /// <inheritdoc/>
    public async Task<MediaInfoResult?> GetMediaInfoAsync(string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath))
        {
            _logger.LogDebug("File not found: {FilePath}", filePath);
            return null;
        }

        if (_tools.Find(HelperTool.Ffprobe) is not { } ffprobe)
        {
            _logger.LogDebug("ffprobe not found");
            return null;
        }

        // Read before the probe, so a file that changes meanwhile is probed again next time.
        var fullPath = Path.GetFullPath(filePath);
        var version = ReadVersion(fullPath, ffprobe);
        if (version is not null &&
            _remembered.TryGetValue(fullPath, out var remembered) &&
            remembered.Version == version)
        {
            return remembered.Details;
        }

        var json = await RunFfprobeAsync(ffprobe, fullPath, ct).ConfigureAwait(false);
        var details = json is null ? null : ParseFfprobeJson(filePath, json);

        // A failure can be temporary, such as a sleeping disk, so only real details are kept.
        if (version is not null && details is not null)
            Remember(fullPath, new RememberedDetails(version, details));
        return details;
    }

    /// <inheritdoc/>
    public Task<bool> IsAvailableAsync(CancellationToken ct = default) =>
        HelperToolCheck.WorksAsync(_runner, HelperTool.Ffprobe, _tools.Find(HelperTool.Ffprobe), ct);

    private void Remember(string fullPath, RememberedDetails details)
    {
        // Dropping one arbitrary file keeps most of a larger library remembered between previews.
        if (_remembered.Count >= MaximumRememberedFiles && !_remembered.ContainsKey(fullPath))
        {
            foreach (var entry in _remembered)
            {
                _remembered.TryRemove(entry);
                break;
            }
        }

        _remembered[fullPath] = details;
    }

    private static FileVersion? ReadVersion(string fullPath, string ffprobe)
    {
        try
        {
            var file = new FileInfo(fullPath);

            // A link has its own size and time, which stay the same when the video behind it changes.
            if (file.LinkTarget is not null)
                file = (FileInfo)file.ResolveLinkTarget(returnFinalTarget: true)!;
            return new FileVersion(file.Length, file.LastWriteTimeUtc, ffprobe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed record FileVersion(long Length, DateTime LastWriteTimeUtc, string Ffprobe);

    private sealed record RememberedDetails(FileVersion Version, MediaInfoResult Details);

    private async Task<string?> RunFfprobeAsync(string ffprobe, string fullPath, CancellationToken ct)
    {
        var result = await _runner.RunAsync(
            new HelperToolRequest(
                ffprobe,
                [
                    "-v", "quiet",
                    "-print_format", "json",
                    "-show_streams",
                    "-show_format",
                    "-i", fullPath
                ],
                ProbeTimeout),
            ct).ConfigureAwait(false);
        if (result.Succeeded && !string.IsNullOrWhiteSpace(result.Output))
            return result.Output;

        _logger.LogDebug(
            "ffprobe gave no details for {File}: {Outcome}, exit code {Code}",
            fullPath,
            result.Outcome,
            result.ExitCode);
        return null;
    }

    private MediaInfoResult? ParseFfprobeJson(string filePath, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // Parse general/format properties
            var general = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("format", out var format))
            {
                FlattenJsonObject(format, general);
            }

            // Parse streams
            var videoStreams = new List<Dictionary<string, string>>();
            var audioStreams = new List<Dictionary<string, string>>();
            var textStreams = new List<Dictionary<string, string>>();

            if (root.TryGetProperty("streams", out var streams))
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    var codecType = stream.TryGetProperty("codec_type", out var ct)
                        ? ct.GetString() : null;

                    var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    FlattenJsonObject(stream, props);

                    switch (codecType)
                    {
                        case "video":
                            videoStreams.Add(props);
                            break;
                        case "audio":
                            audioStreams.Add(props);
                            break;
                        case "subtitle":
                            textStreams.Add(props);
                            break;
                        default:
                            // Attachment or data streams — include in general
                            foreach (var kv in props)
                                general.TryAdd($"stream_{codecType}_{kv.Key}", kv.Value);
                            break;
                    }
                }
            }

            return new MediaInfoResult
            {
                FilePath = filePath,
                General = general,
                VideoStreams = videoStreams,
                AudioStreams = audioStreams,
                TextStreams = textStreams
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse ffprobe JSON for {File}", filePath);
            return null;
        }
    }

    /// <summary>
    /// Flattens a JSON object into a string dictionary, converting nested objects
    /// and arrays into dot-separated keys (e.g., "tags.title", "disposition.default").
    /// </summary>
    private static void FlattenJsonObject(JsonElement element, Dictionary<string, string> dict, string prefix = "")
    {
        if (element.ValueKind != JsonValueKind.Object) return;

        foreach (var prop in element.EnumerateObject())
        {
            var key = string.IsNullOrEmpty(prefix) ? ToPascalCase(prop.Name) : $"{prefix}.{ToPascalCase(prop.Name)}";

            switch (prop.Value.ValueKind)
            {
                case JsonValueKind.String:
                    dict[key] = prop.Value.GetString() ?? "";
                    break;
                case JsonValueKind.Number:
                    dict[key] = prop.Value.GetRawText();
                    break;
                case JsonValueKind.True:
                    dict[key] = "true";
                    break;
                case JsonValueKind.False:
                    dict[key] = "false";
                    break;
                case JsonValueKind.Object:
                    FlattenJsonObject(prop.Value, dict, key);
                    break;
                case JsonValueKind.Array:
                    // Store array as comma-separated string
                    var items = new List<string>();
                    foreach (var item in prop.Value.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String)
                            items.Add(item.GetString() ?? "");
                        else
                            items.Add(item.GetRawText());
                    }
                    dict[key] = string.Join(", ", items);
                    break;
            }
        }
    }

    /// <summary>
    /// Converts snake_case ffprobe property names to PascalCase for expression compatibility.
    /// e.g., "codec_name" → "CodecName", "display_aspect_ratio" → "DisplayAspectRatio"
    /// </summary>
    private static string ToPascalCase(string snakeCase)
    {
        if (string.IsNullOrEmpty(snakeCase)) return snakeCase;

        var parts = snakeCase.Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 0)
                parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i][1..];
        }

        return string.Join("", parts);
    }
}
