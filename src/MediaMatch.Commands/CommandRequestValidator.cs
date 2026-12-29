using System.Text.RegularExpressions;
using MediaMatch.Application.MissingEpisodes;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;

namespace MediaMatch.Commands;

public static class CommandRequestValidator
{
    public static IReadOnlyList<string> Validate(
        CommandRequest request,
        IDataSourceCatalog dataSources,
        string workingDirectory,
        bool deferProviderDefaults = false,
        AppSettings? settings = null)
    {
        var errors = new List<string>();
        var configurationError = CommandConfigurationResolver.Validate(
            request.Output.ConfigurationPath,
            request.Output.IgnoreConfiguration,
            request.Command);
        if (configurationError is not null)
            errors.Add(configurationError);
        switch (request)
        {
            case ScanRequest scan:
                ValidatePaths(scan.Paths, workingDirectory, errors);
                ValidateFilter(scan.Mask, scan.IgnorePatterns, scan.MediaType, errors);
                ValidateProvider(
                    scan.ProviderSelection,
                    scan.MediaType,
                    dataSources,
                    errors,
                    deferProviderDefaults);
                break;
            case MatchRequest match:
                ValidatePaths(match.Paths, workingDirectory, errors);
                ValidateFilter(match.Mask, match.IgnorePatterns, match.MediaType, errors);
                ValidateProvider(
                    match.ProviderSelection,
                    match.MediaType,
                    dataSources,
                    errors,
                    deferProviderDefaults);
                if (!match.DetectOnly &&
                    ProviderSelectionConverter.TryParseMediaType(
                        match.MediaType,
                        out var matchMediaType) &&
                    matchMediaType == MediaMatch.Core.Enums.MediaType.Music)
                {
                    errors.Add(
                        "Music metadata lookup is not supported by match; use --local-only, --legacy, --detect-only, or scan.");
                }
                if (match.DetectOnly && match.ProviderSelection is not null)
                    errors.Add(
                        "--local-only, --legacy, and --detect-only cannot be combined with provider selection.");
                if (match.Language is not null && string.IsNullOrWhiteSpace(match.Language))
                    errors.Add("--language cannot be empty.");
                break;
            case RenameRequest rename:
                ValidateRename(
                    rename,
                    dataSources,
                    workingDirectory,
                    errors,
                    deferProviderDefaults,
                    settings);
                break;
            case MissingEpisodesCommandRequest missing:
                ValidatePaths(missing.Paths, workingDirectory, errors);
                if (!MissingEpisodesCommandHandler.TryParseOrder(missing.Order, out _))
                    errors.Add($"--order must be one of: {string.Join(", ", MissingEpisodesCommandHandler.OrderNames)}.");
                if (missing.Provider is not null &&
                    !MissingEpisodesSupport.ProviderIds.Contains(
                        missing.Provider.Trim(), StringComparer.OrdinalIgnoreCase))
                    errors.Add($"--provider must be one of: {string.Join(", ", MissingEpisodesSupport.ProviderIds)}.");
                if (missing.SeriesId is not null)
                {
                    if (missing.Provider is null)
                        errors.Add("--series-id requires --provider.");
                    if (!int.TryParse(missing.SeriesId, out var seriesId) || seriesId <= 0)
                        errors.Add("--series-id must be a positive number.");
                }
                if (missing.Destination is not null && string.IsNullOrWhiteSpace(missing.Destination))
                    errors.Add("--to requires a non-empty file path.");
                if (missing.ExportFormat is not ("json" or "csv"))
                    errors.Add("--export-format must be json or csv.");
                break;
            case SubtitleDownloadCommandRequest download:
                ValidateSinglePath(download.Path, workingDirectory, mustBeFile: true, errors);
                if (download.FileId <= 0)
                    errors.Add("--file-id must be a positive OpenSubtitles file ID.");
                if (!SubtitleDownloadService.IsValidLanguage(download.Language))
                    errors.Add("--lang must be a subtitle language code.");
                if (string.IsNullOrWhiteSpace(download.Destination) ||
                    !Directory.Exists(Resolve(download.Destination, workingDirectory)))
                    errors.Add("--to must be an existing destination directory.");
                if (download.Confirmed == download.DryRun)
                    errors.Add("Choose --dry-run to check the request offline or --yes to download.");
                break;
            case SubtitleRequest subtitle:
                ValidateSinglePath(subtitle.Path, workingDirectory, mustBeFile: true, errors);
                if (string.IsNullOrWhiteSpace(subtitle.Language))
                    errors.Add("--lang cannot be empty.");
                break;
            case UndoRequest undo:
                ValidateUndo(undo, errors);
                break;
        }

        return errors;
    }

