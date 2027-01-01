using MediaMatch.Application.Expressions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.Commands;

/// <summary>Renders a template against fixed sample metadata. Offline and read-only.</summary>
public sealed class TemplateCommandHandler
{
    public static IReadOnlyList<string> SampleNames { get; } = ["movie", "episode", "music"];

    private readonly IExpressionEngine _engine;

    public TemplateCommandHandler(IExpressionEngine? engine = null)
    {
        _engine = engine ?? new ScribanExpressionEngine();
    }

    public async Task<CommandExecutionResult> ExecuteAsync(
        TemplateTestRequest request,
        CommandExecutionContext context,
        CancellationToken ct = default)
    {
        var sample = request.Sample.Trim().ToLowerInvariant();
        IMediaBindings bindings;
        object metadata;
        switch (sample)
        {
            case "movie":
                var movie = new Movie("Blade Runner 2049", 2017, TmdbId: 335984, ImdbId: "tt1856101");
                bindings = MediaBindings.ForMovie(movie, filePath: "Blade.Runner.2049.2017.1080p.BluRay.x264.mkv");
                metadata = new { title = movie.Name, year = movie.Year, imdbId = movie.ImdbId, tmdbId = movie.TmdbId };
                break;
            case "episode":
                var episode = new Episode("Breaking Bad", 1, 1, "Pilot", AbsoluteNumber: 1);
                bindings = MediaBindings.ForEpisode(episode, filePath: "Breaking.Bad.S01E01.720p.HDTV.mkv");
                metadata = new { series = episode.SeriesName, season = episode.Season, episode = episode.EpisodeNumber, title = episode.Title };
                break;
            case "music":
                var track = new MusicTrack(
                    "Bohemian Rhapsody",
                    "Queen",
                    Album: "A Night at the Opera",
                    TrackNumber: 11,
                    Year: 1975);
                bindings = MediaBindings.ForMusic(track, "11 - Bohemian Rhapsody.flac");
                metadata = new { artist = track.Artist, album = track.Album, track = track.TrackNumber, title = track.Title, year = track.Year };
                break;
            default:
                return CommandExecutionResult.Failure(
                    request.Command,
                    $"--sample must be one of: {string.Join(", ", SampleNames)}.",
                    MediaMatchExitCodes.UsageOrConfiguration);
        }

        if (!_engine.Validate(request.Expression, bindings, out var error))
        {
            return CommandExecutionResult.Failure(
                request.Command,
                $"Invalid template: {error}",
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        string rendered;
        try
        {
            rendered = _engine.Evaluate(request.Expression, bindings);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                $"Invalid template: {ex.Message}",
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        if (context.OutputOptions.Format == CommandOutputFormat.Table)
        {
            await new CommandEventWriter(context)
                .WriteMessageAsync(rendered, cancellationToken: ct)
                .ConfigureAwait(false);
            return new CommandExecutionResult(request.Command, "success", MediaMatchExitCodes.Success, Errors: []);
        }

        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            new { expression = request.Expression, sample, metadata, result = rendered });
    }
}

/// <summary>Lists and shows saved presets from the effective settings.</summary>
public sealed class PresetCommandHandler
{
    private readonly AppSettings _settings;

    public PresetCommandHandler(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    public async Task<CommandExecutionResult> ExecuteAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken ct = default)
    {
        var presets = _settings.Presets.Where(preset => !string.IsNullOrWhiteSpace(preset.Name)).ToArray();
        if (request is PresetShowRequest show)
        {
            var preset = presets.FirstOrDefault(candidate =>
                candidate.Name.Equals(show.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (preset is null)
            {
                return CommandExecutionResult.Failure(
                    request.Command,
                    presets.Length == 0
                        ? $"Preset '{show.Name}' was not found; no presets are saved."
                        : $"Preset '{show.Name}' was not found. Available: {string.Join(", ", presets.Select(candidate => candidate.Name))}.",
                    MediaMatchExitCodes.UsageOrConfiguration);
            }

            var item = Describe(preset);
            if (IsTable(context))
            {
                var writer = new CommandEventWriter(context);
                foreach (var line in new[]
                         {
                             $"name: {item.name}",
                             $"pattern: {item.renamePattern}",
                             $"output: {(item.inPlace ? "(in place)" : item.outputFolder)}",
                             $"action: {item.action}",
                             $"datasource: {item.datasource}",
                             $"language: {item.language}",
                             $"episodeOrder: {item.episodeOrder}",
                             $"matchMode: {item.matchMode}",
                             $"input: {item.inputFolder}",
                             $"include: {item.includeFilter}",
                             $"excludeDirectories: {string.Join(", ", item.excludeDirectories)}",
                             $"postActions: {string.Join(", ", item.postActions)}"
                         })
                {
                    await writer.WriteMessageAsync(line, cancellationToken: ct).ConfigureAwait(false);
                }
            }

            return CommandExecutionResult.SuccessWithItems(request.Command, item);
        }

        var items = presets.Select(Describe).ToArray();
        if (IsTable(context))
        {
            var writer = new CommandEventWriter(context);
            foreach (var item in items)
            {
                await writer.WriteMessageAsync(
                    $"{item.name}\t{item.action}\t{item.renamePattern}",
                    cancellationToken: ct).ConfigureAwait(false);
            }
        }

        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            items,
            items.Length == 0 ? "No presets are saved." : null);
    }

    private static PresetItem Describe(PresetDefinitionSettings preset) =>
        new(
            preset.Name,
            preset.RenamePattern,
            preset.OutputFolder,
            preset.InPlace,
            preset.RenameActionType.ToString().ToLowerInvariant(),
            preset.Datasource,
            preset.Language,
            preset.EpisodeOrder,
            preset.MatchMode,
            preset.InputFolder,
            preset.IncludeFilter,
            preset.ExcludeDirectories.ToArray(),
            preset.PostActions.ToArray());

    private static bool IsTable(CommandExecutionContext context) =>
        context.OutputOptions.Format == CommandOutputFormat.Table && !context.OutputOptions.Quiet;

#pragma warning disable IDE1006 // camelCase members keep the JSON contract stable.
    private sealed record PresetItem(
        string name,
        string renamePattern,
        string outputFolder,
        bool inPlace,
        string action,
        string datasource,
        string language,
        string episodeOrder,
        string matchMode,
        string inputFolder,
        string includeFilter,
        string[] excludeDirectories,
        string[] postActions);
#pragma warning restore IDE1006
}

/// <summary>Read-only provider search used to pick <c>--candidate</c> or <c>--id-*</c> values.</summary>
public sealed class LookupCommandHandler
{
    private readonly IMediaProviderRegistry _registry;
    private readonly IDataSourceCatalog _dataSources;
    private readonly AppSettings _settings;
    private readonly IProviderFailureDiagnostics? _failures;

    public LookupCommandHandler(
        IMediaProviderRegistry registry,
        IDataSourceCatalog dataSources,
        AppSettings settings,
        IProviderFailureDiagnostics? failures = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(dataSources);
        ArgumentNullException.ThrowIfNull(settings);
        _registry = registry;
        _dataSources = dataSources;
        _settings = settings;
        _failures = failures;
    }

    public async Task<CommandExecutionResult> ExecuteAsync(
        LookupRequest request,
        CommandExecutionContext context,
        CancellationToken ct = default)
    {
        var kind = request.Kind == LookupKind.Movie ? MediaKinds.Movie : MediaKinds.TvEpisode;
        var provider = ResolveProvider(request, kind, out var providerError);
        if (provider is null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                providerError!,
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        try
        {
            return request.Kind == LookupKind.Episodes
                ? await EpisodesAsync(request, provider, context, ct).ConfigureAwait(false)
                : await SearchAsync(request, provider, kind, context, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or IOException or
                                       TaskCanceledException && !ct.IsCancellationRequested)
        {
            return LookupFailed(request, provider, ex.GetType().Name);
        }
    }

    private static CommandExecutionResult LookupFailed(
        LookupRequest request, IMediaMetadataProvider provider, string reason) =>
        CommandExecutionResult.Failure(
            request.Command,
            $"{provider.DisplayName} lookup failed ({reason}). Check connectivity and 'mediamatch providers test {provider.Id}'.",
            MediaMatchExitCodes.OperationalFailure);

    private IMediaMetadataProvider? ResolveProvider(
        LookupRequest request,
        MediaKinds kind,
        out string? error)
    {
        error = null;
        var valid = kind == MediaKinds.Movie ? _dataSources.MovieProviders : _dataSources.EpisodeProviders;
        var requested = request.Provider ??
            (kind == MediaKinds.Movie ? _settings.CommandDefaults.MovieApi : _settings.CommandDefaults.EpisodeApi);
        IMediaMetadataProvider? provider;
        if (requested is not null)
        {
            var resolved = kind == MediaKinds.Movie
                ? _dataSources.TryResolveMovie(requested, out var id)
                : _dataSources.TryResolveEpisode(requested, out id);
            provider = resolved ? _registry.Find(id) : null;
            if (provider is null || (provider.SupportedKinds & kind) == 0)
            {
                error = $"Provider '{requested}' cannot search {(kind == MediaKinds.Movie ? "movies" : "TV series")}. " +
                    $"Valid IDs: {string.Join(", ", valid)}.";
                return null;
            }
        }
        else
        {
            provider = _registry.GetProviders(kind).FirstOrDefault(candidate => candidate.IsConfigured);
            if (provider is null)
            {
                error = "No configured provider can perform this lookup. Use --provider or 'mediamatch providers list'.";
                return null;
            }
        }

        if (!provider.IsConfigured)
        {
            error = $"Provider '{provider.Id}' is not configured. See 'mediamatch providers test {provider.Id}'.";
            return null;
        }

        return provider;
    }

    private async Task<CommandExecutionResult> SearchAsync(
        LookupRequest request,
        IMediaMetadataProvider provider,
        MediaKinds kind,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        // Providers can return an empty list on failure as well as on a genuine miss.
        using var scope = _failures?.BeginScope(captureUnavailable: true);
        var results = await provider
            .SearchAsync(
                new MediaSearchQuery(request.Query, kind, Year: request.Year),
                ct)
            .ConfigureAwait(false);
        var failures = scope?.Failures ?? [];
        if (failures.Count > 0)
        {
            // A TVDb token refresh can recover from an HTTP 401. Keep explicit
            // provider errors even when the search returned partial results.
            if (results.Count > 0)
                failures = failures.Where(failure => failure.Kind != ProviderFailureKind.Unavailable).ToArray();
            else if (failures is [{ Kind: ProviderFailureKind.Unavailable }])
                return LookupFailed(request, provider, nameof(HttpRequestException));
            else
                failures = failures.OrderBy(failure => failure.Kind == ProviderFailureKind.Unavailable).ToArray();
        }

        var items = results
            .Take(request.Hits)
            .Select((candidate, index) => new
            {
                candidate = index + 1,
                provider = provider.Id,
                id = candidate.ProviderSeriesId ?? candidate.ProviderId,
                title = candidate.Title,
                year = candidate.PremiereYear,
                kind = candidate.Kind.ToString(),
                status = candidate.Status,
                ids = new
                {
                    imdb = candidate.ExternalIds.ImdbId,
                    tmdb = candidate.ExternalIds.TmdbId,
                    tvdb = candidate.ExternalIds.TvdbId,
                    tvmaze = candidate.ExternalIds.TvMazeId
                },
                overview = candidate.ShortOverview
            })
            .ToArray();
        if (IsTable(context))
        {
            var writer = new CommandEventWriter(context);
            foreach (var item in items)
            {
                await writer.WriteMessageAsync(
                    $"{item.candidate}. {item.title}{(item.year is null ? string.Empty : $" ({item.year})")}\t" +
                    $"{item.provider}:{item.id}" +
                    (item.ids.imdb is null ? string.Empty : $"\timdb:{item.ids.imdb}"),
                    cancellationToken: ct).ConfigureAwait(false);
            }
        }

        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            items,
            items.Length == 0
                ? $"No {provider.DisplayName} results for '{request.Query}'."
                : $"Use --provider {provider.Id} --candidate <n> or --provider-id <id> with match/rename.")
            .WithProviderFailures(failures);
    }

    private static async Task<CommandExecutionResult> EpisodesAsync(
        LookupRequest request,
        IMediaMetadataProvider provider,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        var episodes = await provider.GetEpisodesAsync(request.Query, ct: ct).ConfigureAwait(false);
        var items = episodes
            .Where(episode => request.Season is null || episode.Season == request.Season)
            .Select(episode => new
            {
                season = episode.Season,
                episode = episode.EpisodeNumber,
                title = episode.Title,
                airDate = episode.AirDate?.ToString(),
                absolute = episode.AbsoluteNumber
            })
            .ToArray();
        if (IsTable(context))
        {
            var writer = new CommandEventWriter(context);
            foreach (var item in items)
            {
                await writer.WriteMessageAsync(
                    $"S{item.season:D2}E{item.episode:D2}\t{item.title}\t{item.airDate}",
                    cancellationToken: ct).ConfigureAwait(false);
            }
        }

        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            items,
            items.Length == 0 ? $"No episodes found for {provider.Id}:{request.Query}." : null);
    }

    private static bool IsTable(CommandExecutionContext context) =>
        context.OutputOptions.Format == CommandOutputFormat.Table && !context.OutputOptions.Quiet;
}
