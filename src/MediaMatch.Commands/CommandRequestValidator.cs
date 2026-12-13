namespace MediaMatch.Commands;

internal static class CommandRequestValidator
{
    public static IReadOnlyList<string> Validate(
        CommandRequest request,
        IDataSourceCatalog dataSources,
        string workingDirectory)
    {
        var errors = new List<string>();
        switch (request)
        {
            case ScanRequest scan:
                ValidatePaths(scan.Paths, workingDirectory, errors);
                ValidateFilter(scan.Mask, scan.IgnorePatterns, scan.MediaType, errors);
                ValidateProvider(scan.ProviderSelection, dataSources, errors);
                break;
            case MatchRequest match:
                ValidatePaths(match.Paths, workingDirectory, errors);
                ValidateFilter(match.Mask, match.IgnorePatterns, match.MediaType, errors);
                ValidateProvider(match.ProviderSelection, dataSources, errors);
                break;
            case RenameRequest rename:
                ValidateRename(rename, dataSources, workingDirectory, errors);
                break;
            case SubtitleRequest subtitle:
                ValidateSinglePath(subtitle.Path, workingDirectory, mustBeFile: true, errors);
                if (string.IsNullOrWhiteSpace(subtitle.Language))
                    errors.Add("--lang cannot be empty.");
                break;
        }

        return errors;
    }

    private static void ValidateRename(
        RenameRequest request,
        IDataSourceCatalog dataSources,
        string workingDirectory,
        ICollection<string> errors)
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
                request.Action != MediaMatch.Core.Enums.RenameAction.Move)
            {
                errors.Add(
                    "--plan cannot be combined with preview, provider, filter, action, or output overrides.");
            }
            return;
        }

        ValidatePaths(request.Paths, workingDirectory, errors);
        if (request.Confirmed)
            errors.Add("--yes is valid only with --plan.");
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
        ValidateProvider(request.ProviderSelection, dataSources, errors);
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
                errors.Add("--ignore cannot be empty.");
        }

        if (mediaType is not null &&
            !new[] { "auto", "movie", "episode", "tv", "series", "music" }
                .Contains(mediaType, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add("--media must be one of auto, movie, episode, series, tv, or music.");
        }
    }

    private static void ValidateProvider(
        ProviderSelectionOptions? selection,
        IDataSourceCatalog dataSources,
        ICollection<string> errors)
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
            !dataSources.TryResolveEpisode(selection.EpisodeProvider, out _))
        {
            errors.Add($"Episode provider '{selection.EpisodeProvider}' is not registered.");
        }
    }

    private static void ValidateReplacementRules(
        IReadOnlyList<string> rules,
        string option,
        ICollection<string> errors)
    {
        foreach (var rule in rules)
        {
            var separator = rule.IndexOf('=');
            if (separator < 1)
                errors.Add($"{option} values must use OLD=NEW syntax.");
        }
    }

    private static string Resolve(string path, string workingDirectory) =>
        Path.GetFullPath(
            Path.IsPathRooted(path)
                ? path
                : Path.Combine(workingDirectory, path));
}