    private static void ValidateUndo(
        UndoRequest request,
        ICollection<string> errors)
    {
        var selectorCount =
            (request.SessionId.HasValue ? 1 : 0) +
            (request.Last ? 1 : 0) +
            (request.List ? 1 : 0);
        if (selectorCount != 1)
        {
            errors.Add(
                "Specify exactly one undo target: --list, --last, or a session ID.");
        }
        if (request.SessionId == Guid.Empty)
            errors.Add("Session ID cannot be empty.");
        if (request.List && request.Confirmed)
            errors.Add("--yes cannot be combined with --list.");
        if (selectorCount == 1 && request.Last && request.Output.Batch && !request.Confirmed)
            errors.Add("In batch mode, undo --last requires --yes (or --confirm). Use undo --list to inspect the journal.");
    }

    private static void ValidateRename(
        RenameRequest request,
        IDataSourceCatalog dataSources,
        string workingDirectory,
        ICollection<string> errors,
        bool deferProviderDefaults,
        AppSettings? settings)
    {
        if (request.PlanPath is not null)
        {
            ValidateSinglePath(request.PlanPath, workingDirectory, mustBeFile: true, errors);
            if (request.SavePlanPath is not null ||
                request.Paths.Count > 0 ||
                request.Pattern is not null ||
                request.MovieFormat is not null ||
                request.EpisodeFormat is not null ||
                request.OutputRoot is not null ||
                request.MovieOutputRoot is not null ||
                request.EpisodeOutputRoot is not null ||
                request.Recursive ||
                request.NoCache ||
                request.PostActions is not null ||
                request.ProviderSelection is not null ||
                request.MediaType is not null ||
                request.Mask is not null ||
                request.IgnorePatterns.Count > 0 ||
                request.NoGuess ||
                request.Lowercase ||
                request.Scene ||
                request.IncludeCompanions is not null ||
                request.RemoveEmptyFolders is not null ||
                request.Language is not null ||
                request.ReplacementsBefore.Count > 0 ||
                request.ReplacementsAfter.Count > 0 ||
                request.HitsSpecified ||
                request.Action != MediaMatch.Core.Enums.RenameAction.Move)
            {
                errors.Add(
                    "--plan cannot be combined with preview, provider, filter, action, or output overrides.");
            }
            if (!request.DryRun && !request.Confirmed && request.Output.Batch)
                errors.Add("--batch requires --yes when applying a reviewed plan.");
            return;
        }

        foreach (var patternError in CommandRenamePatternValidator.Validate(
                     settings,
                     request.Pattern,
                     request.MovieFormat,
                     request.EpisodeFormat))
        {
            errors.Add(patternError);
        }

        ValidatePaths(request.Paths, workingDirectory, errors);
        if (request.Confirmed)
            errors.Add("--yes is valid only with --plan.");
        if (request.NoGuess &&
            !request.DryRun &&
            request.Action != MediaMatch.Core.Enums.RenameAction.Test &&
            request.ProviderSelection is null &&
            request.SavePlanPath is null)
        {
            errors.Add(
                "--no-guess direct apply requires --provider with an exact ID/candidate or a reviewed plan.");
        }
        if (!request.DryRun &&
            request.Action != MediaMatch.Core.Enums.RenameAction.Test &&
            ProviderSelectionConverter.IsProviderOnly(request.ProviderSelection) &&
            request.SavePlanPath is null)
        {
            errors.Add(
                "Provider-only rename is restricted to --dry-run or --save-plan review; specify an exact ID/candidate to apply directly.");
        }
        if (request.SavePlanPath is not null && request.PostActions is not null)
            errors.Add("--save-plan cannot be combined with --apply.");
        if (request.SavePlanPath is not null && request.Confirmed)
            errors.Add("--yes is not valid with --save-plan.");
        if (request.PostActions is not null && string.IsNullOrWhiteSpace(request.PostActions))
            errors.Add("--apply requires at least one action name.");
        if (request.Pattern is not null && string.IsNullOrWhiteSpace(request.Pattern))
            errors.Add("--pattern cannot be empty.");
        if (request.MovieFormat is not null && string.IsNullOrWhiteSpace(request.MovieFormat))
            errors.Add("--movie-format cannot be empty.");
        if (request.EpisodeFormat is not null && string.IsNullOrWhiteSpace(request.EpisodeFormat))
            errors.Add("--episode-format cannot be empty.");
        foreach (var root in new[]
                 {
                     request.OutputRoot,
                     request.MovieOutputRoot,
                     request.EpisodeOutputRoot
                 })
        {
            if (root is null)
                continue;
            var fullPath = Resolve(root, workingDirectory);
            if (File.Exists(fullPath))
                errors.Add($"Output path is a file: {fullPath}");
        }

        ValidateFilter(request.Mask, request.IgnorePatterns, request.MediaType, errors);
        ValidateProvider(
            request.ProviderSelection,
            request.MediaType,
            dataSources,
            errors,
            deferProviderDefaults);
        if (ProviderSelectionConverter.TryParseMediaType(
                request.MediaType,
                out var renameMediaType) &&
            renameMediaType == MediaMatch.Core.Enums.MediaType.Music)
        {
            errors.Add("Music metadata lookup is not supported by rename.");
        }
        ValidateReplacementRules(request.ReplacementsBefore, "--replace-before", errors);
        ValidateReplacementRules(request.ReplacementsAfter, "--replace-after", errors);
    }

