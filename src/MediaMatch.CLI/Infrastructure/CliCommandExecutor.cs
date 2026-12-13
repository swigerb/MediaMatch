using MediaMatch.CLI.Commands;
using MediaMatch.Commands;
using Microsoft.Extensions.DependencyInjection;

namespace MediaMatch.CLI.Infrastructure;

internal sealed class CliCommandExecutor(IServiceProvider services) : ICommandExecutor
{
    public async Task<CommandExecutionResult> ExecuteAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var requestedLanguage = request switch
        {
            RenameRequest rename => rename.Language,
            MatchRequest match => match.Language,
            _ => null
        };
        using var languageScope = requestedLanguage is null
            ? null
            : services.GetService<MediaMatch.Core.Configuration.IMetadataRequestContext>()
                ?.BeginLanguage(requestedLanguage);
        var exitCode = request switch
        {
            ScanRequest scan => await ExecuteMatchAsync(
                    scan,
                    "scan",
                    context,
                    cancellationToken)
                .ConfigureAwait(false),
            MatchRequest match => await ExecuteMatchAsync(
                    match,
                    "match",
                    context,
                    cancellationToken)
                .ConfigureAwait(false),
            RenameRequest rename => await ExecuteRenameAsync(
                    rename,
                    context,
                    cancellationToken)
                .ConfigureAwait(false),
            SubtitleRequest subtitle => await ExecuteSubtitleAsync(
                    subtitle,
                    context,
                    cancellationToken)
                .ConfigureAwait(false),
            CacheClearRequest => await Create<CacheClearCommand>()
                .ExecuteAsync(
                    null!,
                    new CacheClearSettings
                    {
                        Format = Format(context.OutputOptions)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            ConfigSetRequest set => await Create<ConfigSetCommand>()
                .ExecuteAsync(
                    null!,
                    new ConfigSetSettings
                    {
                        Key = set.Key,
                        Value = set.Value,
                        Format = Format(context.OutputOptions)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            ConfigGetRequest get => await Create<ConfigGetCommand>()
                .ExecuteAsync(
                    null!,
                    new ConfigGetSettings
                    {
                        Key = get.Key,
                        Reveal = get.Reveal,
                        IgnoreConfiguration = context.OutputOptions.IgnoreConfiguration,
                        Format = Format(context.OutputOptions)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            ConfigListRequest list => await Create<ConfigListCommand>()
                .ExecuteAsync(
                    null!,
                    new ConfigListSettings
                    {
                        Reveal = list.Reveal,
                        IgnoreConfiguration = context.OutputOptions.IgnoreConfiguration,
                        Format = Format(context.OutputOptions)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            ConfigDumpRequest dump => await Create<ConfigListCommand>()
                .ExecuteAsync(
                    null!,
                    new ConfigListSettings
                    {
                        Reveal = dump.Reveal,
                        IgnoreConfiguration = context.OutputOptions.IgnoreConfiguration,
                        Format = Format(context.OutputOptions)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            ConfigCheckRequest => Create<ConfigCheckCommand>()
                .Execute(
                    null!,
                    new ConfigCheckSettings
                    {
                        Format = Format(context.OutputOptions)
                    },
                    cancellationToken),
            ConfigRecoveryShowRequest recovery => await Create<ConfigRecoveryShowCommand>()
                .ExecuteAsync(
                    null!,
                    new ConfigRecoveryShowSettings
                    {
                        Reveal = recovery.Reveal,
                        Format = Format(context.OutputOptions)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            _ => throw new InvalidOperationException(
                $"No CLI adapter is registered for {request.GetType().Name}.")
        };

        return new CommandExecutionResult(
            request.Command,
            exitCode switch
            {
                MediaMatchExitCodes.Success => "success",
                MediaMatchExitCodes.UsageOrConfiguration => "error",
                MediaMatchExitCodes.Cancelled => "cancelled",
                _ => "error"
            },
            exitCode,
            HostRendered: true);
    }

    private async Task<int> ExecuteMatchAsync(
        ScanRequest request,
        string command,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        var selection = request.ProviderSelection is null
            ? null
            : ConvertSelection(request.ProviderSelection);
        var settings = new MatchSettings
        {
            Paths = ResolvePaths(request.Paths, context.WorkingDirectory),
            Recursive = request.Recursive,
            NoCache = request.NoCache,
            Mask = request.Mask,
            IgnorePatterns = request.IgnorePatterns,
            Preset = request.Preset,
            Provider = selection?.ProviderName,
            ProviderId = selection?.ProviderId,
            CandidateIndex = selection?.CandidateIndex,
            Format = Format(context.OutputOptions),
            CommandName = command,
            LookupMetadata = false,
            Hits = 10,
            Quiet = context.OutputOptions.Quiet,
            MediaTypeOverride = request.MediaType
        };
        return await Create<MatchCommand>()
            .ExecuteAsync(null!, settings, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<int> ExecuteMatchAsync(
        MatchRequest request,
        string command,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        var selection = request.ProviderSelection is null
            ? null
            : ConvertSelection(request.ProviderSelection);
        var settings = new MatchSettings
        {
            Paths = ResolvePaths(request.Paths, context.WorkingDirectory),
            Recursive = request.Recursive,
            NoCache = request.NoCache,
            Mask = request.Mask,
            IgnorePatterns = request.IgnorePatterns,
            Preset = request.Preset,
            Provider = selection?.ProviderName,
            ProviderId = selection?.ProviderId,
            CandidateIndex = selection?.CandidateIndex,
            Format = Format(context.OutputOptions),
            CommandName = command,
            LookupMetadata = !request.DetectOnly,
            Hits = request.Hits,
            Quiet = context.OutputOptions.Quiet,
            MediaTypeOverride = request.MediaType
        };
        return await Create<MatchCommand>()
            .ExecuteAsync(null!, settings, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<int> ExecuteRenameAsync(
        RenameRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        var selection = request.ProviderSelection is null
            ? null
            : ConvertSelection(request.ProviderSelection);
        var settings = new RenameSettings
        {
            Paths = ResolvePaths(request.Paths, context.WorkingDirectory),
            Pattern = request.Pattern,
            MovieFormat = request.MovieFormat,
            EpisodeFormat = request.EpisodeFormat,
            MovieOutput = ResolveOptional(request.MovieOutputRoot, context.WorkingDirectory),
            EpisodeOutput = ResolveOptional(request.EpisodeOutputRoot, context.WorkingDirectory),
            Output = ResolveOptional(request.OutputRoot, context.WorkingDirectory),
            DryRun = request.DryRun,
            Recursive = request.Recursive,
            NoCache = request.NoCache,
            Mask = request.Mask,
            IgnorePatterns = request.IgnorePatterns,
            Lowercase = request.Lowercase,
            Scene = request.Scene,
            Quiet = context.OutputOptions.Quiet,
            NoGuess = request.NoGuess,
            MediaTypeOverride = request.MediaType,
            ReplacementsBefore = request.ReplacementsBefore,
            ReplacementsAfter = request.ReplacementsAfter,
            Preset = request.Preset,
            Provider = selection?.ProviderName,
            ProviderId = selection?.ProviderId,
            CandidateIndex = selection?.CandidateIndex,
            Format = Format(context.OutputOptions),
            Action = request.Action == Core.Enums.RenameAction.Move
                ? null
                : request.Action.ToString(),
            Apply = request.PostActions,
            SavePlan = ResolveOptional(request.SavePlanPath, context.WorkingDirectory),
            Plan = ResolveOptional(request.PlanPath, context.WorkingDirectory),
            Yes = request.Confirmed,
            Interaction = context.Interaction
        };
        return await Create<RenameCommand>()
            .ExecuteAsync(null!, settings, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<int> ExecuteSubtitleAsync(
        SubtitleRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        var settings = new SubtitleSettings
        {
            Path = Resolve(request.Path, context.WorkingDirectory),
            Language = request.Language,
            Format = Format(context.OutputOptions),
            Quiet = context.OutputOptions.Quiet
        };
        return await Create<SubtitleCommand>()
            .ExecuteAsync(null!, settings, cancellationToken)
            .ConfigureAwait(false);
    }

    private T Create<T>() where T : class =>
        ActivatorUtilities.CreateInstance<T>(services);

    private static MediaMatch.Application.Matching.MatchSelection ConvertSelection(
        ProviderSelectionOptions selection)
    {
        var provider = selection.Provider
            ?? selection.MovieProvider
            ?? selection.EpisodeProvider;
        var providerId = selection.ProviderId
            ?? selection.TmdbId?.ToString()
            ?? selection.TvdbId?.ToString()
            ?? selection.TvmazeId?.ToString()
            ?? selection.ImdbId;
        return new MediaMatch.Application.Matching.MatchSelection(
            provider!,
            providerId,
            selection.CandidateIndex);
    }

    private static string[] ResolvePaths(
        IReadOnlyList<string> paths,
        string workingDirectory) =>
        paths.Select(path => Resolve(path, workingDirectory)).ToArray();

    private static string? ResolveOptional(
        string? path,
        string workingDirectory) =>
        path is null ? null : Resolve(path, workingDirectory);

    private static string Resolve(string path, string workingDirectory) =>
        Path.GetFullPath(
            Path.IsPathRooted(path)
                ? path
                : Path.Combine(workingDirectory, path));

    private static string Format(CommandOutputOptions output) =>
        output.Format == CommandOutputFormat.Json ? "json" : "table";
}
