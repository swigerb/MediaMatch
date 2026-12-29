using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MediaMatch.Application.Metadata;
using MediaMatch.Application.MissingEpisodes;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;

namespace MediaMatch.Commands;

/// <summary>Lists the episodes that a library lacks. Never changes media files.</summary>
public sealed class MissingEpisodesCommandHandler
{
    public static IReadOnlyList<string> OrderNames { get; } = ["airdate", "dvd", "absolute"];

    private static readonly JsonSerializerOptions ExportOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly IMissingEpisodesService _service;
    private readonly MediaFileDiscovery _discovery;
    private readonly AppSettings _settings;

    public MissingEpisodesCommandHandler(
        IMissingEpisodesService service,
        MediaFileDiscovery discovery,
        AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(settings);
        _service = service;
        _discovery = discovery;
        _settings = settings;
    }

    public static bool TryParseOrder(string? value, out SortOrder order)
    {
        (var known, order) = value?.Trim().ToLowerInvariant() switch
        {
            "airdate" => (true, SortOrder.Airdate),
            "dvd" => (true, SortOrder.DvdOrder),
            "absolute" => (true, SortOrder.AbsoluteNumber),
            _ => (false, SortOrder.Airdate)
        };
        return known;
    }

    public async Task<CommandExecutionResult> ExecuteAsync(
        MissingEpisodesCommandRequest request,
        CommandExecutionContext context,
        CancellationToken ct = default)
    {
        TryParseOrder(request.Order, out var order);
        var available = _service.AvailableProviderIds;
        var preferred = request.Provider?.Trim() ??
            available.FirstOrDefault(id =>
                _settings.CommandDefaults.EpisodeApi is { Length: > 0 } saved &&
                id.Equals(MediaProviderCatalog.Canonicalize(saved), StringComparison.OrdinalIgnoreCase) &&
                MissingEpisodesSupport.Supports(id, order)) ??
            available.FirstOrDefault(id => MissingEpisodesSupport.Supports(id, order));
        var provider = available.FirstOrDefault(id => id.Equals(preferred, StringComparison.OrdinalIgnoreCase));
        if (preferred is not null && !MissingEpisodesSupport.Supports(preferred, order) ||
            preferred is null && order == SortOrder.DvdOrder)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "Only TheTVDB has DVD order. Configure it and use --provider tvdb, or choose another --order.",
                MediaMatchExitCodes.UsageOrConfiguration);
        }
        if (provider is null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                preferred is null
                    ? "No configured service has episode lists. See 'mediamatch providers list'."
                    : $"Provider '{preferred}' is not configured. See 'mediamatch providers test {preferred}'.",
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        var destination = request.Destination is null
            ? null
            : Path.GetFullPath(request.Destination, context.WorkingDirectory);
        if (File.Exists(destination))
            return DestinationExists(request, destination);

        IReadOnlyList<string> files;
        try
        {
            files = _discovery.ScanMany(
                request.Paths.Select(path => Path.GetFullPath(path, context.WorkingDirectory)),
                recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unread folder would make its episodes look missing.
            return CommandExecutionResult.Failure(
                request.Command,
                $"Could not read the whole library, so nothing was compared: {ex.Message}");
        }

        var report = await _service
            .FindAsync(
                new MissingEpisodesRequest(files, provider, order, request.IncludeSpecials, request.SeriesId),
                ct: ct)
            .ConfigureAwait(false);
        var items = Describe(report);
        if (destination is not null)
        {
            var content = request.ExportFormat == "csv"
                ? MissingEpisodesExport.ToCsv(report)
                : JsonSerializer.Serialize(items, ExportOptions);
            try
            {
                await using var stream = new FileStream(
                    destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                // Excel needs the byte order mark to read accents in a CSV file.
                await using var text = new StreamWriter(stream, new UTF8Encoding(request.ExportFormat == "csv"));
                await text.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
            }
            catch (IOException) when (File.Exists(destination))
            {
                return DestinationExists(request, destination);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return CommandExecutionResult.Failure(
                    request.Command,
                    $"Could not write the list ({ex.GetType().Name}): {destination}");
            }
        }

        var unavailable = report.Shows
            .Where(show => show.Status == MissingEpisodesStatus.ServiceUnavailable)
            .ToArray();
        string? message = Summarize(report) +
            (destination is null ? string.Empty : $" Saved to {destination}.");
        if (context.OutputOptions is { Format: CommandOutputFormat.Table, Quiet: false })
        {
            var writer = new CommandEventWriter(context);
            foreach (var line in FormatLines(report).Append(message))
                await writer.WriteMessageAsync(line, cancellationToken: ct).ConfigureAwait(false);
            message = null;
        }

        if (unavailable.Length == 0)
            return CommandExecutionResult.SuccessWithItems(request.Command, items, message);

        return CommandExecutionResult.WithItems(
            request.Command,
            unavailable.Length == report.Shows.Count ? "error" : "partial",
            MediaMatchExitCodes.OperationalFailure,
            items,
            message) with
        {
            Errors = unavailable
                .Select(show => $"{show.Name} was not checked. {Reason(show, report.ProviderName)}")
                .ToArray()
        };
    }

    private static CommandExecutionResult DestinationExists(
        MissingEpisodesCommandRequest request,
        string destination) =>
        CommandExecutionResult.Failure(
            request.Command,
            $"Export destination already exists; choose a new file: {destination}");

    private static string Reason(MissingEpisodesShow show, string providerName) => show.Status switch
    {
        MissingEpisodesStatus.ServiceUnavailable =>
            show.Failure?.Message ?? $"{providerName} did not answer. Try again later.",
        MissingEpisodesStatus.NotIdentified =>
            $"{providerName} has no show with this name. Use --series-id for its folder.",
        MissingEpisodesStatus.NoEpisodeList =>
            $"{providerName} has no episode list for it in this order.",
        MissingEpisodesStatus.NumberingMismatch =>
            "None of its files fit the episode list. Try another --order or --series-id.",
        _ => string.Empty
    };

    private static string? Note(MissingEpisodesShow show, string providerName)
    {
        if (show.Status is not (MissingEpisodesStatus.Complete or MissingEpisodesStatus.HasGaps))
            return Reason(show, providerName);

        var notes = new List<string>();
        if (show.UnmatchedFiles.Count > 0)
            notes.Add($"{show.UnmatchedFiles.Count} file(s) fit no episode, so some gaps may be wrong. Try another --order.");
        if (show.IsNameAmbiguous)
            notes.Add("Several shows have this name. Use --series-id if this is the wrong one.");
        return notes.Count == 0 ? null : string.Join(' ', notes);
    }

    private static IEnumerable<string> FormatLines(MissingEpisodesReport report)
    {
        foreach (var show in report.Shows)
        {
            var note = Note(show, report.ProviderName);
            if (show.MissingCount == 0 && note is null)
                continue;

            yield return show.Status == MissingEpisodesStatus.HasGaps
                ? $"{show.Name} ({report.ProviderId}:{show.SeriesId}): {show.MissingCount} missing"
                : show.Name;
            if (note is not null)
                yield return $"  Note: {note}";
            foreach (var season in show.Seasons)
            {
                if (season is { IsWholeSeason: true, Season: > 0 })
                {
                    yield return $"  Season {season.Season}: whole season, {season.Episodes.Count} episode(s)";
                    continue;
                }

                foreach (var episode in season.Episodes)
                    yield return $"  S{season.Season:D2}E{episode.EpisodeNumber:D2}\t{episode.Title}\t{episode.AirDate}";
            }
        }
    }

    private static string Summarize(MissingEpisodesReport report)
    {
        if (report.Shows.Count == 0)
            return "No episodes found in these folders.";

        var gaps = report.Shows.Count(show => show.Status == MissingEpisodesStatus.HasGaps);
        var complete = report.Shows.Count(show => show.Status == MissingEpisodesStatus.Complete);
        var notCompared = report.Shows.Count - gaps - complete;
        return $"{report.MissingCount} missing episode(s) in {gaps} of {report.Shows.Count} show(s)." +
            (notCompared > 0 ? $" {notCompared} show(s) could not be compared." : string.Empty);
    }

    private static object Describe(MissingEpisodesReport report) => new
    {
        provider = report.ProviderId,
        order = OrderNames[(int)report.Order],
        missingCount = report.MissingCount,
        ignoredFiles = report.IgnoredFileCount,
        shows = report.Shows.Select(show => new
        {
            name = show.Name,
            id = show.SeriesId,
            status = JsonNamingPolicy.CamelCase.ConvertName(show.Status.ToString()),
            files = show.FileCount,
            missingCount = show.MissingCount,
            note = Note(show, report.ProviderName),
            seasons = show.Seasons.Select(season => new
            {
                season = season.Season,
                wholeSeason = season.IsWholeSeason,
                episodes = season.Episodes.Select(episode => new
                {
                    episode = episode.EpisodeNumber,
                    absolute = episode.AbsoluteNumber,
                    title = episode.Title,
                    airDate = episode.AirDate?.ToString()
                }).ToArray()
            }).ToArray(),
            unmatchedFiles = show.UnmatchedFiles
        }).ToArray()
    };
}