    private static void ValidatePaths(
        IReadOnlyList<string> paths,
        string workingDirectory,
        ICollection<string> errors)
    {
        if (paths.Count == 0)
        {
            errors.Add("--path or a positional path is required.");
            return;
        }

        foreach (var path in paths)
            ValidateSinglePath(path, workingDirectory, mustBeFile: false, errors);
    }

    private static void ValidateSinglePath(
        string path,
        string workingDirectory,
        bool mustBeFile,
        ICollection<string> errors)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            errors.Add("--path cannot be empty.");
            return;
        }

        var fullPath = Resolve(path, workingDirectory);
        if (mustBeFile && !File.Exists(fullPath))
            errors.Add($"File not found: {fullPath}");
        else if (!mustBeFile && !File.Exists(fullPath) && !Directory.Exists(fullPath))
            errors.Add($"Path not found: {fullPath}");
    }

    private static void ValidateFilter(
        string? mask,
        IReadOnlyList<string> ignore,
        string? mediaType,
        ICollection<string> errors)
    {
        if (mask is not null && string.IsNullOrWhiteSpace(mask))
            errors.Add("--mask cannot be empty.");
        foreach (var pattern in ignore)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                errors.Add("--ignore cannot be empty.");
                continue;
            }

            try
            {
                _ = new Regex(
                    pattern,
                    RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException ex)
            {
                errors.Add($"Invalid --ignore regular expression '{pattern}': {ex.Message}");
            }
        }

        if (mediaType is not null &&
            !new[] { "auto", "movie", "episode", "tv", "series", "anime", "music" }
                .Contains(mediaType, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add(
                "--media must be one of auto, movie, episode, series, tv, anime, or music.");
        }
    }

    private static void ValidateProvider(
        ProviderSelectionOptions? selection,
        string? requestedMediaType,
        IDataSourceCatalog dataSources,
        ICollection<string> errors,
        bool deferProviderDefaults)
    {
        if (selection is null)
            return;

        if (selection.Provider is not null && !dataSources.TryResolve(selection.Provider, out _))
            errors.Add($"Provider '{selection.Provider}' is not registered.");
        if (selection.MovieProvider is not null &&
            !dataSources.TryResolveMovie(selection.MovieProvider, out _))
        {
            errors.Add($"Movie provider '{selection.MovieProvider}' is not registered.");
        }
        if (selection.EpisodeProvider is not null &&
            !TryResolveEpisodeOrAnime(dataSources, selection.EpisodeProvider))
        {
            errors.Add($"Episode provider '{selection.EpisodeProvider}' is not registered.");
        }
        if (selection.AnimeProvider is not null &&
            !dataSources.TryResolveAnime(selection.AnimeProvider, out _))
        {
            errors.Add($"Anime provider '{selection.AnimeProvider}' is not registered.");
        }

        var provider = selection.Provider
            ?? (selection.MovieProvider is not null &&
                selection.EpisodeProvider is null
                    ? selection.MovieProvider
                    : selection.MovieProvider is null &&
                        selection.EpisodeProvider is not null
                            ? selection.EpisodeProvider
                            : selection.AnimeProvider
                    )
            ?? ProviderSelectionConverter.InferProvider(selection);
        var explicitProviderCount = new[]
            {
                selection.Provider,
                selection.MovieProvider,
                selection.EpisodeProvider,
                selection.AnimeProvider
            }
            .Count(value => !string.IsNullOrWhiteSpace(value));
        var hasPerMediaProviders =
            selection.Provider is null &&
            explicitProviderCount > 1;
        if (explicitProviderCount > 1 &&
            (selection.Provider is not null || !hasPerMediaProviders))
            errors.Add(
                "Use only one of --provider, --movie-api, --episode-api, or --anime-api.");
        var providerDomainConflict = false;
        var hasRequestedMediaType = ProviderSelectionConverter.TryParseMediaType(
            requestedMediaType,
            out var requestedType);
        if (hasRequestedMediaType)
        {
            var providerType = ProviderSelectionConverter.GetMediaType(selection);
            if (providerType is not null &&
                ProviderSelectionConverter.NormalizeDomain(providerType.Value) !=
                ProviderSelectionConverter.NormalizeDomain(requestedType))
            {
                providerDomainConflict = true;
                errors.Add(
                    $"--media {requestedMediaType} conflicts with the provider or ID domain {providerType}.");
            }

            if (selection.Provider is not null)
            {
                var registeredInDomain = requestedType switch
                {
                    MediaMatch.Core.Enums.MediaType.Movie =>
                        dataSources.TryResolveMovie(selection.Provider, out _),
                    MediaMatch.Core.Enums.MediaType.TvSeries =>
                        dataSources.TryResolveEpisode(selection.Provider, out _),
                    MediaMatch.Core.Enums.MediaType.Anime =>
                        dataSources.TryResolveAnime(selection.Provider, out _),
                    _ => true
                };
                if (!registeredInDomain)
                {
                    errors.Add(
                        $"Provider '{selection.Provider}' is not registered for --media {requestedMediaType}.");
                }
            }
        }
        var explicitIdCount =
            new[] { selection.ProviderId, selection.ImdbId }
                .Count(value => !string.IsNullOrWhiteSpace(value)) +
            new[]
                {
                    selection.TmdbId.HasValue,
                    selection.TvdbId.HasValue,
                    selection.TvmazeId.HasValue
                }
                .Count(value => value);
        if (explicitIdCount > 1)
            errors.Add("Use only one provider or external ID option.");
        if (hasPerMediaProviders && explicitIdCount > 0)
            errors.Add(
                "Per-media provider routes cannot be combined with an exact provider ID.");
        if (explicitIdCount > 0 &&
            explicitProviderCount == 0 &&
            !string.IsNullOrWhiteSpace(selection.ProviderId))
        {
            errors.Add("--provider-id requires an explicit provider option.");
        }
        var missingCandidateProvider =
            selection.CandidateIndex.HasValue &&
            provider is null &&
            !hasPerMediaProviders;
        if (missingCandidateProvider && !deferProviderDefaults)
        {
            errors.Add("--candidate requires an explicit provider option.");
        }
        if (selection.CandidateIndex.HasValue && explicitIdCount > 0)
            errors.Add("--candidate cannot be combined with a provider ID.");
        if (selection.ProviderId is not null &&
            (!Regex.IsMatch(
                selection.ProviderId,
                "^(?:[1-9][0-9]*|[A-Za-z]{1,6}[0-9]+)$",
                RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1))))
        {
            errors.Add(
                "--provider-id must be a positive numeric ID or a provider-defined alphanumeric ID such as a QID/IMDb ID.");
        }
        if (selection.ImdbId is not null &&
            !Regex.IsMatch(
                selection.ImdbId,
                "^tt[0-9]{7,}$",
                RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1)))
        {
            errors.Add("--id-imdb must use the tt-prefixed IMDb numeric form, for example tt0133093.");
        }
        if (selection.TmdbId is < 1)
            errors.Add("--id-tmdb must be a positive integer.");
        if (selection.TvdbId is < 1)
            errors.Add("--id-tvdb must be a positive integer.");
        if (selection.TvmazeId is < 1)
            errors.Add("--id-tvmaze must be a positive integer.");
        ValidateProviderNamespace(provider, "tmdb", selection.TmdbId.HasValue, errors);
        ValidateProviderNamespace(provider, "tvdb", selection.TvdbId.HasValue, errors);
        ValidateProviderNamespace(provider, "tvmaze", selection.TvmazeId.HasValue, errors);
        ValidateProviderNamespace(provider, "omdb", selection.ImdbId is not null, errors);
        if (explicitProviderCount == 0 && provider is not null)
        {
            var registered = provider.Equals("tmdb", StringComparison.OrdinalIgnoreCase)
                ? hasRequestedMediaType
                    ? requestedType switch
                    {
                        MediaMatch.Core.Enums.MediaType.Movie =>
                            dataSources.TryResolveMovie(provider, out _),
                        MediaMatch.Core.Enums.MediaType.TvSeries =>
                            dataSources.TryResolveEpisode(provider, out _),
                        MediaMatch.Core.Enums.MediaType.Anime =>
                            dataSources.TryResolveAnime(provider, out _),
                        _ => false
                    }
                    : dataSources.TryResolve(provider, out _)
                : provider.Equals("omdb", StringComparison.OrdinalIgnoreCase)
                    ? dataSources.TryResolveMovie(provider, out _)
                    : TryResolveEpisodeOrAnime(dataSources, provider);
            if (!registered)
                errors.Add($"Inferred provider '{provider}' is not registered.");
        }

        if (missingCandidateProvider)
        {
            return;
        }

        try
        {
            if (!providerDomainConflict &&
                selection.MovieProvider is not null &&
                selection.EpisodeProvider is not null)
            {
                _ = ProviderSelectionConverter.Convert(
                    selection,
                    requestedMediaType,
                    MediaMatch.Core.Enums.MediaType.Movie);
                _ = ProviderSelectionConverter.Convert(
                    selection,
                    requestedMediaType,
                    MediaMatch.Core.Enums.MediaType.TvSeries);
            }
            else if (!providerDomainConflict)
            {
                _ = ProviderSelectionConverter.Convert(
                    selection,
                    requestedMediaType);
            }
        }
        catch (ArgumentException ex)
        {
            errors.Add(ex.Message);
        }
    }

    private static bool TryResolveEpisodeOrAnime(
        IDataSourceCatalog dataSources,
        string provider) =>
        dataSources.TryResolveEpisode(provider, out _) ||
        dataSources.TryResolveAnime(provider, out _);

    private static void ValidateProviderNamespace(
        string? provider,
        string expectedNamespace,
        bool selected,
        ICollection<string> errors)
    {
        if (!selected || provider is null)
            return;
        if (!provider.Contains(expectedNamespace, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add(
                $"The --id-{expectedNamespace.Replace("omdb", "imdb")} identifier must be used with a registered {expectedNamespace.ToUpperInvariant()} provider.");
        }
    }

    private static void ValidateReplacementRules(
        IReadOnlyList<ReplacementRule> rules,
        string option,
        ICollection<string> errors)
    {
        foreach (var error in RenamePathTransformer.ValidateReplacementRulePairs(rules))
            errors.Add($"{option}: {error}");
    }

    private static string Resolve(string path, string workingDirectory) =>
        Path.GetFullPath(
            Path.IsPathRooted(path)
                ? path
                : Path.Combine(workingDirectory, path));
}
