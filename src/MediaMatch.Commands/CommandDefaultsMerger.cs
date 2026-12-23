using MediaMatch.Core.Configuration;

namespace MediaMatch.Commands;

/// <summary>Applies reusable settings without replacing explicitly parsed options.</summary>
public static class CommandDefaultsMerger
{
    public static CommandRequest Apply(CommandRequest request, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);
        var defaults = settings.CommandDefaults;
        var output = ApplyOutput(
            request.Output,
            defaults,
            request.ExplicitOptions);

        return request switch
        {
            ScanRequest scan => scan with
            {
                Recursive = Select(scan, "recursive", scan.Recursive, defaults.Recursive),
                Mask = SelectText(scan, "mask", scan.Mask, defaults.Mask),
                IgnorePatterns = Select(
                    scan,
                    "ignore",
                    scan.IgnorePatterns,
                    defaults.Ignore),
                MediaType = Select(
                    scan,
                    "media",
                    scan.MediaType,
                    defaults.MediaType),
                Output = output
            },
            MatchRequest match => match with
            {
                Recursive = Select(match, "recursive", match.Recursive, defaults.Recursive),
                Mask = SelectText(match, "mask", match.Mask, defaults.Mask),
                IgnorePatterns = Select(
                    match,
                    "ignore",
                    match.IgnorePatterns,
                    defaults.Ignore),
                MediaType = Select(
                    match,
                    "media",
                    match.MediaType,
                    defaults.MediaType),
                ProviderSelection = match.DetectOnly
                    ? match.ProviderSelection
                    : SelectProvider(
                        match.ProviderSelection,
                        Select(match, "media", match.MediaType, defaults.MediaType),
                        defaults),
                Hits = Select(match, "hits", match.Hits, defaults.Hits),
                Language = Select(match, "language", match.Language, defaults.Language),
                Output = output
            },
            RenameRequest { PlanPath: not null } plan => plan with
            {
                DryRun = Select(plan, "dry_run", plan.DryRun, defaults.DryRun),
                Output = output
            },
            RenameRequest rename => rename with
            {
                OutputRoot = SelectOutputRoot(rename, defaults.OutputRoot),
                DryRun = Select(rename, "dry_run", rename.DryRun, defaults.DryRun),
                Recursive = Select(rename, "recursive", rename.Recursive, defaults.Recursive),
                Mask = SelectText(rename, "mask", rename.Mask, defaults.Mask),
                IgnorePatterns = Select(
                    rename,
                    "ignore",
                    rename.IgnorePatterns,
                    defaults.Ignore),
                MediaType = Select(
                    rename,
                    "media",
                    rename.MediaType,
                    defaults.MediaType),
                Action = Select(
                    rename,
                    "rename_action",
                    rename.Action,
                    defaults.RenameAction),
                PostActions = SelectText(
                    rename,
                    "post_actions",
                    rename.PostActions,
                    defaults.PostActions),
                NoGuess = Select(rename, "no_guess", rename.NoGuess, defaults.NoGuess),
                NoOverwrite = Select(
                    rename,
                    "no_overwrite",
                    rename.NoOverwrite,
                    defaults.NoOverwrite),
                Lowercase = Select(rename, "lower", rename.Lowercase, defaults.Lowercase),
                Scene = Select(rename, "scene", rename.Scene, defaults.Scene),
                Language = Select(rename, "language", rename.Language, defaults.Language),
                ProviderSelection = SelectProvider(
                    rename.ProviderSelection,
                    Select(rename, "media", rename.MediaType, defaults.MediaType),
                    defaults),
                Hits = Select(rename, "hits", rename.Hits, defaults.Hits),
                ReplacementsBefore = Select(
                    rename,
                    "replace_before",
                    rename.ReplacementsBefore,
                    defaults.ReplacementsBefore),
                ReplacementsAfter = Select(
                    rename,
                    "replace_after",
                    rename.ReplacementsAfter,
                    defaults.ReplacementsAfter),
                Output = output
            },
            SubtitleDownloadCommandRequest download => download with
            {
                Language = Select(download, "language", download.Language, defaults.Language ?? "en"),
                Output = output
            },
            SubtitleRequest subtitle => subtitle with
            {
                Language = Select(
                    subtitle,
                    "language",
                    subtitle.Language,
                    defaults.Language ?? "en"),
                Output = output
            },
            _ => request with
            {
                Output = output
            }
        };
    }

    public static CommandOutputOptions ApplyOutput(
        CommandOutputOptions output,
        CommandDefaultSettings defaults,
        CommandOptionPresence? presence = null)
    {
        presence ??= CommandOptionPresence.AllOptions;
        var format = output.Format;
        var compact = output.Compact;
        if (!presence.Contains("format") &&
            !presence.Contains("json"))
        {
            if (!CommandOutputOptions.TryParseFormat(defaults.Format, out format, out compact))
                (format, compact) = (CommandOutputFormat.Table, false);
        }

        return output with
        {
            Format = format,
            Compact = format == CommandOutputFormat.Json && compact,
            Quiet = presence.Contains("quiet") ? output.Quiet : defaults.Quiet,
            Verbose = presence.Contains("verbose") ? output.Verbose : defaults.Verbose,
            NoStyle = presence.Contains("no_style") ? output.NoStyle : defaults.NoStyle,
            Batch = presence.Contains("batch") ? output.Batch : defaults.Batch
        };
    }

    private static T Select<T>(
        CommandRequest request,
        string key,
        T explicitValue,
        T defaultValue) =>
        request.ExplicitOptions.Contains(key) ? explicitValue : defaultValue;

    private static string? SelectText(
        CommandRequest request,
        string key,
        string? explicitValue,
        IReadOnlyList<string> defaults) =>
        request.ExplicitOptions.Contains(key)
            ? explicitValue
            : defaults.Count == 0
                ? null
                : string.Join(',', defaults);

    private static string? SelectOutputRoot(
        RenameRequest request,
        string? defaultRoot)
    {
        if (request.ExplicitOptions.Contains("output") ||
            request.ExplicitOptions.Contains("movies_root") ||
            request.ExplicitOptions.Contains("series_root"))
        {
            return request.OutputRoot;
        }
        if (request.MovieOutputRoot is not null ||
            request.EpisodeOutputRoot is not null)
        {
            return request.OutputRoot;
        }
        return defaultRoot;
    }

    private static ProviderSelectionOptions? SelectProvider(
        ProviderSelectionOptions? explicitSelection,
        string? mediaType,
        CommandDefaultSettings defaults)
    {
        if (explicitSelection is not null &&
            (explicitSelection.Provider is not null ||
             explicitSelection.MovieProvider is not null ||
             explicitSelection.EpisodeProvider is not null ||
             explicitSelection.AnimeProvider is not null ||
             explicitSelection.ProviderId is not null ||
             explicitSelection.ImdbId is not null ||
             explicitSelection.TmdbId.HasValue ||
             explicitSelection.TvdbId.HasValue ||
             explicitSelection.TvmazeId.HasValue))
        {
            return explicitSelection;
        }

        var normalizedMediaType = mediaType?.ToLowerInvariant();
        var movie = normalizedMediaType switch
        {
            null or "auto" or "movie" => defaults.MovieApi,
            _ => null
        };
        var episode = normalizedMediaType switch
        {
            null or "auto" or "episode" or "series" or "tv" => defaults.EpisodeApi,
            _ => null
        };
        var anime = normalizedMediaType switch
        {
            null or "auto" or "anime" => defaults.AnimeApi,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(movie) &&
            string.IsNullOrWhiteSpace(episode) &&
            string.IsNullOrWhiteSpace(anime))
        {
            return explicitSelection;
        }

        if (explicitSelection is null)
        {
            return new ProviderSelectionOptions(
                Provider: null,
                MovieProvider: movie,
                EpisodeProvider: episode,
                ProviderId: null,
                ImdbId: null,
                TmdbId: null,
                TvdbId: null,
                TvmazeId: null,
                CandidateIndex: null,
                AnimeProvider: anime);
        }

        return explicitSelection with
        {
            MovieProvider = movie,
            EpisodeProvider = episode,
            AnimeProvider = anime
        };
    }

}
